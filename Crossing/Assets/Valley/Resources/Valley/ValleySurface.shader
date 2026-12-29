Shader "Crossing/ValleySurface"
{
    Properties
    {
        [Enum(None,0,Bearing,1,Winding,2)] _BronzeFinish("Heavy bronze", Float) = 0
        [ToggleUI] _CourtFinish("Market shell and apron", Float) = 0
        [HideInInspector] _TerminalFinish("Custodian tidal terminal", Float) = 0
        [ToggleUI] _RidgeEquipment("Reflect cool sky on equipment", Float) = 0
        [HideInInspector] _RareCargo("Rare ore", Float) = 0
        [HideInInspector] _RidgeScar("Skin area", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeLoss("Missing health", Float) = 0
        [HideInInspector] _BrokenSupport("Failed fitting rest centre and inverse reach", Vector) = (0,0,0,0)
        [PerRendererData] [HideInInspector] _RidgeRoleHistory("Rigid role history", Float) = 0
        _Stone("River rock", 2D) = "gray" {}
        _Asphalt("Asphalt", 2D) = "gray" {}
        _Plate("Deck", 2D) = "gray" {}
        _Soil("Sediment", 2D) = "grey" {}
        _BranchMap("Broadleaf and pine", 2D) = "white" {}
        [Normal] _BranchBump("Leaf relief", 2D) = "bump" {}
        _FrondMap("Fern and fir", 2D) = "white" {}
        [Normal] _FrondBump("Fern and fir relief", 2D) = "bump" {}
        _Bark("Bark", 2D) = "grey" {}
        [Normal] _BarkBump("Bark relief", 2D) = "bump" {}
        _Parcels("Field edges and loading marks", 2D) = "black" {}
        [HideInInspector] _Habitat("Water, drainage, stone and roots", 2D) = "black" {}
        [HideInInspector] _BankFloor("Bank hollows and old stands", 2D) = "black" {}
        [HideInInspector] _Litter("Forest pigment and relief", 2D) = "black" {}
        [HideInInspector] _LitterResponse("Forest cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _LitterMetres("Public woodland repeat (m)", Float) = 0
        [HideInInspector] _Ballast("Worn gravel and relief", 2D) = "black" {}
        [HideInInspector] _BallastResponse("Gravel cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _BallastMetres("Public aggregate repeat (m)", Float) = 0
        [HideInInspector] _Loam("Ground 024 pigment and relief", 2D) = "black" {}
        [HideInInspector] _LoamResponse("Loam cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _LoamMetres("Woodland soil repeat (m)", Float) = 0
        [HideInInspector] _TrackBed("Stony dirt path pigment and relief", 2D) = "black" {}
        [HideInInspector] _TrackBedResponse("Track cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _TrackBedMetres("Stony path repeat (m)", Float) = 0
        [HideInInspector] _StoneHeight("Rock Face 03 height", 2D) = "gray" {}
        [HideInInspector] _SoilHeight("Rocky Terrain 02 height", 2D) = "gray" {}
        [HideInInspector] _AsphaltHeight("Worn Asphalt height", 2D) = "gray" {}
        [HideInInspector] _StoneMetres("Rock Face 03 repeat (m)", Float) = 2.7
        [HideInInspector] _SoilMetres("Rocky Terrain 02 repeat (m)", Float) = 90
        [HideInInspector] _AsphaltMetres("Worn Asphalt repeat (m)", Float) = 2
        [HideInInspector] _BedrockFrame("Bedrock strike and phase in metres", Vector) = (1,0,0,0)
        [HideInInspector] _BankAxes("Bed strike and cross-strike in radial Z", Vector) = (1,0,0,-1)
        [HideInInspector] _BankArea("Bank minimum and extent in metres", Vector) = (0,0,0,0)
        [HideInInspector] _ParcelTint("Public ground colour and coverage", 2D) = "black" {}
        [HideInInspector] _ParcelRelief("Public slopes, film and grass", 2D) = "black" {}
        [HideInInspector] _ParcelLod("Ground texel pitch in metres", Float) = 0
        [HideInInspector] _GroundCoverMap("Filtered public verge sprays", 2D) = "black" {}
        [HideInInspector] _GroundCoverGrid("Origin and inverse metres", Vector) = (0,0,0,0)
        [HideInInspector] _GroundCoverEye("Observer and focal pixels", Vector) = (0,0,0,0)
        [HideInInspector] _GroundGreen("Green linear colour", Vector) = (0,0,0,0)
        [HideInInspector] _GroundSedge("Sedge linear colour", Vector) = (0,0,0,0)
        _Canopy("Mixed crop leaves and stubble", 2D) = "gray" {}
        _CanopyMix("Crop canopy detail", Range(0,1)) = 0
        _Cultivated("Worked ground", Float) = 0
        _RouteExtent("Survey size and origin", Vector) = (512,160,256,64)
        _ParcelDepth("Inland field depth in metres", Float) = 160
        _ShelfBays("Industrial bay centres and half width", Vector) = (0,0,0,0)
        _ShelfLanes("Spine half width and service street", Vector) = (0,0,0,0)
        _WorksPlan("Bank wear, ring radius and outer tread", Vector) = (0,0,0,0)
        _FieldCuts("West and east field skew and offset", Vector) = (0,0,0,0)
        [HideInInspector] _Drill("Drill spacing and bend", Vector) = (1,0,0,0)
        [HideInInspector] _PlantingPhase("Row phase", Float) = 0
        [HideInInspector] _LandscapeRim("Shared watershed edges", Vector) = (0,0,0,0)
        [HideInInspector] _WearCells("Observed ground cells", 2D) = "black" {}
        [HideInInspector] _WearPatches("Compacted ground and char", 2D) = "black" {}
        [HideInInspector] _WearGrid("Ground origin, inverse cell size and patch columns", Vector) = (0,0,0,0)
        [HideInInspector] _FootingCuts("Visible foundation sections", 2D) = "black" {}
        [HideInInspector] _FootingGrid("Foundation grid origin, scale and count", Vector) = (0,0,0,0)
        [HideInInspector] _FootingShape("Foundation half axes, inset and trim", Vector) = (0,0,0,0)
        _HighBank("Upper reach centre, half width and bearing edges", Vector) = (0,0,0,0)
        _LowBanks("Lower reach centres and half widths", Vector) = (0,0,0,0)
        _Verge("Path, planting, runoff, extent", 2D) = "black" {}
        _InlandWorks("West service road", Vector) = (0,0,0,0)
        _InlandEast("East service road", Vector) = (0,0,0,0)
        _OuterWorks("West rear approaches", Vector) = (0,0,0,0)
        _OuterEast("East rear approaches", Vector) = (0,0,0,0)
        _VergeMap("Verge world scale and offset", Vector) = (0,0,0,0)
        [Normal] _StoneBump("Stone relief", 2D) = "bump" {}
        _StoneRough("Stone roughness", 2D) = "grey" {}
        [Normal] _AsphaltBump("Asphalt relief", 2D) = "bump" {}
        _AsphaltRough("Asphalt roughness", 2D) = "grey" {}
        [Normal] _SoilBump("Soil relief", 2D) = "bump" {}
        _SoilRough("Soil roughness", 2D) = "grey" {}
        [Normal] _PlateBump("Plate relief", 2D) = "bump" {}
        _PlateRough("Plate roughness", 2D) = "grey" {}
        [HideInInspector] _SurveyWater("Public sea level (m)", Float) = 0
        _Surface("Surface", Float) = 0
        _FlushDeck("Inspection deck", Float) = 0
        [HideInInspector] _SpanBay("Rest station and local deck mask", Vector) = (0,0,0,0)
        [HideInInspector] _ApronSize("Service slab half axes and scale", Vector) = (0,0,0,0)
        [HideInInspector] _ApronBanks("Outer socket offsets and half count", Vector) = (0,0,0,0)
        [HideInInspector] _ApronEdge("Corner, socket radius, skirt and district", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "RidgeCondition.hlsl"
            #if defined(CROSSING_PLANT_INDIRECT)
                #include "RidgePlantPoses.hlsl"
            #endif

            struct Input
            {
                float3 local : POSITION;
                float3 normal : NORMAL;
                float4 color : COLOR;
                float4 edges : TEXCOORD0;
                #if defined(CROSSING_PLANT_INDIRECT)
                    uint plantInstance : SV_InstanceID;
                #else
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                #endif
            };

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 color : COLOR;
                float3 local : TEXCOORD2;
                half3 localNormal : TEXCOORD3;
                float4 edges : TEXCOORD4;
                half foreground : TEXCOORD5;
                #if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                #endif
            };

            CBUFFER_START(UnityPerMaterial)
                float _Surface, _FlushDeck, _Cultivated;
                float4 _RouteExtent, _ShelfBays, _ShelfLanes, _WorksPlan;
                float4 _HighBank, _LowBanks, _LandscapeRim;
                float4 _BankArea, _BankAxes, _BedrockFrame;
                float _StoneMetres, _SoilMetres, _AsphaltMetres, _LitterMetres;
                float _BallastMetres, _SurveyWater;
                float _LoamMetres, _TrackBedMetres;
                float4 _FieldCuts, _Drill;
                float _PlantingPhase, _ParcelLod;
                float4 _GroundCoverEye, _GroundCoverGrid, _GroundGreen, _GroundSedge;
                float4 _FootingGrid, _FootingShape;
                float4 _WearGrid;
                float4 _VergeMap, _InlandWorks, _InlandEast, _OuterWorks, _OuterEast;
                float _CanopyMix, _BronzeFinish, _CourtFinish, _RidgeEquipment, _RareCargo, _ParcelDepth;
                float4 _RidgeScar;
                float4 _SpanBay;
                float4 _ApronSize, _ApronBanks, _ApronEdge;
                float _RidgeLoss;
                float4 _BrokenSupport;
                float _TerminalFinish;
            CBUFFER_END
            #include "RidgeAperture.hlsl"
            #include "RidgeFootingCuts.hlsl"

            #include "RidgeWeather.hlsl"
            float _ValleyQuality, _ValleyCollapse;
            // Shared with standing blades. Zero is the production stand.
            // Survey offsets in [-1,1] for dry extent, sedge extent, seed
            // heads and exposed mineral. Bind before composing the parcels.
            half4 _RidgeHeathLook;
            // Zero is the field material. The bounded inspection vector controls
            // twig scale, leaf relief, canopy light and weathered rock response.
            // It never modifies the survey, species, placement or exposure.
            float4 _RidgeGroveStudy;
            TEXTURE2D(_BranchMap); SAMPLER(sampler_BranchMap);
            TEXTURE2D(_BranchBump);
            TEXTURE2D(_FrondMap);
            TEXTURE2D(_FrondBump);

            // Rebuilt conifers opt in at native transfer. Kind 0
            // includes ordinary foliage. Cutouts use 1/2 (leaf and pine)
            // or 4/5 (fern and fir). Kind 3 is rigid conifer bark.
            bool FirBark(float kind)
            {
                return _Surface == 3 && _FlushDeck > .5 && abs(kind - 3) < .001;
            }

            // Rigid Quay*Wood has alpha byte 3 and zero wind, UV and kind.
            // It can arrive with the windbreak batch or with field works.
            bool LimbTag(float alpha)
            {
                return alpha >= .0105 && alpha <= .013;
            }

            bool BarkBand(float alpha)
            {
                return _Surface == 2 && _FlushDeck > .5 && LimbTag(alpha);
            }

            // Understory's right-hand 2048 page has seven pinned native
            // fir sockets. The reduced levels omit shoulder vertices but
            // share the sockets. Recover coordinates at the authored pixel
            // centres before interpolation, independently of eye and wind.
            float2 FirSocket(float2 uv)
            {
                float2 p = uv*2048-.5;
                float4 frame;
                if (p.y<1200 || (p.x>1000 && p.y>1240 && p.y<1260))
                {
                    float divide = p.y<820 ? 1198 : (p.y<1080 ? 1510 : 1300);
                    frame = p.x>divide ? float4(1615,349,1.52/801,1.03/801)
                                       : float4(988,461,1./794,1./794);
                }
                else if (p.x>1380 || (p.x>1246 && p.y>1558))
                    frame = float4(1654,1294,1.72/718,1.07/718);
                else if (p.x>1000 && p.y>1560)
                    frame = float4(1143,1581,1.64/287,1.03/287);
                else if (p.x<700 || (p.x<955 && p.y>1514))
                    frame = float4(625,1411,1.52/589,1.07/589);
                else if (p.x<995 && (p.x<955 || p.y<1450 || p.y>1490))
                    frame = float4(886,1271,1./220,1./220);
                else
                    frame = float4(1106,1231,.97/323,1./323);
                return (p-frame.xy)*frame.zw;
            }

            Varying ValleyVertex(Input v, bool animate, bool forward)
            {
                Varying o;
                #if defined(CROSSING_PLANT_INDIRECT)
                    uint plantIndex = PlantIndex(v.plantInstance);
                #else
                    UNITY_SETUP_INSTANCE_ID(v);
                #endif
                o.local = v.local;
                o.localNormal = v.normal;
                RidgeYield(v.local,v.normal,_RidgeScar,_RidgeLoss);
                #if defined(CROSSING_PLANT_INDIRECT)
                    o.world = PlantPosition(plantIndex, v.local);
                #else
                    o.world = TransformObjectToWorld(v.local);
                #endif
                if (_Surface > 2.5 && animate)
                {
                    float weight = saturate(v.edges.x);
                    float wind = sin(dot(o.world.xz,float2(.66,.43)) + 1.76 * _ValleySeconds);
                    o.world.xz += float2(.051,.019) * weight * (wind + .37 * sin(_ValleySeconds * 3 + o.world.y * 1.6));
                }
                o.clip = TransformWorldToHClip(o.world);
                o.foreground = 0;
                UNITY_BRANCH if (_RidgePlantClearance.y >= 8 && _FlushDeck > .5 && _RidgeEquipment < .5 &&
                                (_Surface == 3 || _Surface == 2))
                {
                    #if defined(CROSSING_PLANT_INDIRECT)
                        float3 socket = _PlantPoses[plantIndex].origin.xyz;
                    #else
                        float3 socket = TransformObjectToWorld(float3(0,0,0));
                    #endif
                    o.foreground = RidgeForegroundStand(socket);
                }
                #if defined(CROSSING_PLANT_INDIRECT)
                    o.normal = PlantNormal(plantIndex, v.normal);
                #else
                    o.normal = TransformObjectToWorldNormal(v.normal);
                #endif
                // The Quay leaf mesh also carries bare snags above the
                // one-metre nursery. Include the terminal trunk and the
                // slim conifer stems by their rigid RGB8 tags. Only their
                // tips can clear a metre. Classifying those vertices alone
                // would interpolate through two cutout kinds on one stem.
                if (_Surface == 3 && forward && _FlushDeck > .5 && _RidgeEquipment < .5 &&
                    all(v.edges==0) && v.color.a==0 && v.color.r>v.color.g && v.color.g>v.color.b &&
                    (v.local.y>1 || all(abs(v.color.rgb*255-float3(16,10,6))<.5) ||
                     all(abs(v.color.rgb*255-float3(32,17,8))<.5)))
                    v.edges.w = 3;
                // Translate the wood tag before interpolation. Meter the scan
                // with the same planted axes as a fir. Keep the original rest
                // geometry for depth and shadow, and never reinterpret a spray.
                if (forward && _Surface == 3 && _FlushDeck > .5 && _RidgeEquipment < .5 &&
                    LimbTag(v.color.a) && all(v.edges == 0))
                {
                    v.color.a = 0;
                    v.edges.w = 3;
                }
                o.color = v.color;
                o.edges = v.edges;
                // Rigid bedrock instances inherit the world-space contact of the static cut.
                // The negative lane carries the water datum in z.
                if (_Surface == 1 && v.edges.w == 21 && v.edges.y < 0)
                {
                    o.local = o.world;
                    o.localNormal = o.normal;
                    o.edges = float4(-1,0,o.world.y-v.edges.z,21);
                }
                // One stable flush per root in either submission path.
                // Neither the animated position nor the packed index is
                // stable when an adjacent tree disappears.
                if (_Surface==3 && _FlushDeck>.5 &&
                    (v.edges.w==5 || (forward && v.edges.w==1 && v.local.y>1)))
                {
                    #if defined(CROSSING_PLANT_INDIRECT)
                        float2 root = _PlantPoses[plantIndex].origin.xz;
                    #else
                        float2 root = TransformObjectToWorld(float3(0,0,0)).xz;
                    #endif
                    float2 seed = frac(root*float2(.107,.149));
                    float flush = frac((seed.x+.31)*(seed.y+.74)*11.21);
                    if (v.edges.w==5)
                    {
                        // The needle scan needs no box projection. Carry
                        // the socket in those two lanes, leaving the local
                        // height, actual normals, bend and planted pose intact.
                        float2 sprig = FirSocket(v.edges.yz);
                        sprig.x = (flush<.5 ? -sprig.x : sprig.x) + (.12*flush-.06)*sprig.y;
                        o.local.xz = sprig;
                        // Retain the master's red-blue contrast. It separates
                        // the cooler firs from the warm larch even at the
                        // lowest level. Age at this root changes brightness,
                        // never the species encoded by the branch.
                        float cohort = smoothstep(.13,.95,flush);
                        o.color.rgb *= lerp(.76,1.27,cohort);
                    }
                    else
                        o.color.rgb *= lerp(float3(.82,.88,1.05),float3(1.31,1.06,.71),flush);
                }
                // Only a tagged field-works vertex denotes a limb. Equipment
                // reuses byte 3 and interpolated lights cross it between vertices.
                // Limbs have no panel edge distances. Mark their spare lane here.
                if (_RidgeEquipment < .5 && BarkBand(v.color.a)) o.edges.z = -1;
                if (forward && FirBark(v.edges.w))
                {
                    // Reject a mixed bark and spray payload before reusing
                    // the two spare lanes on the forward path.
                    if (any(v.edges.xyz != 0) || v.color.a != 0 || v.edges.w != 3)
                        o.edges.w = 0;
                }
                if (forward && (FirBark(o.edges.w) || (_RidgeEquipment<.5 && BarkBand(v.color.a))))
                {
                    // Resolve both nurseries into planted metres before
                    // interpolation. Keep the authored channels, including
                    // the field-works aperture marker in Z, independent.
                    #if defined(CROSSING_PLANT_INDIRECT)
                        PlantPose axes = _PlantPoses[plantIndex];
                        float3 scale = float3(length(axes.right.xyz),length(axes.up.xyz),length(axes.forward.xyz));
                        float3 root = axes.origin.xyz;
                        float stem = axes.up.y;
                    #else
                        float4x4 axes = GetObjectToWorldMatrix();
                        float3 scale = float3(length(axes._m00_m10_m20),length(axes._m01_m11_m21),length(axes._m02_m12_m22));
                        float3 root = axes._m03_m13_m23;
                        float stem = axes._m11;
                    #endif
                    scale = max(scale,1e-5);
                    o.local *= scale;
                    o.localNormal = normalize(v.normal/scale);
                    // Fallen timber is seated along its length. Measure
                    // moisture up from that axis instead of drying the tip
                    // by the full length of the log.
                    float prone = 1-smoothstep(.33,.73,abs(stem)/scale.y);
                    float rise = o.world.y-root.y-prone*v.local.y*stem;
                    float seed = frac(dot(root.xz,float2(.107,.149)));
                    o.edges.xy = float2(rise,seed);
                }
                #if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                    UNITY_TRANSFER_INSTANCE_ID(v,o);
                #endif
                return o;
            }

            Varying DepthVertex(Input v)
            {
                // The rescue exercise retains its original static depth and shadows.
                return ValleyVertex(v, _FlushDeck > .5, false);
            }

            // RidgeGrove stores wind, UV and kind in one channel. Stock Lit
            // depth passes use .xy for UV and would leave solid, static cards.
            bool HasSpray(float4 edges)
            {
                return _Surface == 3 && _FlushDeck > .5 &&
                    (abs(edges.w - 1) < .001 || abs(edges.w - 2) < .001 ||
                     abs(edges.w - 4) < .001 || abs(edges.w - 5) < .001);
            }

            float2 SprayUV(float4 edges)
            {
                float column = round(edges.w) - (edges.w > 3.5 ? 4 : 1);
                return float2((edges.y + column) * .5, edges.z);
            }

            // A whole scanned branch on a metre-wide billow reads as
            // one solid blade. Resolve the large forks on that real stem,
            // retaining the original filtered spray on small or distant
            // cards. The bend has already been applied. Reuse its lane for
            // the split and selected side, preserving the authored UVs.
            void SizeBranch(inout Varying i)
            {
                UNITY_BRANCH if (abs(i.edges.w-1)<.001 && _Surface==3 && _FlushDeck>.5)
                {
                    float2 dx = ddx(i.edges.yz), dy = ddy(i.edges.yz);
                    float footprint = abs(dx.x*dy.y-dx.y*dy.x);
                    float area = length(cross(ddx(i.world),ddy(i.world)))/max(footprint,1e-10);
                    // Split a large spray while a separate leaf still occupies
                    // several pixels. Thin edge-on strips lose the cross shoots
                    // sooner. Root the transition in the card's metric area.
                    float narrow = max(dot(dx,dx),dot(dy,dy));
                    float resolved = (1-smoothstep(1./370,1./71,footprint))
                        * (1-smoothstep(.016,.094,narrow));
                    float fork = smoothstep(.068,.276,area*exp2(_RidgeGroveStudy.x));
                    i.edges.x = fork*smoothstep(.93,1.48,i.local.y)*resolved;
                }
                else if (abs(i.edges.w-5)<.001 && _Surface==3 && _FlushDeck>.5)
                {
                    // Never ask the mip tail to carry five separate shoots.
                    float2 dx = ddx(i.local.xz), dy = ddy(i.local.xz);
                    float footprint = abs(dx.x*dy.y-dx.y*dy.x);
                    float narrow = max(dot(dx,dx),dot(dy,dy));
                    // Keep the original socket and the five-shoot projection
                    // simultaneously through the transition. Edge-on cards
                    // lose blade resolution before their area runs out.
                    i.edges.x = (1-smoothstep(1./400,1./100,footprint))*
                        (1-smoothstep(.014,.094,narrow));
                }
            }

            // First the leader, then two staggered pairs on its rachis.
            // Only one side shoot can cover this coordinate. Transform the
            // two gradient vectors alongside the scan on mirrored shoots.
            float2 BranchUV(float4 edges, bool lateral, out float4 jac)
            {
                float split = abs(edges.x);
                float2 p = edges.yz-float2(.5,0);
                if (!lateral)
                {
                    float k = split*split*split;
                    float width = 1+1.47*k;
                    jac = float4(width,0,0,1-.94*k*(1-2*p.y));
                    return float2(.25+.5*width*p.x,p.y*(1-.94*k*(1-p.y)));
                }
                float side = p.x<0 ? -1 : 1;
                bool upper = p.y > .38+.03*side+.48*abs(p.x);
                p.y -= upper ? .452+.031*side : .134+.026*side;
                float a = upper ? .58+.044*side : .724-.036*side;
                float b = sqrt(1-a*a);
                float2 size = rcp(float2(.461,.48)*(.80+.20*split));
                jac = float4(b*side,-a,a*side,b)*size.xxyy;
                return float2(.25+.5*dot(jac.xy,p),dot(jac.zw,p));
            }

            float2 BranchStep(float4 jac, float2 delta)
            {
                return float2(.5*dot(jac.xy,delta),dot(jac.zw,delta));
            }

            // Keep a continuous central leader at the socket. A lower
            // pair of spreading shoots and an upper pair of rising tips
            // overlap it. At most one lateral sample per covered pixel.
            float2 NeedleUV(float2 p, bool lateral, out float4 jac)
            {
                jac = float4(1./.42,0,0,1);
                if (lateral)
                {
                    float side = p.x<0 ? -1 : 1;
                    bool upper = p.y>.38+.03*side+.37*abs(p.x);
                    p.y -= (upper ? .405 : .103)+.03*side;
                    float a = (upper ? .61 : .74)+.04*side;
                    float b = sqrt(1-a*a);
                    jac = float4(b*side,-a,a*side,b)/float4(.42,.42,.505,.505);
                }
                float2 q = float2(dot(jac.xy,p),dot(jac.zw,p));
                jac *= 794./2048;
                return float2(.5,0)+(float2(988.5,461.5)+794*q)/float2(4096,2048);
            }

            bool OnNeedle(float2 uv)
            {
                // Exclude the neighbouring twig islands at the shoulders.
                float2 p = (uv*float2(4096,2048)-float2(3036.5,461.5))/794;
                float width = min(.49,min(.03+1.08*p.y,.061+1.29*(.98-p.y)));
                return p.y>=0 && p.y<=.98 && abs(p.x)<width;
            }

            half3 SprayColor(inout float4 edges, float2 socket)
            {
                float2 uv = SprayUV(edges);
                float2 dx = ddx(edges.yz), dy = ddy(edges.yz);
                float2 stemDx = ddx(socket), stemDy = ddy(socket);
                half4 texel;
                UNITY_BRANCH if (edges.w>4.5 && edges.x>0)
                {
                    float4 leader, shoulder;
                    float2 stem = NeedleUV(socket,false,leader);
                    float2 tip = NeedleUV(socket,true,shoulder);
                    texel = SAMPLE_TEXTURE2D_GRAD(_FrondMap,sampler_BranchMap,stem,
                        BranchStep(leader,stemDx),BranchStep(leader,stemDy));
                    if (!OnNeedle(stem)) texel.a = 0;
                    if (OnNeedle(tip))
                    {
                        half4 tuft = SAMPLE_TEXTURE2D_GRAD(_FrondMap,sampler_BranchMap,tip,
                            BranchStep(shoulder,stemDx),BranchStep(shoulder,stemDy));
                        if (tuft.a>=.45h)
                        {
                            texel = tuft;
                            edges.x = -edges.x;
                        }
                    }
                    float split = abs(edges.x);
                    UNITY_BRANCH if (split < 1)
                    {
                        // Blend coverage and associated colour together, before
                        // every pass applies the same alpha test. Transparent
                        // atlas gutters must not darken the residual needles.
                        float4 socketScan = SAMPLE_TEXTURE2D_GRAD(_FrondMap,sampler_BranchMap,uv,
                            dx*float2(.5,1),dy*float2(.5,1));
                        float2 cover = float2((1-split)*socketScan.a,split*texel.a);
                        float alpha = cover.x+cover.y;
                        texel.rgb = (socketScan.rgb*cover.x+texel.rgb*cover.y)/max(.001,alpha);
                        texel.a = alpha;
                        edges.x = sign(edges.x)*cover.y/max(.001,alpha);
                    }
                }
                else if (edges.w > 3.5)
                    texel = SAMPLE_TEXTURE2D(_FrondMap, sampler_BranchMap, uv);
                else if (edges.w<1.5 && edges.x>0)
                {
                    float4 mainBasis, sideBasis;
                    float2 mainUV = BranchUV(edges,false,mainBasis);
                    float2 sideUV = BranchUV(edges,true,sideBasis);
                    texel = SAMPLE_TEXTURE2D_GRAD(_BranchMap,sampler_BranchMap,
                        clamp(mainUV,0,float2(.5,1)),BranchStep(mainBasis,dx),BranchStep(mainBasis,dy));
                    if (mainUV.x<=0 || mainUV.x>=.5) texel.a = 0;
                    if (all(sideUV>0) && all(sideUV<float2(.5,1)))
                    {
                        half4 sprig = SAMPLE_TEXTURE2D_GRAD(_BranchMap,sampler_BranchMap,
                            sideUV,BranchStep(sideBasis,dx),BranchStep(sideBasis,dy));
                        if (sprig.a*min(1,edges.x*5)>=.45h)
                        {
                            texel = sprig;
                            edges.x = -edges.x;
                        }
                    }
                }
                else
                    texel = SAMPLE_TEXTURE2D(_BranchMap, sampler_BranchMap, uv);
                clip(texel.a - .45h);
                return texel.rgb;
            }

            // Rebuild the tangent frame from the posed surface and UV gradients.
            float3 Relief(float3 p, float2 uv, float3 n, float3 tangentNormal, float amount)
            {
                float3 dp1 = ddx(p), dp2 = ddy(p);
                float2 du1 = ddx(uv), du2 = ddy(uv);
                float3 a = cross(dp2,n), b = cross(n,dp1);
                float3 tangent = a * du1.x + b * du2.x;
                float3 bitangent = a * du1.y + b * du2.y;
                float gain = rsqrt(max(1e-16, max(dot(tangent,tangent),dot(bitangent,bitangent))));
                return normalize(n + (tangent * tangentNormal.x + bitangent * tangentNormal.y) * gain * amount);
            }

            // A private condition names a failed side only. Show crushed
            // cladding wrapping the part, never a guessed projectile hole.
            // The rest frame stays with the fold and the articulated rails.
            // Return stripped paint, tarnish, bright splinter edges and cavity.
            float4 FailedFitting(Varying i, inout float3 n)
            {
                float3 p = (i.local - _BrokenSupport.xyz) * _BrokenSupport.w;
                float across = p.x + .43*p.y;
                float along = p.z - .17*p.y;
                float px = clamp(length(fwidth(p)),.003,.3);
                float fine = 1-smoothstep(.015,.083,px);
                float fold = along + .47*across - .54*abs(across-.12);
                float2 grain = float2(9*across+6*along,11*along-4*across);
                // Splinter boundaries vary by facet. Attenuate subpixel chips
                // before filtering the larger buckle at command distance.
                float2 cell = floor(grain);
                float seed = frac(dot(cell,float2(.437,.742))+.136*cell.x*cell.y);
                float2 cut = frac(grain)-.5;
                float nick = saturate(1-2.3*max(abs(cut.x+.32*cut.y),abs(cut.y-.2*cut.x)));
                float chip = nick*(seed-.33)*fine;
                float tear = abs(fold-.15*abs(across+.08)+.023*chip);
                float spur = abs(along-.33*across+.07)+.64*abs(across+.13);
                float split = min(tear+.09*abs(across+.05),spur);
                float wedge = max(.54*abs(across+.16)+.35*abs(along),abs(fold));
                float width = min(wedge,split+.075) - .17*chip;
                float bare = 1-smoothstep(.115,.31+px,width);
                float crush = 1-smoothstep(.014,.109+px,split);
                float rip = 1-smoothstep(.006,.037+px,split);
                float edge = saturate((1-smoothstep(.012,.055+px,abs(width-.14)))*(.56+chip)
                                    + 1.65*chip + .86*(crush-rip));
                // Resolve the surface gradient of the depression in world
                // space for both forward light and camera normals. No change
                // to the silhouette, shadow caster or authoritative receiver.
                float depth = (-.032*crush + .008*edge - .009*rip)/_BrokenSupport.w;
                float3 dx = ddx(i.world), dy = ddy(i.world);
                float3 r = cross(dy,n), s = cross(n,dx);
                float det = dot(dx,r);
                float3 grad = r*ddx(depth) + s*ddy(depth);
                float gain = min(rcp(max(abs(det),1e-10)),rsqrt(max(dot(grad,grad),1e-20)));
                n = normalize(n - grad * (sign(det)*gain*fine));
                return float4(bare,saturate(.32+.53*crush+chip),edge*fine,rip*fine);
            }

            // The active GTAO raster pass reads camera normals. Keep the
            // same folded lamina and relief in that pass and in forward.
            float3 SprayTilt(float3 px, float3 py, float2 dx, float2 dy,
                             float3 n, float2 bump, out float3 normal)
            {
                // The two windings share authored normals. Transport the
                // actual U and V axes onto that smooth crown rather than
                // deriving their sign from screen handedness. Smooth folds
                // keep the same ribs on a reverse view and in depth normals.
                float side = dx.x*dy.y < dx.y*dy.x ? -1 : 1;
                float3 tangent = SafeNormalize((px*dy.y-py*dx.y)*side);
                float3 across = (py*dx.x-px*dy.x)*side;
                normal = SafeNormalize(cross(tangent,across));
                float face = dot(n,normal);
                float3 bitangent = cross(normal,tangent);
                normal *= face<0 ? -1 : 1;
                float3 change = (normal+n)*rcp(1+abs(face));
                tangent -= change*dot(n,tangent);
                bitangent -= change*dot(n,bitangent);
                return tangent*bump.x+bitangent*bump.y;
            }

            float3 SprayNormal(Varying i)
            {
                float2 uv = SprayUV(i.edges);
                float2 dx = ddx(uv), dy = ddy(uv);
                float2 socketUV = uv, socketDx = dx, socketDy = dy;
                float2 stemDx = ddx(i.local.xz), stemDy = ddy(i.local.xz);
                float3 px = ddx(i.world), py = ddy(i.world);
                bool crown = i.edges.w<1.5 && abs(i.edges.x)>0;
                if (crown)
                {
                    float4 basis;
                    uv = BranchUV(i.edges,i.edges.x<0,basis);
                    dx = BranchStep(basis,dx*float2(2,1));
                    dy = BranchStep(basis,dy*float2(2,1));
                }
                bool shoot = i.edges.w>4.5 && abs(i.edges.x)>0;
                if (shoot)
                {
                    float4 basis;
                    uv = NeedleUV(i.local.xz,i.edges.x<0,basis);
                    dx = BranchStep(basis,stemDx);
                    dy = BranchStep(basis,stemDy);
                }
                // Keep cutout coverage on its original mip. Resolve the
                // scanned veins a little earlier on resolved broad leaves.
                float wide = max(dot(dx,dx),dot(dy,dy));
                float detail = 1-smoothstep(.00016,.0036,wide);
                float gain = 1-.27*detail;
                float3 bump;
                UNITY_BRANCH if (shoot)
                    bump = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_FrondBump,sampler_BranchMap,uv,dx,dy));
                else if (i.edges.w > 3.5)
                    bump = UnpackNormal(SAMPLE_TEXTURE2D(_FrondBump, sampler_BranchMap, uv));
                else
                    bump = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BranchBump, sampler_BranchMap, uv, gain*dx, gain*dy));
                float3 n = normalize(i.normal);
                bool fern = abs(i.edges.w-4)<.001;
                float3 normal;
                float3 slope = SprayTilt(px,py,dx,dy,n,bump.xy,normal);
                float face = dot(n,normal);
                // The socket and shoot have different handedness and scale.
                // Combine the two slopes in world space using visible coverage.
                UNITY_BRANCH if (shoot && abs(i.edges.x)<1)
                {
                    float3 baseBump = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(
                        _FrondBump,sampler_BranchMap,socketUV,socketDx,socketDy));
                    float3 rootNormal;
                    float3 baseSlope = SprayTilt(px,py,socketDx,socketDy,n,baseBump.xy,rootNormal);
                    slope = lerp(baseSlope,slope,abs(i.edges.x));
                }
                // Minified foliage keeps mass, not a sparkling specular rim.
                float strength = lerp(.49,fern ? 1.21 : (i.edges.w<1.5 ? .86 : .76),detail);
                if (i.edges.w<1.5 && _FlushDeck>.5)
                {
                    // Mip filtering of the scanned spray collapses its local
                    // normal spread. Carry the bend of a resolved lamina over
                    // the smoothed crown, then release it below pixel scale.
                    float visible = 1-smoothstep(.0009,.009,wide);
                    strength += visible*(.24+.18*_RidgeGroveStudy.y);
                }
                strength *= smoothstep(.02,.24,abs(face));
                float3 fold = SafeNormalize(n+slope*strength);
                if (fern || i.edges.w>4.5 || (i.edges.w<1.5 && i.local.y>1))
                {
                    // Each spray has two windings sharing a folded normal.
                    // Select the visible side from the actual posed triangle,
                    // keeping the scan relief and the whole fold together.
                    // A curl cannot point behind the viewer in camera normals.
                    float3 eye = GetWorldSpaceNormalizeViewDir(i.world);
                    float winding = dot(normal,eye)<0 ? -1 : 1;
                    fold += normal*max(0,.22-dot(normal,fold));
                    fold *= winding;
                    fold = SafeNormalize(fold + eye*max(0,.035-dot(eye,fold)));
                }
                return fold;
            }

            // Shared by the live surface and the public colour pass.
            TEXTURE2D(_Bark); SAMPLER(sampler_Bark);
            TEXTURE2D(_BarkBump);
            TEXTURE2D(_Stone); SAMPLER(sampler_Stone);
            TEXTURE2D(_Asphalt); SAMPLER(sampler_Asphalt);
            TEXTURE2D(_Plate); SAMPLER(sampler_Plate);
            TEXTURE2D(_StoneBump); TEXTURE2D(_StoneRough);
            TEXTURE2D(_StoneHeight); TEXTURE2D(_SoilHeight); TEXTURE2D(_AsphaltHeight);
            TEXTURE2D(_AsphaltBump); TEXTURE2D(_AsphaltRough);
            TEXTURE2D(_SoilBump); TEXTURE2D(_SoilRough);
            TEXTURE2D(_PlateBump); TEXTURE2D(_PlateRough);
            TEXTURE2D(_Soil);
            TEXTURE2D(_Parcels); SAMPLER(sampler_Parcels);
            TEXTURE2D(_Habitat);
            TEXTURE2D(_BankFloor);
            TEXTURE2D(_Litter); TEXTURE2D(_LitterResponse);
            TEXTURE2D(_Ballast); TEXTURE2D(_BallastResponse);
            TEXTURE2D(_Loam); TEXTURE2D(_LoamResponse);
            TEXTURE2D(_TrackBed); TEXTURE2D(_TrackBedResponse);
            TEXTURE2D(_ParcelTint);
            TEXTURE2D(_GroundCoverMap);
            TEXTURE2D(_ParcelRelief);
            TEXTURE2D(_Canopy); SAMPLER(sampler_Canopy);
            TEXTURE2D(_Verge); SAMPLER(sampler_Verge);

            float2 ParcelExtent() { return float2(_RouteExtent.x,_ParcelDepth); }

            float Stripe(float distanceToLine, float width, float aa)
            {
                return saturate((width - abs(distanceToLine)) / aa + .5) * saturate(2 * width / aa);
            }

            // Metres to the staggered joints on the quay and its dry face.
            float2 QuaySeams(float2 face, bool top)
            {
                float2 scale = float2(1.84,top ? 1.14 : .74);
                float2 block = face/scale;
                block.x += .5*floor(block.y);
                return abs(frac(block+.5)-.5)*scale;
            }

            float RoadDistance(float2 p, float z)
            {
                float x = abs(p.x);
                float approach = z - 4.85;
                float bypass = max(abs(x - 18.5) - 3.35, abs(p.y - 13) - 13);
                // Rounded junctions where the approach meets the bypass.
                float j = saturate(.5 + .5 * (approach - bypass) / 3);
                return lerp(approach, bypass, j) - 3 * j * (1 - j);
            }

            // Native scan axes stay fixed in metres, even as the bank turns.
            // A changing face normal must never slide a distant world point.
            struct BankLayer
            {
                float3 pigment, tilt;
                float height, roughness;
            };

            float2 BankProject(float3 p,float3 a,float3 b)
            {
                return float2(dot(p,a),dot(p,b))/_StoneMetres;
            }

            void BankPlane(inout BankLayer layer,float weight,float3 a,float3 b,
                float3 p,float3 dx,float3 dy,float3 view)
            {
                UNITY_BRANCH if (weight<.001) return;
                float2 uv = BankProject(p,a,b);
                float2 gx = BankProject(dx,a,b), gy = BankProject(dy,a,b);
                // Keep the strata, moisture and lichen fixed. Driving an
                // oblique offset from individual 1.3 mm height texels folded
                // the projected grain over itself on the close river bank.
                // Filter only the optical guide over at least two centimetres.
                float footprint = max(length(gx),length(gy));
                float2 radius = float2(max(.021/_StoneMetres,footprint),0);
                float guide = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,uv,radius,radius.yx).r;
                layer.height += SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,uv,gx,gy).r*weight;
                float facing = abs(dot(view,cross(a,b)));
                float visible = smoothstep(.16,.67,facing)*(1-smoothstep(.012,.058,footprint));
                uv += BankProject(view,a,b)*(.007*(guide-.57)*visible/(.68+facing));
                float2 slope = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,uv,gx,gy)).xy;
                layer.tilt += (a*slope.x+b*slope.y)*weight;
                layer.pigment += SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,uv,gx,gy).rgb*weight;
                layer.roughness += SAMPLE_TEXTURE2D_GRAD(_StoneRough,sampler_Stone,uv,gx,gy).r*weight;
            }

            // Shared lattice for loose stones, cliff faces and ground cover.
            // The three edge directions of the triangular grid advance by
            // one, two or minus one quarter turns. Two neighbouring cells
            // cannot stamp the same stone cluster in the same orientation.
            float2x2 PatchRotation(float2 cell)
            {
                float quarter = 4*frac(dot(cell,float2(.25,.5)));
                float2 axis = float2(abs(quarter-2)-1,1-abs(quarter-1));
                return float2x2(axis.x,-axis.y,axis.y,axis.x);
            }

            float3 PatchWeights(float2 p,float scale,out float2 baseCell,out float upper)
            {
                float2 grid = float2(p.x-.57735*p.y,1.1547*p.y)*scale;
                baseCell = floor(grid);
                float2 f = frac(grid);
                upper = step(1,f.x+f.y);
                float2 opposite = lerp(f,1-f,upper);
                float3 weight = float3(abs(1-f.x-f.y),opposite.x,opposite.y);
                weight *= weight;
                weight *= rcp(weight.x+weight.y+weight.z);
                return weight;
            }

            // Sample the same registered scan across a cliff, its underlying
            // relief and the slab joints. Adjacent triangle corners receive
            // different rigid frames and offsets. Transform the axes rather
            // than the pigment alone so height, parallax, normal and roughness
            // stay together at the measured rock scale.
            void BankStone(inout BankLayer layer,float weight,float3 a,float3 b,
                float3 p,float3 dx,float3 dy,float3 view)
            {
                UNITY_BRANCH if (weight<.001) return;
                UNITY_BRANCH if (_Cultivated<.5)
                {
                    BankPlane(layer,weight,a,b,p,dx,dy,view);
                    return;
                }
                float2 cell;
                float upper;
                float3 areas = PatchWeights(BankProject(p,a,b),1.12,cell,upper);
                // Retain distinct chips at a handoff. Do not spend a full
                // plane sample on corners whose contribution has died out.
                areas = max(0,areas*areas-.004);
                areas *= weight/(areas.x+areas.y+areas.z);
                [loop] for (int j=0;j<3;j++)
                {
                    float amount = areas[j];
                    UNITY_BRANCH if (amount<.001) continue;
                    float2 key = cell+(j==0 ? float2(upper,upper) :
                        (j==1 ? float2(1-upper,upper) : float2(upper,1-upper)));
                    float2x2 turn = PatchRotation(key);
                    float3 u = turn[0][0]*a+turn[0][1]*b;
                    float3 v = turn[1][0]*a+turn[1][1]*b;
                    float2 shift = RainColumn(key+float2(29,-13)).xy;
                    float3 origin = p+_StoneMetres*(shift.x*u+shift.y*v);
                    BankPlane(layer,amount,u,v,origin,dx,dy,view);
                }
            }

            // Old growth follows the face of the substrate. Keep this
            // stationary through lighting changes, harvest and seat swaps.
            // The two colours bracket the dry fern bed and sheltered turf.
            float3 CushionColour(float shelter,float textureValue)
            {
                float3 tips = lerp(float3(.112,.120,.040),float3(.060,.105,.022),saturate(shelter));
                return tips*(.48+.77*saturate(textureValue))*(1-.33*_RidgeClimate.y);
            }

            float3 RidgeBedDip(float3 strike,float3 across)
            {
                return normalize(float3(0,.97,0)-.24*across+.09*strike);
            }

            BankLayer BankShale(float3 p,float3 dx,float3 dy,float3 grade,float3 view,float2 strike,float2 crossBed)
            {
                float3 a = float3(strike.x,0,strike.y), b = float3(crossBed.x,0,crossBed.y);
                float3 up = float3(0,1,0);
                // The coastal chart is radial. The main bed instead strikes
                // *across* the valley. A mirrored chart flips its pigment at
                // the centreline. Project actual metres in the same dipping
                // frame as the weathered sections, including undercuts.
                if (_Cultivated>.5)
                {
                    a = float3(_BedrockFrame.x,0,_BedrockFrame.y);
                    b = float3(a.z,0,-a.x);
                    up = RidgeBedDip(a,b);
                    a = normalize(a-up*dot(a,up));
                    b = cross(up,a);
                }
                // A nearly edge-on projection has no area. Retire that
                // plane before its long streaks can reach a rounded lip.
                float3 projected = abs(float3(dot(grade,up),dot(grade,b),dot(grade,a)));
                float3 fraction = _Cultivated>.5 ? smoothstep(.26,.94,projected) : projected*projected;
                fraction *= fraction;
                fraction /= max(.001,fraction.x+fraction.y+fraction.z);
                BankLayer bed = (BankLayer)0;
                BankStone(bed,fraction.x,a,b,p,dx,dy,view);
                BankStone(bed,fraction.y,a,up,p,dx,dy,view);
                BankStone(bed,fraction.z,b,up,p,dx,dy,view);

                // A dipping wash of different minerals continues down the
                // exposed face. Only this broad distribution uses stretched
                // coordinates. The rock grain above retains its native scale.
                float3 u = lerp(.096*a+.051*up,.019*a+.028*b+.009*up,_Cultivated);
                float3 w = lerp(.245*b-.448*up,.036*b-.071*up+.017*a,_Cultivated);
                float2 band = float2(dot(p,u),dot(p,w));
                float depth = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,band,
                    float2(dot(dx,u),dot(dx,w)),float2(dot(dy,u),dot(dy,w))).r;
                depth = lerp(depth,.42*depth+.58*bed.height,_Cultivated);
                float fissure = 1-smoothstep(.344,.433,depth+.41*(bed.height-.57));
                float quartz = smoothstep(.681,.794,depth+.56*(bed.height-.57));
                float split = 1-smoothstep(.314,.49,bed.height);
                float uplift = smoothstep(.405,.738,bed.height);
                float3 graphite = bed.pigment*float3(.89,1.08,1.35);
                // Oxide follows the broad dip. Pale crystal seams split
                // at exposed flakes, retaining the scan even at a white tip.
                float3 grit = bed.pigment*float3(1.24,1.18,1.11)+float3(.026,.012,.004);
                float stain = smoothstep(.36,.78,depth+.23*(uplift-.5));
                float edge = smoothstep(.006,.113,dot(bed.tilt,bed.tilt));
                float crystal = smoothstep(.48,.742,bed.height+.61*(bed.pigment.g-.14));
                float3 quartzite = bed.pigment*float3(1.31,1.47,1.51)+float3(.039,.027,.016);
                float inclusions = quartz*(.14+.35*edge+.38*crystal);
                bed.pigment = lerp(lerp(graphite,grit,stain),quartzite,inclusions);
                bed.pigment *= (.71+.49*uplift)*(1-.60*fissure)*(1-.32*split);
                float polished = (1-fissure)*(1-split)*_RidgeClimate.y;
                bed.roughness = clamp(.89*bed.roughness-.14+.18*fissure-.26*polished,.29,.88);
                bed.tilt = (bed.tilt-grade*dot(grade,bed.tilt))*(1.24+.55*split);
                return bed;
            }

            // Fines, exposed pebbles and displaced wet grit use one sample set
            // both sides of a reported landing. No route is inferred from it.
            struct BankGrain
            {
                float3 binder, flint;
                float2 slope;
                float rise, chips, basin, roughness;
            };

            // One world-space aerial survey, including the bank junction.
            static const float2x2 WashAxes = float2x2(.8,.6,-.6,.8);

            // Stationary projections for loose sediment and the stone
            // underneath it. Never multiply the world origin by the normal
            // of a changing face. Weight the material samples instead.
            void ShoreSedimentPlane(float3 a,float3 b,float3 p,float3 dx,float3 dy,
                float weight,float sand,inout float3 clay,inout float3 rubble,inout float3 tilt)
            {
                UNITY_BRANCH if (weight<.001) return;
                float2 basis = float2(dot(a,p),dot(b,p));
                float2 gx = float2(dot(a,dx),dot(b,dx)), gy = float2(dot(a,dy),dot(b,dy));
                float2 slab = basis/_StoneMetres;
                float2 sx = gx/_StoneMetres,sy = gy/_StoneMetres;
                float2 dust = mul(WashAxes,basis)/_SoilMetres;
                float2 rx = mul(WashAxes,gx)/_SoilMetres,ry = mul(WashAxes,gy)/_SoilMetres;
                rubble += weight*SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,slab,sx,sy).rgb;
                clay += weight*SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,dust,rx,ry).rgb;
                float2 floorN = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_SoilBump,sampler_Stone,dust,rx,ry)).xy;
                float2 rockN = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,slab,sx,sy)).xy;
                float2 slope = lerp(rockN,mul(floorN,WashAxes),sand);
                tilt += weight*(slope.x*a+slope.y*b);
            }

            BankGrain BankGravel(float2 p,float2 dx,float2 dy,float2 washUV,float2 washSlope,
                float3 sand,float2x2 axes)
            {
                float2 sx = mul(axes,dx), sy = mul(axes,dy);
                float2 gx = sx/_SoilMetres, gy = sy/_SoilMetres;
                float height = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,washUV,gx,gy).r;
                float rough = SAMPLE_TEXTURE2D_GRAD(_SoilRough,sampler_Stone,washUV,gx,gy).r;
                // The ninety metre aerial survey sorts the sediment. The
                // two metre aggregate supplies restrained fine-scale relief.
                float2 q = mul(axes,p);
                float2 uv = q/_AsphaltMetres;
                gx = sx/_AsphaltMetres;
                gy = sy/_AsphaltMetres;
                float grit = SAMPLE_TEXTURE2D_GRAD(_AsphaltHeight,sampler_Stone,uv,gx,gy).r;
                float3 stone = SAMPLE_TEXTURE2D_GRAD(_Asphalt,sampler_Stone,uv,gx,gy).rgb;
                float wear = SAMPLE_TEXTURE2D_GRAD(_AsphaltRough,sampler_Stone,uv,gx,gy).r;
                float2 fine = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_AsphaltBump,sampler_Stone,uv,gx,gy)).xy;

                // Subangular fragments gather where fines have washed out.
                // Bound the fragment inside its cell and filter by footprint.
                float span = max(length(sx),length(sy));
                float2 st = q/.376;
                float2 cell = floor(st);
                float3 seed = RainColumn(cell);
                float3 fracture = RainColumn(cell+float2(17,-9));
                float2 pos = (frac(st)-(.336+.328*seed.xy))*.376;
                float2 face = normalize(float2(1-2*fracture.x,.06+fracture.y));
                float2 axis = float2(-face.y,face.x);
                float shape = 1.09+1.62*fracture.z;
                float2 local = float2(dot(pos,face),dot(pos,axis)*shape);
                float radius = .022+.071*seed.z;
                float d = max(length(local)*.83,max(abs(local.x),abs(local.y)));
                d = max(d,abs(.87*local.x+(.72-seed.y)*local.y));
                d = max(d,dot(local,float2(.81,-.74))+.32*fracture.y*radius);
                float aa = min(.032,.004+span*.47);
                float fade = 1-smoothstep(.64,1.82,span/radius);
                float rock = (1-smoothstep(radius-aa,radius+aa,d))*fade;
                // Shed flakes in groups where the broad, pale mineral
                // bands surface. Leave pockets of sorted shallow fines.
                float pale = smoothstep(.037,.147,sand.r+.51*sand.b-.35*sand.g);
                float exposure = smoothstep(.33,.544,height+.21*(seed.z-.5)
                    +.59*(grit-.32)+.18*(pale-.36));
                float chips = rock*exposure;
                float rim = smoothstep(.34,.92,d/radius);
                float contact = rim*(1-smoothstep(radius,radius+.019,d))*fade*exposure;
                float2 bevel = (face*local.x+axis*local.y)/radius;
                BankGrain g;
                g.slope = mul(.56*washSlope+.88*fine+bevel*chips*(.22+.76*rim),axes);
                g.rise = saturate(.5+2.1*(height-.405)+1.92*(grit-.32)+.34*chips);
                g.basin = saturate(.45+3.5*(.41-height)+2.6*(.32-grit)-.83*chips);
                g.chips = chips;
                g.roughness = saturate(.39*rough+.61*wear);
                // The aerial survey includes pale rock among oxidised
                // seams. Use their actual contours to sort local grit,
                // without tinting a pale inclusion with the iron binder.
                float3 fines = sand*float3(1.54,1.02,1.45);
                float silica = dot(sand,float3(.36,.52,.12));
                float3 chalk = float3(.069,.049,.021)+silica*float3(.56,.45,.26);
                float3 course = float3(.107,.071,.044)+lerp(fines,chalk,pale)
                    +stone*float3(1.24,1.34,1.49);
                g.binder = course*(.69+.61*g.rise)*(1-.48*contact);
                g.flint = (float3(.269,.189,.121)+stone)*(.73+.66*fracture.x)*(1-.29*rim);
                return g;
            }


            // Only the main crossing feeds this quay. Other approaches
            // arrive via the survey wear map, including both distant seats.
            float QuayDistance(float2 p, float z, bool shelf, out float through, out float street,
                out float hardstand)
            {
                hardstand = 0;
                float x = abs(p.x);
                float end = abs(p.y);
                float halfWidth = _Cultivated>.5 ? 2.73-.51*smoothstep(55,106,x) : 0;
                float road = z - lerp(4.85,halfWidth,smoothstep(12.45,22,x));
                float4 farms = p.x < 0 ? _InlandWorks : _InlandEast;
                float4 other = p.x < 0 ? _OuterWorks : _OuterEast;
                float4 sites = float4(farms.xz,other.xz);
                float4 toWorks = abs(x - sites + 6);
                float4 loading = abs(p.y - float4(farms.yw,other.yw));
                // A lorry apron turns off each service road to the producer.
                // The offset leaves all five physical deployment points open.
                float4 inlets = max(abs(x - sites + 2.4) - 4.5, loading - 2.25);
                float4 connectors = max(toWorks-1.45, loading-5);
                float service = min(min(connectors.x,connectors.y),min(connectors.z,connectors.w));
                service = min(service,min(min(inlets.x,inlets.y),min(inlets.z,inlets.w)));
                // Unbound aprons have no loading face at the origin.
                bool fixedAprons = farms.x > 0;
                if (!fixedAprons) service = 1e4;
                // Fade the ramp out inland and back into the authored mountain track.
                float transition = smoothstep(13,20,x)*(1-smoothstep(228,256,x))*(shelf ? 1 : 1-smoothstep(68,78,end));
                road = lerp(road,8-halfWidth,transition);
                if (shelf && _ShelfBays.w > 0)
                {
                    // Follow the measured wide hauls, bearing circles and service stands.
                    float2 bays = abs(x - _ShelfBays.xy);
                    float side = abs(p.y - _ShelfBays.z);
                    float yard = max(min(bays.x,bays.y),side) - _ShelfBays.w;
                    float spine = max(max(_ShelfBays.x-x,x-_ShelfBays.y),side-_ShelfLanes.x);
                    float assembly = max(max(_ShelfBays.x-x,x-_ShelfLanes.w),abs(p.y-_ShelfLanes.y)-_ShelfLanes.z);
                    float envelope = min(assembly,min(yard,spine));
                    hardstand = 1-smoothstep(-1.14,.12,envelope);
                    road = min(road,envelope);
                }
                street = service+1.85;
                float spur = service;
                float turn = saturate(.5 + (road-spur)/4.4);
                through = 1-turn;
                return lerp(road,spur,turn) - 2.2*turn*(1-turn);
            }

            // Two maps share a registered footprint. Red and blue in the
            // linear response hold cavity visibility and dry roughness.
            // Turn each normal back into world XZ before blending it.
            void BedPatch(TEXTURE2D(pigment), TEXTURE2D(relief), float2 cell,float2 uv,float2 dx,float2 dy,
                             out float4 colour,out float4 response)
            {
                float2x2 turn = PatchRotation(cell);
                float2 tile = mul(turn,uv)+RainColumn(cell).xy;
                float2 gx = mul(turn,dx), gy = mul(turn,dy);
                colour = SAMPLE_TEXTURE2D_GRAD(pigment,sampler_Stone,tile,gx,gy);
                float4 data = SAMPLE_TEXTURE2D_GRAD(relief,sampler_Stone,tile,gx,gy);
                response = float4(mul(data.ag*2-1,turn),data.rb);
            }

            void GroundBed(TEXTURE2D(pigment), TEXTURE2D(relief), float metres,
                           float2 p,float2 dx,float2 dy,float2 lattice,out float4 colour,out float4 response)
            {
                float2 baseCell;
                float upper;
                float scale = rcp(metres);
                // Only move the handoff between patches. The scan's metre
                // coordinates, derivatives and relief basis remain rigid.
                float3 w = PatchWeights(lattice,scale,baseCell,upper);
                float2 uv = p*scale;
                dx *= scale;
                dy *= scale;
                float4 a,b,c,r,s,t;
                BedPatch(pigment,relief,baseCell+upper,uv,dx,dy,a,r);
                BedPatch(pigment,relief,baseCell+float2(1-upper,upper),uv,dx,dy,b,s);
                BedPatch(pigment,relief,baseCell+float2(upper,1-upper),uv,dx,dy,c,t);
                // Keep raised twigs or gravel across a tile change. Increasing
                // the transition width at distance avoids a sharp mip switch.
                float3 pile = w*float3(.5+a.a,.5+b.a,.5+c.a);
                float peak = max(pile.x,max(pile.y,pile.z));
                float soft = .17+saturate(3*max(length(dx),length(dy)));
                w *= max(0,pile+soft-peak);
                w *= rcp(w.x+w.y+w.z);
                colour = a*w.x+b*w.y+c*w.z;
                response = r*w.x+s*w.y+t*w.z;
            }

            #include "SurfaceWear.hlsl"

            float3 TurfPatch(float2 cell, float2 uv, float2 dx, float2 dy, out float2 slope)
            {
                float2x2 turn = PatchRotation(cell);
                float2 sampleUV = mul(turn,uv) + RainColumn(cell).xy;
                float2 gx = mul(turn,dx), gy = mul(turn,dy);
                // Transform the filter footprint with the scan and bring
                // its normal back to the common XZ frame before blending.
                float2 patchN = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_SoilBump,sampler_Stone,sampleUV,gx,gy)).xy;
                slope = mul(patchN,turn);
                return SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,sampleUV,gx,gy).rgb;
            }

            float3 TurfScan(float2 p, out float2 slope, out float detail)
            {
                // A 6.8 m scan with new offsets about every three metres.
                float2 uv = p * .147;
                float2 dx = ddx(uv), dy = ddy(uv);
                float footprint = max(length(dx),length(dy));
                detail = 1-smoothstep(.018,.052,footprint);
                float3 result = float3(.084,.078,.015);
                slope = 0;
                UNITY_BRANCH
                if (detail > 0)
                {
                    float2 baseCell;
                    float upper;
                    float3 weight = PatchWeights(p,.326,baseCell,upper);
                    float2 da, db, dc;
                    float3 a = TurfPatch(baseCell+upper,uv,dx,dy,da);
                    float3 b = TurfPatch(baseCell+float2(1-upper,upper),uv,dx,dy,db);
                    float3 c = TurfPatch(baseCell+float2(upper,1-upper),uv,dx,dy,dc);
                    slope = (da*weight.x + db*weight.y + dc*weight.z)*detail;
                    result = lerp(result,a*weight.x + b*weight.y + c*weight.z,detail);
                }
                return result;
            }

            // Retain the surveyed moisture response. Use the drainage fields
            // as weights only. Offsetting the surface by their fine detail
            // stretches individual stones into streaks at foot level.
            float3 Catchment(float2 p, out float moisture, out float2 slope, out float4 scan)
            {
                float2 across = float2(.83*p.x+.56*p.y,.83*p.y-.56*p.x);
                const float basinScale = .0037;
                float2 basinUV = across*basinScale;
                float basin = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,basinUV).r;
                float flow = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                    float2(p.y-.31*p.x,p.x+.31*p.y)*float2(.012,.006)+basin*.23).r;
                float2 warp = float2(basin-.23,flow-.23);
                float fines = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                    p*.103 + warp*1.31).r;
                moisture = smoothstep(.139,.302,basin*.49 + flow*.51 + .24*(fines-.23));

                float detail;
                float3 bed = TurfScan(p,slope,detail);
                scan = float4(bed,detail);
                float clay = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,across*.047).r;
                // A fracture in the rock scan can cut a straight line across
                // the sod. Let roots follow water held over two metres of
                // soil. Local clay and the clasts still break up the cover.
                // Keep runoff at full resolution and the survey tint intact.
                float2 rootSpan = float2(2*basinScale,0);
                float retained = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,basinUV,rootSpan,rootSpan.yx).r;
                float cover = lerp(basin,retained,detail);
                float moss = smoothstep(.143,.310,.71*cover+.29*clay+1.45*(bed.g-bed.r));
                float3 grass = lerp(float3(.213,.163,.082),float3(.068,.142,.061),moss);
                grass *= clamp(.04+8.6*bed.g+1.32*clay,.46,1.64);
                // Soil shows through the low grass at the broken edges of
                // gravel patches. The cool cover leaves darker exposed roots
                // than the dry verge. Keep the large clasts and their relief.
                float bare = bed.b+.36*(bed.r-bed.g);
                float roots = smoothstep(.018,.041,bare);
                float3 earth = lerp(float3(.252,.169,.080),float3(.111,.078,.044),moss);
                earth *= clamp(.42+4.7*bed.g+.72*clay,.6,1.38);
                grass = lerp(grass,earth,roots*.84);
                float mineral = smoothstep(.021,.070,bare);
                float3 stone = bed*float3(1.06,1.17,1.54)+float3(.012,.016,.021);
                return lerp(grass,stone,mineral);
            }

            // Convert the slope of the worked soil into a world XZ normal
            // offset. Sampling in metres keeps the relief fixed on orbit.
            float2 FieldSlope(float2 p, float height)
            {
                float3 a = ddx(float3(p,height)), b = ddy(float3(p,height));
                float det = a.x*b.y-a.y*b.x;
                float2 slope = float2(a.y*b.z-b.y*a.z,b.x*a.z-a.x*b.z);
                return clamp(slope*(sign(det)/max(abs(det),1e-8)),-.48,.48);
            }

            // Cool, deep growth in peat hollows, short lime-green tips on
            // the raised clumps. Only the drained seed heads turn to straw.
            // Use the same reflectance on the field, the crest and the coast.
            float3 GrassMat(float water,float clump,float seed)
            {
                float3 roots = lerp(float3(.059,.109,.025),float3(.024,.061,.021),water);
                float3 crown = lerp(float3(.134,.197,.037),float3(.062,.151,.038),water);
                return lerp(lerp(roots,crown,clump),float3(.216,.173,.051),seed);
            }

            // Follow the same folds through the rolling grass, across the
            // field and up the far slope. Keep this layer separate from the
            // shore and from the fine stone relief that fades at a distance.
            float3 TurfFolds(float2 p, float2 downhill, float3 turf, inout float moisture, out float2 folds,
                             out float drying, out float4 habitat, out float4 pasture, out float talus)
            {
                float pixel = max(length(ddx(p)),length(ddy(p)));
                // A long bend in the drainage turns the low banks of silt.
                // Filter both scans in metres before deriving the normal.
                float2 valley = p.x*float2(.0019,-.0013)+p.y*float2(.0017,.0024);
                float2 span = float2(max(.021,.003*pixel),0);
                float bend = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,valley,span,span.yx).r-.23;
                float2 fall = p.x*float2(.0037,.0026)+p.y*float2(-.0013,.0081);
                fall += bend*float2(.13,-.43);
                span.x = max(.016,.009*pixel);
                float drift = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,fall,span,span.yx).r-.23;
                float rise = .72*drift+.56*bend;
                // Carry the survey's cooler wet hollows into the scanned
                // cover. Keep relief on the unbroken rock folds. Differencing
                // sharp road or copse masks would light their square grid.
                float soilBias = 0;
                habitat = 0;
                talus = 0;
                UNITY_BRANCH if (_Cultivated > .5)
                {
                    float2 station = p+_RouteExtent.zw;
                    float2 border = min(station,ParcelExtent()-station);
                    float extent = smoothstep(0,14,min(border.x,border.y));
                    float4 local = SAMPLE_TEXTURE2D(_Habitat,sampler_Parcels,station/ParcelExtent());
                    float4 soil = RidgeSoilProfile(station,downhill,local,talus);
                    talus *= extent;
                    habitat = lerp(float4(.5,.27,.30,.5),soil,extent);
                    moisture = lerp(moisture,soil.r,.78*extent);
                    soilBias = extent*(.017*(soil.b-.30)-.012*(soil.g-.27)-.023*(soil.a-.5));
                    // The broad ridges and sediment fans come from the same
                    // topographic profile as rooted ground cover.
                    // Retain short variation in the grain, not procedural
                    // hills competing with the actual silhouette.
                    float catchment = .056*(soil.b-.31)-.059*(soil.g-.28);
                    soilBias = lerp(soilBias,catchment,extent);
                    rise *= 1-.38*extent;
                }
                float grade = rise+soilBias;
                drying = smoothstep(-.059,.067,grade);
                pasture = float4(moisture,drying,0,0);

                // Broken turves run along the lip in short groups. Lower
                // portions retain deeper green cover and the exposed crests
                // dry to straw. The original scan still supplies the stones.
                // Keep the scanned clods rigid. The strike rotates the
                // patch. Drainage and the larger folds change which crowns
                // survive, without stretching a chip along a whole shelf.
                float2 weather = BedStation(p);
                const float clodRate = .018;
                float2 hummocks = weather*clodRate;
                span.x = max(.015,clodRate*pixel);
                float sod = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,hummocks,span,span.yx).r;
                float lump = smoothstep(.065,.114,sod+.032*drift+.014*bend);
                float rough = .52+.48*(1-smoothstep(.33,.81,abs(2*drying-1)));
                float clods = (lump-.29)*rough*(1-smoothstep(.16,.66,pixel));
                float crest = smoothstep(.012,.084,grade+.029*clods);
                float hollow = 1-smoothstep(-.078,-.012,grade+.021*clods);
                // Keep the fine clods in albedo. Differentiating their
                // broken crests quantizes sunlight into two-pixel blocks.
                // The broader unbroken fold supplies the relief instead.
                folds = FieldSlope(p,1.61*rise)*(1-smoothstep(.37,1.86,pixel));

                float3 grass = lerp(float3(.145,.222,.048),float3(.056,.115,.043),hollow);
                float3 straw = lerp(float3(.274,.244,.079),float3(.402,.287,.139),crest);
                float3 bank = lerp(grass,straw,saturate(drying+.21*clods-.19*(moisture-.5)));
                float grain = clamp(.39+3.06*turf.g+.36*clods,.48,1.59);
                float3 mat = lerp(turf,bank*grain,.42+.29*max(crest,hollow));
                UNITY_BRANCH if (_Cultivated > .5)
                {
                    // Continue the 90 m aerial scan through both sides of
                    // the seam. Its gravel tongues run through the local
                    // moss and tussocks. At range they retain the large
                    // grouping that a filtered stone tile cannot provide.
                    float2 wash = mul(WashAxes,p)/_SoilMetres;
                    float3 sand = SAMPLE_TEXTURE2D(_Soil,sampler_Stone,wash).rgb;
                    float depth = SAMPLE_TEXTURE2D(_SoilHeight,sampler_Stone,wash).r;
                    float high = smoothstep(.25,.61,depth+.14*(drying-.5)+.32*drift);
                    float chipped = smoothstep(.015,.062,sand.b+.36*(sand.r-sand.g));
                    float loose = smoothstep(.18,.88,.46*high+.47*chipped+
                        .37*habitat.b-.34*habitat.a+.21*clods);
                    float moss = smoothstep(.16,.75,.46*habitat.a+.55*moisture+
                        .26*(1-high)-.26*loose+.83*bend);
                    // Broad water retention under the grass. The measured
                    // aerial height runs .369/.404/.443 at its quartiles.
                    // Tie the long sweeps to the drainage survey and break
                    // their edges on the cross-slope wash, never on lot UVs.
                    float seep = .54*moisture+.31*habitat.g+.22*habitat.a-.18*habitat.b;
                    float bankWet = smoothstep(.13,.69,seep+1.86*(.404-depth)-.93*bend-.54*drift);
                    float rind = smoothstep(.26,.78,.32+.34*drying+.23*high+.19*loose
                        +1.64*(depth-.404)+.72*drift-.43*bankWet);
                    // Preserve registration with the gravel underfoot. When
                    // one pixel spans several tussocks the survey supplies
                    // the long wash instead of repeating a photograph uphill.
                    float resolved = 1-smoothstep(.16,1.92,pixel);
                    float runnel = .115*(habitat.b-.31)-.12*(habitat.g-.32)+.31*drift;
                    float riseField = lerp(runnel,depth-.404,resolved);
                    pasture = float4(bankWet,rind,riseField,(lump-.5)*(.31+.69*resolved));
                    float tips = smoothstep(.13,.76,.21+.57*moss+.36*clods+.21*high-.28*loose);
                    float rye = smoothstep(.50,.96,.42*rind+.31*drying+.46*clods-.32*bankWet);
                    float3 rooted = GrassMat(bankWet,tips,rye);
                    rooted *= clamp(.33+5.3*sand.g+.33*grain,.50,1.58);
                    float3 earth = sand*float3(1.11,1.04,.92)+float3(.063,.037,.019);
                    float3 parentRock = RockFormation(p);
                    earth = RockSpall(earth,parentRock,chipped);
                    // Retain pebbles in otherwise continuous sod. Open scree
                    // only on a break of slope or a raised mineral tongue.
                    float cut = smoothstep(.08,.46,length(downhill)+.22*high-.29*moss);
                    float armour = loose*saturate(.18+.81*cut+.32*chipped-.27*tips);
                    float3 mixed = lerp(rooted,earth,armour);
                    mat = lerp(mat,mixed,.83+.14*armour);
                }
                return mat;
            }

            // Keep the rotated stone pigment with its own slope. The same
            // public soil texels guide the field margin and planted stands.
            struct TurfSamples { float4 scan, habitat, pasture; float3 bed; float talus; };

            float3 InlandTurf(float2 p, float2 downhill, out float moisture, out float2 slope,
                out float2 folds, out float drying, out TurfSamples samples)
            {
                float3 turf = Catchment(p,moisture,slope,samples.scan);
                samples.bed = TurfFolds(p,downhill,turf,moisture,folds,drying,samples.habitat,samples.pasture,samples.talus);
                return samples.bed;
            }

            // MeadowLight is carried by the surveyed ground vertices. Its
            // footprint is shared with open forest, the fern edge and bloom
            // groups. Keep exposed grades and the wet foot in their own beds.
            float MeadowCover(float lightGap,float support)
            {
                return _Cultivated*support*smoothstep(.085,.8,lightGap);
            }

            // The mineral toe, wet rushes and upper oat heads have to read
            // in the public parcel bake beyond the last geometry tier. The
            // same roots and tips grade into the standing blades up close.
            float3 MeadowTips(float sedge,float oats,float crown)
            {
                // A mature stand still has a live basal fan. Only raised
                // flags and panicles dry out together. Keep the darker
                // tussock beneath them in the distant composite as well.
                float3 sheath = lerp(float3(.056,.098,.023),float3(.108,.116,.031),oats);
                float3 green = lerp(sheath,float3(.161,.198,.051),crown);
                float3 rush = lerp(float3(.045,.087,.033),float3(.115,.176,.060),crown);
                float3 heads = lerp(float3(.202,.155,.047),float3(.349,.282,.112),crown);
                float ripe = oats*smoothstep(.16,.96,crown+.13*oats);
                return lerp(lerp(green,heads,ripe),rush,sedge);
            }

            // A shoulder supplies stone. Only a real break through the
            // matted roots reveals it. Keep the low wet toe independent.
            float4 HeathStand(float4 fold,float4 support,TurfSamples samples,float2 catchment,
                              float stream,float shade,float drift,float hummock)
            {
                float exposure = saturate(.5+2.6*dot(support.zw,_BedrockFrame.xy));
                float raised = smoothstep(1.5,15,support.y);
                float supply = .61*samples.habitat.r+.39*samples.habitat.g;
                float4 look = MeadowHabit(supply,samples.habitat.b,_RidgeHeathLook);
                float dry = .28+.15*raised+.16*exposure+.13*fold.x-.37*supply+.24*(.5-fold.y);
                float wet = .48*supply+.32*fold.y+.25*catchment.x+.16*(1-raised)-.12*exposure;
                float sweep = .44*samples.pasture.z+.11*samples.pasture.w+.08*drift;
                float sedge = smoothstep(.31,.90,wet+.14*(stream-.5)-.53*sweep+.14*look.y);
                float oats = smoothstep(.19,.80,dry+sweep-.15*shade+.15*look.x);
                float crown = saturate(.23+.22*hummock+.19*fold.y+.30*samples.pasture.w
                    +.17*drift+.18*samples.pasture.y-.17*shade+.22*look.z);
                float supplyRock = saturate(.69*samples.habitat.b+.29*samples.talus+.23*fold.w);
                float opening = .17+.54*fold.z-.34*fold.y+.43*fold.w+.17*exposure
                    +.57*sweep-.16*stream-.11*sedge+.18*look.w;
                return float4(sedge,oats,crown,supplyRock*smoothstep(.34,.71,opening));
            }

            // Carry the intermediate stands onto the dry cape as well.
            // Keep root fibre in the exposed scan, including in broken turf.
            float3 MeadowSward(TurfSamples samples,float moisture,float drying)
            {
                float4 soil = samples.habitat;
                float supply = .61*soil.r+.39*soil.g;
                float3 look = MeadowHabit(supply,soil.b,_RidgeHeathLook).xyz;
                float wet = smoothstep(.26,.81,supply+.18*(moisture-.5)
                    -.17*soil.b-.60*samples.pasture.z+.11*look.y);
                float ripe = smoothstep(.19,.75,.29+.25*drying+.21*samples.pasture.y
                    +.14*samples.pasture.w-.37*supply+.12*look.x);
                float crown = saturate(.27+.38*soil.a+.27*samples.pasture.w
                    +.25*drying+.20*look.z);
                float3 blades = MeadowTips(wet,ripe,crown);
                float3 sod = samples.scan.rgb;
                float tips = 4.3*(sod.g-.078)+1.6*(sod.g-sod.r);
                blades *= clamp(.94+.12*soil.a+.16*(.5-drying)+tips*samples.scan.a,.50,1.51);
                // Full meadow light opens the canopy, not an opaque sheet
                // of seed heads. Carry the same full-scale rocky soil and
                // its relief through the opening on both banks. Break the
                // mat over raised clasts before the blades resolve.
                float gravel = smoothstep(.012,.046,sod.b+.36*(sod.r-sod.g))*samples.scan.a;
                float crest = .54*soil.b+.45*samples.talus+2.7*samples.pasture.z;
                // Embedded gravel survives between leaves. A dry clast
                // alone should not strip the lower fan from a wet hollow.
                float feed = saturate(.58*soil.b+.46*samples.talus+.32*samples.pasture.y);
                float gaps = smoothstep(.08,.62,crest+gravel*(.18+.49*feed)-.26*soil.a-.17*wet);
                return lerp(blades,samples.bed,.16+.77*gaps);
            }
            // A five metre canopy and a slightly larger, rotated repeat.
            // The texture's Mirror sampler keeps both edges continuous.
            // Prefer the interior of the other patch near each fold.
            float3 CropAlbedo(float4 uv, float4 dx, float4 dy, float drift)
            {
                float4 fold = abs(2*frac(uv)-1);
                float pick = smoothstep(-.21,.21,max(fold.x,fold.y)-max(fold.z,fold.w)+.37*drift);
                float3 first = SAMPLE_TEXTURE2D_GRAD(_Canopy,sampler_Canopy,uv.xy,dx.xy,dy.xy).rgb;
                float3 second = SAMPLE_TEXTURE2D_GRAD(_Canopy,sampler_Canopy,uv.zw,dx.zw,dy.zw).rgb;
                return lerp(first,second,pick);
            }

            // Weathering exposes the same ochre fines and broken gravel
            // from field to landing. Both follow the registered soil scan.
            // Keep the colour of the fines tied to local drainage.
            float3 WornGround(float3 ground, float3 soil, float damp, float fines, float gravel)
            {
                float3 earth = lerp(float3(.201,.123,.055),float3(.046,.031,.017),damp);
                earth *= clamp(.21+10.1*soil.g,.54,1.56);
                float3 stone = soil*float3(1.18,1.36,1.64)+float3(.038,.040,.046);
                return lerp(lerp(ground,earth,fines),stone,gravel);
            }

            // A root mat and leaf litter are different layers. Forest Leaves 02
            // supplies the copper leaves, fibre relief and cavities, not a
            // uniform autumn pigment for the entire plain. Transfer only the
            // local contrast of the scan to live growth. Both receivers use
            // the same albedos and the same registered normal and roughness.
            float3 LivingFloor(float4 leaves, float4 response, float3 sod,
                               float damp, float woods, float flush, float clearing)
            {
                // Keep the scan's raised leaves and their cavities together.
                // At the measured median (height .416, cavity .608) the bed
                // can carry either moss or duff. The previous sum saturated
                // even on buried fibre, replacing whole woods with green.
                float lift = leaves.a-.416;
                float pore = response.z-.608;
                float nap = .86*lift+.43*pore;
                float water = saturate(.71*damp+.26*woods-.17*clearing);
                float grit = saturate(.44+4.7*(sod.g-.078)+3.6*(sod.g-sod.r));
                float growth = .52*flush+.36*damp+.24*grit+.11*woods-.13*clearing;
                float moss = smoothstep(.30,.65,growth+.84*nap);
                float straw = smoothstep(.55,.92,.63*clearing+.18*(1-damp)+nap-.36*woods);
                float flag = saturate(.33+1.65*nap+.42*grit);
                float3 tips = GrassMat(water,flag,straw*flag*(1-water));
                tips *= clamp(.79+.47*grit+1.39*nap+1.63*(leaves.g-.156),.29,1.92);
                // Trapped copper leaves bridge the roots and open ground.
                // Retain their photographed veins even in shade and let
                // patches of dark mineral earth show through the gaps.
                float3 earth = lerp(float3(.166,.102,.048),float3(.058,.041,.025),water);
                earth *= clamp(.56+4.3*sod.g+.69*nap,.38,1.35);
                float3 litter = leaves.rgb*float3(.63,.68,.86)*(1-.34*water);
                float copper = smoothstep(-.095,.143,nap+.11*woods+.21*(leaves.r-leaves.g));
                float mat = smoothstep(.17,.59,.29*flush+.38*growth+.21*grit+.19*water+.29*nap);
                float3 floorColour = lerp(earth,tips,max(moss,mat));
                float fallen = copper*saturate(.12+.46*woods+.47*(1-mat));
                return lerp(floorColour,litter,fallen)*clamp(1+1.35*pore,.39,1.31);
            }

            // The public survey describes whole holdings. Reuse the same
            // scans as the surrounding banks for soil, leaves and road wear.
            void Cultivation(float2 p, float4 support, float glade, float hardstand, float edge, float margin, float fine, float gravel,
                float3 sediment, float moisture, float silt, float pockets, float seam, float drying, float paved, float3 turf, TurfSamples samples, inout float2 turfSlope,
                inout float3 color, inout float wetness,
                inout float meadow, out float2 ridges, inout float2 finish)
            {
                float4 plot = SAMPLE_TEXTURE2D(_Parcels,sampler_Parcels,(p+_RouteExtent.zw)/ParcelExtent());
                float grain = clamp(.55+1.25*fine+.82*gravel+.57*sediment.r,.56,1.54);
                float rubble = 1.87*(fine-.23)+1.4*(gravel-.21)+1.34*(sediment.r-.10);
                float drift = clamp(3.2*(silt-.22)+1.4*(pockets-.22),-.5,.5);
                float loam = saturate(.20+.58*moisture+.62*drift-.39*rubble);
                float wear = saturate((plot.b-.505)*2.1);
                // A meadow can span many former holdings. Let its shared
                // opening replace historical crop rows and copse outlines.
                // Root contact persists below a gap in the upper crown.
                float shade = saturate(1-plot.b*2);
                glade *= (1-hardstand)*(1-shade);
                shade *= 1-.49*glade;
                float border = plot.g*5;
                float rim = border + rubble + .73*drift;
                // Let the wet meadow reach further between passes, without
                // moving a drill or planting the idle 1.1 metre grass rim.
                float field = smoothstep(1.1,3.24,rim+1.28*(drying-.5))*(1-shade)*smoothstep(1.1,1.72,border);

                // FieldPlan's U and V axes, in metres. A long bend carries
                // the drill and its wheel runs through the same swath. Break
                // up the leaves with the scans instead of a grid of dots.
                float crop = abs(2*plot.r-1);
                float2 plan = p.x < 0 ? _FieldCuts.xy : _FieldCuts.zw;
                float2 across = normalize(lerp(float2(1,-plan.x),float2(plan.x,1),step(.5,plot.r)));
                float bearing = dot(p,float2(-across.y,across.x));
                float run = dot(p,across)+plan.y+_Drill.z*sin(bearing*_Drill.w+crop*_PlantingPhase);
                float row = run/(_Drill.x+_Drill.y*crop);
                float footprint = max(fwidth(row),edge*1.65);
                float resolve = 1-smoothstep(.12,.46,footprint);
                float furrow = abs(frac(row)-.5);
                // Let the wet verge grow back between passes. Combine two
                // fixed projections of the weathered stone with the public
                // root cover. A warped clod mask would stretch into bands.
                float4 habitat = samples.habitat;
                float gradeCover = support.x;
                BasinBed basin = RidgeBasin(support.xy,habitat,samples.pasture.xy,sediment,seam,pockets);
                float interior = smoothstep(1.25,4.9,border);
                float tuft = smoothstep(.153,.304,.61*pockets+.39*seam-.04*drift);
                float mat = smoothstep(.20,.72,.63*tuft+.35*habitat.a+.24*habitat.g
                    -.13*habitat.b+.24*(1-interior));
                // A holding can be worked without every metre carrying
                // standing rows. Let an unbroken succession of damp pasture,
                // dry stubble and mineral ground cross the parcel outlines.
                float washed = smoothstep(.29,.77,habitat.g+.38*habitat.r-.25*habitat.b);
                float coarse = smoothstep(.17,.63,habitat.b+.21*drying-.22*habitat.a+.16*drift);
                float stand = smoothstep(.20,.70,.49+.52*(habitat.a-.42)
                    +.46*(tuft-.5)+.39*drift-.42*washed-.57*coarse);
                field *= (1-mat*(.95-.50*interior))*(.24+.76*stand);
                field *= 1-glade;
                // Reduce relief and colour together where the furrows have
                // filled in. Do not move the centres of the planted rows.
                float worked = interior*(1-wear)*(.94-.72*mat)*stand;
                float heads = resolve*worked;
                // Bare pockets interrupt drills. Heads lean across the
                // troughs in sheltered areas while the furrow stays put.
                float bedCover = smoothstep(.06,.86,loam+.68*rubble-.25*drift);
                float crown = 1-smoothstep(.035,.45,furrow+.19*rubble-.12*drift);
                float vitality = saturate(.29+.49*bedCover+.68*rubble+.15*drift);
                float canopy = lerp(.43,crown,heads*vitality);
                // Damp soil carries a green fringe into the ripening crop.
                // A compressed strip between passes dries sooner higher up.
                float pitch = 7.4+3.8*crop;
                float swath = abs(frac(run/pitch+.5)-.5)*pitch;
                float seepage = smoothstep(.14,.78,moisture+.34*drift-.19*rubble);
                float ripeness = saturate(crop+.27*drift+.095*(.5-moisture)+.21*(drying-.5)
                    +.11*interior*(1-smoothstep(.8,3.5,swath))-.24*(1-interior)*seepage);
                float stubble = smoothstep(.79,.98,ripeness);
                float shoots = saturate(.71+.41*drift+.39*rubble-.51*stubble+.24*bedCover);
                shoots *= lerp(1,.55+.45*crown,heads*(1-vitality));
                float fleck = smoothstep(.17,.42,rubble)*canopy*resolve;

                // Darker exposed earth between shoots. Dry tips pick up
                // the light, with occasional pale seeds in the headland.
                float3 earth = lerp(float3(.234,.153,.081),float3(.081,.060,.032),loam)+.29*sediment;
                float3 harvest = lerp(float3(.057,.178,.064),float3(.22,.29,.075),smoothstep(.08,.56,ripeness));
                harvest = lerp(harvest,float3(.434,.311,.093),smoothstep(.44,.79,ripeness));
                harvest = lerp(earth,harvest,shoots*(.58+.40*canopy));
                harvest *= (.86+.38*canopy)*lerp(1.1,.90,loam);
                harvest += fleck*shoots*float3(.135,.132,.066);
                float3 grass = lerp(float3(.203,.232,.086),float3(.060,.122,.054),loam);
                grass *= .81+.23*smoothstep(.23,1.38,rim)+.26*rubble;
                // The blue mask reserves the whole copse, even after cutting.
                // Keep its outer clearing grassy. Only the sheltered core
                // carries pockets of leaf mould and exposed soil.
                float litter = smoothstep(.67,1,shade)*saturate(.44+.46*drift-.66*rubble);
                grass = lerp(grass,earth*.92,litter);
                // Let the same undrilled ground run into both headlands.
                // Keep cut rows, worn approaches and leaf mould distinct.
                float3 verge = lerp(grass*grain,turf,.79*(1-litter));
                float sod = smoothstep(.22,.72,habitat.a+.27*drift-.24*coarse+.13*tuft);
                verge *= lerp(float3(.94,.74,.64),float3(.57,.91,.72),sod);
                float3 land = lerp(verge,harvest*grain,field);
                // Parcel alpha fades with planting depth. That ownership
                // limit must not expose the apron under a natural wet bank.
                float soilArea = max(plot.a,basin.reach*(1-hardstand));
                float bare = soilArea*(1-paved);
                float opening = 0;
                float3 sward = MeadowSward(samples,moisture,drying);
                float4 herbs = 0;
                UNITY_BRANCH
                if (_CanopyMix > 0)
                {
                    // Keep both leaf scans rigid in world metres. Local drift
                    // selects the patch, without stretching leaves over grit.
                    float4 uv = p.x*float4(.16,-.12,.17,.025)+p.y*float4(.12,.16,-.025,.17)
                        +float4(.28,.11,.14,.25)*.23+float4(0,0,.31,.31);
                    float4 dx = ddx(uv), dy = ddy(uv);
                    float detail = _CanopyMix*(1-smoothstep(.15,.38,edge));
                    float planted = detail*field*shoots;
                    // Only resolve the low broad leaves at close range.
                    // Their seed pockets follow the same moist soil. Share
                    // the existing pair of canopy projections with crops.
                    float rosettes = glade*detail*(1-smoothstep(.014,.087,edge))
                        *smoothstep(.31,.76,.55*habitat.a+.42*habitat.g+.34*tuft-.27*coarse);
                    UNITY_BRANCH
                    if (max(planted,rosettes)*bare > 0)
                    {
                        // Ripen green leaves while retaining soil and straw.
                        float3 bed = CropAlbedo(uv,dx,dy,drift);
                        float green = saturate(.18+6*(bed.g-bed.r));
                        float dry = field*smoothstep(.31,.82,ripeness);
                        float3 tips = lerp(bed,bed.g*float3(1.48,1.06,.46),dry*green);
                        // Preserve the leaves rather than tinting the whole
                        // swath. Low green coverage exposes soil first in the
                        // troughs, with higher cover on the drill crowns.
                        float leaf = smoothstep(.14,.42,bed.g+1.8*(bed.g-bed.r));
                        herbs = float4(bed*float3(.85,.92,.73),rosettes*leaf*.57);
                        opening = planted*(1-leaf)*(1-canopy);
                        land = lerp(land,tips,planted*lerp(.16,.98,leaf));
                        fleck = lerp(fleck,smoothstep(.32,.57,bed.g)*green,planted);
                    }
                }
                // Carry the same pale, dry ridges and damp furrows through
                // neighbouring holdings, leaving the worn tracks distinct.
                float3 tint = lerp(float3(.70,.84,.83),float3(1.30,1.18,1.06),drying);
                land = lerp(land,land*tint,field);
                // Broken mineral soil comes through at dry cuts and in the
                // furrows. Reuse the 6.8 m scan before the broad straw tint,
                // retaining each stone's relief on both sides of the headland.
                float4 scan = samples.scan;
                float clast = smoothstep(.012,.046,scan.b+.36*(scan.r-scan.g))*scan.a;
                float exposed = smoothstep(.09,.62,habitat.b+.22*drying-.19*habitat.a+.46*rubble);
                float shelter = saturate(.66*shade+.47*habitat.a+.19*habitat.g-.31*exposed);
                float seams = smoothstep(.31,.82,loam+.27*drift+.24*shelter-.42*rubble);
                float gaps = lerp(1,saturate(1-shoots*(.51+.49*canopy)),field);
                // Roots hold the bank. Rubbing first breaks up the raised
                // turves at the worked margins, then between planted rows.
                float rubbed = smoothstep(.26,.78,.66*(1-tuft)+.19*exposed+.17*drying-.28*shelter);
                float fines = saturate(opening+gaps*rubbed*(.56-.27*field*interior))*scan.a;
                float mineral = clast*saturate(gaps+opening)*(.55+.45*exposed);
                float humus = gaps*seams*(.32+.68*shelter);
                float3 duff = lerp(earth*grain,turf,.37*habitat.a)*(.98-.26*shade);
                land = lerp(land,duff,.81*humus);
                land = WornGround(land,scan.rgb,loam,fines,mineral);

                // The same viable roots that feed low cover form connected
                // mats. Keep scan-scale fibre, dark humus in the depressions
                // and broken straw on the drained crests between tufts.
                float rootedPatch = smoothstep(.28,.79,.75*habitat.a+.25*tuft
                    +.16*seams+.23*shade-.33*coarse-.22*clast);
                float bottom = saturate(.61*washed+.35*habitat.r+.39*shade-.22*drying);
                float fibre = saturate(.39+3.6*(scan.g-scan.r)+2.4*scan.g+.39*rubble);
                float3 thatch = lerp(float3(.183,.117,.042),float3(.068,.101,.022),rootedPatch);
                thatch = lerp(thatch,float3(.024,.059,.018),bottom);
                thatch *= clamp(.26+.74*fibre+.38*grain,.49,1.54);
                float3 rootMat = lerp(duff*float3(.64,.56,.47),thatch,.26+.72*fibre);
                float bedRoots = (1-wear)*(1-field)*(1-.83*mineral)
                    *(.15+.66*rootedPatch)*(1-.45*exposed);
                land = lerp(land,rootMat,bedRoots);

                // Graded loose shoulders bleed into the verge. Long traces
                // come from actual pickup, return, deployment and service
                // points. They survive through an empty or inactive site.
                float compact = saturate(wear*1.86+rubble*.25*wear);
                // Keep the bearing course and tyre centres continuous.
                // At the edges of a court, let silt and living cover break
                // the maintenance strip into the surrounding substrate.
                float shoulderWear = smoothstep(.16,.68,wear+.17*rubble+.19*drift-.14*habitat.a);
                compact *= lerp(1,.34+.66*shoulderWear,1-smoothstep(.45,.81,wear));
                float shoulder = 1-smoothstep(.10,1.85,margin+rubble*1.34+drift*.81);
                // One end bears the bulk traffic. Along the quieter leg,
                // grass encroaches on the shoulders of the return road.
                // The bias follows the public holdings even on empty banks.
                float x = abs(p.x);
                float bias = p.x < 0 ? _WorksPlan.x : _WorksPlan.y;
                float bankRun = (_ShelfBays.x+_ShelfBays.y-2*x)/max(1,_ShelfBays.y-_ShelfBays.x);
                float haul = smoothstep(-.64,.64,bias*bankRun);
                float returnLeg = _ShelfLanes.z > 0 ? (1-haul)*
                    smoothstep(_ShelfLanes.y-max(.001,_ShelfLanes.z*3),_ShelfLanes.y,p.y) : 0;
                shoulder *= 1-.65*returnLeg*(1-hardstand);
                float3 ballast = (float3(.29,.221,.136)+.63*sediment)*grain;
                float rut = smoothstep(.81,.99,wear+.22*rubble-.14*drift);
                float imprint = smoothstep(.71,.99,wear);
                float grooves = max(rut,shoulder*.19);
                float traffic = max(compact,shoulder);
                // Sample the same metre-registered stone and windfall as the
                // coast, including in the distant public field bake. All masks
                // here derive from the public survey.
                // Keep normal gradients independent of the parcel boundaries.
                float2 bedDx = ddx(p), bedDy = ddy(p);
                float2 bedSlope = 0;
                float pore = 0;
                float clearing = (1-field)*(1-traffic)*(1-paved);
                // Separate broad shoulder, hollow and meadow masses before
                // resolving stems. These are public drainage and former-root
                // fields, never a current shadow, actor, or harvest record.
                float mantle = gradeCover*(1-hardstand);
                float damp = saturate(.57*habitat.r+.28*habitat.g+.21*moisture+
                    .22*shade-.17*drying+.32*(seam-.23));
                float sweep = saturate(.50+1.58*(silt-.23)+1.37*(seam-.23)
                    +.43*(drying-.5)+.37*(tuft-.5)-.34*habitat.g);
                // The basin survey spans whole hills. Let the measured clods
                // and local wash split each coarse mineral shoulder into damp
                // hummocks and bare seams before any gravel covers the turf.
                float pocketsOfSoil = saturate(.50+2.17*(pockets-.23)-1.52*(seam-.23)
                    +.29*(tuft-.5)+.22*(1-drying)+.36*drift);
                float flushCover = smoothstep(.25,.96,.33*habitat.a+.26*damp+.50*pocketsOfSoil+
                    .13*(1-sweep)-.12*shade-.23*habitat.b-.10*exposed);
                // The catchment supplies gravel, but only a local cut exposes
                // it. A bank can carry turf on a mineral-rich shoulder. Read
                // the same public bank relief as the emergent plants. Alpha
                // measures concavity over 2–16 m. Convert the planting field
                // to water here, exactly as for the individual blades.
                float2 bedStation = p-_BankArea.xy;
                float2 bedEdge = min(bedStation,_BankArea.zw-bedStation);
                float inside = smoothstep(0,6,min(bedEdge.x,bedEdge.y));
                float4 bankBed = SAMPLE_TEXTURE2D(_BankFloor,sampler_Parcels,
                    bedStation/max(1,_BankArea.zw));
                bankBed = lerp(float4(habitat.r,0,0,.5),bankBed,inside);
                float2 rimMetres = p+_RouteExtent.zw;
                rimMetres = min(rimMetres,ParcelExtent()-rimMetres);
                float inland = smoothstep(0,14,min(rimMetres.x,rimMetres.y));
                bankBed.r = MeadowWater(habitat.rgb,bankBed,support.y,inland);
                float2 catchment = bankBed.ra;
                float4 heather = HeathFold(BedStation(p),support.zw,bankBed);
                float headwall = heather.w;
                float low = 1-smoothstep(1.12,5.8,support.y);
                float reliefWash = samples.pasture.z;
                float rise = samples.pasture.w;
                // Dry spurs and wet feeder hollows cross the water contour.
                // Keep the long sweeps in the public mip bake and break their
                // margins with the short registered hummocks and fibre.
                float stream = saturate(.26+.43*catchment.x+.62*(catchment.y-.5)
                    +.23*habitat.g+.17*low-.29*headwall-1.87*reliefWash-.26*drift);
                float hummock = smoothstep(.16,.76,.14+.21*catchment.x+.14*habitat.a+.47*heather.y
                    +.36*rise+.22*(tuft-.5)+.23*drift-.29*headwall);
                float seepageBed = smoothstep(.46,.85,stream-.24*hummock+.18*(1-pocketsOfSoil));
                float spur = .33*(.5-catchment.y)+1.68*reliefWash-.26*stream+.20*drift;
                float4 heath = HeathStand(heather,support,samples,catchment,stream,shade,drift,hummock);
                float rill = smoothstep(.28,.70,.31*heather.z+.52*spur+.27*habitat.b
                    +.21*samples.talus-.41*hummock);
                float cut = max(headwall,max(heath.w,rill));
                float marsh = saturate(.51*stream+.30*basin.damp+.34*hummock+.15*low);
                float foothold = smoothstep(.028,.29+.46*cut,support.y)*(1-headwall);
                float matArea = max(mantle,foothold*(1-hardstand))*clearing;
                float bank = basin.reach*clearing*(1-hardstand)*(1-wear);
                float sedges = bank*(1-shade)*max(basin.roots,foothold*marsh*(1-cut));
                float scour = saturate(.38*basin.wash+.63*cut+.54*seepageBed-.61*hummock);
                float bar = bank*(1-.87*shade)*max(1-foothold,scour);
                // Recessed silt holds a film. The rims keep coarse chips
                // from the same formation as the adjacent exposed shoulder.
                float3 formation = RockFormation(p);
                float3 siltBed = RockSpall(sediment+float3(.070,.054,.036),formation,basin.coarse);
                siltBed *= lerp(float3(1.19,1.12,.97),float3(.46,.53,.54),max(stream,basin.damp));
                land = lerp(land,siltBed,bar);
                float2 floorGrid = p + mantle*float2(1.95*(habitat.g-.31)+1.27*(damp-.5),
                    1.86*(habitat.r-.52)-1.47*(habitat.b-.33));
                float mould = saturate(shade*(.80+.34*seams)+.68*humus+.26*washed);
                float fallen = clearing*smoothstep(.18,.88,mould+.26*drift);
                float rootedBed = shade*clearing;
                fallen = max(fallen,rootedBed*(.68+.32*seams));
                // Continue the woodland bed through the open, cleared
                // benches. The same two-metre habitat samples seed the
                // sedge and fern stands. Retain their metre-scale sweeps
                // at command distance, with moss broken by scanned fibre
                // and gravel on inspection. No live occupants in this bake.
                float pasture = matArea*(1-.81*shade);
                float lush = smoothstep(.28,.83,habitat.a+.22*(habitat.g-.35)
                    +.24*(tuft-.5)+.29*drift-.21*clast);
                float matting = matArea*(.65+.35*max(flushCover,shade))*(1-.36*mineral);
                // Keep an established sward between exposed cuts. Its colour
                // follows the depth of the soil instead of the bulk mineral
                // fraction of the hillside. Shade retains the woodland bed.
                float edgeStone = .47*clast+.29*rubble+.27*(1-tuft)+.21*(1-pocketsOfSoil);
                float scree = samples.talus*cut*smoothstep(.05,.66,edgeStone+.38*samples.talus);
                float established = saturate(.42+.32*heather.y+.32*hummock+.23*stream-.14*seepageBed);
                float nursery = matArea*(1-shade)*(1-wear)*max(established,basin.sod);
                float breach = cut*(1-.83*shade)*(1-bank)*mantle;
                float greenBed = max(nursery,glade*clearing*(1-.74*wear)*(1-.49*mineral));
                greenBed = max(greenBed*(1-bar)*(1-cut),sedges*(1-.79*bar));
                matting = max(matting*(1-bar)*(1-.88*cut),greenBed);
                float3 shootsBed = MeadowTips(max(heath.x,sedges),heath.y,heath.z);
                float fringeMoss = saturate(.69*bankBed.g+.29*hummock+.32*seepageBed+.24*shade-.19*heath.y);
                shootsBed = lerp(shootsBed,float3(.078,.149,.041),fringeMoss*.77);
                sward = lerp(sward,shootsBed*clamp(.34+.55*grain+.13*tuft+.16*rise,.48,1.44),
                    saturate(.39+.56*established+.13*sedges));
                land = lerp(land,sward,greenBed*(.78+.16*lush));
                fallen = max(fallen*(1-bar),matting);
                UNITY_BRANCH if (_LitterMetres>0 && fallen>0)
                {
                    float4 duffScan, response;
                    GroundBed(_Litter,_LitterResponse,_LitterMetres,p,bedDx,bedDy,floorGrid,duffScan,response);
                    float cover = fallen*smoothstep(.11,.58,duffScan.a+.28*mould-.21*clast);
                    float3 mulch = duffScan.rgb*(.40+.57*response.z)*(1-.36*loam);
                    // A trapped leaf sits above the root mat. Its high edges
                    // catch light while the lower fibres return to moss.
                    float tip = smoothstep(.31,.64,duffScan.a+.24*response.z-.11*bottom);
                    mulch = lerp(mulch,lerp(rootMat,mulch*(.79+.53*tip),.42+.57*tip),
                        rootedPatch);
                    mulch *= 1-rootedBed*(.13+.26*habitat.r);
                    land = lerp(land,mulch,cover);
                    float3 living = LivingFloor(duffScan,response,scan.rgb,max(damp,stream),
                        shade,max(flushCover,established*hummock),sweep);
                    // The meadow keeps its surveyed colour between patches
                    // of scanned fibre. Shallow cavities expose the lower
                    // stems, while damp furrows still collect organic soil.
                    float rimLight = .54*(duffScan.a-.4)+.79*(response.z-.64);
                    float3 blades = sward*clamp(.99+rimLight+.61*(duffScan.g-.15),.47,1.48);
                    blades = lerp(blades,herbs.rgb,herbs.a);
                    // Keep living turf above the buried leaf layer on the
                    // open ground but let raised clasts and dark peat show.
                    float3 matTips = lerp(float3(1.02,1.06,.86),float3(.71,.89,.78),samples.pasture.x);
                    living *= lerp(1,matTips,pasture);
                    float openBed = max(glade,greenBed)*(1-.56*mineral)*(1-.75*wear)
                        *smoothstep(.23,.69,.17+.75*rimLight+.26*lush-.18*exposed+.25*flushCover);
                    float stalk = smoothstep(.06,.59,.32+rimLight+.41*tip-.24*bottom);
                    openBed = max(openBed,greenBed*(.58+.41*stalk));
                    living = lerp(living,blades,openBed);
                    land = lerp(land,living,matting);
                    cover = max(cover,matting);
                    bedSlope = response.xy*cover*(.76+.36*matting);
                    float nap = lerp(response.w,.84-.13*damp,matting*flushCover);
                    finish = float2(nap,1)*cover;
                    pore = cover*(1-response.z);
                }
                // A broken skirt of gravel reaches beyond each wheel run.
                // Keep the hard carriageway legible and the sealed yard intact.
                float course = max(traffic,paved);
                // Keep sediment attached to a source. On shallow open
                // ground, short chips part the grass. A bare landslip needs
                // a real mineral shoulder or a feed from an upslope cut.
                float fracture = smoothstep(.27,.69,habitat.b+.17*edgeStone-.17*habitat.a);
                float scatter = smoothstep(.16,.73,edgeStone+.38*fracture);
                float gravelRun = max(scree,fracture*scatter);
                float bankRock = smoothstep(.24,.64,habitat.b+.47*(1-gradeCover)-.29*washed);
                // Chips remain on the crowns of the gravel tongues even
                // where turf has closed the surrounding low-angle slope.
                float rib = smoothstep(.11,.34,spur+.31*habitat.b+.16*edgeStone-.19*hummock);
                float talus = max(gravelRun,bankRock*(.35+.65*scatter))*max(cut,.26*rib*(1-hummock));
                talus = max(talus,breach*(.43+.57*scatter));
                float driftBed = clearing*(1-hardstand)*(1-.78*shade)*(1-.77*wear)
                    *talus*(1-.73*greenBed)*(1-bank);
                driftBed = max(driftBed,bar*basin.coarse*(1-.79*seepageBed));
                float aggregate = max(course,driftBed)*(1-hardstand);
                float packedMud = 0;
                float pebble = 0, voids = 0;
                UNITY_BRANCH if (_BallastMetres>0 && aggregate>0)
                {
                    float4 rock, response;
                    GroundBed(_Ballast,_BallastResponse,_BallastMetres,p,bedDx,bedDy,floorGrid,rock,response);
                    float crest = smoothstep(.30,.67,rock.a+.16*rubble-.11*loam);
                    float strength = aggregate*(.67+.32*crest);
                    strength = max(strength,driftBed*smoothstep(.21,.64,rock.a+.16*response.z));
                    float3 face = rock.rgb*float3(1.33,1.56,1.88)*(.44+.66*response.z);
                    face *= 1-.33*loam*(1-crest);
                    ballast = lerp(ballast,face,saturate(2*aggregate)*(.74+.25*crest));
                    float chips = smoothstep(.32,.69,rock.a+.16*rubble-.09*loam+.13*scatter);
                    pebble = chips;
                    voids = saturate(.57*(1-rock.a)+.93*(.92-response.z)+.29*habitat.g);
                    float3 gravelBed = lerp(face,face*float3(.78,.84,.89),loam);
                    float3 flint = rock.rgb*float3(1.76,1.94,2.14)*(.48+.52*response.z);
                    float3 outwash = lerp(gravelBed*float3(.66,.78,.96),flint,chips*chips);
                    UNITY_BRANCH if (driftBed>0)
                        outwash = RockSpall(outwash,formation,chips);
                    float lichen = smoothstep(.29,.79,damp+.29*flushCover+.31*(response.z-.7))
                        *smoothstep(.30,.54,rock.a)*(1-smoothstep(.57,.77,rock.a));
                    float3 crust = lerp(float3(.167,.191,.088),float3(.086,.144,.071),damp);
                    outwash = lerp(outwash,crust*(.36+.65*response.z+2.8*rock.g),.83*lichen*mantle);
                    // Fines fill the gaps below a sandstone bench. Open
                    // granite rubble catches the block tops, weathered
                    // slate carries smaller split chips through the grass.
                    float armoured = smoothstep(.27,.64,rock.a+.23*(response.z-.72)+.24*scree);
                    float armouring = saturate(.62*formation.y+.38*formation.z+.18*(1-formation.x));
                    float rubbleField = scree*(.43+.53*armoured);
                    float3 finesBed = RockSpall(sediment+float3(.069,.055,.037),formation,armoured);
                    outwash = lerp(outwash,finesBed,rubbleField*(1-armouring*armoured));
                    float protrusion = smoothstep(.28,.69,rock.a+.13*response.z-.17*basin.damp);
                    float scatterCover = driftBed*lerp(.57+.42*crest,.21+.78*protrusion,bank);
                    land = lerp(land,outwash,scatterCover);
                    bedSlope = lerp(bedSlope,response.xy,strength*(1-.55*grooves));
                    finish = lerp(finish,float2(response.w,1),strength);
                    packedMud = course*(1-crest)*(.41+.59*loam);
                    pore = lerp(pore,(1-response.z)*(1-crest),strength);
                }
                land = lerp(land,lerp(ballast,earth,.47*grooves+.16*loam),traffic);
                // Paired 28 cm impressions in worked soil. They die out on
                // the headland before an actual road, copse or loading face.
                float tread = Stripe(abs(swath-.72),.14,max(.18,edge))*(1-smoothstep(.27,.74,edge));
                float press = tread*field*(1-traffic)*interior*saturate(.58+.57*drift+.34*moisture-.5*rubble);
                land = lerp(land,earth*grain,.57*press);
                // Runoff collects in the low folds, crossing the cadastral
                // lines. A property boundary alone has no excavated banks.
                float swale = seepageBed*(1-.64*hummock)*(1-cut);
                float wash = (1-bar)*clearing*max(swale*foothold*(1-hardstand)*(1-wear),
                    washed*seepage*smoothstep(.20,.83,
                    .69*habitat.r+.32*seams+.17*drift-.42*drying)*(1-mineral));
                // Keep water film and runoff intact. Interspersed blades
                // remain visible above the damp organic ground.
                float3 peat = lerp(float3(.038,.061,.021),float3(.032,.028,.016),swale);
                land = lerp(land,peat*grain,wash*(.76-.28*greenBed));
                // A sheltered toe holds moss and dark fragments. Cliff
                // strata belong on surveyed cuts and real rock formations.
                float bedReach = clearing*(1-hardstand)*(1-.86*shade);
                float flush = (1-bar)*bedReach*washed*smoothstep(.30,.79,
                    habitat.a+.23*tuft-.31*coarse+.21*drift);
                float3 sedge = lerp(float3(.124,.115,.047),float3(.053,.088,.026),habitat.r);
                land = lerp(land,sedge*(.57+.61*grain),.63*flush*(1-.86*matting)*(1-.81*driftBed));

                float rooted = (1-field)*(1-litter);
                turfSlope *= lerp(1,max(rooted,lerp(.38*humus,1,mineral))*(1-traffic),bare);
                float leaves = field*shoots*(1-traffic)*(1-.74*press);
                float dew = fleck*leaves*loam;
                float canopyDry = lerp(.61-.44*dew,.89,greenBed)*(1-bar);
                meadow = lerp(meadow,canopyDry*(1-traffic)*(1-.79*wash)*(1-.68*driftBed)*(1-.58*press),bare);
                // Broken wet pockets in sheltered duff. Leave the drained
                // clasts, road, service runs and woodland floor distinct.
                float retained = saturate(humus*(1-mineral)*(1-traffic)+pore)*habitat.r;
                float surfaceFilm = (.065+.18*traffic+.21*press)*moisture+.20*grooves+.46*wash+.32*dew;
                float seep = pasture*bottom*habitat.r*(1-lush)*(.12+.31*pore);
                seep += bank*max(stream,basin.damp)*(.09+.23*bar)*(1-.61*basin.coarse);
                wetness = lerp(wetness,surfaceFilm+(.19*retained+seep)*(1-saturate(surfaceFilm)),bare);
                color = lerp(color,land,bare);

                float polish = saturate(.70+.46*drift-.86*rubble);
                float tyre = .78*rut;
                float3 grit = (float3(.301,.248,.18)+.64*sediment)*grain;
                grit = lerp(grit,ballast,.90*aggregate);
                float3 path = lerp(grit,earth,.14*loam+tyre*(.34+.19*loam));
                path = lerp(path,lerp(earth,grass,.65)*grain,
                    returnLeg*.83*(1-.78*wear));
                float film = (.10+.21*tyre)*loam+.07*tyre+.14*packedMud;
                float rutDepth = .026*(.78*imprint);
                UNITY_BRANCH
                if (hardstand > 0)
                {
                    // FS-U01 / FS-Y01. Two bearing circles joined by a
                    // compacted bed. The whole surveyed rectangle remains
                    // prepared, including the loose stone turning margins.
                    float end = min(abs(x-_ShelfBays.x),abs(x-_ShelfBays.y));
                    float bay = abs(p.y-_ShelfBays.z);
                    float avenue = abs(p.y-_ShelfLanes.y);
                    float turn = length(float2(end,bay));
                    float ring = turn-_WorksPlan.z;
                    float reach = max(_ShelfBays.x-x,x-_ShelfBays.y);
                    float spine = max(reach,bay-lerp(_WorksPlan.w,_ShelfLanes.x,.39));
                    float sweep = min(spine,ring);
                    // CU-U03 / CU-Y35. A narrower sealed carriageway.
                    float street = avenue-_ShelfLanes.z*(.48+.20*haul);
                    float bed = min(sweep,street);
                    float seal = 1-smoothstep(-.55,1.72,bed+.78*rubble+.87*drift);
                    float pull = 1-smoothstep(0,4,reach);
                    float cleat = min(bay,abs(bay-_WorksPlan.w));
                    float track = pull*Stripe(cleat+.11*drift,.78,edge);
                    float rimMark = Stripe(ring+.56,.28,edge);
                    float scuff = max(tyre,Stripe(avenue-2.18,.39,edge));
                    float rolling = saturate(max(track,rimMark)+.77*scuff)*polish;
                    float turnIn = smoothstep(.53,.87,wear);
                    float3 foundation = lerp(color*float3(.82,.91,.96),grit,.09+.17*haul+.11*drift);
                    float3 bedding = lerp(grit*.79,earth+.32*sediment,.22+.47*loam);
                    float worn = saturate(.55+.46*drift+.31*haul-.43*rubble);
                    float3 yard = lerp(bedding,foundation,seal)*(1-rolling*.26);
                    yard = lerp(yard,path,.54*turnIn);
                    // Carry the drain round the sealed edge. Interrupt it
                    // before an entrance, leaving flush crossings at grade.
                    float inset = bed+.66;
                    float iron = Stripe(inset,.16,edge);
                    float rimWear = Stripe(abs(inset)-.19,.037,edge);
                    float slot = Stripe(frac((p.x+p.y)*7)-.5,.16,edge*7);
                    float band = 1-smoothstep(.14,1.44,abs(inset+.36*rubble));
                    float outside = 1-turnIn;
                    float3 grate = float3(.074,.086,.086)*(1-.74*slot)*grain;
                    float3 edgeMetal = lerp(float3(.24,.21,.153),float3(.53,.365,.143),worn);
                    float3 curb = lerp(yard,grit*1.19,band*(.19+.39*worn));
                    curb = lerp(lerp(curb,grate,iron),edgeMetal,rimWear);
                    path = lerp(path,lerp(yard,curb,outside),hardstand);
                    float rain = saturate(.11*loam+.17*seal+.28*rolling+.16*moisture*seal
                        +outside*(.14*band+.31*iron));
                    film = lerp(film,rain,hardstand);
                    rutDepth = lerp(rutDepth,.012*rolling+.018*iron*outside,hardstand);
                }
                color = lerp(color,path,paved*plot.a);
                wetness = lerp(wetness,film,paved*plot.a);

                // Derive slope from the drilled bed, not the individual
                // leaf and grit samples. Differentiating that fine detail
                // produces visible two-pixel steps in the lighting.
                float drill = resolve*(1-smoothstep(.05,.47,furrow));
                float bedHeight = (.011*drill-.014*tread)*interior;
                float relief = bare*(bedHeight*(1-shade)*(1-traffic)-.021*imprint)
                    - paved*plot.a*rutDepth;
                ridges = FieldSlope(p,relief)*(1-smoothstep(.14,.43,edge));
                // Attenuate after taking the slope. Differentiating the
                // survey or the patch mask here leaves square steps in light.
                // Preserve tyre imprints and the sealed travel surface.
                ridges *= lerp(1,worked*field*(.54+.45*bedCover),(1-traffic)*bare);
                ridges += bedSlope*soilArea*(1-.74*wetness)*(1-smoothstep(.12,.54,edge));
                finish *= soilArea;

                // FS-Y39 and CU-Y44. The continuous bearing course turns
                // over the retaining wall, then breaks into damp aggregate
                // and worn earth. No end marks for a particular deck.
                UNITY_BRANCH
                if (x < _HighBank.w+2 && x > _HighBank.z-1)
                {
                    float2 ends = abs(p.y-_LowBanks.xz)-_LowBanks.yw;
                    float limit = min(min(ends.x,ends.y),abs(p.y-_HighBank.x)-_HighBank.y);
                    float acrossBank = x-_HighBank.z;
                    float loss = clamp(1.17*rubble+.86*drift,-.8,.8);
                    float inland = x-_HighBank.w+loss+.47*rut;
                    float apron = smoothstep(-1,-.06,acrossBank)
                        *(1-smoothstep(-1.36,1.18,max(inland,limit+.74*loss)));
                    float2 seam = QuaySeams(float2(p.y,acrossBank),true);
                    float joint = max(Stripe(seam.x,.014,edge),Stripe(seam.y,.014,edge));
                    float chipped = smoothstep(-1.21,.44,inland+.75*rubble);
                    float3 cap = float3(.235,.239,.222)*(.39+1.65*fine+.68*gravel);
                    float rain = saturate(.39*loam+.29*joint+.19*rut);
                    cap = lerp(cap,ballast,.76*chipped)*(1-.31*joint-.19*rain-.14*rut);
                    color = lerp(color,cap,apron);
                    wetness = lerp(wetness,rain,apron);
                    meadow *= 1-apron;
                }
            }

            // Match the aerial wash in TurfFolds, BankGravel and the
            // saturated strand. Its ninety-metre scan formerly repeated
            // every 3.88 m in the open field, including its normal map.
            float2 FieldSoilUV(float2 p)
            {
                return mul(WashAxes,p)/_SoilMetres;
            }

            float3 Apron(float2 p, float4 support, float glade, float2 lanes, bool shelf, float outerMargin, float fringe, out float paved, out float wetness, out float meadow,
                out float2 ridges, out float2 finish)
            {
                ridges = 0;
                finish = 0;
                float2 aa = max(.002, fwidth(p));
                float edge = max(aa.x, aa.y);
                float x = abs(p.x);
                float bend = max(0, x - 51);
                float center = p.y - .0038 * bend * bend;
                float z = min(abs(center), abs(center - 26));
                if (_FlushDeck > .5)
                {
                    // No lateral copy of the main road under the surveyed
                    // watershed. The second route is a standalone scene cue.
                    z = abs(lanes.x);
                }
                float through = 1, street = 0, ramp, hardstand = 0;
                if (_FlushDeck > .5)
                    ramp = QuayDistance(p,z,shelf,through,street,hardstand);
                else
                    ramp = RoadDistance(p,z);
                float relay = length(p - float2(32, -7));
                float yard = length((p - float2(-25, -4)) * float2(.83, 1));
                float fine = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .168).r;
                float3 gravel = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .046 + fine * .032).rgb;
                float seam = SAMPLE_TEXTURE2D(_Stone, sampler_Stone,
                                            float2(p.y + p.x * .37, p.x - p.y * .37) * .011).r;
                float dust = SAMPLE_TEXTURE2D(_Asphalt, sampler_Asphalt, p * .121).r;
                float wear = saturate((dust * 1.45 + fine - .18) * 3.4);
                float flood = saturate((seam - .17) * 4 + .12);
                float runoff = seam * 1.8 + fine * .33 - .46;
                float3 soil = lerp(float3(.55, .81, .94), float3(1.15, .98, 1.16), flood) * gravel;
                soil *= .57 + 1.95 * fine;
                float moss = saturate((gravel.r - .15) * 6 + runoff - .24);
                soil = lerp(soil, float3(.1, .112, .068) * (fine * 3 + .26), moss);
                float silt = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .0017 + seam * .04).r;
                float2 wind = p * .016 + float2(runoff, seam) * .095;
                float banks = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, wind).r;
                float wet = smoothstep(.08, .24, banks + .48 * seam - .04 * runoff);
                soil *= lerp(float3(.47, .72, .81), float3(.9, 1.05, .86), wet) * (.69 + .82 * silt);

                float pad = min(relay - 6.5, yard - 6.4);
                float shoulderFade = 1 - smoothstep(98, 163, x + (gravel.r - .22) * 38);
                if (_FlushDeck > .5)
                {
                    // The relay has a real plinth. The west loading yard
                    // opens onto the street without a painted circle.
                    pad = min(relay - 6.16, yard - 4.97);
                    shoulderFade = 1 - smoothstep(226, 243, x + (gravel.r - .22) * 14);
                }
                float asphalt, groove;
                float3 lane;
                float apron = 1 - smoothstep(-.065, .065, pad);
                if (_FlushDeck > .5)
                {
                    // CU-W01 rain-polished stone, CW-W01 repair slabs and
                    // compacted tracks. Keep the centre quiet at command scale.
                    float east = step(0,p.x);
                    float mouth = 1-smoothstep(12.45,17,x);
                    float hill = smoothstep(51,87,x);
                    float service = saturate(1-through + hill)*(1-mouth);
                    float kerb = min(ramp,pad);
                    float worn = saturate(.25 + .73*service + .4*hill);
                    float erosion = clamp(runoff + .74*(gravel.r-.22),-.32,.36);
                    float lip = kerb + erosion*worn*(1-mouth)*smoothstep(0,2,23-abs(p.y-13));
                    float feather = .058 + worn*.33*(1-mouth) + min(.47,edge*.46);
                    asphalt = (1-smoothstep(-feather,feather,lip))*shoulderFade;

                    // A narrow damp trail follows wheels onto the loading
                    // apron. Break up the track where traffic changes direction.
                    // Let both sets of tracks die away in the turning space.
                    // Interpolating the two distances paints diagonal streaks.
                    float axle = lerp(.81,1.42,mouth);
                    float2 tracks = abs(float2(street-.81,z-axle)) + erosion*.31;
                    float2 polish = 1-smoothstep(.07,.37,tracks);
                    float traffic = smoothstep(.14,.31,gravel.r+.43*(fine-.22));
                    groove = lerp(polish.x,polish.y,through)*smoothstep(.12,.48,abs(through-.5));
                    groove *= (.09+.34*traffic)*(1-.78*apron)*(1-.66*hill);

                    float2 slab = p * lerp(float2(.54,.79),float2(.82,1.16),east);
                    slab.x += .5*floor(slab.y);
                    float2 seamDist = abs(frac(slab+.5)-.5);
                    float joint = max(Stripe(seamDist.x,.009,aa.x),Stripe(seamDist.y,.012,aa.y));
                    float3 ashlar = lerp(float3(.162,.148,.133),float3(.166,.187,.181),east);
                    ashlar *= .62 + 1.18*fine + .38*gravel.r + .85*dust;
                    float haul = saturate(.10+.34*service+.20*hill-.14*east);
                    float3 aggregate = gravel*float3(.94,.85,.72)*(.62+1.71*fine);
                    lane = lerp(ashlar*(1-.37*joint),aggregate,haul);
                    if (shelf)
                    {
                        // Neutral rain-darkened cast panels. Their sparse
                        // expansion joints recede below the tactical marks.
                        float2 joints = abs(frac(p*.25+.5)-.5)*4;
                        float expansion = max(Stripe(joints.x,.018,aa.x), Stripe(joints.y,.018,aa.y));
                        float3 concrete = float3(.133,.142,.141) * (.64+fine+gravel.r*.42+dust*.84);
                        lane = lerp(concrete*(1-.15*expansion),aggregate,.29);
                    }
                    lane = lerp(lane,float3(.114,.132,.139)*(.78+3.75*dust),mouth*.6);
                    lane *= 1-.055*groove;
                    // Exposed pale aggregate keeps the two western junctions
                    // distinct from wet shoulders at command height.
                    float west = smoothstep(0,4,min(55-x,21-abs(p.y-13))) * (1-east) * (1-mouth);
                    lane *= 1+west*(.12+.09*wear);
                    // Slotted runnels inside the dressed edges. Restrict
                    // warning paint to the bridge and relay, well off the units.
                    float gutter = Stripe(kerb+.14,.085,edge)*(1-.7*haul)*(1-hill);
                    float slots = Stripe(frac((p.x+p.y)*4.7)-.5,.19,edge*4.7);
                    lane *= 1-gutter*(.29+.46*slots);
                    float sill = Stripe(x-12.12,.54,aa.x)*Stripe(z-2.65,.86,aa.y);
                    float stripe = Stripe(frac(z*1.49)-.5,.13,aa.y*1.49);
                    float ring = Stripe(relay-5.63,.057,edge)*smoothstep(2.75,3.47,z);
                    float warning = saturate(sill*stripe + ring)*(.21+.36*wear);
                    lane = lerp(lane,float3(.62,.365,.125),warning);
                }
                else
                {
                    asphalt = (1 - smoothstep(-.34, .38, min(ramp + runoff, pad))) * shoulderFade;
                    groove = Stripe(z - 2.07, .52, edge) + Stripe(z - .88, .46, edge);
                    lane = float3(.075, .095, .111) * (.5 + 7 * dust + .34 * fine);
                    lane *= 1 + .13 * wear - .12 * groove;
                    lane = lerp(lane, float3(.152, .159, .159) * (.78 + dust * 3.6), apron);
                    float2 joints = abs(frac((p + 2) * .25) - .5) * 4;
                    lane *= 1 - apron * .42 * Stripe(min(joints.x, joints.y), .017, edge);

                    // Drained shoulders, staggered lane markers and chevrons. Their
                    // width stays in metres and fades out below a screen pixel.
                    float divider = Stripe(z, .051, aa.y) *
                                    (1 - smoothstep(.64, .69, abs(frac(x * .25 + .11) - .5) * 2));
                    float border = Stripe(ramp + .91, .074, edge);
                    float drainage = Stripe(ramp + .29, .11, edge);
                    float slots = Stripe(frac((x + p.y) * 4.7) - .5, .19, edge * 4.7);
                    float crossing = saturate(abs(x - 18.5) - 2.8);
                    float shoulder = Stripe(ramp + 1.19, .043, edge);
                    float chevron = Stripe(abs(frac((x + z * .66) * .7) - .5), .108, edge) *
                                     Stripe(z - 3.61, .24, edge) * crossing;
                    float circle = Stripe(relay - 5.35, .087, edge) + Stripe(yard - 5.86, .046, edge);
                    float ring = Stripe(relay - 6.04, .056, edge) + Stripe(yard - 6.13, .105, edge);
                    float threshold = Stripe(x - 12.12, .73, aa.x) * Stripe(z - 1.81, 1.35, aa.y) *
                                      Stripe(frac(z * 1.49) - .5, .15, aa.y * 1.49);
                    float warning = saturate(shoulder + chevron + ring + threshold * .91);
                    float paint = saturate(divider * crossing + border + circle);
                    float clear = (1 - smoothstep(80, 126, x)) * (.46 + .54 * wear);
                    lane *= 1 - (.33 + slots * .52) * drainage;
                    lane = lerp(lane, float3(.81, .41, .094), warning * clear);
                    lane = lerp(lane, float3(.74, .75, .68), paint * clear * .83);
                }
                float3 color = lerp(soil, lane, asphalt);
                // Transport treads have worn two curved tracks in the gravel
                // where the relief column joins the west apron.
                float tread = abs(p.y + 8.5 + 4.7 * sin(p.x * .1 + 1.4));
                float track = Stripe(tread - 1.34, .33, edge) * smoothstep(0, 10, -35 - p.x) *
                              (1 - smoothstep(55, 76, -p.x)) * (1 - asphalt);
                float notch = Stripe(frac((p.x + abs(tread - 1.34) * .65) * 2.6) - .5, .18, edge * 2.6);
                color *= 1 - track * (.18 + .18 * notch);
                float occlusion = smoothstep(3.3, 5.23, relay) * .57 + .43;
                occlusion *= .78 + .22 * smoothstep(10, 11.1, x);
                paved = asphalt;
                float3 sediment = SAMPLE_TEXTURE2D(_Soil,sampler_Stone,FieldSoilUV(p)).rgb;
                color = lerp(color, color * .28 + sediment * float3(.93, .98, .90), .74 * (1-asphalt));
                float pockets = SAMPLE_TEXTURE2D(_Stone,sampler_Stone, p * .045 + float2(.1,.38)).r;
                wetness = smoothstep(.155,.26, pockets + .19 * fine + .12 * flood);
                wetness = saturate(wetness * (.52 + .38 * asphalt) + .25 * groove * asphalt);
                // The shoulders drain better than the deep wheel grooves.
                // Keep broad wet highlights broken at longer mip distances.
                float runoffBand = smoothstep(.044,.19,banks+.36*seam-.15*fine);
                wetness *= lerp(.38,1,runoffBand) * lerp(.78,1,saturate(groove+apron));
                meadow = 0;
                if (_FlushDeck > .5)
                {
                    float moisture, drying;
                    float2 turfSlope, folds;
                    TurfSamples samples;
                    float3 turf = InlandTurf(p,support.zw,moisture,turfSlope,folds,drying,samples);
                    // Both the field and dry cape carry the same seeded
                    // opening into the shore soil. Preserve its full spread.
                    turf = lerp(turf,MeadowSward(samples,moisture,drying),glade);
                    float3 bankTurf = turf;
                    float2 bankSlope = turfSlope+folds;
                    float margin = min(ramp,pad);
                    float soilDrift = 3.9*(gravel.r-.22)+1.76*(fine-.23)+1.47*runoff;
                    float verge = smoothstep(.27,2.94,margin + soilDrift);
                    float edgeFade = smoothstep(5.4,6.99,z) * smoothstep(54,68,x);
                    float coverage = max(verge,edgeFade) * (1-asphalt);
                    meadow = coverage;
                    // The open grades break into low sod, gravel fans and
                    // exposed fines. Broad shelves of stone follow the same
                    // drainage as the apron, with short gaps in the turf.
                    // Preserve the scanned relief and all graded surfaces.
                    float loose = smoothstep(3,9,margin)*smoothstep(0,9,-outerMargin);
                    float bars = smoothstep(.125,.325,seam+.52*(pockets-.22));
                    float exposed = smoothstep(.024,.080,sediment.b+.36*(sediment.r-sediment.g));
                    float3 shingle = sediment*float3(1.08,1.21,1.54)+float3(.02,.024,.029);
                    float3 grass = turf*lerp(float3(.88,.94,.83),float3(1.19,1.10,.96),bars);
                    turf = lerp(turf,lerp(grass,shingle,bars*exposed*.71),loose);
                    color = lerp(color,turf,coverage);
                    // Compacted gravel only where the landings meet the
                    // ward fronts. Keep broken, permeable margins elsewhere.
                    float2 fan = float2(x-39,abs(p.y-13)-29+.081*(x-39))/float2(27,11);
                    float spread = length(fan)+.38*(.5-drying)+.095*soilDrift;
                    float courts = (1-smoothstep(.42,1.24,spread))*smoothstep(12,20,x)*(1-asphalt);
                    courts *= smoothstep(16,23,abs(p.y-13))*(.60+.31*bars);
                    color = lerp(color,gravel*float3(.81,.94,1.1)*(.52+fine*1.8),courts);
                    meadow *= 1-courts;
                    wetness = lerp(wetness,.12*moisture*(1-edgeFade),coverage);

                    // The same mask plants the two river walks and the old
                    // haul road. Keep the hard surface of both approaches.
                    float2 districtUV = p*_VergeMap.xy+_VergeMap.zw;
                    float4 plot = SAMPLE_TEXTURE2D(_Verge, sampler_Verge, districtUV);
                    // Low grazing angles can collapse the zero border into
                    // a single coarse mip. Don't extend it along distant roads.
                    float2 limit = abs(districtUV - .5);
                    float blend = plot.a * (1-asphalt) * step(max(limit.x,limit.y),.5);
                    float rain = saturate(plot.b + .66*(pockets-.22) + .33*(seam-.2));
                    float growth = saturate(plot.g + .84*(fine-.23) - .24*(sediment.r-.1));
                    float3 young = lerp(float3(.089,.124,.038),float3(.029,.082,.047),rain);
                    float3 straw = lerp(float3(.194,.122,.056),float3(.079,.088,.045),rain);
                    float3 bed = lerp(straw, young, growth);
                    bed = bed * (.46 + fine*1.18 + .88*gravel.r) + sediment*.19;
                    // Dark humus at the planted lip meets the exposed mineral
                    // edge in pockets where the grasses stop at the bank.
                    float lip = 1-smoothstep(10.04,11.26,x + (gravel.r-.22)*1.53);
                    bed = lerp(bed,gravel*float3(.51,.48,.34),lip*(1-growth));
                    bed *= 1-.34*growth*lip;

                    // Cut stone on the garden walk, crushed rock on the
                    // collector side. Carry saturation through to the BRDF.
                    float path = saturate(plot.r + (fine-.21)*plot.r*(1-plot.r)*2.6);
                    float masonry = step(0,p.x);
                    float2 bond = p*float2(1.1,1.72);
                    bond.x += .5 * floor(bond.y);
                    float2 joint = abs(frac(bond+.5)-.5);
                    float grout = max(Stripe(joint.x,.011,aa.x*1.1),Stripe(joint.y,.017,aa.y*1.72));
                    float3 stone = lerp(.39*sediment + .53*gravel*float3(1.15,.96,.77),
                                        float3(.208,.205,.174)*(.59+1.08*gravel.r+.68*fine)
                                        *(1-.52*grout),masonry);
                    bed *= 1-.35*saturate(path*4)*masonry;
                    color = lerp(color,lerp(bed,stone,path),blend);
                    float film = smoothstep(.47,.94,rain) * (.63 - .41*growth);
                    wetness = lerp(wetness,film,blend);
                    meadow = lerp(meadow,growth*(1-path)*(1-film),blend);
                    paved = max(paved,blend*path*masonry);
                    // Loose fines gather at the toe of the hard surface.
                    // Carry this boundary through the wetness and normal mix.
                    float toe = (1-smoothstep(.09,1.22,margin+.45*soilDrift))*(1-asphalt)*(1-path*blend);
                    float3 grit = lerp(sediment,gravel*float3(.71,.65,.51),.56);
                    color = lerp(color,grit,.66*toe);
                    wetness = lerp(wetness,.29*rain+.22*flood,toe);
                    meadow *= 1-toe;
                    if (_Cultivated > .5)
                        Cultivation(p,support,glade,hardstand,edge,margin,fine,gravel.r,sediment,moisture,
                            silt,pockets,seam,drying,paved,turf,samples,turfSlope,color,wetness,meadow,ridges,finish);
                    ridges += (turfSlope+folds*(1-blend)*(1-paved))*meadow*(1-wetness);
                    // Both sides of the inland survey join the same root
                    // mat. Keep the landing and hard road on their own bed.
                    color = lerp(color,bankTurf,fringe);
                    ridges = lerp(ridges,bankSlope,fringe);
                    occlusion = lerp(occlusion,1,fringe);
                    wetness *= 1-fringe;
                    meadow = lerp(meadow,1,fringe);
                }
                color *= 1 - .44 * wetness;
                return color * occlusion;
            }

            struct FieldLayer
            {
                float3 color;
                float2 slope;
                float wet, dry, rough;
            };

            // Signed metres above the same water as the live shoreline.
            // Carry this into the public survey bake as well as close detail.
            // World zero is the old apron, several metres above the floodplain.
            float4 FieldCover(float height, float3 geometric)
            {
                float freeboard = height-_SurveyWater;
                float3 unit = geometric*rsqrt(max(.0001,dot(geometric,geometric)));
                float up = unit.y;
                float rooted = smoothstep(.035,.62,freeboard)*smoothstep(.72,.931,up);
                return float4(rooted,freeboard,unit.xz);
            }

            FieldLayer FieldMaterial(float2 p, float4 edges, float margin, float fringe,
                                     float3 tint, float4 support, float meadowLight)
            {
                FieldLayer land;
                float paved, meadow;
                float2 ridges, finish;
                float glade = MeadowCover(meadowLight,support.x);
                land.color = Apron(p,support,glade,edges.xy,edges.w < -1.5,margin,fringe,paved,land.wet,meadow,ridges,finish);
                land.dry = meadow*(1-paved);
                if (_FlushDeck < .5) land.color *= lerp(tint,float3(1,1,1),meadow);
                float2 s = FieldSoilUV(p), t = p*.121;
                float3 gravelN = UnpackNormal(SAMPLE_TEXTURE2D(_SoilBump,sampler_Stone,s));
                float3 laneN = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,t));
                float2 relief = lerp(mul(gravelN.xy,WashAxes),laneN.xy,paved);
                float strength = (1-fringe)*lerp(.86,_FlushDeck > .5 ? .32 : .62,paved);
                land.slope = relief*strength*(1-.93*land.wet)*(1-.79*meadow)+ridges;
                float grit = SAMPLE_TEXTURE2D(_SoilRough,sampler_Stone,s).r;
                float road = SAMPLE_TEXTURE2D(_AsphaltRough,sampler_Stone,t).r;
                land.rough = lerp(.31+.63*lerp(grit,road,paved),.122,land.wet);
                land.rough = lerp(land.rough,.81,meadow);
                // Premultiplied dry roughness and its footprint. The measured
                // stone and litter finish gives way to the live water film.
                land.rough += (finish.x-finish.y*land.rough)*(1-land.wet)*(1-fringe);
                return land;
            }

            float FieldMargin(float2 outside,float tag)
            {
                return max(outside.x,min(outside.y,(tag+1.5)*20));
            }

            // The public opening runs from meadow into the cape. Carry
            // its soil and slope across the join in both the field bake
            // and the live view, fading to sediment at the actual tide.
            float FieldFringe(float2 p,float side,float freeboard)
            {
                float rim = _LandscapeRim.z > 0 ? max(side,p.y-_LandscapeRim.w) : side;
                if (_FlushDeck <= .5 || abs(rim)>=72 || freeboard<=.17) return 0;
                float wind = sin(dot(p,float2(.0107,.0136))+.83*sin(dot(p,float2(.029,-.018))));
                float reach = 16+smoothstep(1,13,freeboard)*(32+21*wind);
                return (1-smoothstep(0,reach,abs(rim)))*smoothstep(.17,.85,freeboard);
            }

            float2 FieldOutside(float2 p)
            {
                float x = _LandscapeRim.z > 0 ? _LandscapeRim.z : 243;
                return abs(p-float2(0,13))-float2(x,69);
            }
            static const float SlopeOrigin = 128.0/255.0;
        ENDHLSL

        Pass
        {
            Name "Valley"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local_vertex _ CROSSING_PLANT_INDIRECT
            #pragma target 4.5 CROSSING_PLANT_INDIRECT
            #pragma vertex Vertex
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"
            #include "RidgeReflections.hlsl"
            #include "RidgeMarsh.hlsl"

            Varying Vertex(Input v)
            {
                return ValleyVertex(v, true, true);
            }

            FieldLayer FieldView(float2 p, float4 edges, float margin, float fringe, float3 tint, float4 support, float meadowLight)
            {
                // Area in metres per pixel works in the reflection as well as
                // in the game camera. At a grazing angle keep detail along the
                // resolved axis instead of classing the whole patch as distant.
                float2 dx = ddx(p), dy = ddy(p);
                float metres = sqrt(abs(dx.x*dy.y-dx.y*dy.x));
                float blend = 0;
                float4 wide = 0, relief = 0;
                UNITY_BRANCH if (_ParcelLod>0 && metres>.42*_ParcelLod)
                {
                    float2 uv = (p+_RouteExtent.zw)/ParcelExtent();
                    float2 gx = dx/ParcelExtent(), gy = dy/ParcelExtent();
                    float2 inside = min(uv,1-uv)*ParcelExtent();
                    wide = SAMPLE_TEXTURE2D_GRAD(_ParcelTint,sampler_Parcels,uv,gx,gy);
                    relief = SAMPLE_TEXTURE2D_GRAD(_ParcelRelief,sampler_Parcels,uv,gx,gy);
                    // Cleared texels represent water, walls and other materials.
                    // Keep the original detail path at their filtered edges.
                    blend = smoothstep(.42,.86,metres/_ParcelLod)*smoothstep(.79,.995,wide.a)
                        *smoothstep(0,3,min(inside.x,inside.y));
                }
                FieldLayer land = (FieldLayer)0;
                UNITY_BRANCH if (blend<1)
                    land = FieldMaterial(p,edges,margin,fringe,tint,support,meadowLight);
                UNITY_BRANCH if (blend>0)
                {
                    float weight = rcp(max(.5,wide.a));
                    relief *= weight;
                    land.color = lerp(land.color,wide.rgb*weight,blend);
                    land.slope = lerp(land.slope,(relief.rg-SlopeOrigin)*1.25,blend);
                    land.wet = lerp(land.wet,relief.b,blend);
                    land.dry = lerp(land.dry,relief.a,blend);
                    // The mean dry response of rocky_terrain_02 and worn_asphalt
                    // is .914 and .861 after remapping. Keep rain and sun live.
                    float rough = lerp(lerp(.888,.122,relief.b),.81,relief.a);
                    land.rough = lerp(land.rough,rough,blend);
                }
                return land;
            }

            float2 DominantUV(float3 p, float3 n)
            {
                float3 weights = abs(n);
                if (weights.y >= max(weights.x, weights.z)) return p.xz;
                return weights.x > weights.z ? p.zy : p.xy;
            }

            // Follow the existing bevel in plate axes so the courses stay
            // with the foundation through heading and scale changes.
            void ServiceApron(Varying i, out float3 albedo, out float3 n,
                              out float roughness, out float metal, out float wetness, out float3 lamp)
            {
                float2 p = i.local.xz * _ApronSize.zw;
                float2 inset = _ApronSize.xy - abs(p);
                float2 invScale = rcp(_ApronSize.zw);
                float chamfer = (dot(inset,invScale)-_ApronEdge.x) / length(invScale);
                float rim = min(min(inset.x,inset.y),chamfer);
                float2 pixel = max(.0005,fwidth(p));
                float aa = max(.0005,fwidth(rim));
                float top = smoothstep(.45,.96,i.localNormal.y);
                float depth = saturate(-i.local.y / _ApronEdge.z);
                float2 uv = DominantUV(float3(p.x,i.local.y,p.y),i.localNormal);
                float3 grain = SAMPLE_TEXTURE2D(_Asphalt,sampler_Asphalt,uv*.55).rgb;
                float pores = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,uv*.74).r;
                float wash = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,uv*.126).r;

                lamp = 0;

                // Both tower plates carry a circular maintenance walk.
                // The square outside corners stay on the surveyed apron.
                UNITY_BRANCH if (_ApronBanks.w == 0)
                {
                    float city = _ApronEdge.w;
                    float radius = length(p);
                    float track = .894*min(_ApronSize.x,_ApronSize.y)-radius;
                    float footprint = max(pixel.x,pixel.y);
                    float arc = max(.001,fwidth(radius));
                    float detail = 1-smoothstep(.019,.08,footprint);
                    // Fold the 24 wedge joints into a single quadrant.
                    float sector = atan2(abs(p.y),max(.001,abs(p.x))) * 3.81971863;
                    float seam = radius*abs(sector-round(sector))*.26179939;
                    float inside = smoothstep(-arc,arc,track);
                    float walk = inside*(1-smoothstep(.81,.81+arc,track));
                    float radial = Stripe(seam,.012,footprint)*smoothstep(.5,1.45,radius);
                    float joint = max(radial,Stripe(track-.81,.016,arc));
                    float course = abs(frac(track*.83+.5)-.5)/.83;
                    joint = max(joint,Stripe(course,.013,arc)*inside);
                    // Pale vitrified stone in the city, honed basalt on the
                    // far bank. Both keep a separate, darker coping course.
                    float3 tile = lerp(float3(.125,.119,.112),float3(.34,.315,.286),city);
                    tile *= (.56+.81*grain+.68*pores+.5*wash)*(1+.19*walk);
                    float3 block = tile*lerp(.54,1,inside*top)*(1-.47*joint);
                    block *= 1-.44*depth;
                    block *= 1-.74*Stripe(rim-.213,.018,aa);
                    float3 trim = lerp(float3(.53,.313,.128),float3(.365,.36,.34),city);
                    // Slotted perimeter drain with two bright edges. Blend
                    // unresolved slots to their area average on pullback.
                    float gutter = Stripe(track+.016,.116,arc);
                    float rib = frac(12*seam)-.5;
                    float grate = lerp(.36,Stripe(rib,.18,.5*footprint*12),detail);
                    float rail = Stripe(abs(track+.016)-.105,.014,arc);
                    float3 iron = float3(.029,.031,.034) + .135*grate+.28*rail;
                    // Ferrules straddle each joint. The recessed bronze
                    // shoe reads wider on the industrial installation.
                    float strap = Stripe(seam,lerp(.104,.071,city),footprint)
                                * Stripe(track-.005,.254,arc);
                    float bore = length(float2(seam,abs(track-.005)-.17));
                    float washer = (1-smoothstep(.041,.057,bore))*detail;
                    float head = (1-smoothstep(.022,.035,bore))*detail;
                    float3 brass = trim*(.74+grain)*(1-.91*washer+.97*head);
                    float inlay = Stripe(track-.224,.041,arc)*smoothstep(.16,.26,seam);
                    block = lerp(block,iron,gutter);
                    block = lerp(block,brass,max(strap,inlay));
                    // The city light guide sits between its metal rails.
                    // No point light or contribution to nearby objects.
                    float guide = inlay*Stripe(track-.224,.023,arc)*top*city;
                    lamp = float3(1.9,.94,.39)*guide;
                    albedo = block;
                    metal = saturate(.71*gutter+.69*strap+.58*inlay)*top;
                    wetness = saturate(.12+.91*wash+.29*joint)*(1-.58*metal)*top;
                    roughness = .56+.18*pores-.24*metal-.084*walk;
                    float3 pit = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,uv*.55));
                    n = Relief(i.world,uv,normalize(i.normal),pit,.4-.27*metal);
                }
                else
                {
                    // Close the last course on the coping rather than leaving
                    // slivers of paving at the edges of the smaller depots.
                    float2 span = 2*(_ApronSize.xy-.28);
                    float2 courses = max(1,round(span/float2(1.54,1.21)));
                    float2 size = span / courses;
                    float2 cell = p/size + .5*courses;
                    float2 edge = abs(frac(cell+.5)-.5) * size;
                    float bed = smoothstep(.28-aa*.5,.28+aa*.5,rim);
                    float joint = max(Stripe(edge.x,.012,pixel.x),Stripe(edge.y,.012,pixel.y));
                    float arris = max(Stripe(edge.x-.023,.009,pixel.x),Stripe(edge.y-.023,.009,pixel.y));
                    float tone = SAMPLE_TEXTURE2D_LOD(_Stone,sampler_Stone,floor(cell)*.214,5).r;
                    float3 mineral = lerp(float3(.228,.22,.207),float3(.343,.322,.284),_ApronEdge.w);
                    float3 flag = mineral*(.55+1.08*grain+.57*pores+.75*tone)*(1-.64*joint+.18*arris);

                    // Split the return blocks through the skirt. The five front
                    // and rear couplings have different pitches. The three side
                    // positions use the service stands instead.
                    bool bank = inset.y < inset.x;
                    float along = bank ? p.x : p.y;
                    float da = bank ? pixel.x : pixel.y;
                    float reach = bank ? (p.y>0 ? _ApronBanks.x : _ApronBanks.y) : _ApronBanks.z;
                    float pitch = reach / (bank ? _ApronBanks.w : 1);
                    float station = abs(along - pitch*round(along/pitch));
                    float block = Stripe(station-pitch*.5,.015,da);
                    float3 kerb = mineral*(.83+.82*grain+.72*pores)*(1-.65*block);
                    kerb *= lerp(1,.34+.48*wash,smoothstep(.08,.53,depth));
                    albedo = lerp(kerb,flag,bed)*(1-.74*Stripe(rim-.28,.014,aa));

                    // Recessed galvanised drain and flush abrasion shoes over
                    // the brass socket ends. Average the ribs beyond resolution.
                    float active = 1-smoothstep(reach+.54-da,reach+.54+da,abs(along));
                    float trench = Stripe(rim-.391,.088,aa)*active*top;
                    float lip = Stripe(abs(rim-.391)-.077,.011,aa);
                    float rib = lerp(Stripe(frac(along*14)-.5,.20,da*14),.40,smoothstep(.018,.052,da));
                    float steel = .053+.18*rib+.22*lip;
                    // Seat two countersunk studs either side of the service line.
                    float shoulder = _ApronEdge.y+.028-max(0,rim-.17)*.66;
                    float shoe = Stripe(station,shoulder,da)*active*(1-bed)*(1-smoothstep(.06,.14,depth));
                    float stud = length(float2(station-_ApronEdge.y*.71,rim-.151));
                    float detail = 1-smoothstep(.014,.045,max(aa,da));
                    float head = (1-smoothstep(.012,.021,stud))*detail;
                    float recess = (1-smoothstep(.022,.032,stud))*detail;
                    float trim = Stripe(station-shoulder+.014,.011,da);
                    float3 plate = float3(.39,.382,.35)*(.79+grain+.58*trim)*(1-.87*recess);
                    plate += lerp(float3(.51,.338,.145),float3(.56,.58,.59),_ApronEdge.w)*head;
                    float polish = active*Stripe(station,.39,da)*(1-smoothstep(.44,1.28,rim))*top;
                    albedo *= 1+.105*polish;
                    albedo = lerp(albedo,float3(.91,.96,1)*steel,trench);
                    albedo = lerp(albedo,plate,shoe);
                    metal = max(.66*shoe,.78*trench);
                    wetness = top*saturate(.07+.72*wash+.22*joint*bed)*(1-.7*metal);
                    roughness = .60+.21*pores-.12*polish-.28*metal;
                    float3 pits = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,uv*.55));
                    n = Relief(i.world,uv,normalize(i.normal),pits,.46-.32*metal);
                }
            }

            // Both exposed banks and submerged stone share the contact band.
            // The river owns the glossy air-water interface above the bed.
            float SubmergedStone(float depth, inout float roughness)
            {
                float immersed = smoothstep(.016,.27,depth);
                roughness = lerp(roughness,.78,immersed);
                return immersed;
            }

            float3 ValleyAmbient(float3 n)
            {
                float3 ambient = lerp(float3(.10,.091,.078),float3(.205,.294,.382),.5+.5*n.y);
                ambient = lerp(ambient, clamp(SampleSH(n),.045,.89), .35);
                ambient *= lerp(1,float3(.50,.58,.72),_RidgeClimate.z);
                return ambient;
            }

            float3 GroveThrough(float3 n,float3 v,float3 sun,float2 tip)
            {
                // RidgeLeafLight owns the shadowed beam and forward lobe.
                // A grazing ray crosses more tissue on entry AND exit.
                // Use their harmonic mean as the fraction that escapes the
                // spray. A second bright rim erased every dark needle edge.
                float enter = saturate(abs(dot(n,sun)));
                float leave = saturate(abs(dot(n,v)));
                float path = 2*enter*leave/max(.001,enter+leave);
                float tissue = RidgeLeafThinness(tip.x,tip.y);
                float scatter = saturate(dot(-v,sun))*RidgeClearDay();
                float flush = saturate(tissue*(.51+.49*scatter)*(1+.56*_RidgeGroveStudy.z));
                float3 sap = lerp(float3(.88,.86,.82),float3(1.36,1.09,.87),flush);
                return sap*lerp(.27,1,path);
            }

            half4 Fragment(Varying i) : SV_Target
            {
                #if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                    UNITY_SETUP_INSTANCE_ID(i);
                #endif
                RidgeFoundation foundation = RidgeCutGround(i.world);
                float3 contact = foundation.pad;
                RidgeAperture(i.world);
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z, i.foreground);
                SizeBranch(i);
                float3 n = normalize(i.normal);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float3 albedo = i.color.rgb;
                float roughness = .78, metal = 0, wetness = 0;
                float terrainOpen = 1;
                float bankHorizon = 0;
                float tidalImmersion = 0;
                float dryGround = 0;
                float chipHeight = .57;
                float courtExposure = -1;
                float weatherGrain = -1;
                // Negative field tags carry surveyed meadow light in the
                // formerly unused alpha byte. Equipment and coast use their
                // original channels, including the dry rocky crown.
                bool meadowVertex = _Surface==1 && _FlushDeck>.5 && i.edges.w<-.5 && i.edges.w>-2.5;
                float meadowLight = meadowVertex ? i.color.a : 0;
                float emission = meadowVertex ? 0 : i.color.a;
                float3 guideLight = 0;
                // Moisture retained above the waterline breaks up across
                // seams. Splash darkening only starts on observed impact.
                float rise = max(0, _ValleyCollapse - .55);
                float reach = smoothstep(0,.7,rise) * exp(-.058*rise)
                            * (1 - smoothstep(5.2,10,abs(i.world.z)));
                float2 uv = DominantUV(i.local, i.localNormal);
                // Signed metres outside the apron. The surveyed upper
                // shelf extends the dressed ground through the north edge.
                float2 outside = FieldOutside(i.world.xz);
                float margin = FieldMargin(outside,i.edges.w);
                float fringe = FieldFringe(i.world.xz,outside.x,i.world.y-_SurveyWater);
                // On flanked surveys the field mesh ends at the tidal bank.
                // Its last pixel still needs the adjacent helper lanes for
                // TurfFolds' height derivatives. Extend only the branch support
                // by one pixel footprint, keeping the surveyed margin for shading.
                float2 fieldSupport = outside;
                if (_LandscapeRim.z > 0) fieldSupport.x -= fwidth(outside.x);
                UNITY_BRANCH
                if (_Surface < .5 && _FlushDeck > .5)
                {
                    // Distant ground extension under the skyline.
                    float moisture, drying;
                    float2 turfSlope, folds;
                    TurfSamples samples;
                    albedo = InlandTurf(i.world.xz,normalize(i.normal).xz,moisture,turfSlope,folds,drying,samples);
                    turfSlope += folds;
                    n = normalize(n+float3(turfSlope.x,0,turfSlope.y));
                }
                else if (_Surface == 1 && _FlushDeck > .5 && i.edges.w < -3.5)
                {
                    // The divide. Read the same geological bedding in the
                    // mirror, without the close grain or its normal taps.
                    float2 p = i.world.xz;
                    float3 ridgeDx=ddx(i.world), ridgeDy=ddy(i.world);
                    RidgeBeds divideBed = RidgeBedding(i.world,ridgeDx,ridgeDy);
                    float2 fold = float2(.78*p.x+.61*p.y, .78*p.y-.61*p.x);
                    float strata = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,fold*.0042).r;
                    float strataFine = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                        float2(.013*fold.x,.029*fold.y+.037*i.world.y)+.32*strata).r;
                    float rain = saturate(.47*i.edges.y+1.63*strata+.97*(strataFine-.23));
                    float talus = 1-smoothstep(.52,.93,n.y+.18*(rain-.5)-.15*(divideBed.resistant-.5));
                    // Snow accumulates on the shelves. Exposed ribs stay
                    // dark down to the alluvial deposits at their feet.
                    float slip = saturate(1.18*(strataFine-.20)+1.04*(strata-.16));
                    float snowLine = smoothstep(211,338,i.world.y+128*(rain-.59)+114*(n.y-.77));
                    float spine = RidgeColdBelt(i.world.y);
                    float stones = smoothstep(.15,.28,strataFine+.12*strata);
                    float conifers = smoothstep(.22,.73,i.edges.x+.33*(rain-.5))*(1-talus);
                    float3 outcrop = lerp(float3(.074,.071,.058),float3(.36,.32,.286),rain);
                    float3 ridgeStone=RockSpall(outcrop,RockFormation(p),divideBed.resistant);
                    outcrop=lerp(outcrop,ridgeStone,.63)*(1-.39*divideBed.parting);
                    float3 grass = lerp(float3(.161,.14,.064),float3(.035,.077,.048),rain);
                    grass *= (.43+1.18*i.color.rgb);
                    float3 cover = lerp(grass,float3(.014,.041,.031),conifers);
                    float3 ground = lerp(cover,outcrop,talus);
                    float mineral = smoothstep(.16,.38,strataFine+.15*strata);
                    ground *= .69+.48*mineral;
                    float shoal = 1-smoothstep(-3.9,2.4,i.world.y+4*strata);
                    ground = lerp(ground,outcrop*float3(.77,.92,1.08),shoal);
                    float3 scree = lerp(float3(.041,.052,.068),float3(.22,.199,.17),slip);
                    ground = lerp(ground,scree*(.6+.73*stones),spine*(.51+.47*talus));
                    // Fresh cover reaches below the permanent divide snow.
                    // Its leading edge follows the same exposed ribs as the
                    // old pack. The public drying phase uncovers them again.
                    float fresh = spine*_RidgeClimate.y*smoothstep(.28,.86,n.y+.29*(slip-.5));
                    float snow = lerp(snowLine,1,fresh)*saturate(.58+.81*slip-.92*talus);
                    albedo=lerp(ground,float3(.73,.79,.83)*(.68+.47*stones),snow);
                    roughness=.84-.27*shoal;
                    float3 bedSlope=divideBed.slope*talus*(1-snow);
                    float3 exposedNormal=normalize(n-bedSlope+n*dot(n,bedSlope));
                    float metres=max(length(ridgeDx),length(ridgeDy));
                    UNITY_BRANCH
                    if (i.edges.w > -4.5 && metres<.72)
                    {
                        // Blend samples in fixed world planes. On a steep
                        // wall the vertical basis must survive a rounded
                        // shoulder without dragging the scan around it.
                        float wear=(1-smoothstep(.12,.72,metres))*saturate(.37+talus+shoal);
                        float3 planes=n*n;
                        planes=max(0,planes*planes-.018);
                        planes/=planes.x+planes.y+planes.z;
                        float3 ledge=0, tilt=0;
                        [loop] for (int plane=0;plane<3;plane++)
                        {
                            float share=planes[plane];
                            UNITY_BRANCH if (share<=0) continue;
                            float3 a=plane==0 ? float3(0,0,1) : float3(1,0,0);
                            float3 b=plane==1 ? float3(0,0,1) : float3(0,1,0);
                            float height;
                            float3 stone;
                            float2 slope;
                            RidgeStonePatch(float2(dot(i.world,a),dot(i.world,b))*.166,
                                float2(dot(ridgeDx,a),dot(ridgeDx,b))*.166,
                                float2(dot(ridgeDy,a),dot(ridgeDy,b))*.166,height,stone,slope);
                            ledge+=share*stone;
                            tilt+=share*(a*slope.x+b*slope.y);
                        }
                        exposedNormal=normalize(exposedNormal+.76*wear*(tilt-n*dot(n,tilt)));
                        albedo*=lerp(1,clamp(.32+2.46*ledge,.4,1.75),wear);
                    }
                    n=exposedNormal;
                    // Signed metres from the same embankment that carries
                    // the feeder line. Let the tracks dissolve into the pass.
                    float verge=abs(i.edges.z);
                    UNITY_BRANCH
                    if (verge<116)
                    {
                        float band=smoothstep(-206,-119,p.y)*(1-smoothstep(460,650,p.y));
                        float working=band*(1-smoothstep(28,102,verge))*(1-talus);
                        float2 field=float2(i.edges.z*.019,p.y*.013+.18*strataFine);
                        float2 div=abs(frac(field)-.5);
                        float rim=1-smoothstep(.422,.496,max(div.x,div.y));
                        float crop=frac(dot(floor(field),float2(.437,.742)));
                        float plough=1-smoothstep(.2,.88,metres);
                        float stubble=cos(4.45*i.edges.z+2.12*p.y)*plough;
                        float3 harvest=lerp(float3(.047,.106,.032),float3(.32,.243,.099),crop);
                        harvest*=.71+.84*strata+.091*stubble;
                        albedo=lerp(albedo,harvest,.62*working*rim*(1-conifers));
                        float edge=clamp(.62*metres,.06,3);
                        float road=1-smoothstep(2.56-edge,2.56+edge,verge);
                        float bed=1-smoothstep(3.1-edge,4.85+edge,verge+1.55*(strataFine-.25));
                        float track=1-smoothstep(.14,.51+edge,abs(verge-1.30));
                        float3 paving=lerp(float3(.22,.171,.104),float3(.074,.082,.086),road);
                        paving*=.61+1.21*strataFine+.19*track;
                        albedo=lerp(albedo,paving,bed*band);
                        roughness=lerp(roughness,.69,road*band);
                    }
                }
                else if (_Surface == 1 && _FlushDeck > .5 && abs(i.edges.w-21)<.1)
                {
                    // Decode dry meadow light before material or lighting
                    // uses Y as the top mask. Submerged tops and vertical
                    // faces keep their original mask and carry no grass.
                    meadowLight = saturate(i.edges.y-1);
                    i.edges.y = saturate(i.edges.y);
                    // ValleyCoast stores public cape exposure in the dry
                    // survey's alpha. It must never feed a signal light.
                    emission = 0;
                    // CU-N01, FS-N01. ValleyCoast marks only the surveyed
                    // terrain. Distance to the working lip and height above
                    // water are in metres, independent of dock placement.
                    // Roll the scan over the cut, including the rounded
                    // upper course. Its shading normal can point skyward
                    // even as the wall below drops several metres. Sampling
                    // the flat terrace there stretched the stone into stripes.
                    float2 bedding = i.world.xz;
                    // The surveyed slope crosses the dominant-axis boundary.
                    // Give its sediment one stationary XZ basis. Exposed rock
                    // and rooted cover turn up onto the face independently.
                    bool sedimentCut = i.edges.y < .5 && i.edges.x >= 0;
                    if (i.edges.y > .5) uv = bedding;
                    else if (sedimentCut)
                    {
                        // A weak dip in the broad depositional bands follows
                        // the cliff around each bend. Physical grain is
                        // projected independently on the face below.
                        bedding = uv = i.world.xz + float2(.33,-.76)*i.world.y;
                    }
                    else if (i.edges.y < .5 && RidgeInletWall(i.edges.x))
                    {
                        // The two long inlet walls run along Z. Carry one
                        // dipping bed through each fold, even where the
                        // normal turns upwards. Ease the strike across
                        // broad faults so cracks stop lining up in rows.
                        float along = i.world.z + .36*i.world.x;
                        float climb = -2 - i.edges.x;
                        float fault = sin(.51*along + .24*climb);
                        float dip = sin(.96*along - .39*climb + .64*fault);
                        bedding = uv = float2(.91*along + .21*climb + .44*fault,
                            .84*climb + .14*along + .43*fault + .17*dip);
                    }
                    float2 stoneScale = float2(.273,.394);
                    float2 stoneUV = uv*stoneScale;
                    float2 run = mul(WashAxes,bedding);
                    float3 shale = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,stoneUV).rgb;
                    // On the dry terrace, project pigment and normal on the
                    // same rotated soil scan. Shale controls the deposits, not
                    // the position of each grain. Keep the cut and bed intact.
                    bool dryTop = i.edges.y > .5 && i.edges.z > 0;
                    float2 washUV = dryTop ? run/_SoilMetres : run*.139+shale.r*.076;
                    float3 sand = SAMPLE_TEXTURE2D(_Soil,sampler_Stone,washUV).rgb;
                    float3 coastDx = ddx(i.world), coastDy = ddy(i.world);
                    float3 grade = normalize(i.normal);
                    float3 sandTilt = 0;
                    UNITY_BRANCH if (sedimentCut)
                    {
                        float3 w = grade*grade;
                        w *= w;
                        w /= max(.001,w.x+w.y+w.z);
                        float3 east = float3(1,0,0), up = float3(0,1,0), north = float3(0,0,1);
                        sand = 0;
                        shale = 0;
                        ShoreSedimentPlane(north,up,i.world,coastDx,coastDy,w.x,i.edges.x,sand,shale,sandTilt);
                        ShoreSedimentPlane(east,north,i.world,coastDx,coastDy,w.y,i.edges.x,sand,shale,sandTilt);
                        ShoreSedimentPlane(east,up,i.world,coastDx,coastDy,w.z,i.edges.x,sand,shale,sandTilt);
                    }
                    float moisture;
                    float2 turfSlope;
                    TurfSamples samples;
                    float3 grass = Catchment(i.world.xz,moisture,turfSlope,samples.scan);
                    // Match the adjacent field's turf, slope and water
                    // datum. Fitted rock, the exposed cut and submerged
                    // bed never carry the seam blend.
                    float apron = dryTop && _LandscapeRim.z>0 ? fringe : 0;
                    UNITY_BRANCH if (apron>0)
                    {
                        float2 folds;
                        float drying, retained = moisture;
                        float3 field = TurfFolds(i.world.xz,normalize(i.normal).xz,grass,retained,folds,drying,samples.habitat,samples.pasture,samples.talus);
                        samples.bed = field;
                        float glade = MeadowCover(meadowLight,FieldCover(i.world.y,i.normal).x);
                        field = lerp(field,MeadowSward(samples,retained,drying),glade);
                        grass = lerp(grass,field,apron);
                        turfSlope += apron*folds;
                        moisture = lerp(moisture,retained,apron);
                    }
                    float toLip = i.edges.x + 3.3*(moisture-.5) + 2.8*(shale.r-.23);
                    float terrace = smoothstep(.8,7.1,toLip)*smoothstep(.14,.68,i.edges.z);
                    float scour = 1-smoothstep(.08,.77,i.edges.z+.5*(shale.r-.23));
                    float3 silt = lerp(shale*float3(.99,.89,.72),sand*float3(1.64,1.41,1.15),
                        smoothstep(.05,.18,sand.r));
                    // Fractured rock drains quickly. Only sheltered pores
                    // and the splash line return a sharp image of the sky.
                    // Share the soil, stone and valley dampness samples.
                    float rockFace = 1-i.edges.y;
                    float crest = smoothstep(.45,.75,i.edges.z);
                    float mottling = saturate(1.7*shale.g+1.8*sand.r+.37*moisture-.31);
                    float weed = (1-smoothstep(.09,.30,abs(i.edges.z-.12-.13*mottling)))*
                        smoothstep(.08,.30,shale.g);
                    float3 basalt = shale * float3(.91,1.04,1.19)*i.color.rgb*1.74;
                    float lichen = smoothstep(.19,.78,mottling)*saturate(i.edges.z*1.47);
                    basalt = lerp(basalt,basalt*float3(.78,1.11,.38),.8*lichen);
                    // The deeper upland soil breaks into mineral fans
                    // and violet-grey runnels on its way to the sea. Use
                    // the same storage scales on each side of the grade.
                    float drainage = smoothstep(.19,.79,moisture+.35*(shale.r-.23));
                    float high = smoothstep(1.3,7.1,i.edges.z+1.86*drainage);
                    float3 upland = GrassMat(drainage,lichen,smoothstep(.71,.93,1-drainage));
                    high *= 1-apron;
                    // The living mat and its loose litter continue to the
                    // dry lip. Read their grain from the same rotated soil
                    // patches as the relief below them.
                    // The shingle thins out above the strand. The public
                    // rock beds can continue over the headland behind it.
                    float dryShelf = (dryTop ? crest : 0)*(1-apron)*(1-scour);
                    float dryStrand = dryShelf*(1-smoothstep(1.1,3.7,i.edges.z));
                    float3 sod = samples.scan.rgb;
                    float chips = sod.b+.36*(sod.r-sod.g);
                    float litter = smoothstep(.009,.033,chips)*samples.scan.a;
                    float nap = clamp(.12+11.6*sod.g,.48,1.61);
                    float3 matting = lerp(grass*float3(1.36,.91,.61),float3(.243,.105,.046),.86*litter);
                    grass = lerp(grass,matting*nap,dryStrand);
                    float3 turf = grass*(1+.39*high);
                    turf = lerp(turf,upland,high*(.13+.38*drainage));
                    float3 crown = lerp(silt,turf,terrace);
                    // Terrain RGB carries the local sediment fraction,
                    // smoothed land coverage and reach of the actual
                    // ShoreEdges. On the narrow cut only, X holds the
                    // same fraction. Keep the rock and inlet UVs intact.
                    float sediment = lerp(saturate(i.edges.x),i.color.r,i.edges.y);
                    float coastal = i.edges.y*i.color.b*(1-smoothstep(1.1,3.7,i.edges.z));
                    // At the landing the moisture and shingle fields mix
                    // materials. Let neither bend a projection back over
                    // itself. Keep the existing submerged and cut mapping.
                    float2 deposits = run*float2(.013,.025) + .076*(dryTop ? .5 : moisture);
                    float seamStone = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,deposits).r;
                    float bar = smoothstep(.11,.29,.6*seamStone+.40*moisture-.115);
                    // Broad tongues of shingle follow the strike of the
                    // tilted beds. Fractures cut through the grass first,
                    // then divide into smaller lenses towards the lip.
                    float2 foldUV = run*float2(.016,.051)+float2(.13,-.046)*(dryTop ? .5 : bar);
                    float strata = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,foldUV).r;
                    float fold = smoothstep(.154,.31,strata+.086*(moisture-.5));
                    float drift = .13*(bar-.5)+.17*(fold-.5)+.24*(shale.r-.23);
                    float dune = i.color.g - .21*sediment - drift;
                    float shoal = coastal*(1-smoothstep(.43,.65,dune));
                    float breaks = smoothstep(.07,.30,.52*shale.g+.37*seamStone+.11*sand.r);
                    float3 clast = lerp(shale*float3(.45,.50,.47),silt*float3(1.79,1.58,1.22),breaks);
                    float moss = smoothstep(.37,.72,.68*moisture+.51*seamStone+.37*sand.g);
                    float3 wrack = lerp(clast,grass*float3(1.12,1.37,.78),.76*moss);
                    // Pale sand fills the pockets between runs of ferric
                    // shingle. Continue the wet toe onto the submerged
                    // bar without projecting grass onto the sea floor.
                    float grain = saturate(.58+1.54*sand.r+.72*shale.g);
                    float3 gravelBar = lerp(.086+shale*float3(.76,.71,.62),
                        float3(.44,.349,.205)*grain,breaks);
                    float sift = smoothstep(.14,.74,sediment*(1+.33*fold)-.24*moss);
                    // Sort the iron fines by the broad beds. The loose
                    // aggregate follows the wash at the lip and the rotated
                    // soil patches inland, just like its relief. Read the
                    // scan once as colour. Using its bright chips again as
                    // a white mask makes them flare under the storm sky.
                    float gritBed = smoothstep(.012,.046,sand.b+.36*(sand.r-sand.g));
                    float sorting = smoothstep(.15,.31,.60*seamStone+.40*strata+.17*(shale.r-.23));
                    float3 binder = lerp(float3(.118,.075,.046),float3(.172,.121,.073),sorting);
                    float3 shingle = binder+lerp(sand,sod,terrace)*float3(1.12,1.03,.83);
                    float3 strand = lerp(gravelBar,shingle,dryStrand);
                    float3 beach = lerp(wrack,strand,sift);
                    float flooded = 1-smoothstep(-.22,.25,i.edges.z);
                    beach = lerp(beach,lerp(clast,gravelBar,.22+.78*sift),flooded);
                    crown = lerp(crown,beach,shoal*(.81+.19*breaks));
                    // Exposed runs of dry earth follow the dipping beds.
                    // Keep the lower beach, cut face, shelf join and the
                    // submerged bar intact. Haul marks cover this layer.
                    float shoulder = dryStrand*(1-shoal);
                    float swept = smoothstep(.22,.74,.57*fold+.42*bar+.25*breaks-.29*moss);
                    // Roots hold the sheltered pockets. Pale sorted gravel
                    // advances over the exposed seams between them. Keep
                    // the larger clasts in the registered wash projection.
                    float roots = terrace*smoothstep(.24,.76,.46*moss+.42*drainage+.23*(1-fold)-.33*gritBed);
                    float deposit = smoothstep(.16,.67,.44*fold+.38*breaks+.41*sediment-.35*roots);
                    // The chart extends past the beach. Its reach is not a
                    // grass mask. Inland of the lip follow the dry grade and
                    // distance to the actual strand, leaving wet sand intact.
                    float2 substrate = i.world.xz-_BankArea.xy;
                    float refuge = RidgeHorizonSpan(i.world.xz,_BankArea);
                    // Shingle stops at the high water mark. The surveyed
                    // soil and its damp sheen continue onto the dry banks.
                    float inland = smoothstep(3.2,10.8,i.edges.x);
                    float upperSoil = (dryShelf-dryStrand)*refuge*(1-shoal)*terrace*inland;
                    float backshore = shoulder*terrace*inland+upperSoil;
                    float2 bankDx = ddx(i.world.xz), bankDy = ddy(i.world.xz);
                    float4 stand = float4(.5,0,0,.5);
                    // The bank rises around a rocky receiver even where no
                    // soil survives. Keep the old bed confined to the soil.
                    UNITY_BRANCH if (refuge > 0 && (backshore > 0 || i.edges.z > 0))
                    {
                        float2 texel = rcp(_BankArea.zw);
                        stand = SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,
                            substrate*texel,bankDx*texel,bankDy*texel);
                        bankHorizon = refuge*stand.b;
                        if (backshore <= 0) stand = float4(.5,0,0,.5);
                    }
                    UNITY_BRANCH if (backshore > 0)
                    {
                        float bedSignal = .63*seamStone+.37*strata+.19*(shale.g-.23);
                        float spine = smoothstep(.159,.293,bedSignal);
                        float bank = spine*smoothstep(.151,.313,strata+.26*(shale.r-.23));
                        // Ochre litter and broken roots sit on the rotating
                        // turf patches. Use their own grain and normal. Damp
                        // hollows keep dark sod between the exposed beds.
                        // Ease the sod across the raw beds. Following the
                        // sharpened gravel mask here draws a hard green rim.
                        // Keep the same litter cover in the deepest pockets.
                        float sodCover = 1-smoothstep(.157,.253,bedSignal+.036*litter);
                        float hollow = sodCover*(1-smoothstep(.12,.43,.32*litter));
                        float3 loam = lerp(float3(.065,.047,.029),float3(.128,.086,.049),spine);
                        float3 duff = lerp(loam,float3(.192,.130,.047),litter)*nap;
                        float3 mat = lerp(duff,grass,hollow*(1-.81*litter));
                        float poreWater = .63-.49*spine;
                        // Beyond the inland map, follow the public wet
                        // hollows and old woodland floor. Keep the actual
                        // soil colour aligned with its scanned relief.
                        UNITY_BRANCH if (refuge > 0)
                        {
                            // A former woodlot may retain organic earth, but
                            // only the surveyed horizon can close this sky.
                            float influence = saturate(backshore*refuge);
                            terrainOpen = 1-influence*stand.b;
                            float gradeLoss = 1-smoothstep(.83,.993,i.normal.y);
                            float catchment = stand.a-.5;
                            float water = saturate(.62*stand.r+.38*drainage+.41*catchment-.32*gradeLoss);
                            poreWater = lerp(poreWater,water,refuge);
                            bank = lerp(bank,saturate(.27*bank+.68*gradeLoss
                                +.42*spine-.45*catchment-.14*water),refuge);
                        }
                        grass = lerp(grass,mat,backshore);
                        crown = lerp(crown,mat,backshore);
                        roots = lerp(roots,(1-spine)*(1-.52*litter),backshore);
                        gritBed *= 1-backshore*(1-bank);
                        swept = lerp(swept,.27+.73*spine,backshore);
                        drainage = lerp(drainage,poreWater,backshore);
                        deposit = lerp(deposit,bank,backshore);
                        turfSlope *= 1+.34*litter*backshore;
                    }
                    float fines = shoulder*swept*(1-.78*roots);
                    float fan = shoulder*deposit*(.38+.62*gritBed);
                    crown = WornGround(crown,sand,drainage,fines*(1-.81*backshore),
                        shoulder*gritBed*(.43+.57*swept));
                    crown = lerp(crown,grass*float3(1.14,1.18,.82),.68*shoulder*roots);
                    crown = lerp(crown,lerp(silt,strand,.42+.40*gritBed),fan);
                    // Carry soil onto the eroded cut. Free-standing boulders
                    // retain the mineral crust on their whole upper surface.
                    float cap = saturate(crest*(i.normal.y+.55*mottling-.25));
                    float3 rock = lerp(basalt,crown,cap*step(-.5,i.edges.x));
                    rock = lerp(rock,gravelBar,sift*step(0,i.edges.x));
                    albedo = lerp(crown,rock,rockFace);
                    albedo *= lerp(1,float3(.36,.63,.37),weed*(1-.71*sift))
                        * (1-(.46-.19*sift)*scour);
                    float runnel = saturate(.26+.46*mottling+.28*weed);
                    wetness = scour*lerp(1,runnel,rockFace);
                    roughness = lerp(.81,.28+.27*rockFace,wetness);
                    // Damp fines hold a softer sheen. Gravel drains, and
                    // the turf normal recedes where the mineral fan lies.
                    float poreMoisture = fines*drainage*(1-gritBed);
                    roughness = lerp(roughness,.56,poreMoisture);
                    // A broken sheen catches on damp cushions between
                    // stones. Keep the rain film, runnel and contact masks.
                    float fibre = lerp(gritBed,litter,terrace*(1-shoal));
                    float wetCushion = saturate(.72*roots+.48*drainage*(1-fibre));
                    float exposed = (dryStrand+upperSoil)*(1-smoothstep(0,.04,scour));
                    roughness = lerp(roughness,.79-.05*fibre-.24*wetCushion,exposed);
                    // ValleyCoast supplies signed freeboard in metres. Keep
                    // the saturated soil colour below the mean waterline.
                    tidalImmersion = SubmergedStone(-i.edges.z,roughness);
                    // Registered station and gradients precede the
                    // material gates. Do not derive a basis from lane data
                    // off the aperture or from the changing cut normals.
                    float2 laneSteps = float2(ddx(foundation.service.x),ddy(foundation.service.x));
                    float2 radial = float2(i.world.x < 0 ? -1 : 1,1);
                    float2 strike = _BankAxes.xy*radial;
                    float2 crossBed = _BankAxes.zw*radial;
                    float3 ledge = UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,stoneUV));
                    float3 grit = UnpackNormal(SAMPLE_TEXTURE2D(_SoilBump,sampler_Stone,washUV));
                    n = Relief(i.world,dryTop ? washUV : stoneUV,n,lerp(ledge,grit,i.edges.y),.76-.55*terrace);
                    if (sedimentCut)
                        n = normalize(grade+.84*(sandTilt-grade*dot(grade,sandTilt)));
                    // Only the surveyed sea floor. The same strike and native
                    // scan as the cut carry through submerged ribs of stone.
                    // Their relief sorts pale gravel from dark trapped fines.
                    // The deposit and cross-cut seam decide which plates
                    // break through. A uniform exposure of the isolated
                    // scan would repeat the same pale rib at every pitch.
                    float armour = smoothstep(.184,.298,.44*strata+.56*shale.r+.11*(.5-sediment));
                    float seabed = i.edges.y * i.color.b * tidalImmersion
                                 * (.24+.72*armour) * (1-smoothstep(1.5,4.9,-i.edges.z));
                    UNITY_BRANCH if (seabed>0)
                    {
                        BankLayer lens = (BankLayer)0;
                        BankPlane(lens,1,float3(strike.x,0,strike.y),float3(crossBed.x,0,crossBed.y),
                                  i.world,coastDx,coastDy,v);
                        float crownHeight = lens.height+.16*(fold-.5)+.24*(armour-.5)-.08*(sift-.5);
                        float split = smoothstep(.396,.538,crownHeight);
                        float flake = smoothstep(.572,.710,crownHeight);
                        float3 shaleTop = lens.pigment*float3(1.38,1.28,1.12)+.23*gravelBar;
                        if (_Cultivated>.5)
                            shaleTop = RockSpall(shaleTop,RockFormation(i.world.xz),flake);
                        float3 finesBed = lerp(float3(.031,.047,.028)+.34*shale,gravelBar,.37*sift);
                        float3 sortedBed = lerp(finesBed,shaleTop,flake)*(.39+.61*split);
                        albedo = lerp(albedo,sortedBed,seabed);
                        float2 washTilt = mul(grit.xy,WashAxes);
                        float3 bottomTilt = lerp(float3(washTilt.x,0,washTilt.y),lens.tilt,.36+.64*flake);
                        n = normalize(lerp(n,normalize(grade+bottomTilt),seabed));
                        roughness = lerp(roughness,clamp(lens.roughness,.68,.9),seabed*flake);
                    }
                    float terraceTurf = terrace*i.edges.y*(1-scour);
                    n = normalize(lerp(n,grade,apron));
                    dryGround = apron*terraceTurf;
                    terraceTurf *= 1-.68*fan;

                    BankGrain grains = (BankGrain)0;
                    UNITY_BRANCH if (dryTop && (dryShelf>0 || foundation.landing.w>0 || foundation.service.z>0))
                    {
                        grains = BankGravel(i.world.xz,bankDx,bankDy,washUV,grit.xy,sand,WashAxes);
                        // Water collects in the lee of shingle fans. Keep
                        // saturated green to raised rooted pockets. The
                        // approach exposes lighter shale and muddy iron fines.
                        float lip = 1-smoothstep(2.4,12.7,i.edges.x+2.6*(fold-.5));
                        float breakup = .74*(grains.rise-.5)+.48*(strata-.23)+.31*(fold-.5);
                        float pocket = smoothstep(.37,.78,.43*roots+.62*drainage+.18*litter
                            +breakup-.34*lip-.29*deposit);
                        float mineral = smoothstep(.24,.68,.51*lip+.53*deposit+.16*sediment+breakup-.31*pocket);
                        float3 humus = grains.binder*float3(.69,.54,.51)+float3(.036,.012,.006);
                        float3 thatch = sod*float3(1.47,1.11,.66)+float3(.125,.065,.017);
                        humus = lerp(humus,thatch,litter*(.32+.68*grains.rise));
                        float3 pocketTurf = lerp(grass,GrassMat(drainage,pocket,0)*nap,.68);
                        float3 shoulderSoil = lerp(humus,pocketTurf,pocket);
                        shoulderSoil = lerp(shoulderSoil,grains.binder*float3(1.08,1.11,1.17),mineral);
                        float loose = grains.chips*(.24+.76*mineral);
                        shoulderSoil = lerp(shoulderSoil,grains.flint,loose);
                        // At a surveyed shoulder, blend by relative height
                        // as in Terrain Lit. The metre-scale hollows hold
                        // peat and sedge. The registered ground scans break
                        // that cover on crowns and pack stone into the lee.
                        float contactBed = saturate(backshore*refuge);
                        float leaf = 0, forest = 0;
                        float4 floorResponse = 0;
                        float3 floorTilt = 0;
                        UNITY_BRANCH if (contactBed > 0)
                        {
                            // Retain turf below the cliff even on a mineral
                            // shoulder. Rock cuts into its edge where water
                            // has stripped a convex spur, not all along a rise.
                            float slopeLoss = smoothstep(.23,.52,length(grade.xz));
                            float foot = stand.a-.5;
                            float groundWater = saturate(.41*drainage+.46*stand.r+.51*foot
                                +.17*stand.g+.13*(1-fold));
                            float cushion = smoothstep(.18,.77,groundWater+.22*roots
                                +.34*(fold-.5)+.20*breakup-.24*slopeLoss);
                            float historic = stand.g;
                            float litterBed = saturate(.14+.51*historic+.24*litter+.16*(1-groundWater));
                            float bankStone = saturate(.12+.39*deposit+.16*sediment+.73*slopeLoss
                                -.61*foot-.26*cushion+.21*breakup);
                            float living = saturate(.43+.51*cushion+.15*fold-.54*slopeLoss-.19*historic);
                            float3 masses = float3(litterBed,living,bankStone);
                            float blade = saturate(.54+3.7*(sod.g-sod.r)+2.1*(sod.g-.078));
                            float3 pile = masses * float3(.49+.43*grains.basin+.19*litter,
                                .45+.42*blade+.19*grains.rise,.23+.87*grains.rise+.41*grains.chips);
                            // Widen the transition with the world footprint,
                            // without taking derivatives inside the branch.
                            float soften = .21+min(.21,.93*max(length(bankDx),length(bankDy)));
                            float summit = max(pile.x,max(pile.y,pile.z));
                            float3 mass = masses*max(0,pile+soften-summit);
                            mass /= max(.0001,mass.x+mass.y+mass.z);
                            // Ochre dead leaves, moss over raised grass and
                            // exposed gray aggregate keep separate material
                            // responses down to the scale of a single flake.
                            float3 fibres = sod*float3(1.13,1.07,.61)+float3(.065,.041,.009);
                            float3 duff = grains.binder*float3(.48,.34,.29)+float3(.037,.015,.006);
                            duff = lerp(duff,fibres,litter*(.31+.52*blade));
                            float dryBank = smoothstep(.49,.86,.42*grains.rise+.25*blade
                                +.41*fold-.54*groundWater-.19*historic);
                            float shoots = saturate(.57*cushion+.53*blade+.33*breakup-.14*historic);
                            float3 growth = GrassMat(groundWater,shoots,dryBank);
                            growth *= clamp(.37+.42*nap+.43*grains.rise+.31*breakup,.42,1.51);
                            float3 outwash = grains.binder*float3(.94,1.01,1.05);
                            float3 gravelChips = grains.flint;
                            if (_Cultivated>.5)
                            {
                                float3 formation = RockFormation(i.world.xz);
                                outwash = RockSpall(outwash,formation,0);
                                gravelChips = RockSpall(gravelChips,formation,1);
                            }
                            float3 soilBed = duff*mass.x+growth*mass.y+outwash*mass.z;
                            float fragment = grains.chips*(.18+.82*mass.z);
                            soilBed = lerp(soilBed,gravelChips,fragment);
                            // The historic stand and catchment are public
                            // substrate. They never depend on live occupants,
                            // a hidden harvest or which seat sees this bend.
                            UNITY_BRANCH if (_LitterMetres>0)
                            {
                                float catchLeaf = saturate(.58*historic+.42*groundWater+.34*mass.x+.24*cushion
                                    -.52*mass.z-.37*slopeLoss-.64*lip);
                                float spread = smoothstep(.13,.62,catchLeaf);
                                UNITY_BRANCH if (spread>0)
                                {
                                    float4 colour;
                                    RidgeRootSkin(i.world,coastDx,coastDy,grade,colour,floorResponse,floorTilt);
                                    float veil = smoothstep(.16,.50,colour.a+.32*spread-.23*grains.rise);
                                    forest = spread*veil*(1-fragment);
                                    float damp = saturate(.74*groundWater+.48*_RidgeClimate.y);
                                    float3 mulch = colour.rgb*lerp(1.,.55,damp);
                                    mulch *= lerp(.56,1.,floorResponse.z);
                                    // Hold open the breaks between root clusters.
                                    // Humus, moss and shingle share the local
                                    // mineral wash, even on level dry coast.
                                    float cover = saturate(.21+.56*living+.28*roots-.43*bankStone
                                        +.26*fold+.23*(grains.rise-.5)+.87*(seamStone-.23));
                                    float3 mat = LivingFloor(colour,floorResponse,sod,groundWater,
                                        historic,cover,saturate(.64*fold+.37*(1-groundWater)));
                                    mulch = lerp(mulch,mat,_Cultivated*(1-slopeLoss)*(1-lip));
                                    soilBed = lerp(soilBed,mulch,forest);
                                    forest *= contactBed;
                                }
                            }
                            // Material contact follows measured depressions
                            // and scanned relief, never a removed tree.
                            float cavity = grains.basin*(1-grains.rise)*(1-fragment);
                            shoulderSoil = lerp(shoulderSoil,soilBed*(1-.23*cavity),contactBed);
                            pocket = lerp(pocket,mass.y,contactBed);
                            loose = lerp(loose,fragment,contactBed);
                            leaf = contactBed*(1-fragment)*(mass.y+.49*mass.x);
                        }
                        float hollow = smoothstep(.47,.82,grains.basin+.42*(drainage-.5));
                        float film = _RidgeClimate.y*hollow*(1-loose)*(1-.78*pocket)*smoothstep(.79,.96,grade.y);
                        float field = dryShelf*(1-.76*shoal)*lerp(.72+.26*lip,.96,contactBed);
                        albedo = lerp(albedo,shoulderSoil*(1-.29*film),field);
                        float porous = clamp(.83*grains.roughness+.11*pocket,.53,.87);
                        porous = lerp(porous,floorResponse.w,forest);
                        roughness = lerp(roughness,lerp(porous,.276,film),field);
                        float2 relief = lerp(grains.slope,.61*grains.slope+1.14*turfSlope,leaf);
                        float3 bias = lerp(float3(relief.x,0,relief.y),floorTilt,forest)*(1-.78*film);
                        float3 stones = normalize(grade+bias-grade*dot(grade,bias));
                        n = normalize(lerp(n,stones,field));
                        terraceTurf *= 1-field*(1-.58*pocket*(1-contactBed));
                    }

                    // Gate intact rock by the public dry exposure. Geometric
                    // cleavage and dressed wet ledges use the same grain,
                    // including their upper crowns. Keep sand on beaches.
                    float intact = 0, outcrop = 0;
                    UNITY_BRANCH if (dryTop && i.color.a > 0)
                    {
                        float rib = i.color.a*dryShelf;
                        float breakage = 1.44*(grains.rise-.5)+.74*(fold-.48)-.41*gritBed;
                        float weathered = rib+rib*(1-rib)*breakage;
                        intact = smoothstep(.28,.72,weathered);
                        outcrop = smoothstep(.011,.47,weathered);
                    }
                    else if (i.edges.y<.5 && !RidgeInletWall(i.edges.x))
                    {
                        intact = 1;
                        outcrop = smoothstep(-.31,.11,i.edges.z)*(1-smoothstep(.035,.36,i.edges.x));
                    }
                    UNITY_BRANCH if (outcrop>0)
                    {
                        BankLayer bed = BankShale(i.world,coastDx,coastDy,grade,v,strike,crossBed);
                        chipHeight = bed.height;
                        float3 scree = lerp(grains.binder,grains.flint,grains.chips);
                        float3 plate = lerp(scree,bed.pigment,intact);
                        plate *= (1-.36*scour)*lerp(1,float3(.56,.74,.48),weed);
                        // Both the high crowns and the fitted tidal courses
                        // carry authored cleavage. A zero sediment fraction
                        // alone can also mean an unbroken bank.
                        if (i.edges.y<.5 && i.edges.x<=0)
                        {
                            float crownDry = smoothstep(.45,.75,i.edges.z);
                            // Preserve the cut faces at command distance. The
                            // authored linear stone tint carries occluded joints,
                            // oxidized shoulders and fresh fracture planes.
                            // Leave the wet foot to the tidal treatment below.
                            float mineral = dot(i.color.rgb,float3(.25,.62,.13));
                            float face = smoothstep(.085,.27,mineral);
                            float breakEdge = smoothstep(.31,.53,mineral);
                            float3 slate = lerp(float3(.32,.39,.46),float3(.81,.96,1.08),face);
                            float3 tint = clamp((i.color.rgb+.09)/(mineral+.09),.69,1.16);
                            float3 plane = lerp(slate,float3(1.55,1.57,1.48),breakEdge)*tint;
                            // Strand uses neutral RGB and dry top owns alpha.
                            // Ramp the new ledges over one stored colour step.
                            // The older explicitly tagged rock stays unchanged.
                            float chroma = max(abs(i.color.r-i.color.g),abs(i.color.b-i.color.g));
                            float fracture = i.edges.x<-.5 ? 1 : saturate(255*chroma);
                            if (_Cultivated>.5 && i.edges.x<-.5) plane = lerp(1,plane,.38);
                            plate *= lerp(1,plane,crownDry*fracture);
                        }
                        float stoneRough = lerp(.75,bed.roughness-.064*scour,intact);
                        float3 bedTilt = bed.tilt;
                        // Root thin moss in the same fixed substrate as the
                        // fern bed. Parallax on the stone is a viewing effect,
                        // so the split face's displaced depth cannot place it.
                        // Leave cleavage and grain visible through thin tuftCover.
                        // RidgeUplandStone already deposits humus on fitted plates.
                        UNITY_BRANCH if (_LitterMetres>0 && i.edges.z>0 && (_Cultivated<.5 || i.edges.x>=-.5))
                        {
                            float shelf = smoothstep(.47,.91,grade.y)*crest*(1-scour)*(1-apron);
                            float shelter = saturate(.43*drainage+.27*stand.r+.18*stand.g+.30*stand.b);
                            float carpetRate = rcp(_LitterMetres);
                            float4 tuftScan = SAMPLE_TEXTURE2D_GRAD(_LitterResponse,sampler_Stone,
                                i.world.xz*carpetRate,bankDx*carpetRate,bankDy*carpetRate);
                            float tuftWeight = saturate(.42*(1-tuftScan.r)+.36*tuftScan.b+2.87*sod.g);
                            float bedCover = smoothstep(.36,.82,.57*shelter+.43*moss);
                            float tuftCover = shelf*bedCover*smoothstep(.22,.70,tuftWeight);
                            float3 tuftTips = (sod*float3(.86,1.13,.47)+float3(.018,.026,.006))*
                                (.43+.81*tuftScan.r)*(1-.34*_RidgeClimate.y);
                            plate = lerp(plate,tuftTips,.73*tuftCover);
                            stoneRough = lerp(stoneRough,max(.37,tuftScan.b-.12*_RidgeClimate.y),tuftCover);
                            float3 matNormal = float3(tuftScan.a,0,tuftScan.g)*2-float3(1,0,1);
                            bedTilt += .27*tuftCover*(matNormal-grade*dot(grade,matNormal));
                        }
                        albedo = lerp(albedo,plate,outcrop);
                        roughness = lerp(roughness,stoneRough,outcrop);
                        n = normalize(lerp(n,normalize(grade+bedTilt),outcrop));
                        terraceTurf *= 1-outcrop;
                    }
                    float2 footprint = fwidth(i.world.xz);
                    if (terraceTurf > 0) n = normalize(n+float3(turfSlope.x,0,turfSlope.y)*terraceTurf);
                    UNITY_BRANCH if ((foundation.landing.w>0 || foundation.service.z>0) && dryTop && i.normal.y>.8)
                        RidgeLanding(i.world.xz,foundation.landing,foundation.service,footprint,min(i.edges.x,foundation.toLip),i.edges.z,i.normal,
                            sand,shale,grains,bankDx,bankDy,laneSteps,moisture,albedo,n,roughness,metal,wetness);
                }
                else if (_Surface < .5 || (_Surface < 1.5 && _FlushDeck > .5 && i.edges.w < -.5 && FieldMargin(fieldSupport,i.edges.w) < 0))
                {
                    FieldLayer ground = FieldView(i.world.xz,i.edges,margin,fringe,i.color.rgb,
                        FieldCover(i.world.y,i.normal),meadowLight);
                    albedo = ground.color;
                    wetness = ground.wet;
                    dryGround = ground.dry;
                    n = normalize(n+float3(ground.slope.x,0,ground.slope.y));
                    roughness = ground.rough;
                }
                else if (_Surface < 1.5)
                {
                    // Negative W tags only height grids. Preserve close stone,
                    // bark and cliff scans. Avoid the repeating 4.67 m rock
                    // slab on the long slopes and match the apron at y = 0.
                    if (_FlushDeck > .5 && i.edges.w < -.5)
                    {
                        float moisture, drying;
                        float2 turfSlope, folds;
                        TurfSamples samples;
                        float3 turf = InlandTurf(i.world.xz,normalize(i.normal).xz,moisture,turfSlope,folds,drying,samples);
                        turfSlope += folds;
                        // Both materials meet on the same undressed turf.
                        // Ease in the baked hillside tint and stone on the
                        // outside only. Never extend haul marks off the apron.
                        float bank = smoothstep(0,lerp(6,10,i.color.g),margin);
                        turf *= lerp(1,i.color.rgb*2,.82*bank);
                        // Follow the strike of the exposed layers. A second,
                        // rotated bedding scale breaks the scan repetition.
                        float2 face = float2(i.world.x*.69+i.world.z*.73,
                            i.world.y + i.world.z*.073 - i.world.x*.112);
                        float2 rockUV = face * float2(.061,.124);
                        float3 strata = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,rockUV).rgb;
                        float3 chunks = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                            float2(i.world.x-i.world.z*.72,i.world.y+i.world.x*.24)*.031 + .12*strata.r).rgb;
                        float3 outcrop = i.color.rgb * (.16+1.63*strata+1.38*chunks);
                        float exposure = 1-smoothstep(.55,.93,n.y+.19*(moisture-.5)+.26*(chunks.r-.23));
                        exposure *= bank*smoothstep(0,1.45,i.world.y);
                        // Dressed terraces are horizontal, with a narrow dark
                        // spill edge, separated by bare vertical risers.
                        float field = bank*i.edges.z * smoothstep(.83,.98,n.y);
                        float bed = i.world.y/2.35;
                        float parcel = floor(bed+.42);
                        float age = frac(parcel*.618 + (i.world.x < 0 ? .48 : 0));
                        float3 crops = lerp(float3(.078,.127,.049),float3(.342,.226,.077),age);
                        float2 course = lerp(float2(.982,.188), float2(-.154,.988), 2*frac(parcel*.5));
                        course.x *= i.world.x < 0 ? -1 : 1;
                        float furrow = (dot(course, i.world.xz) + moisture*.26) * lerp(.46,.61,age);
                        float rows = Stripe(frac(furrow)-.5,.13,max(.004,fwidth(furrow)));
                        crops *= (.47 + 1.75*chunks.r + .65*strata.r) * (1-.39*rows);
                        float glade = MeadowCover(meadowLight,FieldCover(i.world.y,i.normal).x);
                        field *= 1-glade;
                        turf = lerp(turf,MeadowSward(samples,moisture,drying),glade);
                        float3 grass = lerp(turf,crops,field);
                        albedo = lerp(grass,outcrop,exposure);
                        float3 cleavage = UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,rockUV));
                        n = Relief(i.world,rockUV,n,cleavage,.63*exposure);
                        n = normalize(n+float3(turfSlope.x,0,turfSlope.y)*(1-exposure)*(1-field));
                        roughness = lerp(.81,.84,bank) - .17*exposure;
                    }
                    else
                    {
                        float3 vein = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, uv * .214).rgb;
                        float3 grit = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, uv.yx * .57).rgb;
                        float damp = 1 - smoothstep(-4.2,-3.32+1.55*reach,i.world.y-.81*grit.r);
                        float open = smoothstep(-4.21, -.31, i.world.y);
                        albedo *= (vein + grit * .47) * float3(1.45, 2.06, 2.92) * (.41 + open * .68);
                        albedo *= lerp(1, .51, damp);
                        roughness = lerp(.22 + .63*SAMPLE_TEXTURE2D(_StoneRough,sampler_Stone,uv*.214).r,.165,damp);
                        n = Relief(i.world, uv, n, UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,uv*.214)), .96);
                        // Submerged rock has no second air-to-water
                        // reflection. Keep the glossy contact, then expose
                        // the mineral colour through the overlying water.
                        if (_FlushDeck > .5 && abs(i.edges.w-22)<.1)
                        {
                            float immersed = SubmergedStone(i.edges.z,roughness);
                            albedo *= lerp(1,float3(1.36,1.87,1.84),immersed);
                        }
                        // The public landing carries ValleyMesh's cast-stone
                        // paint byte. Continue the cap joints onto the wall.
                        // Neither a proposed deck nor occupancy affects them.
                        if (_Cultivated > .5 && i.color.a > .002 && i.color.a < .006)
                        {
                            emission = 0;
                            float2 face = float2(i.world.z, i.normal.y > .7 ? abs(i.world.x) : i.world.y);
                            float2 pixel = max(.002,fwidth(face));
                            float2 seam = QuaySeams(face,i.normal.y > .7);
                            float joint = max(Stripe(seam.x,.014,pixel.x),Stripe(seam.y,.014,pixel.y));
                            float stain = smoothstep(.16,.34,vein.r+.31*grit.r);
                            float run = (1-smoothstep(.021,.23,seam.x))*(1-stain);
                            float3 ashlar = float3(.235,.239,.222)*(.39+1.65*vein+.68*grit);
                            float film = saturate(damp+.44*run+.31*joint);
                            albedo = lerp(albedo,ashlar,.48+.22*stain)*(1-.34*film-.28*joint);
                            roughness = lerp(roughness,.23,film);
                        }
                    }
                }
                else if (BarkBand(i.color.a) || FirBark(i.edges.w))
                {
                    bool pine = FirBark(i.edges.w);
                    // Keep the trunk, forks and root buttresses in one
                    // planted frame. A hard switch of projected coordinates
                    // put a magnified mip stripe down the axis tie. Every
                    // scan now gets its own continuous physical derivatives.
                    float3 wood = i.local;
                    float3 dx = ddx(wood), dy = ddy(wood);
                    float3 worldX = ddx(i.world), worldY = ddy(i.world);
                    float3 weights = smoothstep(.23,.91,abs(normalize(i.localNormal)));
                    weights *= weights;
                    weights *= rcp(max(.001,weights.x+weights.y+weights.z));
                    float detail = 1-smoothstep(.021,.089,max(length(dx),length(dy)));
                    float phase = i.edges.y;
                    float3 bark = 0;
                    float3 slopes = 0;
                    float2 floorScan = 0;
                    float3 floorTilt = 0;
                    float furrow = 0;
                    [loop] for (int axis=0;axis<3;axis++)
                    {
                        float share = weights[axis];
                        UNITY_BRANCH if (share<=0) continue;
                        float3 a = axis==0 ? float3(0,0,1) : float3(1,0,0);
                        float3 b = axis==1 ? float3(0,0,1) : float3(0,1,0);
                        float2 station = float2(dot(wood,a),dot(wood,b));
                        float2 sx = float2(dot(dx,a),dot(dx,b));
                        float2 sy = float2(dot(dy,a),dot(dy,b));
                        float2 offset = float2(phase,.67*phase)+axis*float2(.39,.81);
                        float2 rate = axis==1 ? float2(1.17,1.17) : float2(1.17,.61);
                        float2 grain = station*rate+offset;
                        bark += share*SAMPLE_TEXTURE2D_GRAD(_Bark,sampler_Bark,grain,sx*rate,sy*rate).rgb;
                        float2 relief = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BarkBump,sampler_Bark,
                            grain,sx*rate,sy*rate)).xy;
                        // Breaks between lifted bark plates follow growth
                        // along the stem. The transverse faces carry shorter
                        // flakes. Use the same registered scan for both.
                        UNITY_BRANCH if (detail>0)
                        {
                            float2 pitch = axis==1 ? float2(.72,.88) : float2(1.68,.216);
                            float2 seam = station*pitch+offset.yx+float2(.37,.16);
                            float split = SAMPLE_TEXTURE2D_GRAD(_Bark,sampler_Bark,seam,sx*pitch,sy*pitch).g;
                            float2 ridge = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BarkBump,sampler_Bark,
                                seam,sx*pitch,sy*pitch)).xy;
                            furrow += share*detail*clamp((.0395-split)*57,-1,1);
                            relief += ridge*float2(.92,.32)*detail;
                        }
                        UNITY_BRANCH if (_LitterMetres>0 && (pine || i.edges.z<-.5))
                        {
                            float2 imprint = station/_LitterMetres+offset.yx;
                            float4 fibre = SAMPLE_TEXTURE2D_GRAD(_LitterResponse,sampler_Bark,
                                imprint,sx/_LitterMetres,sy/_LitterMetres);
                            floorScan += share*fibre.rb;
                            floorTilt += share*(a*(2*fibre.a-1)+b*(2*fibre.g-1));
                        }
                        slopes += share*(a*relief.x+b*relief.y);
                    }
                    // Preserve authored age and species tint in linear RGB.
                    // Reference mean of the registered pine_tree_01 bark.
                    const float3 barkMean = float3(.050548,.040781,.032322);
                    albedo = bark * (pine || i.edges.z < -.5 ? i.color.rgb / barkMean : .52 + 4.6 * i.color.rgb);
                    roughness = .88;
                    UNITY_BRANCH if (_LitterMetres>0 && (pine || i.edges.z<-.5))
                    {
                        float pore = floorScan.r;
                        float split = smoothstep(.22,.89,furrow+8*(.041-bark.g));
                        float ridge = smoothstep(.027,.064,bark.g-.009*furrow);
                        float shelf = smoothstep(.13,.90,n.y);
                        float lee = saturate(.5-.5*dot(n.xz,normalize(RainLean)));
                        float rise = i.edges.x;
                        float collar = rise+.49*(pore-.61)-.28*split+.21*(ridge-.5);
                        float foot = 1-smoothstep(.06,1.78,collar);
                        float contactEarth = 1-smoothstep(-.11,.42,collar);
                        float shelter = saturate(.57*foot+.30*lee+.35*shelf+.19*split);
                        float cushion = smoothstep(.46,.86,shelter+.47*(.60-pore)+.11*furrow);
                        float damp = saturate(.42*foot+.12*split+_RidgeClimate.y*(.76-.34*lee+.19*shelf));
                        float bloom = smoothstep(.27,.72,.23*lee+.31*shelf+.83*(pore-.47)+.25*ridge);
                        // Phase belongs to the planted tree. The axial
                        // scan distinguishes torn underbark, rough silver
                        // plates and narrow rain-darkened fissures. Avoid
                        // turning the full bole the same brown in shade.
                        float age = smoothstep(.08,.89,phase+.27*(pore-.61));
                        float edge = ridge*(1-split)*(.36+.64*pore);
                        float3 dry = lerp(albedo,bark,.15);
                        float3 silver = Luminance(dry)*float3(1.65,1.61,1.49);
                        dry = lerp(dry,silver,(.12+.62*age)*edge*(1-.69*foot));
                        dry += float3(.054,.022,.007)*ridge*(1-.71*bloom)*(1-.77*age);
                        dry *= clamp(1.12-.33*furrow-.28*split,.51,1.41);
                        float3 lichen = lerp(float3(.156,.157,.109),float3(.085,.113,.058),shelter);
                        dry = lerp(dry,lichen*(.40+.94*pore),bloom*(.68-.34*split));
                        float3 moss = CushionColour(shelter,pore)*(.53+.91*pore+.45*ridge);
                        float3 peat = float3(.071,.045,.023)*(.46+.92*pore);
                        moss = lerp(moss,peat,contactEarth*(.51-.29*shelf));
                        float wetBark = damp*(1-.54*edge);
                        float root = (1-smoothstep(-.04,.27,rise))*(1-.34*pore);
                        float rootContact = max(.32*contactEarth,.57*root);
                        albedo = lerp(dry*(1-.35*wetBark),moss,cushion)*(1-rootContact);
                        roughness = lerp(.90-.31*damp*edge,max(.73,floorScan.g)-.20*damp,cushion);
                        slopes = lerp(slopes,.25*slopes+.92*floorTilt,cushion);
                    }
                    // Reorient the combined scan gradients once through the
                    // posed surface. The cotangent frame also follows mirrored
                    // and nonuniform plants without an added tangent stream.
                    float3 area = cross(worldX,worldY);
                    float3 tilt = (cross(worldY,area)*dot(dx,slopes)+cross(area,worldX)*dot(dy,slopes))
                        /max(1e-20,dot(area,area));
                    tilt -= n*dot(tilt,n);
                    n = normalize(n+tilt*min(1.15,rsqrt(max(.001,dot(tilt,tilt)))));
                    emission = 0;
                }
                else if (_Surface < 2.5)
                {
                    bool concrete = i.color.a > .002 && i.color.a < .006;
                    bool paving = _FlushDeck > .5 && i.color.a > .006 && i.color.a < .010;
                    // The exposed cut around the arcade slab is thinner
                    // than a pixel at play distance. Carry the flag surface
                    // over that edge until its vertical face is resolvable.
                    // Use the local footprint so this follows market scale.
                    if (paving && _CourtFinish > .5 && abs(i.normal.y) < .01)
                    {
                        float cover = smoothstep(.0015,.005,fwidth(i.local.y));
                        i.normal = normalize(lerp(i.normal,float3(0,1,0),cover));
                        uv = lerp(uv,i.local.xz,cover);
                    }
                    // Match the Thimble's warm ore while retaining the cut
                    // faces, plate grain, edge wear and ordinary lighting.
                    if (_RidgeEquipment > .5 && _RareCargo > .5)
                    {
                        float grade = saturate(1.2 * sqrt(Luminance(albedo)));
                        albedo = lerp(float3(.40,.15,.018), float3(1,.62,.17), grade);
                    }
                    float coated = smoothstep(.015,.22, abs(albedo.r - albedo.b));
                    float3 tile = SAMPLE_TEXTURE2D(_Plate, sampler_Plate, uv * .49).rgb;
                    float oxidized = saturate((tile.r - tile.b - .035) * 10);
                    float sheen = saturate((tile.g + tile.r) * 3.45);
                    albedo *= .61 + 2.8 * tile.r + .34 * sheen;
                    albedo = lerp(albedo, float3(.16, .049, .009), oxidized * .22);
                    float2 edges = min(i.edges.xy, i.edges.zw);
                    float clearance = min(edges.x, edges.y);
                    float visible = smoothstep(.002, .027, min(i.edges.x + i.edges.z, i.edges.y + i.edges.w));
                    float bright = Stripe(clearance, .009, max(.002, fwidth(clearance))) * visible;
                    albedo = lerp(albedo, float3(.56, .61, .64), bright * (.32 + .47 * sheen));
                    metal = lerp(.66, .056, coated) * (1 - .55 * oxidized);
                    metal = lerp(metal, .91, bright);
                    float finish = SAMPLE_TEXTURE2D(_PlateRough,sampler_Stone,uv*.49).r;
                    roughness = clamp(.128 + .57 * finish + .15 * oxidized - bright * .18, .13, .82);
                    n = Relief(i.world, uv, n, UnpackNormal(SAMPLE_TEXTURE2D(_PlateBump,sampler_Stone,uv*.49)), .57);
                    float stain = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,uv * float2(.63,.14)).r;
                    // Cast concrete, hardstands, lamps and signal glass own
                    // their finishes. The bare shell carries vertical trails.
                    if (!concrete && !paving && i.color.a == 0)
                        weatherGrain = saturate(.78*smoothstep(.14,.36,stain)+.22*finish);
                    if (_CourtFinish > .5 && i.color.a < .002)
                    {
                        // CU-W01 bonded ivory. Preserve the dark steel returns,
                        // ribs and trim. A rolled panel has a softer lobe than
                        // bare plate and collects residue below the spring.
                        float pale = smoothstep(.48,.63,min(min(i.color.r,i.color.g),i.color.b));
                        // No UV seams on the ivory. Rain trails follow gravity
                        // and thin where the shell curves over the roof.
                        float sidewall = 1-smoothstep(.27,.81,abs(i.normal.y));
                        float2 flow = float2(i.local.x+.58*i.local.z,i.local.y);
                        float trail = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                            flow * float2(1.68,.091)).r;
                        float base = 1-smoothstep(.08,.92,i.local.y);
                        float residue = base*(.18+.82*smoothstep(.16,.35,stain));
                        float drip = sidewall*smoothstep(.283,.403,trail)*smoothstep(.216,.32,stain);
                        float exposure = saturate(.44*residue+.73*drip+.36*oxidized);
                        float3 ivory = i.color.rgb * float3(.935,.975,1.028)
                                     * clamp(.355+1.72*tile.r+.51*stain,.38,.86);
                        ivory = lerp(ivory,float3(.12,.073,.043),exposure);
                        // Pale chips in the top coat expose a glossier primer.
                        float chip = smoothstep(.141,.193,tile.r)*(1-exposure);
                        ivory += .19*chip;
                        albedo = lerp(albedo,ivory,pale);
                        roughness = lerp(roughness,.128+.31*finish+.23*exposure-.075*chip,pale);
                        metal *= 1-pale;
                        n = normalize(lerp(n,normalize(i.normal),.47*pale));
                        // The service doors and their blue-grey steel trim
                        // carry a continuous powder coat over the plate.
                        float steel = (1-smoothstep(.33,.4,i.color.g)) *
                                      (1-smoothstep(.065,.094,abs(i.color.b-i.color.r)));
                        albedo = lerp(albedo,i.color.rgb*(.77+.85*tile.r),.82*steel);
                        roughness = lerp(roughness,.39+.16*finish,steel);
                        metal = lerp(metal,.19,steel);
                        n = normalize(lerp(n,normalize(i.normal),.74*steel));
                    }
                    if (_BronzeFinish > .5)
                    {
                        // Age the broad bronze band and its bright lands together.
                        float rub = saturate(.23 + .52 * sheen + .46 * stain - .48 * finish);
                        float warm = smoothstep(.01,.18,i.color.r-i.color.b);
                        float alloy = saturate(bright + warm + .36 * sheen);
                        albedo = lerp(albedo, float3(.29,.141,.055)*(.46+.91*rub), .74*alloy);
                        metal = lerp(metal,.69,alloy);
                        roughness = lerp(roughness,.61-.29*rub,alloy);
                        if (_BronzeFinish > 1.5)
                        {
                            // Only the FS Heavy uses this finish. Follow the
                            // nine turns of QuayReel in kit space so the
                            // shoulders line up even as the load contracts.
                            const float pitch = .093;
                            float turn = i.local.z / pitch;
                            float detail = 1-smoothstep(.23,.57,fwidth(turn));
                            float band = (1-smoothstep(4.32,4.52,abs(turn))) *
                                         smoothstep(.29,.36,length(i.local.xy));
                            // A polished crown rolls into a dark oxidized
                            // groove. Collapse to the broad copper response
                            // before the turns become narrower than a pixel.
                            float crest = .5+.5*cos(6.2831853*turn);
                            float polish = lerp(.57,smoothstep(.035,.87,crest),detail);
                            float3 wire = lerp(float3(.113,.042,.017),float3(.92,.459,.193),polish);
                            albedo = lerp(albedo,wire*(.87+.23*rub),band);
                            roughness = lerp(roughness,.58-.26*polish,band);
                            metal = lerp(metal,.55+.25*polish,band);
                            float3 axis = TransformObjectToWorldDir(float3(0,0,1));
                            float bevel = .23*band*detail*sin(6.2831853*turn);
                            n = normalize(n+bevel*axis);
                        }
                    }
                    float waterMark = -3.81 + 1.26*stain + reach*(1.61 + 1.24*stain);
                    if (_FlushDeck > .5 && abs(i.world.z) > 45)
                        waterMark = -3.86 + .53*stain;
                    wetness = 1-smoothstep(waterMark-.22,waterMark+.28,i.world.y);
                    if (concrete)
                    {
                        float2 wall = uv*.59;
                        float3 cement = SAMPLE_TEXTURE2D(_Asphalt,sampler_Asphalt,wall).rgb;
                        float grain = saturate(dot(cement,float3(.26,.57,.17))*3.4);
                        float casting = Stripe(frac(i.local.y*.818)-.5,.007,
                                                max(.002,fwidth(i.local.y)*.818));
                        albedo = i.color.rgb * (.46+.89*grain+.42*stain) * (1-.51*casting);
                        albedo *= lerp(1,float3(.46,.67,.48),saturate(stain*2)*wetness);
                        float3 pits = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,wall));
                        n = Relief(i.world,uv,normalize(i.normal),pits,.54);
                        roughness = .51+.39*SAMPLE_TEXTURE2D(_AsphaltRough,sampler_Stone,wall).r;
                        metal = emission = 0;
                    }
                    UNITY_BRANCH if (paving && _ApronSize.x > 0)
                    {
                        ServiceApron(i,albedo,n,roughness,metal,wetness,guideLight);
                        emission = 0;
                    }
                    else if (paving)
                    {
                        // CW-W01 flags already have open joints in the mesh.
                        // CU-W01's continuous embankment needs a fine bond.
                        float2 p = i.world.xz;
                        float2 extent = i.edges.xy + i.edges.zw;
                        bool cutFlag = min(extent.x,extent.y) > .20 && max(extent.x,extent.y) < 2.6;
                        float2 size = float2(1.78,1.06);
                        float2 grid = p / size;
                        grid.x += frac(floor(grid.y)*.5);
                        float2 edge = abs(frac(grid+.5) - .5) * size;
                        float2 dp = fwidth(p);
                        float aa = max(.001,max(dp.x,dp.y));
                        float top = smoothstep(.6,.9,i.normal.y);
                        float joint = cutFlag ? 0 : Stripe(min(edge.x,edge.y),.005,aa)*top;

                        // Scoring runs from the office doors towards the curb
                        // and along the market arcade. No per-tile restart.
                        float2 flags = uv * float2(.59,.247);
                        float3 grain = SAMPLE_TEXTURE2D(_Asphalt,sampler_Asphalt,flags).rgb;
                        float polish = SAMPLE_TEXTURE2D(_AsphaltRough,sampler_Stone,flags).r;
                        // Let one hollow span several flags. The coarse mip
                        // sets the catchment, the finer scan breaks its shore.
                        float basin = SAMPLE_TEXTURE2D_LOD(_Stone,sampler_Stone,
                            float2(.052*p.x+.031*p.y,.065*p.y-.024*p.x),5).r;
                        float pool = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                            float2(.174*p.x-.057*p.y,.127*p.y+.061*p.x)+basin*.19).r;
                        float hollow = lerp(basin,pool,.47)+.16*(stain-.27)-.23*(grain.g-.10);
                        float film = smoothstep(.217,.375,hollow);
                        float standing = smoothstep(.58,.97,film);
                        wetness = max(wetness,top*(.21+.73*film)*(1-.10*joint));
                        float3 slate = i.color.rgb * float3(.91,.96,1.02);
                        albedo = slate*(.39+1.52*grain+.49*stain+.31*pool)*(1-.32*joint);
                        float3 pits = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,flags));
                        n = Relief(i.world,flags,normalize(i.normal),pits,.50-.25*film-.16*standing);
                        roughness = .41+.26*polish+.07*joint;
                        finish = lerp(.54+.25*polish,.12+.16*polish,standing);
                        if (_CourtFinish > .5)
                        {
                            // Water fills the lower flagstone grain before
                            // flooding joints. Keep dry islands between pools.
                            float water = smoothstep(.157,.265,hollow)*top*(1-.76*joint);
                            wetness = max(wetness,.98*water);
                            n = normalize(lerp(n,normalize(i.normal),.85*water));
                            finish = lerp(finish,.055,water);
                            roughness = lerp(roughness,.18,water);

                            // The covered flags continue the street bond but dry
                            // under the awning. Use the scaled roof that shelters
                            // them from rain. Retain grain and the actual lamp
                            // response instead of reflecting open sky indoors.
                            // The roof cuts off falling drops sharply. Splash
                            // and water drawn along the joints leave a wider
                            // drying margin that recedes first on high spots.
                            float inwardReach = .32 * (smoothstep(.13,.38,hollow) - .5);
                            float bevel = min(.26,.5*aa);
                            float2 fade = float2(-.27-bevel,.33+bevel)-inwardReach;
                            courtExposure = RidgeOpenSky(i.world,fade);
                            float shelter = top * (1-courtExposure);
                            float wear = saturate(.36*stain + .85*grain.g + .27*pool);
                            float3 honed = i.color.rgb * float3(1.15,1.03,.91)
                                         * (.81+.68*wear) * (1-.23*joint);
                            albedo = lerp(albedo,honed,shelter);
                            roughness = lerp(roughness,.39+.16*polish+.08*joint,shelter);
                            n = normalize(lerp(n,normalize(i.normal),.48*shelter));
                            wetness = lerp(wetness,.06+.19*wear,shelter);
                        }
                        metal = 0;
                        emission = 0;
                    }
                    // Field panels carry their sockets, gasket and paint
                    // through siting, cable scaling and the whole release.
                    // Keep the historical inspection mask in world space.
                    float3 plate = _SpanBay.y > .5 ? i.local + float3(_SpanBay.x,0,0) : i.world;
                    if (_FlushDeck > .5 && _ApronSize.x == 0 && abs(plate.y)<.002 && abs(plate.z)<4.1 && abs(plate.x)<10)
                    {
                        // CW-W01 wet hardstand. Traffic polishes the oxide along
                        // two wheel paths. Water collects at the shoulders and
                        // in the seams of the actual two-metre access panels.
                        float2 deck = plate.xz;
                        float2 q = abs(deck);
                        float2 pixel = max(fwidth(deck), .0001);
                        float aa = max(pixel.x, pixel.y);
                        float joint = abs(frac(deck.x * .5 + .5) - .5) * 2;
                        float gasket = Stripe(joint, .015, pixel.x);
                        float lip = Stripe(joint - .032, .009, pixel.x);
                        float track = 1 - smoothstep(.22,.68,abs(q.y - 1.42) + .16 * (stain - .24));
                        float runoff = smoothstep(2.3,4.18,q.y);
                        float grain = SAMPLE_TEXTURE2D(_PlateRough,sampler_Stone,deck*5.8).r;
                        float rain = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                                                     deck * float2(.107,.234) + .036 * stain).r;
                        float film = smoothstep(.135,.36,rain + .12 * finish + .11 * runoff - .05 * track);
                        albedo *= (.72 + .53 * grain) * (1 - .56 * gasket + .23 * lip + .13 * track);
                        albedo = lerp(albedo, float3(.19,.076,.024), runoff * oxidized * .33);
                        roughness = max(.28,roughness - .105 * track);
                        wetness = film * (.55 + .24 * runoff);
                        n = normalize(lerp(n,normalize(i.normal),.78 * wetness));

                        // Recessed steel sockets remain flush with the soles.
                        float radius = length(float2(joint - .18, q.y - 3.48));
                        float seat = 1 - smoothstep(.055-aa*.5, .055+aa*.5, radius);
                        float stud = 1 - smoothstep(.033-aa*.5, .033+aa*.5, radius);
                        float visibleSocket = 1 - smoothstep(.047,.098,aa);
                        albedo = lerp(albedo, float3(.017,.024,.028) + .22 * stud, seat * visibleSocket);
                        metal = lerp(metal,.84,stud * visibleSocket);
                        float chevron = q.y - (2.1 + .62 * (deck.x - round(deck.x)));
                        float mark = Stripe(chevron,.073,aa) * (1 - smoothstep(1-aa,1+aa,q.x));
                        mark += Stripe(q.y-3.65,.023,pixel.y) + Stripe(q.y-3.94,.04,pixel.y);
                        mark += Stripe(deck.y,.032,pixel.y) * (1 - smoothstep(.54-aa*.25,.54+aa*.25,frac(deck.x*.25)));
                        float paint = saturate(mark) * saturate(.68 + (grain-.42)*2.1) * (1-.68*gasket);
                        albedo = lerp(albedo,float3(.76,.71,.57),paint);
                        metal *= 1-.85*paint;
                        roughness = lerp(roughness,.44+.22*grain,paint);
                    }
                    // CU-N01. Shell metres survive heading, scale, damage and
                    // LOD changes. The root sits at the still water plane.
                    UNITY_BRANCH if (_TerminalFinish > .5)
                    {
                        float3 p = i.local;
                        float3 paint = i.color.rgb;
                        float plain = 1-step(.002,i.color.a);
                        float ivory = plain*smoothstep(.21,.275,paint.b)
                                    * smoothstep(.002,.033,paint.r-paint.b);
                        float arch = ivory*smoothstep(.39,.52,paint.b)
                                   * (1-smoothstep(-1.1,-.95,p.z))
                                   * max(smoothstep(1.88,2.05,p.y),smoothstep(9.45,9.85,abs(p.x)));
                        float quay = smoothstep(.01,.15,p.z);
                        float pontoon = ivory*quay*(1-smoothstep(.78,.86,p.y));
                        float top = smoothstep(.45,.92,i.localNormal.y);
                        // Adjacent panels each own half the seal. Fade it
                        // before a subpixel joint turns into a dark outline.
                        float aa = max(.002,fwidth(clearance));
                        float seal = visible*Stripe(clearance,.0045,aa);
                        float rim = visible*Stripe(clearance-.015,.0055,aa);
                        // Broken deposits on the crown and walks. Use both
                        // horizontal axes at full scale, stretching only the
                        // vertical component of runoff on the standing faces.
                        float2 runoff = float2(.81*p.x+.47*p.z,.16*p.y+.61*p.z-.33*p.x);
                        float wash = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,runoff).r;
                        float trail = smoothstep(.267,.362,wash+.31*(stain-.23));
                        float dirt = smoothstep(.225,.32,stain+.47*(wash-.23));
                        float foot = 1-smoothstep(.76,1.28,p.y);
                        // On the arched sheets, irregular oxide washes out
                        // from the folds. Keep the return on the seated side
                        // of the raised bevel, away from its bright crown.
                        float2 span = i.edges.xy+i.edges.zw;
                        float sheet = arch*smoothstep(.31,.43,span.y);
                        float bevel = sheet*(1-smoothstep(.21,.28,span.x))
                                    * smoothstep(.26,.47,abs(i.localNormal.z));
                        float toe = i.localNormal.z > 0 ? i.edges.z : i.edges.x;
                        float root = bevel*(1-smoothstep(.008,.104,toe));
                        // Keep the rolled faces mostly clear. A few trails
                        // descend from the brow bolts 16% across and 29%
                        // down the fascia. The packed y axis runs up.
                        float dripBelow = smoothstep(.81,.93,i.localNormal.z)
                                        * (1-smoothstep(.022,.127,abs(i.edges.x-.16*span.x)))
                                        * (1-smoothstep(0,.063,i.edges.y-.71*span.y));
                        float deposit = smoothstep(.246,.333,.58*stain+.42*wash+.36*(finish-.66));
                        float bleed = sheet*deposit*(.14+.14*root+.23*dripBelow);
                        // DockCU.Moor seats three pairs of 267 mm radius
                        // shoes on the plated walks. The far solid deck has
                        // no plates and drops the inshore pair.
                        float2 mount = p.z < 11 ? float2(6.96,5.05)
                                     : (p.z < 18 ? float2(6.63,16.58) : float2(6.96,19.96));
                        float radius = length(float2(abs(p.x),p.z)-mount);
                        float plateTop = pontoon*top*step(.35,paint.b)*(1-step(.008,abs(p.y-.75)));
                        float pad = plateTop*(1-smoothstep(.238,.36+.22*dirt,radius));
                        float bearing = root*(.47+.53*dirt)+pad;
                        float bloom = saturate(.183*trail*(1-top)+.11*dirt+.17*oxidized
                                              +.32*foot*arch+.09*seal+bleed+.21*bearing);
                        float flake = smoothstep(.101,.132,tile.r)*(1-bloom);
                        float3 glaze = paint*float3(1.04,.99,.918)
                                     * clamp(.68+1.47*tile.r+.38*stain,.69,1.05);
                        glaze = lerp(glaze,float3(.21,.103,.042),bloom);
                        glaze = saturate(glaze*(1-.37*seal)+(.083*rim+.102*flake))*(1-.29*bearing);
                        float finishMask = saturate(arch+pontoon);
                        albedo = lerp(albedo,glaze,finishMask);
                        metal = lerp(metal,.046+.29*rim,finishMask);
                        roughness = lerp(roughness,.167+.196*finish+.25*bloom
                                        +.128*pontoon-.071*rim,finishMask);
                        n = normalize(lerp(n,normalize(i.normal),.65*arch+.37*pontoon-.44*bleed));
                        // Nickel rails and capstans catch a narrower sky
                        // band than the scuffed non-slip surface underneath.
                        float nickel = plain*quay*smoothstep(.11,.25,paint.r)
                                     * smoothstep(.009,.048,paint.b-paint.r);
                        albedo = lerp(albedo,paint*(1.34+.26*sheen),nickel);
                        metal = lerp(metal,.83,nickel);
                        roughness = lerp(roughness,.135+.16*finish+.13*dirt,nickel);
                        // Wet shoulders polished by lines and boots. Keep
                        // the centres coarse. The far deck is one plate,
                        // not a new run of joints at the missing posts.
                        float deckTop = pontoon*top*(1-step(.008,abs(p.y-.75)));
                        float outer = abs(abs(p.x)-6.96);
                        float rub = smoothstep(.72,.995,outer+.31*(wash-.23));
                        float rimWear = deckTop*saturate(.64*rim+.45*rub+.46*pad)
                                      * saturate(.59+1.46*(stain-.14)+.36*sheen);
                        albedo = lerp(albedo,float3(.68,.60,.48),rimWear);
                        metal = lerp(metal,.68,rimWear);
                        roughness = lerp(roughness,.24,rimWear);

                        // Master light drums, waiting room coves and header
                        // strips use the same packed diffuser channel. Only
                        // energize a fully commissioned, observed terminal.
                        float diffuser = step(.72,i.color.a);
                        emission *= 1-diffuser;
                        UNITY_BRANCH if (_TerminalFinish > 1.5)
                        {
                            guideLight += diffuser*paint*float3(8.9,3.88,1.39);
                            // Physical rail lenses share the diffuser stream.
                            // Their actual short spots own deck and river spill.
                        }

                        // An uneven mineral fringe just above the fouled
                        // cheeks and sea wall. Keep rubber and lamps intact.
                        float face = (1-top)*smoothstep(-.73,-.14,p.z)
                                   * smoothstep(.04,.15,paint.g)*(1-step(.006,i.color.a));
                        float height = p.y-.18*(stain-.23)-.093*trail;
                        float tide = 1-smoothstep(.035,.22,height);
                        float salt = 1-smoothstep(.005,.066,abs(height-.193));
                        albedo = lerp(albedo,float3(.065,.075,.032)*(.67+1.54*wash),face*tide*.78);
                        albedo += float3(.14,.115,.076)*face*salt*(.34+.66*dirt);
                        wetness = lerp(wetness,1-smoothstep(.029,.34,height),face);
                        // The dry apron meets the bank at z=-9 and x=±12
                        // in DockCU. Foot traffic clears the five-metre
                        // throat first, leaving silt at the sheltered returns.
                        float landing = (concrete || paving) ? 1 : 1-smoothstep(2.5,2.55,abs(p.x));
                        float sill = landing*top*(1-smoothstep(.765,.78,p.y))*smoothstep(.73,.75,p.y);
                        float inland = min(p.z+9,12-abs(p.x));
                        float spread = lerp(.105,.33,smoothstep(2.18,2.6,abs(p.x)));
                        float bed = spread*(.47+.61*dirt+.69*trail);
                        float fines = sill*(1-smoothstep(0,bed,inland))*(1-smoothstep(-.32,0,p.z));
                        float3 silt = float3(.086,.073,.052)*(.31+1.8*wash+1.2*stain);
                        albedo = lerp(albedo,silt,.73*fines);
                        metal *= 1-fines;
                        roughness = lerp(roughness,.74,fines);
                        wetness = lerp(wetness,.11+.12*_RidgeClimate.y,fines);
                    }
                    albedo *= 1-.46*wetness;
                    roughness = lerp(roughness,.12+.21*finish,wetness);
                }
                else
                {
                    float growth = .88 + .25 * saturate(i.world.y);
                    // Keep the folded spray normal. Pulling every leaf
                    // above the horizon erases its lit and backlit faces.
                    if (HasSpray(i.edges))
                    {
                        float3 scan = SprayColor(i.edges,i.local.xz);
                        n = SprayNormal(i);
                        // At all distances the same rooted station controls
                        // flush, transmission and wetting, never an atlas row.
                        if (abs(i.edges.w-5)<.001) i.edges.z = i.local.z;
                        float3 leaves = scan * (.70 + 3.5*i.color.rgb);
                        float3 pigment = lerp(leaves,i.color.rgb,.15);
                        bool needles = abs(i.edges.w-2)<.001 || abs(i.edges.w-5)<.001;
                        float film = RidgeLeafSpan(i.edges.z,i.edges.w)*_RidgeClimate.y;
                        roughness = lerp(.72,.55,film);
                        if (needles)
                        {
                            // Blue-green mature fir, warmer larch flush.
                            // Read the authored species tint separately from
                            // fine grey twigs in the scan. Keep real sunlight,
                            // shadow, wetting and canopy transmission.
                            float age = smoothstep(.069,.224,i.color.g);
                            float warmth = (i.color.r-i.color.b)/max(.012,i.color.g);
                            float larch = smoothstep(-.14,.24,warmth);
                            // Amber rachises and green needles have similar
                            // blue absorption. Resolve the stem using the
                            // red channel of the same registered colour scan.
                            float tissue = (scan.g-.5*(scan.r+scan.b))/(.05+scan.g);
                            float green = smoothstep(-.034,.26,tissue);
                            float tips = RidgeLeafSpan(i.edges.z,i.edges.w);
                            // The lower pair sits under the leader. Up the
                            // shoot the darker old comb gives way to waxed
                            // new tips. Use the socket, independent of the
                            // atlas island and the camera's fork transition.
                            float spread = i.edges.w>4.5 ? abs(i.local.x) : abs(i.edges.y-.5);
                            float shoulder = smoothstep(.035,.31,spread);
                            float shoot = smoothstep(.14,.92,tips+.19*shoulder);
                            float flush = saturate(.56*age+.44*shoot);
                            float3 fir = lerp(float3(.76,.88,.96),float3(1.04,1.10,1.02),flush);
                            float3 spring = lerp(float3(.94,.85,.53),float3(1.43,1.23,.58),flush);
                            float3 wax = lerp(fir,spring,larch);
                            float3 blade = lerp(pigment,Luminance(pigment).xxx,.27-.12*shoot)*wax;
                            blade *= (.69+.32*shoot+.14*shoulder)*rcp(.77+2.22*Luminance(scan));
                            float3 twig = lerp(scan,i.color.rgb,.18)*float3(.73,.54,.39);
                            albedo = lerp(twig,blade,green);
                            roughness = lerp(.87,.79-.13*flush-.12*film,green);
                            growth = lerp(.80,1.09,smoothstep(.17,.95,i.local.y));
                        }
                        else if (i.edges.w<1.5)
                        {
                            // Separate woody petioles and thin laminae on the
                            // existing registered scan. Darker folded leaves
                            // retain detail without treating its photographic
                            // highlights as another directional light.
                            float tissue = smoothstep(.11,.39,(scan.g-.5*(scan.r+scan.b))/(.05+scan.g));
                            float young = smoothstep(.07,.23,i.color.g);
                            // Older shadow leaves are cooler and more opaque.
                            // Carry the broadleaf cohort through the scan
                            // instead of letting one green page own all trees.
                            float spring = smoothstep(.18,.75,i.color.r/max(.012,i.color.g));
                            float3 leaf = leaves * lerp(float3(.61,.80,1.03),float3(.95,1.01,.69),spring);
                            // Preserve differences between waxed, young and
                            // mature tissue before the sky touches the leaf.
                            float value = Luminance(scan);
                            leaf *= rcp(.79+2.31*value);
                            float3 blade = lerp(leaf,Luminance(leaf).xxx,.14+.09*young);
                            // Use pigment and vein variation inside the scanned
                            // spray. A single tint across its entire card reads
                            // as one palm-sized blade from the command camera.
                            if (_FlushDeck>.5)
                            {
                                float cuticle = smoothstep(.054,.218,value);
                                float midrib = smoothstep(.59,.97,scan.r/max(.012,scan.g));
                                float fresh = smoothstep(.04,.24,scan.g);
                                float3 deep = float3(.76,.86,1.07);
                                float3 openLeaf = lerp(float3(.93,1.02,.99),float3(1.18,1.03,.81),midrib);
                                float3 arch = lerp(deep,openLeaf,.58*cuticle+.24*fresh+.18*young);
                                blade *= lerp(1,arch,.86+.26*_RidgeGroveStudy.y);
                            }
                            float3 stalk = lerp(scan,i.color.rgb,.17)*float3(.81,.69,.64)*rcp(.86+1.14*value);
                            albedo = lerp(stalk,blade,tissue);
                            roughness = lerp(.86,.66-.125*film,tissue);
                            // Let warmer terminal growth catch the light
                            // above a cool, dense crown. Keep the veins and
                            // underside transmission on the same sampled leaf.
                            float fork = abs(i.edges.x);
                            float tip = smoothstep(.25,.97,i.edges.z);
                            float3 foliage = lerp(float3(.59,.74,.96),float3(1.13,1.08,.90),tip);
                            albedo *= lerp(1,foliage,tissue*fork);
                            roughness = lerp(roughness,.64-.10*film,tissue*fork*tip);
                        }
                        else
                        {
                            // Fern pinnae. Resolve pale, fibrous midribs from
                            // the registered scan. Keep the chlorophyll detail
                            // under a darker waxy cuticle at the frond base.
                            float chlorophyll = (scan.g-.5*(scan.r+scan.b))/(.02+scan.g);
                            float tissue = smoothstep(.16,.43,chlorophyll);
                            float young = smoothstep(.075,.29,i.color.g);
                            float3 blade = scan * lerp(float3(.58,.94,1.23),float3(.98,1.19,1.15),young);
                            // Pale tissue is less saturated. Retain veins and
                            // leaf light on the young tips without a lime rim.
                            float wax = smoothstep(.09,.27,blade.g);
                            blade = lerp(blade,Luminance(blade).xxx,.12+.21*wax);
                            float3 rib = lerp(scan,i.color.rgb,.14)*float3(1.08,.96,.76);
                            albedo = lerp(rib,blade,tissue);
                            // Authored bend weight follows the stem out from
                            // the rhizome even where a frond arches downhill.
                            growth = lerp(.81,1.06,smoothstep(0,.14,i.edges.x));
                            roughness = lerp(.83,lerp(.62,.73,young)-.29*film,tissue);
                        }
                    }
                    else n = normalize(n + float3(0, 1.21, 0));
                    albedo *= growth;
                }

                // On observed sites only, let the worked apron run out
                // into broken compacted earth. Keep the underlying shelf,
                // road finish, sloping rock and any wet paving visible.
                float2 soilUV = i.world.xz*float2(.274,.283);
                float2 gx = ddx(soilUV), gy = ddy(soilUV);
                float3 landDx = ddx(i.world), landDy = ddy(i.world);
                // Foothills and the outer divide have different survey tags.
                // Release their vertex dyes into the same soil and drainage
                // where the meshes actually meet. Taking the closest infinite
                // axis here used to paint an entire dark line through the bays.
                bool divideGrid = _Surface==1 && _FlushDeck>.5 && i.edges.w < -3.5;
                float2 rim = float2(abs(i.world.x)-_LandscapeRim.x,_LandscapeRim.y-i.world.z);
                float seam = max(abs(max(rim.x,rim.y)),i.world.z-_LandscapeRim.w);
                UNITY_BRANCH if (_LandscapeRim.x>0 && (meadowVertex || divideGrid) && seam<52)
                {
                    float moisture,drying;
                    float2 slope,folds;
                    TurfSamples samples;
                    float3 soil = InlandTurf(i.world.xz,normalize(i.normal).xz,moisture,slope,folds,drying,samples);
                    float run = lerp(16,48,saturate(.72*moisture+.28*(1-drying)));
                    float join = 1-smoothstep(0,run,seam);
                    float3 up = normalize(i.normal);
                    float grass = smoothstep(.54,.91,up.y+.11*(moisture-.5));
                    float3 ledge = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,
                        soilUV*.44,gx*.44,gy*.44).rgb;
                    float3 stone = ledge*float3(.79,.75,.69)+.18*soil;
                    float2 tilt = (slope+folds)*grass;
                    albedo = lerp(albedo,lerp(stone,soil,grass),join);
                    roughness = lerp(roughness,lerp(.69,.81,grass),join);
                    n = normalize(lerp(n,normalize(up+float3(tilt.x,0,tilt.y)),join));
                }
                // The apron joins horizontal soils. Resolve projecting
                // rock afterwards so the join cannot smear them up a scarp.
                bool terrace = _Surface == 1 && abs(i.edges.w-21)<.1 && i.edges.y>.5;
                float freeboard = terrace ? i.edges.z : i.world.y-_SurveyWater;
                // The near shelf and the long divide meet at the same
                // surveyed height. Let glaciated strata cross that join and
                // turn into damp gravel and salt grass in low coves. The
                // shore return uses the same strike in reflected views.
                UNITY_BRANCH if (_LandscapeRim.x>0 && _Cultivated>.5 &&
                    (meadowVertex || divideGrid) && freeboard>-1.4 &&
                    freeboard<96 && max(rim.x,rim.y)>-212)
                {
                    float riseM = freeboard;
                    float band = smoothstep(-212,-83,max(rim.x,rim.y))
                        *(1-smoothstep(42,96,riseM))*smoothstep(-1.4,.09,riseM);
                    float2 loc = BedStation(i.world.xz);
                    float2 strike = _BedrockFrame.xy;
                    float2 bankNormal = float2(strike.y,-strike.x);
                    float2 foldUv = float2(.013*loc.x,.031*loc.y+.050*riseM);
                    float2 du = float2(.013*dot(landDx.xz,strike),.031*dot(landDx.xz,bankNormal)+.050*landDx.y);
                    float2 dv = float2(.013*dot(landDy.xz,strike),.031*dot(landDy.xz,bankNormal)+.050*landDy.y);
                    float tooth = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,foldUv,du,dv).r;
                    float2 chipUv = float2(.062*loc.x+.047*loc.y,.081*loc.y-.133*riseM);
                    float2 chipX = float2(dot(landDx.xz,.062*strike+.047*bankNormal),.081*dot(landDx.xz,bankNormal)-.133*landDx.y);
                    float2 chipY = float2(dot(landDy.xz,.062*strike+.047*bankNormal),.081*dot(landDy.xz,bankNormal)-.133*landDy.y);
                    float cleft = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,chipUv,chipX,chipY).g;
                    float plate = smoothstep(.12,.41,.61*tooth+.39*cleft);
                    float salt = 1-smoothstep(.12,2.8+4.5*plate,riseM);
                    float up = saturate(normalize(i.normal).y);
                    float bare = 1-smoothstep(.63,.95,up+.17*(plate-.48)-.21*salt);
                    float parts = saturate(bare+.48*salt+.34*(1-smoothstep(.18,.41,tooth))*(1-smoothstep(.90,.99,up)));
                    float3 fines = lerp(float3(.035,.042,.044),float3(.267,.252,.216),plate);
                    float3 strata = RockSpall(fines,RockFormation(i.world.xz),saturate(plate+.23*salt));
                    float3 mat = lerp(float3(.022,.055,.036),float3(.113,.131,.064),plate);
                    float glass = salt*(.56+.44*(1-plate));
                    float3 rock = lerp(mat,strata,parts)*(1-.43*glass);
                    float contactWeight = saturate(.69+.18*_RidgeGroveStudy.w+.19*salt);
                    albedo = lerp(albedo,rock,band*contactWeight);
                    roughness = lerp(roughness,.8-.22*glass-.079*parts,band);
                    wetness = max(wetness,glass*.5*band);
                }
                UNITY_BRANCH if (_Surface==1 && _FlushDeck>.5 && _Cultivated>.5)
                    RidgeUplandStone(i,landDx,landDy,v,chipHeight,albedo,n,roughness,dryGround);
                // Only ground receiving the real public meadow. This is after
                // the detail/composite choice, before contact, wear and lighting.
                // Cube faces share the same selection over all public origins.
                UNITY_BRANCH if (meadowVertex && _GroundCoverEye.w!=0 && margin<0)
                {
                    float depth=distance(i.world,_GroundCoverEye.xyz);
                    float2 threshold=float2(1,2)*_GroundCoverEye.w;
                    float2 fade=_GroundCoverEye.w<0 ? float2(1,1) : smoothstep(threshold-2,threshold+2,depth);
                    float2 pitch=_GroundCoverGrid.zw;
                    float2 at=(i.world.xz+_GroundCoverGrid.xy)*pitch;
                    float4 area=SAMPLE_TEXTURE2D_GRAD(_GroundCoverMap,sampler_Parcels,at,
                        landDx.xz*pitch,landDy.xz*pitch);
                    float2 minorCover=area.rg*fade.x, majorCover=area.ba*fade.y;
                    float2 sprays=1-(1-minorCover)*(1-majorCover);
                    float3 leaves=(_GroundGreen.rgb*sprays.x+_GroundSedge.rgb*sprays.y)/
                        max(.0001,sprays.x+sprays.y);
                    // Only the extra stand coverage ends at the last
                    // texel. The common rooted meadow continues under it.
                    float2 metres = min(at,1-at)/pitch;
                    float extent = smoothstep(0,4,min(metres.x,metres.y));
                    float amount=(1-(1-sprays.x)*(1-sprays.y))*extent;
                    // The distant stand represents blade coverage. Preserve
                    // the underlying changes of species colour, drainage and
                    // exposed earth instead of painting a single average.
                    float3 substrate = albedo;
                    float nutrition = saturate(.46+3.6*(substrate.g-substrate.r));
                    float3 tips = leaves*lerp(float3(1.45,.95,.74),float3(.82,.98,.76),nutrition);
                    float vigor = clamp(.42+4.8*substrate.g,.57,1.26);
                    // Filtered distant leaves inherit the host stand.
                    // A green average from the last spray tier must not
                    // repaint pale seed heads or blue-green sedge at range.
                    float3 canopy = substrate*clamp(.69+2.65*tips.g,.76,1.27);
                    float3 pasture = lerp(canopy,tips*vigor,.24);
                    albedo = lerp(albedo,pasture,amount*smoothstep(.60,.92,i.normal.y));
                }
                // Portable, viewer-reported service plates carry their crushed
                // stone into the clearing. Let displaced gravel break the
                // edge and wet fines settle into the lower side of the bay.
                float workedSoil = 0;
                UNITY_BRANCH if (contact.x > 0 && i.normal.y > .68)
                {
                    float3 soil = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,soilUV,gx,gy).rgb;
                    float relief = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,soilUV,gx,gy).r;
                    float fault = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,
                        soilUV*.44,gx*.44,gy*.44).r;
                    float coarse = saturate(.40+2.3*(relief-.44)+1.65*(fault-.14));
                    float2 court = foundation.court.xy;
                    float broken = (coarse-.5)*.46;
                    float front = smoothstep(.06,.90,court.x*(1-broken));
                    float scatter = smoothstep(.10,.92,contact.x+.24*contact.z+broken);
                    float found = max(1.15*contact.y,.12*contact.x+.53*scatter+.30*contact.z);
                    float bank = saturate(court.y*(.52+.96*coarse));
                    float wheel=foundation.court.z;
                    // Gate the loose shoulder by the reported loading face.
                    // Traffic binds the wheel line. Chips on the unpressed
                    // flank leave a broken, partly grassed lip.
                    float shoulder = saturate(foundation.court.w-wheel);
                    float layer = saturate(max(found,front)+.47*bank+.18*wheel
                                          +shoulder*.48*(coarse-.54));
                    float packed = layer*smoothstep(.68,.94,i.normal.y)
                        *(1-smoothstep(.16,.70,wetness))*saturate(contact.x*7);
                    float damp = saturate(.31+.48*_RidgeClimate.y+.45*front-.72*coarse);
                    float3 finesBed = float3(.24,.205,.162)*(.38+1.25*soil.g+coarse);
                    float3 chips = float3(.24,.236,.222)*(.61+1.57*fault+.86*soil.g);
                    float3 bed = lerp(finesBed,chips,saturate(.21*front+.52*coarse+.57*bank));
                    bed *= (1-.28*front)*(1-.35*damp);
                    // The wheel paths cross the dry chalky shoulder but
                    // preserve the fretted verge between working faces.
                    bed = lerp(bed, chips*(.70+.53*coarse),bank*foundation.court.w);
                    bed *= 1-wheel*(.32+.20*damp);
                    albedo = lerp(albedo,bed,packed)*(1-.49*contact.y);
                    roughness = lerp(roughness,clamp(.84+.085*coarse-.20*front-.16*damp,.38,.94),packed);
                    float2 chipsN = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_SoilBump,sampler_Stone,
                        soilUV,gx,gy)).xy;
                    float3 up = normalize(i.normal);
                    float3 bump = float3(chipsN.x,0,chipsN.y)*(.44+.22*bank-.26*front);
                    float3 rolled = normalize(up+bump-up*dot(bump,up));
                    n = normalize(lerp(n,rolled,packed));
                    workedSoil = packed*(1-saturate(contact.y));
                }

                // FieldFringe trades both substrates for turf at the survey
                // join. Keep one registered forest floor through that handoff
                // and into the meadow. A 3 m patch still subtends over 30
                // pixels in the far half of an ordinary command view.
                // On a grazing bank one axis can cross a whole clump while
                // the other still resolves the leaf bed. Use projected area,
                // with a conservative limit on anisotropy. The scan still
                // uses both full gradients. No cut across the forward slope.
                float longest = max(length(landDx),length(landDy));
                float footprintM = sqrt(max(.16*longest*longest,length(cross(landDx,landDy))));
                float patchSize = max(.001,_LitterMetres);
                float resolvedBed = 1-smoothstep(patchSize/52,patchSize/17,footprintM);
                UNITY_BRANCH if (_FlushDeck>.5 && _Cultivated>.5 && _LitterMetres>0 &&
                    (terrace || meadowVertex) && resolvedBed>0 && freeboard>.15)
                {
                    float3 grade = normalize(i.normal);
                    float pad = max(saturate(contact.x+contact.z),saturate(foundation.landing.w+foundation.service.z));
                    float floorChoice = RidgeStudyAt(i.world.xz,1);
                    float screeSoil = 0;
                    float bearing = terrace ? (1-smoothstep(.015,.41,i.color.a))*smoothstep(1.3,6.4,i.edges.x)
                                            : saturate(dryGround*1.54);
                    float soil = bearing*(1-pad)*smoothstep(.15,.88,freeboard)
                        *smoothstep(.78,.946,grade.y)*resolvedBed*(1-smoothstep(.25,.82,wetness));
                    float looseEdge = 0;
                    UNITY_BRANCH if (soil>.001)
                    {
                        float2 p = i.world.xz;
                        float2 dx = landDx.xz, dy = landDy.xz;
                        // Root litter is the green bank channel and the
                        // negative side of the inland wear channel. Their
                        // footprints overlap. Never mistake a hollow for a tree.
                        float2 station = p+_RouteExtent.zw;
                        float2 edgeM = min(station,ParcelExtent()-station);
                        float parcelEdge = min(edgeM.x,edgeM.y);
                        float interior = smoothstep(0,14,parcelEdge);
                        float2 scale = rcp(ParcelExtent());
                        float4 plot = SAMPLE_TEXTURE2D_GRAD(_Parcels,sampler_Parcels,
                            station*scale,dx*scale,dy*scale);
                        float3 rootSoil = SAMPLE_TEXTURE2D_GRAD(_Habitat,sampler_Parcels,
                            station*scale,dx*scale,dy*scale).rgb;
                        float2 bank = p-_BankArea.xy;
                        edgeM = min(bank,_BankArea.zw-bank);
                        float span = smoothstep(0,6,min(edgeM.x,edgeM.y));
                        scale = rcp(max(1,_BankArea.zw));
                        float4 roots = SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,
                            bank*scale,dx*scale,dy*scale);
                        roots = lerp(float4(.5,0,0,.5),roots,span);
                        float traffic = smoothstep(0,2,parcelEdge)*saturate((plot.b-.505)*2.1);
                        float woods = max(roots.g,interior*saturate(1-2*plot.b));
                        roots.r = MeadowWater(rootSoil,roots,freeboard,interior);
                        float2 strikeStation = BedStation(p);
                        float4 bed = HeathFold(strikeStation,grade.xz,roots);
                        float edge = max(1-interior,1-smoothstep(.54,4.15,freeboard));
                        float hollow = lerp(rootSoil.g,roots.a,edge);
                        float2 runs;
                        float lowland = MeadowReach(freeboard,roots.g,bed.w);
                        float3 patchSlope = MeadowRuns(p,strikeStation,hollow,bed.x,lowland,runs);
                        float pocket = patchSlope.x;
                        float2 breaks = MeadowBreaks(runs,pocket,roots.r,lerp(rootSoil.b,bed.z,edge),bed.y);
                        float4 stand = MeadowStand(runs,pocket,breaks,roots.r,roots.g,bed.y,floorChoice);
                        float grit = lerp(bed.z,rootSoil.b,interior);
                        float4 habit = MeadowHabit(roots.r,grit,_RidgeHeathLook);
                        float sedimentLift = roots.a-.5;
                        float opening = saturate(meadowLight*(1-.74*woods));
                        float shade = saturate(.66*woods+.43*roots.b+.2*(1-opening));
                        float3 growthBed = MeadowGrowth(runs,pocket,roots.r,lerp(rootSoil.b,bed.z,edge),
                                                      bed.y,lowland)*(1-woods);
                        // Read the same hard and soft courses in pasture,
                        // bare stone and cliff. Erosion opens narrow gravel
                        // runs across a slope. Sediment stays in its hollows.
                        RidgeBeds country = RidgeBedding(i.world,landDx,landDy);
                        float stepGrade = smoothstep(.055,.43,length(grade.xz));
                        float exposedBed = stepGrade*(country.resistant-.5);
                        float crust = saturate(.42*grit+.34*bed.z+.47*country.resistant
                                     +.44*stepGrade+.30*(.5-country.lens)-.36*roots.r-.24*woods);
                        float trap = saturate(.22+.45*roots.r+.33*hollow+.49*sedimentLift
                                    +.35*country.parting-.38*crust-.32*exposedBed);
                        float marginWear = 4*traffic*(1-traffic);
                        // Growth belongs to the catchment. A shower wets
                        // the live moss and stems without growing new cover.
                        float hold = saturate(.67*roots.r+.19*shade+.10*habit.y+.31*sedimentLift
                                             +.24*trap-.11*crust);
                        float soak = saturate(hold+.47*_RidgeClimate.y);
                        // Use the measured leaf relief as a height field.
                        // Dry tips stand above the root mat. Sheltered cups
                        // catch humus and moss, exposed shoulders shed it.
                        float4 litter, skin;
                        // Warp the handoff between rigid scans with the stand
                        // rather than letting every patch turn on one grid.
                        // Relief registration and physical scan size stay put.
                        float2 mulchGrid = p+lowland*(runs-.5)*float2(2.71,1.44);
                        GroundBed(_Litter,_LitterResponse,_LitterMetres,p,dx,dy,mulchGrid,litter,skin);
                        float ridge = litter.a-.416;
                        float cavity = .608-skin.z;
                        float spine = ridge-.38*cavity;
                        float copper = smoothstep(.026,.17,litter.r-litter.g);
                        float leaf = smoothstep(-.082,.113,spine+.071*woods+.089*(copper-.5));
                        float shelter = .43*bed.y+.34*hold+.21*shade+.24*sedimentLift-.29*bed.w;
                        float moss = smoothstep(.21,.76,shelter+.34*cavity-.62*ridge-.22*copper);
                        float dry = saturate(.48+.20*opening+.16*habit.x-.56*hold-.26*shade);
                        float straw = smoothstep(.36,.82,dry+.19*habit.z+.57*ridge+.18*copper);
                        // Follow the actual hummocks across the inland
                        // and coastal scans. Where there is no canopy a
                        // rooted sward still covers the soil. Dry flags
                        // break through above the fan, together with the
                        // highest oxidised leaf litter and gravel chips.
                        // Shade conserves moisture but restricts low fans.
                        // Let dry litter and peat break through below crowns.
                        float nurse = .40+.36*hold+.17*bed.y-.08*shade+.21*sedimentLift
                            +.13*habit.y-.25*bed.z-.15*grit-.31*bed.w;
                        // Let the sward close over the high points, and catch
                        // downed needles in lee pockets between exposed roots.
                        nurse += .65*(stand.x-.47)-.26*stand.w-.26*woods-.17*stand.z
                                +.32*(trap-.5)-.31*crust-.18*marginWear;
                        nurse += .35*growthBed.y+.21*growthBed.z-.54*growthBed.x;
                        float basal = smoothstep(.04,.67,nurse+.67*spine-.19*copper);
                        float flag = smoothstep(-.064,.22,spine+.48*(litter.g-.156)+.073*bed.y-.09*copper);
                        float nap = clamp(.62+1.17*spine+1.38*litter.g,.38,1.39);
                        float3 living = GrassMat(hold,.15+.41*flag+.24*bed.y,straw*flag)*nap;
                        // From command height read the mass of cool fans and
                        // the higher straw tips. Let the original ground show
                        // between groups, especially in the drained hollows.
                        float3 fans = MeadowTips(.64,0,.22+.56*flag);
                        float3 hay = MeadowTips(.04,1,.18+.64*flag);
                        living = lerp(living,fans*nap,.81*growthBed.y);
                        living = lerp(living,hay*nap,.85*growthBed.z);
                        living *= 1-.24*_RidgeClimate.y;
                        float3 loam = lerp(float3(.159,.106,.063),float3(.068,.045,.026),soak);
                        float3 fibre = litter.rgb*float3(.77,.82,.92)*(1-.37*soak);
                        float3 cover = lerp(loam,living,max(moss,basal));
                        // Lift moss in cushions at the boundary of duff
                        // and rooted turf. Keep coarse chips, cold hollows
                        // and fallen copper leaves distinct in the same
                        // registered bed, across and outside the parcel rim.
                        float bud = smoothstep(.20,.74,.31*woods+.19*bed.y+.28*roots.a
                            +.26*hold+.18*shade+.38*spine-.39*bed.z-.18*copper);
                        float cushionArea = 1-(1-.78*stand.y)*(1-.34*bud)*(1-.23*moss);
                        float mossBed = cushionArea*(1-.41*stand.w)
                            *(1-.56*bed.w)*(1-.36*straw);
                        float budTop = smoothstep(-.13,.15,spine+.11*litter.g-.07*copper+.14*(pocket-.5));
                        float3 cushion = CushionColour(soak,skin.z);
                        float3 growth = lerp(cushion,float3(.111,.159,.049)*(1-.29*_RidgeClimate.y),
                            budTop*(.37+.46*stand.y));
                        growth *= clamp(.64+1.64*spine+1.28*litter.g,.45,1.38);
                        cover = lerp(cover,growth,mossBed*(1-.74*growthBed.x-.61*growthBed.z));
                        float retention = (.19+.67*stand.z+.14*copper)*(1-.36*basal)*(1-.31*stand.w);
                        float needles = retention*smoothstep(-.073,.12,spine+.12*(copper-.44)+.06*cavity);
                        fibre *= lerp(float3(.70,.65,.54),float3(1.21,1.06,.78),leaf);
                        cover = lerp(cover,fibre,saturate(.26*retention+.87*needles));
                        // At a break in the slope keep the local mineral
                        // substrate. Its intact face, loose grit and embedded
                        // roots share the same fines and erosion inputs.
                        float scour = saturate(.51*bed.z+.43*grit+.56*bed.w-.56*sedimentLift
                            +.16*habit.w-.26*woods-.21*moss);
                        float outcrop = smoothstep(.32,.84,scour-.68*spine+.13*cavity
                                                   +.33*exposedBed+.24*(crust-.44));
                        float weight = soil*(1-traffic)*(1-outcrop);
                        float bedRead = saturate(.43+.26*woods+.21*shade+.33*mossBed
                            +.26*retention+.19*abs(2*leaf-1)-.11*opening);
                        float show = weight*max(bedRead,basal*(.78+.17*flag));
                        float pore = clamp(1-1.24*cavity+.57*ridge-.20*mossBed*(1-budTop),.39,1.38);
                        albedo = lerp(albedo,cover,show)*lerp(1,pore,weight);
                        float3 relief = float3(skin.x,0,skin.y);
                        float3 tilt = relief-grade*dot(grade,relief);
                        // Replace the substrate normal where the fan has
                        // grown over it. Accumulating two independent scans
                        // made the damp carpet read like sharp loose scree.
                        float reliefWeight = (.83+.41*mossBed+.26*leaf-.29*_RidgeClimate.y)*show;
                        n = normalize(lerp(n,grade,show*.76*basal)+tilt*reliefWeight);
                        roughness = lerp(roughness,clamp(skin.w-.11*soak-.22*_RidgeClimate.y,.33,.93),show);

                        // Keep part of the moss and fallen litter visible over
                        // the loam. A gap in the canopy is not a worn path.
                        float rootSoilCover = smoothstep(.13,.69,.70*woods+.41*shade+.23*hold-.19*bed.w);
                        // Hold a connected bed of the actual woodland soil
                        // below mature stands. Eroded windows extend into a
                        // clearing. They cannot create traffic or a road.
                        float rootMat = smoothstep(.18,.78,.39*rootSoilCover+.38*woods+.36*shade
                                      +.29*trap+.19*breaks.x-.29*crust);
                        float catchment = saturate(.086+.32*breaks.x+.27*stand.z+.68*rootMat
                                        +.12*marginWear)*(1-.37*stand.x)*(1-.29*mossBed)*(1-.26*stand.w);
                        catchment = lerp(catchment,.91,growthBed.x*(1-.68*crust));
                        float duff = weight*catchment*(1-.62*needles);
                        UNITY_BRANCH if (duff>.001 && _LoamMetres>0)
                        {
                            float4 peat, fibreBed;
                            GroundBed(_Loam,_LoamResponse,_LoamMetres,p,dx,dy,mulchGrid,peat,fibreBed);
                            float tip = smoothstep(.25,.57,peat.a+.18*(fibreBed.z-.8));
                            float rootTip = smoothstep(.32,.67,peat.a+.28*(peat.r-peat.g)+.19*(fibreBed.z-.8));
                            // Ground024 relief is linear. Use a local height
                            // contest with the litter so pale twigs survive
                            // the boundary while damp soil recedes below it.
                            float duffHeight = .37*tip+.32*rootTip+.38*(fibreBed.z-.8)-.58*spine;
                            float grip = saturate(duff*(.62+.53*rootMat+.25*tip)
                                                +duff*(1-duff)*(duffHeight-.29));
                            float3 humus = peat.rgb*(.30+.48*fibreBed.z+.52*rootTip)*(1-.36*soak);
                            float pores = saturate((.94-fibreBed.z)*2.9+.21*(1-tip));
                            humus *= lerp(float3(.93,.78,.62),float3(.76,.88,.58),hold*rootMat)
                                     *(1-.32*pores);
                            albedo = lerp(albedo,humus,grip);
                            float3 grain = float3(fibreBed.x,0,fibreBed.y);
                            n = normalize(lerp(n,grade+.69*(grain-grade*dot(grade,grain)),grip));
                            roughness = lerp(roughness,max(.34,fibreBed.w+.18*rootTip-.16*soak),grip);
                        }
                        // Tilt the registered scans together over the turf.
                        // Compaction flattens the root relief underneath a path.
                        float2 lean = -patchSlope.yz*rsqrt(1+dot(patchSlope.yz,patchSlope.yz));
                        float3 hill = float3(lean.x,0,lean.y);
                        float rise = weight*(.13+.24*stand.x+.19*mossBed)*(1-.64*stand.w)
                                    *(1-.38*lowland-.48*growthBed.x);
                        n = normalize(n+rise*(hill-grade*dot(grade,hill)));
                        albedo *= 1+weight*(.42*(pocket-.5)+.19*(runs.y-.5))*(1-.72*stand.w)
                                      *(1-.66*lowland);
                        // Only marked traffic supplies the continuous binder.
                        // Broken shoulders take proud chips from the same scan.
                        workedSoil = max(workedSoil,soil*traffic);
                        screeSoil = weight*stand.w;
                        // Only genuine service pressure receives binder.
                        // The fringe and stony slopes receive loose chips.
                        looseEdge = weight*saturate(.58*marginWear+.84*crust*stepGrade
                                  +.48*breaks.x*crust+.29*country.parting*grit-.30*rootMat);
                        screeSoil = max(screeSoil,looseEdge);
                    }
                    UNITY_BRANCH if (_TrackBedMetres>0 && max(workedSoil,screeSoil)>.001)
                    {
                        float4 stones, compacted;
                        GroundBed(_TrackBed,_TrackBedResponse,_TrackBedMetres,
                            i.world.xz,landDx.xz,landDy.xz,i.world.xz,stones,compacted);
                        float crest = smoothstep(.41,.67,stones.a+.17*(compacted.z-.81));
                        // Set loose gravel proud of the weathered court.
                        // Dark wet fines collect in the track, beneath the
                        // stones. Retain the wall shadow and service edge.
                        float chip = smoothstep(.55,.71,stones.a+.47*(stones.g-.062)+.08*(compacted.z-.82));
                        float channels = lerp(.56+.38*crest,.92+.08*crest,saturate(foundation.court.x+contact.z));
                        float inset = saturate(max(channels*workedSoil,screeSoil*(.13+.83*chip)))*resolvedBed;
                        float shoulder = saturate(max(looseEdge,4*workedSoil*(1-workedSoil)));
                        float crown = smoothstep(.36,.78,.58*chip+.39*crest+.39*(compacted.z-.86));
                        inset = saturate(inset + inset*(1-inset)*shoulder*(1.53*crown-.41));
                        float waterFilm = saturate(.66*wetness+(.44+.36*(1-crest))*_RidgeClimate.y);
                        float pressed = workedSoil*(1-.69*shoulder)*(1-crown);
                        float3 dirt = stones.rgb*(.68+.48*compacted.z)*(1-.28*waterFilm)*(1-.49*contact.y);
                        dirt = lerp(dirt,float3(.094,.073,.056)*(.45+.67*compacted.z),
                                    .39*pressed*(1-contact.y)*(1-.58*waterFilm));
                        dirt = lerp(dirt,RockSpall(dirt,RockFormation(i.world.xz),crest),.51*crest);
                        float3 shingle = float3(.34,.31,.244)*(.55+.5*compacted.z)*(1-.47*waterFilm);
                        dirt = lerp(dirt,shingle,chip*(.19+.63*screeSoil)*(1-contact.y));
                        // Bind fines under the wheels, leave embedded stone
                        // and gravel proud to either side. Modulate the scan
                        // here so it cannot erase the measured loading runs.
                        float press=foundation.court.z*(1-.38*chip);
                        float lip=foundation.court.y*foundation.court.w;
                        float gravel=saturate(.52*lip+.38*foundation.court.w*chip)*(1-.84*press);
                        float3 fines=stones.rgb*float3(.75,.61,.49)*(.49+.62*compacted.z)
                                    *(1-.43*waterFilm)*(1-.49*contact.y);
                        dirt=lerp(dirt,shingle*(.73+.56*crest),gravel);
                        dirt=lerp(dirt,fines,press)*(1-press*(.46+.16*waterFilm));
                        albedo = lerp(albedo,dirt,inset);
                        float3 grain = float3(compacted.x,0,compacted.y);
                        n = normalize(lerp(n,grade+(.56+.27*lip-.27*press)*(grain-grade*dot(grade,grain)),inset));
                        roughness = lerp(roughness,max(.15,compacted.w-.27*waterFilm-.16*press
                                                     -.12*pressed+.043*crown),inset);
                    }
                }

                // Observed tracks and burns compact the finished surface.
                RidgeSurfaceWear(i,soilUV,gx,gy,wetness,albedo,roughness);

                // Resolve the waterline after the meadow composite and exposed
                // stone. The bank carries surveyed freeboard. A crossing into
                // the inland height grid must meet it at the same public tide.
                float fines = 0;
                UNITY_BRANCH if (_FlushDeck > .5 && (terrace || meadowVertex || divideGrid) &&
                    (freeboard < 1.62 || _RidgeClimate.y > .001))
                {
                    // Match the native aerial wash and chipped aggregate in
                    // BankGravel. Use explicit footprints across both branches.
                    float2 p = mul(WashAxes,i.world.xz);
                    float2 sx = mul(WashAxes,landDx.xz), sy = mul(WashAxes,landDy.xz);
                    float deposit = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,
                        p/_SoilMetres,sx/_SoilMetres,sy/_SoilMetres).r;
                    float grit = SAMPLE_TEXTURE2D_GRAD(_AsphaltHeight,sampler_Stone,
                        p/_AsphaltMetres,sx/_AsphaltMetres,sy/_AsphaltMetres).r;
                    float hollow = saturate(.45+3.5*(.41-deposit)+2.6*(.32-grit));
                    float3 bankUp = normalize(i.normal);
                    float incline = saturate(length(bankUp.xz)/max(.28,bankUp.y));
                    float grains = smoothstep(.21,.48,grit);
                    // Use the same depositional fan above and under water.
                    // Leave the public landing and worked contact alone.
                    float3 sorting = 0;
                    UNITY_BRANCH if (freeboard<1.62 && freeboard> -2.5)
                        sorting = MarshSorting(i.world.xz,SiltTongue(i.world.xz),RidgeStudyAt(i.world.xz,3));
                    float2 limits = MarshShore(sorting,incline,hollow,grains);
                    float cleared = saturate(max(contact.x+contact.z,foundation.landing.w+foundation.service.z));
                    float face = smoothstep(.26,.84,bankUp.y);
                    float wrackEdge = .14+.26*sorting.x+.12*grains;
                    float shore = (1-smoothstep(wrackEdge*limits.x,limits.x,freeboard))*(1-cleared);
                    float strand = shore*face;
                    float damp = 1-smoothstep(.012,limits.y,freeboard);
                    float film = damp*smoothstep(.25,.82,hollow+.19*(1-grains)+.34*sorting.z);
                    float looseShingle = 0;
                    float3 beachNormal = bankUp;
                    float beachFinish = .65;
                    // Actual sand and broken aggregate stay legible between
                    // wavelets. Let dark scum collect in the sheltered slots.
                    UNITY_BRANCH if (strand>0)
                    {
                        float3 sand = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,
                            p/_SoilMetres,sx/_SoilMetres,sy/_SoilMetres).rgb;
                        float3 cobble = SAMPLE_TEXTURE2D_GRAD(_Asphalt,sampler_Stone,
                            p/_AsphaltMetres,sx/_AsphaltMetres,sy/_AsphaltMetres).rgb;
                        float salt = saturate(.11+.58*sorting.x+.24*sorting.y+.27*(deposit-.34));
                        float lag = smoothstep(.14,.87,.69*grains+.51*sorting.y+.21*(1-hollow)-.24*sorting.x);
                        float3 washed = sand*lerp(float3(.77,.65,.52),float3(1.46,1.22,.93),salt);
                        // Keep the loose, medium-scale stones on the
                        // emerged fans. The fine aerial layer spans the tide.
                        float3 pebbles = cobble*float3(1.42,1.28,1.04)+.25*washed;
                        // Roll loose chips from the approach into washed
                        // fans in the same metre frame. Trapped silt covers
                        // small chips first. No path, standing water or
                        // planar gravel stamp down a steep exposed face.
                        float apron = smoothstep(.56,.91,bankUp.y)*smoothstep(-.68,-.05,freeboard);
                        float fan = saturate(sorting.x+.51*sorting.y-.44*sorting.z)*apron;
                        UNITY_BRANCH if (_TrackBedMetres>0 && fan>.001)
                        {
                            float4 shingle, bed;
                            GroundBed(_TrackBed,_TrackBedResponse,_TrackBedMetres,
                                i.world.xz,landDx.xz,landDy.xz,i.world.xz,shingle,bed);
                            float chips = smoothstep(.48,.685,shingle.a+.53*(shingle.g-.062)
                                                    +.12*(bed.z-.86)-.047*sorting.z);
                            float washedOut = fan*(.24+.76*chips);
                            float3 clast = shingle.rgb*(.81+.63*chips)*(.48+.64*bed.z);
                            pebbles = lerp(pebbles,clast,washedOut);
                            lag = saturate(lag+fan*(.77*chips-.14));
                            looseShingle = lag*washedOut;
                            float3 grain = float3(bed.x,0,bed.y)*(.43+.35*chips);
                            beachNormal = normalize(bankUp+grain-bankUp*dot(grain,bankUp));
                            beachFinish = max(.28,bed.w-.35*damp-.08*sorting.y);
                        }
                        float3 bar = lerp(washed,pebbles,lag);
                        if (_Cultivated>.5) bar = RockSpall(bar,RockFormation(i.world.xz),grains*lag);
                        float trapped = sorting.z*damp*(1-lag);
                        bar *= lerp(float3(1,1,1),float3(.52,.69,.38),trapped);
                        albedo = lerp(albedo,bar*(1-.34*damp),strand);
                    }
                    // Wet aggregate retains most of its relief. Narrow
                    // glints belong to small pools between the chips.
                    float bedFinish = lerp(.54+.15*grains-.16*film,beachFinish,looseShingle);
                    roughness = lerp(roughness,bedFinish,strand);
                    UNITY_BRANCH if (strand>0 && freeboard>-.36)
                    {
                        float2 coarse = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_SoilBump,sampler_Stone,
                            p/_SoilMetres,sx/_SoilMetres,sy/_SoilMetres)).xy;
                        float2 fine = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_AsphaltBump,sampler_Stone,
                            p/_AsphaltMetres,sx/_AsphaltMetres,sy/_AsphaltMetres)).xy;
                        float2 tilt = mul(.51*coarse+(.41+.29*grains)*fine,WashAxes);
                        float3 bias = float3(tilt.x,0,tilt.y)*(1-.43*film);
                        float3 pebble = normalize(bankUp+bias-bankUp*dot(bankUp,bias));
                        pebble = normalize(lerp(pebble,beachNormal,looseShingle));
                        n = normalize(lerp(n,pebble,strand*smoothstep(-.36,-.075,freeboard)));
                    }
                    dryGround *= 1-strand;
                    if (meadowVertex || divideGrid) tidalImmersion = SubmergedStone(-freeboard,roughness);
                    wetness = max(wetness,strand*(1-tidalImmersion)*(.18+.28*damp+.35*film));
                    // Keep boulders, landings and the saturated bed distinct.
                    float porous = terrace ? smoothstep(.42,.70,roughness) : dryGround;
                    fines = porous*face*hollow*(1-grains)*(1-shore);
                }
                float rainTip = 0;
                UNITY_BRANCH if (_RidgeClimate.y > .001 && _Surface < 2.5 && _FlushDeck > .5)
                {
                    float top = smoothstep(.56,.96,i.normal.y);
                    // Suppress a second rain film and drop impact on the
                    // submerged tidal bank. Keep exposed paving and roofs.
                    float skyAccess = RidgeOpenSky(i.world) * (1-tidalImmersion);
                    float waterAccess = courtExposure < 0 ? skyAccess : courtExposure;
                    float liquid = 1-RidgeColdBelt(i.world.y);
                    float coat = top * waterAccess * _RidgeClimate.y * liquid;
                    // Silt drinks the first water. Only the lowest material
                    // becomes glossy, then breaks up again as the film dries.
                    float mud = saturate(1.84*coat*fines);
                    albedo = lerp(albedo,float3(.081,.044,.023)*(.71+.53*(1-fines)),mud*.83);
                    roughness = lerp(roughness,.58-.27*mud,mud);
                    float paved = max(step(1.5,_Surface),smoothstep(.04,.48,wetness));
                    paved = max(paved,mud*mud)*liquid;
                    if (weatherGrain >= 0)
                        wetness = max(wetness,RidgeWeatherCoat(i.world.y,i.normal.y,waterAccess,
                            weatherGrain,0,albedo,metal,roughness));
                    float film = weatherGrain >= 0 ? 0 : coat * lerp(.12,.82,paved);
                    float stillWet = wetness;
                    albedo *= 1-.22*film*(1-stillWet);
                    // A slanted or pitted substrate breaks up a water film.
                    // The sheltered and submerged fractions are unchanged.
                    float tilt = saturate(4*(1-dot(n,normalize(i.normal))));
                    float width = lerp(.13,.43,saturate(roughness*roughness+tilt));
                    float wetWidth = lerp(.195,width,RidgeTransport().z);
                    roughness = lerp(roughness,min(roughness,wetWidth),film);
                    wetness = max(wetness,film);
                    UNITY_BRANCH if (_RainDetail > 0 && _RidgeClimate.x > 0 && paved > .1)
                    {
                        float pixel = max(length(ddx(i.world.xz)),length(ddy(i.world.xz)));
                        float3 rain = RidgeRainContact(i.world,_ValleySeconds,pixel) * (top * skyAccess * _RidgeClimate.y) * paved;
                        n = normalize(n + float3(rain.x,0,rain.y)*.145);
                        rainTip = rain.z;
                    }
                }
                RidgeScar(i.local,_RidgeScar,_RidgeLoss,albedo,metal,roughness);
                UNITY_BRANCH if (_BrokenSupport.w>0)
                {
                    float4 finish=FailedFitting(i,n);
                    // Keep the underlying paint and hardware at the ends.
                    float3 oxidized=lerp(float3(.032,.038,.042),float3(.14,.115,.084),finish.y);
                    float3 alloy=lerp(oxidized,float3(.68,.65,.54),finish.z);
                    albedo=lerp(albedo,alloy,finish.x)*(1-.94*finish.w);
                    roughness=lerp(roughness,lerp(.88,.32,finish.z),finish.x);
                    metal=lerp(metal,lerp(.13,.83,finish.z),finish.x);
                }
                float4 coord = TransformWorldToShadowCoord(i.world, false);
                Light sun = GetMainLight(coord, true, false);
                sun.color *= RidgeSunWindow(i.world,sun.direction);
                float keyFade = GetMainLightShadowFade(i.world);
                float shadow = lerp(sun.shadowAttenuation, 1, keyFade);
                float skyVisibility = _FlushDeck > .5 ? RidgeLocalSky(i.world,SafeNormalize(i.normal),sun.direction,keyFade) : 1;
                float diffuseVisibility = skyVisibility;
                float3 ambient = ValleyAmbient(n);
                bool wooded = FirBark(i.edges.w) || (BarkBand(i.color.a) && i.edges.z<-.5);
                bool canopySpray = HasSpray(i.edges);
                if (_ValleySun.w > .5)
                {
                    ambient = RidgeDome(ambient,n,sun.color,sun.direction,shadow,1-tidalImmersion);
                    if (HasSpray(i.edges))
                    {
                        float3 opposite = RidgeDome(ValleyAmbient(-n),-n,sun.color,sun.direction,shadow,1);
                        ambient += RidgeLeafDiffuse(opposite,i.edges.z,i.edges.w);
                    }
                    if (canopySpray || wooded)
                    {
                        float branchReach = canopySpray ? RidgeLeafSpan(i.edges.z,i.edges.w)
                                                        : smoothstep(.04,.92,i.edges.x);
                        float3 bounce = RidgeWoodReturn(sun.color,sun.direction,n,skyVisibility,
                            canopySpray ? 1 : 0,branchReach);
                        ambient += bounce*(1-.31*_RidgeGroveStudy.z);
                    }
                    // A meadow and its supporting bank share a surveyed
                    // horizon, independent of the soil and litter masks.
                    bool bankSurface = _Surface == 1 && (meadowVertex ||
                        (abs(i.edges.w-21)<.1 && i.edges.z>0));
                    if (_FlushDeck>.5 && bankSurface)
                    {
                        UNITY_BRANCH if (meadowVertex)
                        {
                            float2 scale = rcp(max(1,_BankArea.zw));
                            float2 uvBank = (i.world.xz-_BankArea.xy)*scale;
                            float ridge = SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,
                                uvBank,landDx.xz*scale,landDy.xz*scale).b;
                            bankHorizon = RidgeHorizonSpan(i.world.xz,_BankArea)*ridge;
                        }
                        // A surveyed rise can already appear in the light
                        // map. Use the stronger obstruction for diffuse sky.
                        diffuseVisibility = min(skyVisibility,1-bankHorizon);
                        ambient += RidgeBankReturn(sun.color,sun.direction,n,bankHorizon)*(1-tidalImmersion);
                    }
                    // Keep the original specular and directional apertures.
                    skyVisibility *= terrainOpen;
                }
                // Cool reflected sky under the span, warm indirect road light
                // on the structure above. Both use the animated surface normal.
                float openSky = RidgeSkyFill(i.world,n);
                ambient *= openSky;
                ambient *= RidgeDiffuseAccess(diffuseVisibility,albedo,metal);
                // The rescue scene and crafted equipment retain their own
                // return. No world-axis fill under the landscape or foliage.
                if (_ValleySun.w <= .5 || (_Surface == 2 && !(canopySpray || wooded)))
                {
                    float facingGround = saturate(.52-.52*n.y);
                    float pool = (1-smoothstep(7,12,abs(i.world.x)))*(1-smoothstep(-1.7,2.5,i.world.y));
                    ambient += facingGround * lerp(float3(.115,.077,.039),float3(.049,.154,.164),pool);
                }
                // The old stone lookup dimmed stationary geometry but
                // left moving units in full sun. Keep the rescue rig only.
                if (_ValleySun.w > .5)
                {
                    sun.shadowAttenuation = shadow;
                    sun.color *= RidgeBeam();
                }
                else
                {
                    float2 cloud = i.world.xz * .0032 + float2(_ValleySeconds * .00085, 0);
                    float shade = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, cloud).r;
                    float lightWell = smoothstep(.074,.20,shade+.078*exp(-.0018*dot(i.world.xz,i.world.xz)));
                    sun.shadowAttenuation = shadow * lerp(.55,1,lightWell);
                }
                float3 dx = ddx(n), dy = ddy(n);
                float variance = min(.091,.145*(dot(dx,dx)+dot(dy,dy)));
                float nv = dot(n,v);
                float rockSky = 1;
                // Close-packed chips remain rough through the film at
                // the wet foot. A single cut face may have zero normal
                // derivatives even when broken into many wet facets.
                // Keep the river, submerged bed, strand and paving intact.
                if (_Surface==1 && _FlushDeck>.5 && abs(i.edges.w-21)<.1 && i.edges.y<.5)
                {
                    float plate = (1-smoothstep(.035,.36,i.edges.x))*(1-tidalImmersion);
                    float fractured = saturate(3*(1-dot(n,normalize(i.normal))));
                    float glaze = 1-smoothstep(.29,.58,roughness);
                    variance += plate*glaze*(.062+.083*fractured);
                    rockSky = lerp(1,RidgeProjectedVisibility(saturate(nv),.28+.34*fractured),plate);
                }
                roughness = sqrt(saturate(roughness*roughness+variance));
                BRDFData finish = InitializeBRDFData(albedo, metal, 0, 1-roughness, 1, false, false);
                float fresnel = HasSpray(i.edges) ? RidgeLeafFresnel(nv) : Pow4(1 - saturate(nv));
                fresnel *= rockSky;
                float3 ray = reflect(-v,n);
                float3 env = Dusk(ray, 7 * roughness * (1.7 - .7 * roughness));
                if (_ValleySun.w > .5)
                    env *= RidgeSkySpecular(skyVisibility * openSky,roughness,ray.y);
                // Match the neighbouring panes only on tagged paving and
                // smooth wet road or deck films. Leave turf and dry grit alone.
                bool slab = _Surface == 2 && i.color.a > .006 && i.color.a < .010;
                float wetRoad = smoothstep(.35,.70,wetness) * (1-smoothstep(.28,.46,roughness))
                              * smoothstep(.83,.96,n.y);
                UNITY_BRANCH
                if (_FlushDeck > .5 && wetness > .02 && (slab || wetRoad > .001))
                {
                    float3 localSky = RidgeReflection(ray,i.world,GetNormalizedScreenSpaceUV(i.clip),roughness,env);
                    // Roll off only the bright tail of the reflected HDR sky
                    // on stone. Direct lamp highlights retain their full range.
                    float peak = max(0,Luminance(localSky)-.8);
                    localSky *= rcp(1+.38*peak);
                    env = lerp(env,localSky,slab ? .14+.77*wetness*wetness : .68*wetRoad);
                }
                if (_RidgeEquipment > .5)
                {
                    float3 returnSky = RidgeEquipmentSky(albedo,n.y,emission,openSky*skyVisibility);
                    ambient = RidgeEquipmentDiffuse(ambient,returnSky,metal);
                    env = RidgeEquipmentReflection(env,returnSky,ray.y);
                }
                float3 lit = EnvironmentBRDF(finish, ambient, env, fresnel);
                lit += LightingPhysicallyBased(finish, sun, n, v, true, false);
                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = i.world;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.clip);
                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
                    // RidgeField's only extra directional represents broad
                    // bank bounce. As on the river, keep its diffuse fill
                    // without reflecting a second sun off wet surfaces.
                    lamp.color *= skyVisibility;
                    lit += LightingPhysicallyBased(finish, lamp, n, v, _FlushDeck < .5, false);
                }
                #endif
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
                    if (lamp.distanceAttenuation > .0001)
                        lit += LightingPhysicallyBased(finish, lamp, n, v, true, false);
                LIGHT_LOOP_END
                #endif
                if (HasSpray(i.edges))
                    lit += RidgeLeafLight(albedo,n,v,sun.direction,sun.color,shadow,i.edges.z,i.edges.w)
                        *GroveThrough(n,v,sun.direction,i.edges.zw);
                else if (_Surface > 2.5 && _ValleySun.w <= .5)
                    lit += albedo * sun.color * (.09 + .51 * pow(saturate(dot(-v,sun.direction)), 5)) * shadow;
                float red = saturate((i.color.r - i.color.g - .91) * 16);
                float signal = 5.3 + red * (.86 * sin(8 * _ValleySeconds) - .42);
                // Warm amber diffusers, including the lower-power shop trim.
                if (_CourtFinish > .5 && emission > .99)
                    lit = i.color.rgb * float3(8.8,4.3,2.25);
                else
                    lit = lerp(lit, i.color.rgb * signal, emission);
                lit += guideLight + float3(.64,.77,.94) * rainTip;
                return half4(AerialPerspective(lit, i.world, v, _FlushDeck), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local_vertex _ CROSSING_PLANT_INDIRECT
            #pragma target 4.5 CROSSING_PLANT_INDIRECT
            #pragma vertex ShadowVertex
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma fragment ShadowFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            Varying ShadowVertex(Input v)
            {
                Varying o = DepthVertex(v);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDir = SafeNormalize(_LightPosition - o.world);
                #else
                    float3 lightDir = _LightDirection;
                #endif
                // Retain the original full precision on every untouched material.
                #if defined(CROSSING_PLANT_INDIRECT)
                    float3 normalWS = _RidgeLoss > 0 && _RidgeScar.w != 0
                        ? (float3)o.normal : PlantNormal(PlantIndex(v.plantInstance), v.normal);
                #else
                    float3 normalWS = _RidgeLoss > 0 && _RidgeScar.w != 0
                        ? (float3)o.normal : TransformObjectToWorldNormal(v.normal);
                #endif
                float3 biased = ApplyShadowBias(o.world, normalWS, lightDir);
                o.clip = ApplyShadowClamping(TransformWorldToHClip(biased));
                return o;
            }
            half4 ShadowFragment(Varying i) : SV_Target
            {
                RidgeCutGround(i.world);
                SizeBranch(i);
                if (HasSpray(i.edges)) SprayColor(i.edges,i.local.xz);
                return 0;
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local_vertex _ CROSSING_PLANT_INDIRECT
            #pragma target 4.5 CROSSING_PLANT_INDIRECT
            #pragma vertex DepthVertex
            #pragma fragment DepthFragment

            half DepthFragment(Varying i) : SV_Target
            {
                RidgeCutGround(i.world);
                RidgeAperture(i.world);
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z, i.foreground);
                SizeBranch(i);
                if (HasSpray(i.edges)) SprayColor(i.edges,i.local.xz);
                return i.clip.z;
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local_vertex _ CROSSING_PLANT_INDIRECT
            #pragma target 4.5 CROSSING_PLANT_INDIRECT
            #pragma vertex DepthVertex
            #pragma fragment NormalsFragment
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"

            void NormalsFragment(Varying i, out half4 normalWS : SV_Target0
                #ifdef _WRITE_RENDERING_LAYERS
                    , out uint renderingLayers : SV_Target1
                #endif
            )
            {
                RidgeCutGround(i.world);
                RidgeAperture(i.world);
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z, i.foreground);
                SizeBranch(i);
                float3 n = normalize(i.normal);
                if (HasSpray(i.edges))
                {
                    SprayColor(i.edges,i.local.xz);
                    n = SprayNormal(i);
                }
                UNITY_BRANCH if (_BrokenSupport.w>0) FailedFitting(i,n);
                normalWS = half4(PackNormalWSToTexture(n),0);
                #ifdef _WRITE_RENDERING_LAYERS
                    renderingLayers = EncodeMeshRenderingLayer();
                #endif
            }
            ENDHLSL
        }

        // Used once after a public survey change. No camera,
        // contacts, weather, lights or scene colour participate in this pass.
        Pass
        {
            Name "ParcelSurvey"
            Tags { "LightMode"="CrossingParcelSurvey" }
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SurveyVertex
            #pragma fragment SurveyFragment

            struct SurveyPoint
            {
                float4 clip : SV_POSITION;
                float2 world : TEXCOORD0;
                float4 edges : TEXCOORD1;
                float4 support : TEXCOORD2;
                float meadowLight : TEXCOORD3;
            };

            SurveyPoint SurveyVertex(Input v)
            {
                SurveyPoint o;
                o.world = v.local.xz;
                o.edges = v.edges;
                o.support = float4(v.normal,v.local.y);
                o.meadowLight = v.color.a;
                float2 uv = (o.world+_RouteExtent.zw)/ParcelExtent();
                o.clip = float4(uv*2-1,.5,1);
                #if UNITY_UV_STARTS_AT_TOP
                    o.clip.y = -o.clip.y;
                #endif
                return o;
            }

            void SurveyFragment(SurveyPoint i, out float4 color : SV_Target0, out float4 relief : SV_Target1)
            {
                float2 outside = FieldOutside(i.world);
                float margin = FieldMargin(outside,i.edges.w);
                if (i.edges.w >= -.5 || i.edges.w < -3.5 || margin >= 0) discard;
                float fringe = FieldFringe(i.world,outside.x,i.support.w-_SurveyWater);
                FieldLayer land = FieldMaterial(i.world,i.edges,margin,fringe,float3(1,1,1),
                    FieldCover(i.support.w,i.support.xyz),i.edges.w>-2.5 ? i.meadowLight : 0);
                color = float4(land.color,1);
                relief = float4(SlopeOrigin+.8*land.slope,land.wet,land.dry);
            }
            ENDHLSL
        }
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode"="MotionVectors" }
            ZWrite On ColorMask RG
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local_vertex _ CROSSING_PLANT_INDIRECT
            #pragma target 4.5 CROSSING_PLANT_INDIRECT
            #pragma vertex RoleMotion
            #pragma fragment RoleVelocity
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

            // Only the primary rigid batch owns per-sighting history. Other
            // renderers retain URP's camera reprojection, including pooled
            // prefabs, wind-driven cards and indirect or resident draws.
            #if defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                #define RIDGE_ROLE_INSTANCED
                UNITY_INSTANCING_BUFFER_START(RoleHistory)
                    UNITY_DEFINE_INSTANCED_PROP(float, _RidgeRoleHistory)
                UNITY_INSTANCING_BUFFER_END(RoleHistory)
            #endif

            struct RoleSample
            {
                float4 positionCS : SV_POSITION;
                float4 currentCS : TEXCOORD0;
                float4 previousCS : TEXCOORD1;
                float3 world : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            RoleSample RoleMotion(Input v)
            {
                RoleSample o = (RoleSample)0;
                o.positionCS = float4(0,0,0,-1);
                #if defined(RIDGE_ROLE_INSTANCED)
                    UNITY_SETUP_INSTANCE_ID(v);
                    float state = UNITY_ACCESS_INSTANCED_PROP(RoleHistory, _RidgeRoleHistory);
                    if (state != 1 && state != -1) return o;
                    if (_Surface != 2 || _FlushDeck <= .5 || _RidgeEquipment <= .5) return o;
                    UNITY_TRANSFER_INSTANCE_ID(v,o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                    Varying pose = DepthVertex(v);
                    o.positionCS = pose.clip;
                    o.world = pose.world;
                    o.currentCS = mul(_NonJitteredViewProjMatrix,float4(pose.world,1));
                    // A cut must suppress camera motion too. A damaged skin
                    // requires a previous deformation before it can opt in.
                    o.previousCS = o.currentCS;
                    if (state == 1 && _RidgeScar.w == 0 && _RidgeLoss == 0)
                        o.previousCS = mul(_PrevViewProjMatrix,mul(UNITY_PREV_MATRIX_M,float4(v.local,1)));
                #endif
                return o;
            }

            float4 RoleVelocity(RoleSample i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                // Surface 2 is opaque equipment. Only surface 3 has spray alpha.
                RidgeCutGround(i.world);
                RidgeAperture(i.world);
                if (i.previousCS.w <= 0) return 0;
                return float4(CalcNdcMotionVectorFromCsPositions(i.currentCS,i.previousCS),0,0);
            }
            ENDHLSL
        }
    }
}
