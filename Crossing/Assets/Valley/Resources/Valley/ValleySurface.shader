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
        _RouteMap("Surveyed road distance", 2D) = "white" {}
        _Parcels("Field edges and loading marks", 2D) = "black" {}
        [HideInInspector] _Habitat("Water, drainage, stone and roots", 2D) = "black" {}
        [HideInInspector] _BankFloor("Bank hollows and old stands", 2D) = "black" {}
        [HideInInspector] _Litter("Forest pigment and relief", 2D) = "black" {}
        [HideInInspector] _LitterResponse("Forest cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _LitterMetres("Public woodland repeat (m)", Float) = 0
        [HideInInspector] _Ballast("Worn gravel and relief", 2D) = "black" {}
        [HideInInspector] _BallastResponse("Gravel cavities, normal Y, roughness, normal X", 2D) = "gray" {}
        [HideInInspector] _BallastMetres("Public aggregate repeat (m)", Float) = 0
        [HideInInspector] _StoneHeight("Rock Face 03 height", 2D) = "gray" {}
        [HideInInspector] _SoilHeight("Rocky Terrain 02 height", 2D) = "gray" {}
        [HideInInspector] _AsphaltHeight("Worn Asphalt height", 2D) = "gray" {}
        [HideInInspector] _StoneMetres("Rock Face 03 repeat (m)", Float) = 2.7
        [HideInInspector] _SoilMetres("Rocky Terrain 02 repeat (m)", Float) = 90
        [HideInInspector] _AsphaltMetres("Worn Asphalt repeat (m)", Float) = 2
        [HideInInspector] _BankAxes("Bed strike and cross-strike in radial Z", Vector) = (1,0,0,-1)
        [HideInInspector] _BankArea("Bank minimum and extent in metres", Vector) = (0,0,0,0)
        [HideInInspector] _ParcelTint("Public ground colour and coverage", 2D) = "black" {}
        [HideInInspector] _ParcelRelief("Public slopes, film and grass", 2D) = "black" {}
        [HideInInspector] _ParcelLod("Ground texel pitch in metres", Float) = 0
        _Canopy("Mixed crop leaves and stubble", 2D) = "gray" {}
        _CanopyMix("Crop canopy detail", Range(0,1)) = 0
        _Cultivated("Worked ground", Float) = 0
        [HideInInspector] _EstuarySoil("Surveyed estuary catchment", Float) = 0
        [HideInInspector] _ServiceWidths("Service half widths and taper interval (m)", Vector) = (0,0,0,1)
        [HideInInspector] _ServiceTaper("Service half width reduction (m)", Float) = 0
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
        [HideInInspector] _WardDriveWest("Observed west entrances", Vector) = (0,0,0,0)
        [HideInInspector] _WardDriveEast("Observed east entrances", Vector) = (0,0,0,0)
        [HideInInspector] _WardDriveSize("Entrance half width and minimum reach", Vector) = (0,0,0,0)
        [HideInInspector] _WardDriveEnds("Observed side and receiving lane reaches", Vector) = (0,0,0,0)
        [HideInInspector] _WardDriveBends("Observed side and receiving lane offsets", Vector) = (0,0,0,0)
        _HighBank("Upper reach centre, half width and bearing edges", Vector) = (0,0,0,0)
        _LowBanks("Lower reach centres and half widths", Vector) = (0,0,0,0)
        _BypassZ("Surveyed bypass station", Float) = 26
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
                #if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                #endif
            };

            CBUFFER_START(UnityPerMaterial)
                float _Surface, _FlushDeck, _BypassZ, _Cultivated;
                float4 _RouteExtent, _ShelfBays, _ShelfLanes, _WorksPlan;
                float4 _HighBank, _LowBanks, _LandscapeRim;
                float4 _BankArea, _BankAxes;
                float _StoneMetres, _SoilMetres, _AsphaltMetres, _LitterMetres;
                float _BallastMetres, _EstuarySoil, _ServiceTaper;
                float4 _ServiceWidths;
                float4 _FieldCuts, _Drill;
                float _PlantingPhase, _ParcelLod;
                float4 _FootingGrid, _FootingShape;
                float4 _WearGrid;
                float4 _WardDriveWest, _WardDriveEast, _WardDriveSize, _WardDriveEnds, _WardDriveBends;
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

            float _ValleyQuality, _ValleySeconds, _ValleyCollapse;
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

            bool BarkBand(float alpha)
            {
                return _Surface == 2 && _FlushDeck > .5 && alpha >= .0105 && alpha <= .013;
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
                #if defined(CROSSING_PLANT_INDIRECT)
                    o.normal = PlantNormal(plantIndex, v.normal);
                #else
                    o.normal = TransformObjectToWorldNormal(v.normal);
                #endif
                o.color = v.color;
                o.edges = v.edges;
                // Only a tagged field-works vertex denotes a limb. Equipment
                // reuses byte 3 and interpolated lights cross it between vertices.
                // Limbs have no panel edge distances. Mark their spare lane here.
                if (_RidgeEquipment < .5 && BarkBand(v.color.a)) o.edges.z = -1;
                if (forward && FirBark(v.edges.w))
                {
                    // No wind, UV or emission payload on wood. Rigid tree
                    // meshes occupy a unit frame. Carry the three planted
                    // axis lengths in these spare lanes for grain in metres.
                    if (any(v.edges.xyz != 0) || v.color.a != 0 || v.edges.w != 3)
                        o.edges.w = 0;
                    else
                    {
                        #if defined(CROSSING_PLANT_INDIRECT)
                            PlantPose axes = _PlantPoses[plantIndex];
                            o.edges.xyz = float3(length(axes.right.xyz),length(axes.up.xyz),length(axes.forward.xyz));
                        #else
                            float4x4 axes = GetObjectToWorldMatrix();
                            o.edges.xyz = float3(length(axes._m00_m10_m20),length(axes._m01_m11_m21),length(axes._m02_m12_m22));
                        #endif
                    }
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

            half3 SprayColor(float4 edges)
            {
                float2 uv = SprayUV(edges);
                half4 texel;
                UNITY_BRANCH if (edges.w > 3.5)
                    texel = SAMPLE_TEXTURE2D(_FrondMap, sampler_BranchMap, uv);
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
            float3 SprayNormal(Varying i)
            {
                float3 n = normalize(normalize(i.normal) + float3(0,.18,0));
                float2 uv = SprayUV(i.edges);
                float3 bump;
                UNITY_BRANCH if (i.edges.w > 3.5)
                    bump = UnpackNormal(SAMPLE_TEXTURE2D(_FrondBump, sampler_BranchMap, uv));
                else
                    bump = UnpackNormal(SAMPLE_TEXTURE2D(_BranchBump, sampler_BranchMap, uv));
                return Relief(i.world, i.edges.yz, n, bump, .52);
            }
            // Shared by the live surface and the public colour pass.
            #include "RidgeWeather.hlsl"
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
            TEXTURE2D(_RouteMap);
            TEXTURE2D(_Parcels); SAMPLER(sampler_Parcels);
            TEXTURE2D(_Habitat);
            TEXTURE2D(_BankFloor);
            TEXTURE2D(_Litter); TEXTURE2D(_LitterResponse);
            TEXTURE2D(_Ballast); TEXTURE2D(_BallastResponse);
            TEXTURE2D(_ParcelTint);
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

            // A single public R8 survey covers the shelf and the dry coastal
            // approaches. It has no mip chain, even on the longest board.
            float RoadNorth(float z)
            {
                return _EstuarySoil>.5 ? smoothstep(0,max(.001,_BypassZ),z) : step(.5*_BypassZ,z);
            }

            float ServiceRoadHalfWidth(float2 p,float north)
            {
                return lerp(_ServiceWidths.x,_ServiceWidths.y,north)
                    -_ServiceTaper*smoothstep(_ServiceWidths.z,_ServiceWidths.w,abs(p.x));
            }

            float SurveyRoad(float2 p, float north, out float halfWidth)
            {
                halfWidth = ServiceRoadHalfWidth(p,north);
                float2 uv = (p + _RouteExtent.zw)/_RouteExtent.xy;
                return SAMPLE_TEXTURE2D_LOD(_RouteMap,sampler_Verge,uv,0).r*8;
            }

            static const float WheelOffset = .81;
            float WheelWear(float road, float rubble, float drift, float edge)
            {
                float skid = abs(road-WheelOffset+rubble*.24+drift*.19);
                return 1-smoothstep(.07,.32+min(.16,edge*.48),skid);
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
                // Offset the optical grain only. Bound the grazing offset
                // and fade it when an entire crevice lies inside a pixel.
                float survey = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,uv,gx,gy).r;
                float visible = 1-smoothstep(.012,.058,max(length(gx),length(gy)));
                float dip = .42+abs(dot(view,cross(a,b)));
                uv += BankProject(view,a,b)*(.082*(survey-.57)*visible/dip);
                float2 slope = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,uv,gx,gy)).xy;
                layer.tilt += (a*slope.x+b*slope.y)*weight;
                layer.height += SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,uv,gx,gy).r*weight;
                layer.pigment += SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,uv,gx,gy).rgb*weight;
                layer.roughness += SAMPLE_TEXTURE2D_GRAD(_StoneRough,sampler_Stone,uv,gx,gy).r*weight;
            }

            // Old growth follows the face of the substrate. Keep this
            // stationary through lighting changes, harvest and seat swaps.
            // The two colours bracket the dry fern bed and sheltered turf.
            float3 CushionColour(float shelter,float textureValue)
            {
                float3 tips = lerp(float3(.112,.120,.040),float3(.060,.105,.022),saturate(shelter));
                return tips*(.48+.77*saturate(textureValue))*(1-.33*_RidgeClimate.y);
            }

            BankLayer BankShale(float3 p,float3 dx,float3 dy,float3 grade,float3 view,float2 strike,float2 crossBed)
            {
                float3 a = float3(strike.x,0,strike.y), b = float3(crossBed.x,0,crossBed.y);
                float3 up = float3(0,1,0);
                float3 fraction = float3(grade.y,dot(grade,b),dot(grade,a));
                fraction *= fraction;
                fraction *= fraction;
                fraction /= max(.001,fraction.x+fraction.y+fraction.z);
                BankLayer bed = (BankLayer)0;
                BankPlane(bed,fraction.x,a,b,p,dx,dy,view);
                BankPlane(bed,fraction.y,a,up,p,dx,dy,view);
                BankPlane(bed,fraction.z,b,up,p,dx,dy,view);

                // A dipping wash of different minerals continues down the
                // exposed face. Only this broad distribution uses stretched
                // coordinates. The rock grain above retains its native scale.
                float3 u = .096*a+.051*up, w = .245*b-.448*up;
                float2 band = float2(dot(p,u),dot(p,w));
                float depth = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,band,
                    float2(dot(dx,u),dot(dx,w)),float2(dot(dy,u),dot(dy,w))).r;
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


            // Signed metres on the existing road grid. The two steel mouths
            // stay 9.7 m wide through the river walks, then fan into dressed
            // paving, crushed stone and turf. No change to the travel shelf.
            float QuayDistance(float2 p, float z, bool shelf, out float through, out float street,
                out float distanceToRoad, out float hardstand)
            {
                hardstand = 0;
                float x = abs(p.x);
                float middle = _BypassZ*.5;
                float end = abs(p.y - middle);
                float north = RoadNorth(p.y);
                float halfWidth;
                distanceToRoad = SurveyRoad(p,north,halfWidth);
                float road = z - lerp(4.85,halfWidth,smoothstep(12.45,22,x));
                // A service street links the two inside ramps. The outer
                // pair end at the roads, opposite the planted quay walk.
                float bend = 1-smoothstep(2,middle,end);
                float inside = abs(x - 18 - bend * (p.x > 0 ? .63 : .34));
                float outside = max(abs(x-43),15-end);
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
                // A zero apron vector means the road mask stands alone.
                // Never infer a loading face at the old pad or world origin.
                bool fixedAprons = farms.x > 0;
                if (!fixedAprons) service = 1e4;
                // Keep the authored truss and stone landings. Generated rights of
                // way take over inland. Loading aprons serve all possible bases.
                float transition = smoothstep(13,20,x)*(1-smoothstep(228,256,x))*(shelf ? 1 : 1-smoothstep(68,78,end));
                road = lerp(road,distanceToRoad-halfWidth,transition);
                if (shelf && _ShelfBays.w > 0)
                {
                    // The wide haul surfaces use the same surveyed metres as
                    // the transport clearances. Keep the two narrower feeder
                    // roads in the normal distance mask, including their bends.
                    float2 bays = abs(x - _ShelfBays.xy);
                    float side = abs(p.y - _ShelfBays.z);
                    float yard = max(min(bays.x,bays.y),side) - _ShelfBays.w;
                    float spine = max(max(_ShelfBays.x-x,x-_ShelfBays.y),side-_ShelfLanes.x);
                    float assembly = max(max(_ShelfBays.x-x,x-_ShelfLanes.w),abs(p.y-_ShelfLanes.y)-_ShelfLanes.z);
                    float envelope = min(assembly,min(yard,spine));
                    hardstand = 1-smoothstep(-1.14,.12,envelope);
                    road = min(road,envelope);
                }
                street = min(inside,service+1.85);
                float spur = min(max(inside - (2-.43*bend),end-middle-1),service);
                // The surveyed landing remains neutral even with no field
                // bridge. Taper it into the same service street as both ramps.
                if (fixedAprons)
                    spur = min(spur,max(x-18,end-lerp(4.85,1.65,smoothstep(12.45,18,x))));
                float turn = saturate(.5 + (road-spur)/4.4);
                through = 1-turn;
                return lerp(road,spur,turn) - 2.2*turn*(1-turn);
            }

            // Rocky Terrain 02 carries loose stones, moss and short grass.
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
                           float2 p,float2 dx,float2 dy,out float4 colour,out float4 response)
            {
                float2 baseCell;
                float upper;
                float scale = rcp(metres);
                float3 w = PatchWeights(p,scale,baseCell,upper);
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

            // Follow the same folds through the rolling grass, across the
            // field and up the far slope. Keep this layer separate from the
            // shore and from the fine stone relief that fades at a distance.
            float3 TurfFolds(float2 p, float3 turf, inout float moisture, out float2 folds, out float drying, out float4 habitat)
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
                UNITY_BRANCH if (_Cultivated > .5)
                {
                    float2 station = p+_RouteExtent.zw;
                    float2 border = min(station,ParcelExtent()-station);
                    float extent = smoothstep(0,14,min(border.x,border.y));
                    float4 soil = SAMPLE_TEXTURE2D(_Habitat,sampler_Parcels,station/ParcelExtent());
                    habitat = lerp(float4(.5,.27,.30,.5),soil,extent);
                    moisture = lerp(moisture,soil.r,(.47+.31*_EstuarySoil)*extent);
                    soilBias = extent*(.017*(soil.b-.30)-.012*(soil.g-.27)-.023*(soil.a-.5));
                    // The broad ridges and sediment fans come from the same
                    // six and twenty metre survey as rooted ground cover.
                    // Retain short variation in the grain, not procedural
                    // hills competing with the actual silhouette.
                    float catchment = .056*(soil.b-.31)-.059*(soil.g-.28);
                    float weight = extent*_EstuarySoil;
                    soilBias = lerp(soilBias,catchment,weight);
                    rise *= 1-.38*weight;
                }
                float grade = rise+soilBias;
                drying = smoothstep(-.059,.067,grade);

                // Broken turves run along the lip in short groups. Lower
                // portions retain deeper green cover and the exposed crests
                // dry to straw. The original scan still supplies the stones.
                float2 hummocks = p.x*float2(.019,-.008)+p.y*float2(.013,.036);
                hummocks += float2(.61*drift,.74*bend);
                span.x = max(.015,.039*pixel);
                float sod = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,hummocks,span,span.yx).r;
                float lump = smoothstep(.067,.109,sod);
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
                UNITY_BRANCH if (_EstuarySoil > .5)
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
                    float3 rooted = lerp(float3(.144,.099,.041),float3(.046,.084,.021),moss);
                    rooted *= clamp(.33+5.3*sand.g+.33*grain,.50,1.58);
                    float3 earth = sand*float3(1.11,1.04,.92)+float3(.063,.037,.019);
                    float3 mixed = lerp(rooted,earth,loose);
                    mat = lerp(mat,mixed,.57+.19*loose);
                }
                return mat;
            }

            // Keep the rotated stone pigment with its own slope. The same
            // public soil texels guide the field margin and planted stands.
            struct TurfSamples { float4 scan, habitat; };

            float3 InlandTurf(float2 p, out float moisture, out float2 slope,
                out float2 folds, out float drying, out TurfSamples samples)
            {
                float3 turf = Catchment(p,moisture,slope,samples.scan);
                return TurfFolds(p,turf,moisture,folds,drying,samples.habitat);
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

            // The public survey describes whole holdings. Reuse the same
            // scans as the surrounding banks for soil, leaves and road wear.
            void Cultivation(float2 p, float road, float hardstand, float edge, float margin, float fine, float gravel,
                float3 sediment, float moisture, float silt, float pockets, float seam, float drying, inout float paved, float3 turf, TurfSamples samples, inout float2 turfSlope,
                inout float3 color, inout float wetness,
                inout float meadow, out float2 ridges, inout float2 finish, bool survey)
            {
                float4 plot = SAMPLE_TEXTURE2D(_Parcels,sampler_Parcels,(p+_RouteExtent.zw)/ParcelExtent());
                float grain = clamp(.55+1.25*fine+.82*gravel+.57*sediment.r,.56,1.54);
                float rubble = 1.87*(fine-.23)+1.4*(gravel-.21)+1.34*(sediment.r-.10);
                float drift = clamp(3.2*(silt-.22)+1.4*(pockets-.22),-.5,.5);
                float loam = saturate(.20+.58*moisture+.62*drift-.39*rubble);
                float wear = saturate((plot.b-.505)*2.1);
                float shade = saturate(1-plot.b*2);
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
                // One public ribbon, graded once. An exposed shoulder keeps
                // gravel. On a sheltered bend the root mat creeps in, leaving
                // both wheels open. Do this before the other mineral layers.
                float bankDistance = road-ServiceRoadHalfWidth(p,RoadNorth(p.y));
                float publicRun = _EstuarySoil*smoothstep(20,31,abs(p.x))*(1-hardstand)
                    *(1-smoothstep(3.3,4.55,bankDistance))*(1-smoothstep(.12,.74,wear));
                float abrasion = smoothstep(.12,.86,.53+.38*coarse+.35*drying
                    -.45*habitat.a-.19*shade+.47*drift-.19*washed);
                float edgeDrift = clamp(.38*rubble+.46*drift+.47*(.55-abrasion),-.43,.58);
                float looseEdge = bankDistance+edgeDrift;
                float ribbon = 1-smoothstep(-.57,.53,looseEdge);
                ribbon = max(ribbon,1-smoothstep(WheelOffset+.18,WheelOffset+.52,road));
                paved = lerp(paved,ribbon,publicRun);
                float bare = plot.a*(1-paved);
                float opening = 0;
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
                    UNITY_BRANCH
                    if (planted*bare > 0)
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
                float bedRoots = _EstuarySoil*(1-wear)*(1-field)*(1-.83*mineral)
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
                compact *= lerp(1,.34+.66*shoulderWear,_EstuarySoil*(1-smoothstep(.45,.81,wear)));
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
                // Carry the two observed HomeWard ramps into the verge.
                // Match the planting clearance, feathering only outside it.
                // Hidden entrances have zero direction and leave no trace.
                float4 drive = p.x < 0 ? _WardDriveWest : _WardDriveEast;
                float2 ends = p.x < 0 ? _WardDriveEnds.xy : _WardDriveEnds.zw;
                float2 spans = max(_WardDriveSize.yy,ends);
                float inward = (p.x-drive.x)*drive.w;
                UNITY_BRANCH
                if (!survey && abs(drive.w) > .5 && all(_WardDriveSize.xy > 0)
                    && inward >= 0 && inward < max(spans.x,spans.y)+1.2)
                {
                    // Match the low growth clearance. Leave each ramp
                    // straight before turning towards its surveyed edge.
                    float2 bends = p.x < 0 ? _WardDriveBends.xy : _WardDriveBends.zw;
                    float2 turn = smoothstep(_WardDriveSize.xx,spans,inward.xx);
                    float2 lanes = abs(p.y-drive.yz-bends*turn);
                    float axle = min(lanes.x,lanes.y);
                    float reach = lanes.x < lanes.y ? spans.x : spans.y;
                    float2 excess = float2(axle-_WardDriveSize.x,inward-reach);
                    float soft = saturate(.49+drift-.57*rubble);
                    // End the gravel fan in broken shoulders. Keep the
                    // full four metre throat at the ramp. The inward end
                    // blends into the existing field path, even on short
                    // drives where the headland is only six metres deep.
                    float outer = smoothstep(.81,_WardDriveSize.x+.16,axle);
                    float end = excess.y + .62*outer + .45*(soft-.5);
                    float spur = (1-smoothstep(0,.27+.25*soft,excess.x))
                        *(1-smoothstep(-1.28,.50+.43*soft,end));
                    // A zero end on a visible ramp means no nearby edge.
                    if ((lanes.x < lanes.y ? ends.x : ends.y) <= 0)
                        spur *= 1-smoothstep(_WardDriveSize.x,_WardDriveSize.y,inward);
                    compact = max(compact,spur);
                    // Release the tyre marks before the loose grit runs out.
                    float roll = spur*(1-smoothstep(-1.85,.12,end+.18*rubble));
                    rut = max(rut,roll*WheelWear(axle,rubble,drift,edge));
                    imprint = max(imprint,roll*WheelWear(axle,0,0,edge));
                }
                // The conventional graded verge ran 1.85 m beyond each edge
                // even through damp cover. Keep loading traces independent.
                shoulder *= lerp(1,(.24+.56*abrasion)*(1-.71*rootedPatch),publicRun);
                float grooves = max(rut,shoulder*.19);
                float traffic = max(compact,shoulder);
                // Sample the same metre-registered stone and windfall as the
                // coast, including in the distant public field bake. All masks
                // here derive from the public survey or the visible drive above.
                // Keep normal gradients independent of the parcel boundaries.
                float2 bedDx = ddx(p), bedDy = ddy(p);
                float2 bedSlope = 0;
                float pore = 0;
                float clearing = (1-field)*(1-traffic)*(1-paved);
                float mould = saturate(shade*(.80+.34*seams)+.68*humus+.26*washed);
                float fallen = clearing*smoothstep(.18,.88,mould+.26*drift);
                float rootedBed = _EstuarySoil*shade*clearing;
                fallen = max(fallen,rootedBed*(.68+.32*seams));
                UNITY_BRANCH if (_LitterMetres>0 && fallen>0)
                {
                    float4 duffScan, response;
                    GroundBed(_Litter,_LitterResponse,_LitterMetres,p,bedDx,bedDy,duffScan,response);
                    float cover = fallen*smoothstep(.11,.58,duffScan.a+.28*mould-.21*clast);
                    float3 mulch = duffScan.rgb*(.40+.57*response.z)*(1-.36*loam);
                    // A trapped leaf sits above the root mat. Its high edges
                    // catch light while the lower fibres return to moss.
                    float tip = smoothstep(.31,.64,duffScan.a+.24*response.z-.11*bottom);
                    mulch = lerp(mulch,lerp(rootMat,mulch*(.79+.53*tip),.42+.57*tip),
                        _EstuarySoil*rootedPatch);
                    mulch *= 1-rootedBed*(.13+.26*habitat.r);
                    land = lerp(land,mulch,cover);
                    bedSlope = response.xy*cover*.76;
                    finish = float2(response.w,1)*cover;
                    pore = cover*(1-response.z);
                }
                // A broken skirt of gravel reaches beyond each wheel run.
                // Keep the hard carriageway legible and the sealed yard intact.
                float course = max(traffic,paved);
                float driftBed = clearing*(1-shade)*smoothstep(.37,.86,
                    .51*coarse+.36*exposed+.41*rubbed+.22*drift);
                // On surveyed hills distinguish sheltered topsoil, loose
                // outwash and exposed fragments. A traversable slope alone
                // does not warrant the same cliff face over a whole hillside.
                float scatter = smoothstep(.23,.80,.54*habitat.b+.29*coarse+.23*clast+
                    .42*rubble+.29*drift-.31*habitat.a+.17*(1-tuft));
                driftBed = lerp(driftBed,clearing*(1-shade)*scatter,_EstuarySoil);
                float aggregate = max(course,driftBed)*(1-hardstand);
                float packedMud = 0;
                float pebble = 0, voids = 0;
                UNITY_BRANCH if (_BallastMetres>0 && aggregate>0)
                {
                    float4 rock, response;
                    GroundBed(_Ballast,_BallastResponse,_BallastMetres,p,bedDx,bedDy,rock,response);
                    float crest = smoothstep(.30,.67,rock.a+.16*rubble-.11*loam);
                    float strength = aggregate*(.67+.32*crest);
                    float3 face = rock.rgb*float3(1.33,1.56,1.88)*(.44+.66*response.z);
                    face *= 1-.33*loam*(1-crest);
                    ballast = lerp(ballast,face,saturate(2*aggregate)*(.74+.25*crest));
                    float chips = smoothstep(.32,.69,rock.a+.16*rubble-.09*loam+.13*scatter);
                    pebble = chips;
                    voids = saturate(.57*(1-rock.a)+.93*(.92-response.z)+.29*habitat.g);
                    float3 gravelBed = lerp(face,face*float3(.78,.84,.89),loam);
                    float3 flint = rock.rgb*float3(1.76,1.94,2.14)*(.48+.52*response.z);
                    float3 outwash = lerp(gravelBed,flint,chips);
                    land = lerp(land,lerp(face,outwash,_EstuarySoil),driftBed*(.57+.42*crest));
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
                float wash = washed*seepage*clearing*smoothstep(.20,.83,
                    .69*habitat.r+.32*seams+.17*drift-.42*drying)*(1-mineral);
                land = lerp(land,float3(.049,.072,.034)*grain,wash*.68);
                // A sheltered toe holds moss and dark fragments. Cliff
                // strata belong on surveyed cuts and real rock formations.
                float bedReach = _EstuarySoil*clearing*(1-hardstand)*(1-.86*shade);
                float flush = bedReach*washed*smoothstep(.30,.79,
                    habitat.a+.23*tuft-.31*coarse+.21*drift);
                float3 sedge = lerp(float3(.124,.115,.047),float3(.053,.088,.026),habitat.r);
                land = lerp(land,sedge*(.57+.61*grain),.63*flush);

                // Loose service roads have no landing record or active
                // vehicle dependency. Follow only the public R8 distance.
                // Keep the paved mouths, fitted yards and ward entrances.
                float rootedVerge = publicRun*smoothstep(-.15,.94,looseEdge)
                    *(1-smoothstep(1.36,3.95,looseEdge+.63*drift))
                    *smoothstep(.12,.78,.54*habitat.a+.39*habitat.r+.31*tuft-.39*clast+.18*seams);
                float3 bankGrass = lerp(float3(.132,.142,.042),float3(.043,.091,.021),
                    saturate(.19+.65*habitat.r+.34*seams));
                bankGrass *= clamp(.37+4.6*scan.g+.39*grain,.55,1.52);
                land = lerp(land,lerp(bankGrass,turf,.24),rootedVerge*(1-.68*shade));
                float rooted = (1-field)*(1-litter);
                turfSlope *= lerp(1,max(rooted,lerp(.38*humus,1,mineral))*(1-traffic),bare);
                float leaves = field*shoots*(1-traffic)*(1-.74*press);
                float dew = fleck*leaves*loam;
                meadow = lerp(meadow,(.61-.44*dew)*(1-traffic)*(1-.79*wash)*(1-.68*driftBed)*(1-.58*press),bare);
                // Broken wet pockets in sheltered duff. Leave the drained
                // clasts, road, service runs and woodland floor distinct.
                float retained = saturate(humus*(1-mineral)*(1-traffic)+pore)*habitat.r;
                float surfaceFilm = (.065+.18*traffic+.21*press)*moisture+.20*grooves+.46*wash+.32*dew;
                wetness = lerp(wetness,surfaceFilm+.19*retained*(1-saturate(surfaceFilm)),bare);
                color = lerp(color,land,bare);

                float wheel = WheelWear(road,rubble,drift,edge);
                float polish = saturate(.70+.46*drift-.86*rubble);
                // Do not lose a loading turn where it meets the paved road.
                float tyre = max(wheel*polish,.78*rut);
                float crownDust = (1-smoothstep(.04,.57,road))*saturate(.37+drift+1.13*rubble);
                float3 grit = (float3(.301,.248,.18)+.64*sediment)*grain;
                grit = lerp(grit,ballast,.90*aggregate);
                float3 path = lerp(grit,earth,.14*loam+tyre*(.34+.19*loam));
                path = lerp(path,grass,.36*crownDust);
                float fringe = smoothstep(.44,2.26,road+.65*drift+.43*rubble);
                path = lerp(path,lerp(earth,grass,.65*fringe)*grain,
                    returnLeg*(.26+.57*fringe)*(1-.78*wear));
                float film = (.10+.21*tyre)*loam+.07*tyre+.14*packedMud;
                float rutDepth = .026*max(WheelWear(road,0,0,edge),.78*imprint);

                // As at the dock, sort expelled stone to the lips and
                // compress darker damp fines under both wheels. The road
                // mask is unsigned, so retain its surveyed centreline.
                // Only the independent grain breaks the shoulder and tread.
                float serviceLane = publicRun*ribbon;
                UNITY_BRANCH if (serviceLane > 0)
                {
                    float wheelGap = abs(road-WheelOffset+.067*drift+.029*rubble);
                    float laneBlur = min(.17,.53*edge);
                    float trackWidth = .71+.27*abrasion+.17*voids+.16*drift;
                    float wheelSeat = 1-smoothstep(.057*trackWidth,.226*trackWidth+laneBlur,wheelGap);
                    float wheelBank = 1-smoothstep(.019,.14+laneBlur,abs(wheelGap-.23*trackWidth));
                    float laneHold = saturate(.74+.27*voids+.21*habitat.r-.27*pebble+.17*drift);
                    float laneSeal = wheelSeat*laneHold;
                    float laneRaised = wheelBank*(1-.61*wheelSeat)*laneHold;
                    // Open grain at exposed bends, mixed fines in hollows.
                    // A living crown breaks the ribbon between the two ruts.
                    float3 laneGravel = lerp(earth*grain,grit,.39+.57*abrasion);
                    float3 laneChips = lerp(laneGravel,grit*1.19+.048,.17+.64*pebble);
                    float3 laneSurface = laneChips*(.73+.17*abrasion)+float3(.013,.011,.009);
                    float crownCover = 1-smoothstep(.025,.48,road+.16*drift+.10*rubble);
                    crownCover *= (.18+.76*rootedPatch)*(1-.73*abrasion);
                    laneSurface = lerp(laneSurface,rootMat,crownCover);
                    float3 laneClay = lerp(earth*float3(.39,.41,.42),ballast*.47,.33+.26*voids);
                    float3 courseBed = lerp(laneSurface*(1+.23*laneRaised),laneClay,laneSeal);
                    path = lerp(path,courseBed,serviceLane);
                    film = lerp(film,saturate(.04+.11*loam+.21*laneSeal+.09*voids-.05*laneRaised),serviceLane);
                    float wheelLip = 1-smoothstep(.025,.146+laneBlur,abs(abs(road-WheelOffset)-.23));
                    rutDepth = lerp(rutDepth,(.011+.010*bottom)*WheelWear(road,0,0,edge)
                        -.004*wheelLip,serviceLane);
                }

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
                    // CU-U03 / CU-Y35. A narrower sealed carriageway flares
                    // into its approaches. The lateral feeder is already in
                    // the public road mask. No occupation drives this wear.
                    float street = avenue-_ShelfLanes.z*(.48+.20*haul);
                    float inlet = max(road-2.18,avenue-_ShelfLanes.z*1.5);
                    float bed = min(sweep,min(street,inlet));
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
                    float outside = smoothstep(1.6,3.8,road)*(1-turnIn);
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
                ridges += bedSlope*plot.a*(1-.74*wetness)*(1-smoothstep(.12,.54,edge));
                finish *= plot.a;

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

            float3 Apron(float2 p, float2 lanes, bool shelf, float outerMargin, float fringe, out float paved, out float wetness, out float meadow,
                out float2 ridges, out float2 finish, bool survey)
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
                    // Follow the loaded mouth and merge into the generated
                    // road mask before the authored mountain tracks resume.
                    float bypass = lerp(p.y-_BypassZ,lanes.y,smoothstep(20,54,x));
                    z = min(abs(lanes.x),abs(bypass));
                }
                float through = 1, street = 0, ramp, road = 8, hardstand = 0;
                if (_FlushDeck > .5)
                    ramp = QuayDistance(p,z,shelf,through,street,road,hardstand);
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
                    float north = RoadNorth(p.y);
                    float mouth = 1-smoothstep(12.45,17,x);
                    float hill = smoothstep(51,87,x);
                    float service = saturate(1-through + north*.63 + hill)*(1-mouth);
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
                float3 sediment = SAMPLE_TEXTURE2D(_Soil,sampler_Stone, p * .258 + float2(.44,.08)).rgb;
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
                    float3 turf = InlandTurf(p,moisture,turfSlope,folds,drying,samples);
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
                        Cultivation(p,road,hardstand,edge,margin,fine,gravel.r,sediment,moisture,
                            silt,pockets,seam,drying,paved,turf,samples,turfSlope,color,wetness,meadow,ridges,finish,survey);
                    ridges += (turfSlope+folds*(1-blend)*(1-paved))*meadow*(1-wetness);
                    // Across the narrow ungraded strip between the wards
                    // and the slope, join the bare bank with the exact same
                    // tint, roughness and undisturbed turf normal.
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

            FieldLayer FieldMaterial(float2 p, float4 edges, float margin, float fringe,
                                     float3 tint, bool survey)
            {
                FieldLayer land;
                float paved, meadow;
                float2 ridges, finish;
                land.color = Apron(p,edges.xy,edges.w < -1.5,margin,fringe,paved,land.wet,meadow,ridges,finish,survey);
                land.dry = meadow*(1-paved)*(1-fringe);
                if (_FlushDeck < .5) land.color *= lerp(tint,float3(1,1,1),meadow);
                float2 s = p*.258 + float2(.44,.08), t = p*.121;
                float3 gravelN = UnpackNormal(SAMPLE_TEXTURE2D(_SoilBump,sampler_Stone,s));
                float3 laneN = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,t));
                float2 relief = lerp(gravelN.xy,laneN.xy,paved);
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

            float FieldFringe(float edge)
            {
                return _FlushDeck > .5 ? smoothstep(-3.75,-.18,edge) : 0;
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

            Varying Vertex(Input v)
            {
                return ValleyVertex(v, true, true);
            }

            // A visible entrance changes the tyre tracks and cut surface.
            // Evaluate it live, out to the farthest endpoint including its
            // bend and soft gravel fan. A missing drive has no effect.
            float PublicGround(float2 p)
            {
                float4 drive = p.x < 0 ? _WardDriveWest : _WardDriveEast;
                if (abs(drive.w)<.5) return 1;
                float2 ends = p.x < 0 ? _WardDriveEnds.xy : _WardDriveEnds.zw;
                float2 bends = p.x < 0 ? _WardDriveBends.xy : _WardDriveBends.zw;
                float2 sides = abs(p.y-drive.yz)-abs(bends)-_WardDriveSize.x;
                float inward = (p.x-drive.x)*drive.w;
                float farEnd = max(_WardDriveSize.y,max(ends.x,ends.y));
                float gap = max(max(-inward,inward-farEnd),min(sides.x,sides.y));
                return smoothstep(1.25,4,gap);
            }

            FieldLayer FieldView(float2 p, float4 edges, float margin, float fringe, float3 tint)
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
                        *smoothstep(0,3,min(inside.x,inside.y))*PublicGround(p);
                }
                FieldLayer land = (FieldLayer)0;
                UNITY_BRANCH if (blend<1)
                    land = FieldMaterial(p,edges,margin,fringe,tint,false);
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

            half4 Fragment(Varying i) : SV_Target
            {
                #if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(CROSSING_PLANT_INDIRECT)
                    UNITY_SETUP_INSTANCE_ID(i);
                #endif
                RidgeFoundation foundation = RidgeCutGround(i.world);
                float3 contact = foundation.pad;
                RidgeAperture(i.world);
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z);
                float3 n = normalize(i.normal);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float3 albedo = i.color.rgb;
                float roughness = .78, metal = 0, wetness = 0;
                float terrainOpen = 1;
                float tidalImmersion = 0;
                float dryGround = 0;
                float courtExposure = -1;
                float emission = i.color.a;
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
                    albedo = InlandTurf(i.world.xz,moisture,turfSlope,folds,drying,samples);
                    turfSlope += folds;
                    n = normalize(n+float3(turfSlope.x,0,turfSlope.y));
                }
                else if (_Surface == 1 && _FlushDeck > .5 && i.edges.w < -3.5)
                {
                    // The divide. Read the same geological bedding in the
                    // mirror, without the close grain or its normal taps.
                    float2 p = i.world.xz;
                    float2 fold = float2(.78*p.x+.61*p.y, .78*p.y-.61*p.x);
                    float strata = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,fold*.0042).r;
                    float strataFine = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,
                        float2(.013*fold.x,.029*fold.y+.037*i.world.y)+.32*strata).r;
                    float rain = saturate(.47*i.edges.y+1.63*strata+.97*(strataFine-.23));
                    float talus = 1-smoothstep(.52,.93,n.y+.18*(rain-.5));
                    // Snow accumulates on the shelves. Exposed ribs stay
                    // dark down to the alluvial deposits at their feet.
                    float slip = saturate(1.18*(strataFine-.20)+1.04*(strata-.16));
                    float snowLine = smoothstep(211,338,i.world.y+128*(rain-.59)+114*(n.y-.77));
                    float spine = smoothstep(104,242,i.world.y);
                    float stones = smoothstep(.15,.28,strataFine+.12*strata);
                    float conifers = smoothstep(.22,.73,i.edges.x+.33*(rain-.5))*(1-talus);
                    float3 outcrop = lerp(float3(.074,.071,.058),float3(.36,.32,.286),rain);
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
                    float snow = snowLine*saturate(.58+.81*slip-.92*talus);
                    albedo=lerp(ground,float3(.73,.79,.83)*(.68+.47*stones),snow);
                    roughness=.84-.27*shoal;
                    float metres=max(length(ddx(p)),length(ddy(p)));
                    UNITY_BRANCH
                    if (i.edges.w > -4.5 && metres<.72)
                    {
                        float nearWeight = 1-smoothstep(.12,.72,metres);
                        float2 wallUV=float2(.88*fold.y+.12*fold.x,i.world.y+.059*fold.x);
                        float2 closeUV=lerp(p,wallUV,saturate(.22+talus))*.166;
                        float3 ledge=SAMPLE_TEXTURE2D(_Stone,sampler_Stone,closeUV).rgb;
                        float3 grain=UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,closeUV));
                        float wear=saturate(.37+talus+shoal);
                        n=Relief(i.world,closeUV,n,grain,.76*wear*nearWeight);
                        albedo*=lerp(1,clamp(.32+2.46*ledge,.4,1.75),nearWeight*wear);
                    }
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
                    if (i.edges.y < .5 && i.edges.x >= 0)
                    {
                        float2 face = i.localNormal.xz;
                        face = dot(face,face)>1e-8 ? normalize(face) : float2(0,1);
                        float across = abs(face.x)>abs(face.y) ? i.local.z : i.local.x;
                        bedding = uv = float2(across,i.local.y-dot(face,i.local.xz));
                    }
                    else if (i.edges.y < .5 && i.edges.x < -1.5)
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
                    float moisture;
                    float2 turfSlope;
                    TurfSamples samples;
                    float3 grass = Catchment(i.world.xz,moisture,turfSlope,samples.scan);
                    // The side beaches descend from the same cultivated
                    // shoulder. Carry its sod and normal over the junction
                    // and let the gravel take over in the drainage.
                    float apron = _LandscapeRim.z>0 ? (1-smoothstep(.3,16+8*moisture,
                        max(outside.x,i.world.z-_LandscapeRim.w)))*smoothstep(1.4,5.9,i.edges.z) : 0;
                    UNITY_BRANCH if (apron>0)
                    {
                        float2 folds;
                        float drying, retained = moisture;
                        float3 field = TurfFolds(i.world.xz,grass,retained,folds,drying,samples.habitat);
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
                    float3 upland = lerp(float3(.29,.203,.084),float3(.055,.131,.064),drainage);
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
                    float2 border = min(substrate,_BankArea.zw-substrate);
                    float refuge = smoothstep(0,6,min(border.x,border.y));
                    // Shingle stops at the high water mark. The surveyed
                    // soil and its damp sheen continue onto the dry banks.
                    float inland = smoothstep(3.2,10.8,i.edges.x);
                    float upperSoil = (dryShelf-dryStrand)*refuge*(1-shoal)*terrace*inland;
                    float backshore = shoulder*terrace*inland+upperSoil;
                    float2 bankDx = ddx(i.world.xz), bankDy = ddy(i.world.xz);
                    float4 stand = float4(.5,0,0,.5);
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
                        float3 loam = lerp(float3(.132,.051,.032),float3(.242,.096,.055),spine);
                        float3 duff = lerp(loam,float3(.325,.151,.061),litter)*nap;
                        float3 mat = lerp(duff,grass,hollow*(1-.81*litter));
                        float poreWater = .63-.49*spine;
                        // Beyond the inland map, follow the public wet
                        // hollows and old woodland floor. Keep the actual
                        // soil colour aligned with its scanned relief.
                        UNITY_BRANCH if (refuge > 0)
                        {
                            float2 texel = rcp(_BankArea.zw);
                            stand = SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,
                                substrate*texel,bankDx*texel,bankDy*texel);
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
                    float3 coastDx = ddx(i.world), coastDy = ddy(i.world);
                    float2 laneSteps = float2(ddx(foundation.service.x),ddy(foundation.service.x));
                    float3 grade = normalize(i.normal);
                    float2 radial = float2(i.world.x < 0 ? -1 : 1,1);
                    float2 strike = _BankAxes.xy*radial;
                    float2 crossBed = _BankAxes.zw*radial;
                    float3 ledge = UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,stoneUV));
                    float3 grit = UnpackNormal(SAMPLE_TEXTURE2D(_SoilBump,sampler_Stone,washUV));
                    n = Relief(i.world,dryTop ? washUV : stoneUV,n,lerp(ledge,grit,i.edges.y),.76-.55*terrace);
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
                        float3 pocketTurf = lerp(thatch,grass*float3(1.24,1.07,.63),.74);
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
                        UNITY_BRANCH if (contactBed > 0)
                        {
                            float slopeLoss = 1-smoothstep(.79,.998,grade.y);
                            float foot = stand.a-.5;
                            float groundWater = saturate(.64*drainage+.36*stand.r+.21*foot);
                            float cushion = smoothstep(.18,.72,groundWater+.17*roots-.26*slopeLoss);
                            float historic = stand.g;
                            float litterBed = saturate(.22+.47*historic+.34*litter+.17*(1-groundWater));
                            float bankStone = saturate(.11+.48*deposit+.19*sediment+.71*slopeLoss-.52*foot);
                            float living = saturate(.19+.63*cushion+.14*fold-.45*slopeLoss-.22*historic);
                            float3 masses = float3(litterBed,living,bankStone);
                            float blade = saturate(.54+3.7*(sod.g-sod.r)+2.1*(sod.g-.078));
                            float3 pile = masses * float3(.49+.43*grains.basin+.19*litter,
                                .45+.42*blade+.19*grains.rise,.23+.87*grains.rise+.41*grains.chips);
                            // Widen the transition with the world footprint,
                            // without taking derivatives inside the branch.
                            float soften = .14+min(.21,.93*max(length(bankDx),length(bankDy)));
                            float summit = max(pile.x,max(pile.y,pile.z));
                            float3 mass = masses*max(0,pile+soften-summit);
                            mass /= max(.0001,mass.x+mass.y+mass.z);
                            // Ochre dead leaves, moss over raised grass and
                            // exposed gray aggregate keep separate material
                            // responses down to the scale of a single flake.
                            float3 fibres = sod*float3(1.66,1.13,.71)+float3(.126,.052,.014);
                            float3 duff = grains.binder*float3(.48,.34,.29)+float3(.037,.015,.006);
                            duff = lerp(duff,fibres,litter*(.31+.52*blade));
                            float dryTips = smoothstep(.34,.82,.58*grains.rise+.55*blade-.37*groundWater);
                            float3 growth = sod*float3(.68,1.18,.59)+float3(.016,.021,.006);
                            growth = lerp(growth,fibres*float3(.98,1.14,.71),dryTips);
                            float3 outwash = grains.binder*float3(.94,1.01,1.05);
                            float3 soilBed = duff*mass.x+growth*mass.y+outwash*mass.z;
                            float fragment = grains.chips*(.41+.59*mass.z);
                            soilBed = lerp(soilBed,grains.flint,fragment);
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
                                    GroundBed(_Litter,_LitterResponse,_LitterMetres,
                                        i.world.xz,bankDx,bankDy,colour,floorResponse);
                                    float veil = smoothstep(.16,.50,colour.a+.32*spread-.23*grains.rise);
                                    forest = spread*veil*(1-fragment);
                                    float damp = saturate(.74*groundWater+.48*_RidgeClimate.y);
                                    float3 mulch = colour.rgb*lerp(1.,.55,damp);
                                    mulch *= lerp(.56,1.,floorResponse.z);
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
                        relief = lerp(relief,floorResponse.xy,forest);
                        float3 bias = float3(relief.x,0,relief.y)*(1-.78*film);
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
                    else if (i.edges.y<.5 && i.edges.x>=-1)
                    {
                        intact = 1;
                        outcrop = smoothstep(-.31,.11,i.edges.z)*(1-smoothstep(.035,.36,i.edges.x));
                    }
                    UNITY_BRANCH if (outcrop>0)
                    {
                        BankLayer bed = BankShale(i.world,coastDx,coastDy,grade,v,strike,crossBed);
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
                            plate *= lerp(1,plane,crownDry*fracture);
                        }
                        float stoneRough = lerp(.75,bed.roughness-.064*scour,intact);
                        float3 bedTilt = bed.tilt;
                        // Root thin moss in the same fixed substrate as the
                        // fern bed. Parallax on the stone is a viewing effect,
                        // so the split face's displaced depth cannot place it.
                        // Leave cleavage and grain visible through thin tuftCover.
                        UNITY_BRANCH if (_LitterMetres>0 && i.edges.z>0)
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
                    // The same public haul marks descend from the shelf to
                    // the dry seams. The sea floor shares tag 21, so test
                    // freeboard as well as the top-face tag and map bounds.
                    float2 station = i.world.xz+_RouteExtent.zw;
                    float2 footprint = fwidth(i.world.xz);
                    UNITY_BRANCH
                    if (_Cultivated > .5 && i.edges.y > .5 && i.edges.z > .25 && i.normal.y > .8
                        && all(station > 0) && all(station < _RouteExtent.xy))
                    {
                        float halfWidth;
                        float road = SurveyRoad(i.world.xz,1,halfWidth);
                        float edge = max(footprint.x,footprint.y);
                        float rubble = clamp(2*(shale.r-.23)+1.3*(sand.r-.1),-.45,.45);
                        float feather = .36+min(.47,edge*.46);
                        float bed = 1-smoothstep(-feather,feather,road-halfWidth+.85*rubble);
                        bed *= smoothstep(.65,1.7,i.edges.x)*smoothstep(.25,.70,i.edges.z);
                        float wheel = WheelWear(road,rubble,moisture-.5,edge);
                        float3 gravel = (float3(.301,.248,.18)+.64*sand)*(1+.65*rubble);
                        albedo = lerp(albedo,gravel*(.93-.24*wheel-.14*moisture),bed);
                        terraceTurf *= 1-bed;
                        wetness = lerp(wetness,(.10+.21*wheel)*moisture+.07*wheel,bed);
                        roughness = lerp(roughness,.73-.23*wetness,bed);
                    }
                    if (terraceTurf > 0) n = normalize(n+float3(turfSlope.x,0,turfSlope.y)*terraceTurf);
                    UNITY_BRANCH if ((foundation.landing.w>0 || foundation.service.z>0) && dryTop && i.normal.y>.8)
                        RidgeLanding(i.world.xz,foundation.landing,foundation.service,footprint,min(i.edges.x,foundation.toLip),i.edges.z,i.normal,
                            sand,shale,grains,bankDx,bankDy,laneSteps,moisture,albedo,n,roughness,metal,wetness);
                }
                else if (_Surface < .5 || (_Surface < 1.5 && _FlushDeck > .5 && i.edges.w < -.5 && FieldMargin(fieldSupport,i.edges.w) < 0))
                {
                    FieldLayer ground = FieldView(i.world.xz,i.edges,margin,FieldFringe(outside.x),i.color.rgb);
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
                        float3 turf = InlandTurf(i.world.xz,moisture,turfSlope,folds,drying,samples);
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
                    if (pine)
                    {
                        float3 axes = max(i.edges.xyz,1e-5);
                        uv = DominantUV(i.local*axes, i.localNormal/axes);
                    }
                    // DominantUV puts local height on V and XZ on end grain.
                    float2 grain = uv * float2(1.17,.61);
                    float3 bark = SAMPLE_TEXTURE2D(_Bark, sampler_Bark, grain).rgb;
                    // Preserve age, new tips and branch ridges painted in
                    // linear RGB. Modulate these by the scan relative to
                    // pine_tree_01_bark_diff_1k's linear mean.
                    const float3 barkMean = float3(.050548,.040781,.032322);
                    albedo = bark * (pine || i.edges.z < -.5 ? i.color.rgb / barkMean : .52 + 4.6 * i.color.rgb);
                    n = Relief(i.world,uv,n,UnpackNormal(SAMPLE_TEXTURE2D(_BarkBump,sampler_Bark,grain)),.91);
                    roughness = .88;
                    // Splash darkens the foot and the rain-facing ridges.
                    // Broken old wood retains growth on the lee and on ledges.
                    // Use the existing porous floor scan in metres, independent
                    // of wind, the camera, live shadows and private occupants.
                    UNITY_BRANCH if (_LitterMetres>0 && (pine || i.edges.z<-.5))
                    {
                        float3 face = normalize(i.normal);
                        float rise = pine ? i.local.y*i.edges.y : i.local.y;
                        float foot = 1-smoothstep(.05,1.46,rise);
                        float catchment = smoothstep(.13,.91,face.y);
                        float lee = saturate(.5-.5*dot(face.xz,normalize(RainLean)));
                        float2 imprint = (i.world.xz + float2(.66,.75)*i.world.y)/_LitterMetres;
                        float pore = SAMPLE_TEXTURE2D(_LitterResponse,sampler_Bark,imprint).r;
                        float ridge = smoothstep(.024,.067,bark.g);
                        float shelter = saturate(.56*foot+.44*catchment+.26*lee);
                        float cushion = smoothstep(.60,.89,shelter+.51*(.63-pore)+.24*(ridge-.46));
                        float damp = saturate(.34*foot+_RidgeClimate.y*(.81-.43*lee+.17*catchment));
                        albedo = lerp(albedo*(1-.39*damp),CushionColour(shelter,pore),cushion);
                        roughness = lerp(.88-.43*damp*ridge,.91-.18*damp,cushion);
                    }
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
                    // Keep the folded spray normal. Pulling every leaf
                    // above the horizon erases its lit and backlit faces.
                    if (HasSpray(i.edges))
                    {
                        float3 leaves = SprayColor(i.edges) * (.70 + 3.5*i.color.rgb);
                        // Retain the branch scan and age variation. A warmer
                        // golden-hour source already supplies yellow light.
                        float3 pigment = lerp(leaves,i.color.rgb,.15);
                        // Do not apply the older sheet's colour correction
                        // to the independent, unrotated frond photographs.
                        albedo = i.edges.w > 3.5 ? pigment :
                            pigment * (i.edges.w > 1.5 ? float3(.83,1.04,1) : float3(.69,.96,.91));
                        n = SprayNormal(i);
                        // A wet lamina has a broader highlight than a
                        // polished plate. Keep the stem matte.
                        roughness = lerp(.72,.55,RidgeLeafSpan(i.edges.z,i.edges.w)*_RidgeClimate.y);
                    }
                    else n = normalize(n + float3(0, 1.21, 0));
                    albedo *= .88 + .25 * saturate(i.world.y);
                }

                // On observed sites only, let the worked apron run out
                // into broken compacted earth. Keep the underlying shelf,
                // road finish, sloping rock and any wet paving visible.
                float2 soilUV = i.world.xz*float2(.274,.283);
                float2 gx = ddx(soilUV), gy = ddy(soilUV);
                UNITY_BRANCH if (contact.x > 0 && i.normal.y > .68)
                {
                    float fault = SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,
                        soilUV*.44,gx*.44,gy*.44).r;
                    float3 soil = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,soilUV,gx,gy).rgb;
                    float grit = saturate(2.9*soil.g+1.5*fault);
                    float edge = contact.x+.26*contact.z;
                    float scatter = smoothstep(.17,.86,edge+.48*(grit-.53));
                    float packed = saturate((.57*scatter+.34*contact.z+.14*contact.x)
                        * smoothstep(.68,.94,i.normal.y)) * (1-smoothstep(.14,.62,wetness));
                    float3 earth = float3(.196,.155,.108)*(.42+grit+.83*soil.g);
                    float3 chips = float3(.21,.20,.18)*(.62+grit);
                    float3 bed = lerp(earth,chips,.50*smoothstep(.57,.89,grit));
                    albedo = lerp(albedo,bed,packed)*(1-.52*contact.y);
                    roughness = lerp(roughness,.71+.18*soil.g,packed);
                }

                RidgeSurfaceWear(i,soilUV,gx,gy,wetness,albedo,roughness);

                // Follow the real flag, route and metal surfaces. Limit ring
                // normals to thin standing water rather than the grass canopy.
                // One belt of water-worn slate crosses both sampling grids
                // south of the playable shelf. Match the albedo, not the
                // tessellation. Let the original ground return gradually.
                if (_Surface==1 && _FlushDeck>.5 && i.edges.w<-.5 &&
                    (i.world.z< -25 || abs(i.world.x)>264))
                {
                    float2 distanceToRim = abs(float2(abs(i.world.x),i.world.z)-_LandscapeRim.xy);
                    float fade=1-smoothstep(4,48,min(distanceToRim.x,distanceToRim.y));
                    UNITY_BRANCH if (fade>0)
                    {
                        float2 strike=float2(i.world.x*.81+i.world.z*.69,
                            i.world.z*.57-i.world.x*.48+i.world.y*.66);
                        float3 lode=SAMPLE_TEXTURE2D(_Stone,sampler_Stone,strike*float2(.036,.087)).rgb;
                        float3 earth=SAMPLE_TEXTURE2D(_Soil,sampler_Stone,strike*.031+.31*lode.r).rgb;
                        float slope=1-smoothstep(.58,.95,normalize(i.normal).y+.27*(lode.r-.35));
                        float3 patch=lerp(float3(.048,.086,.035),float3(.174,.169,.067),
                            smoothstep(.056,.142,earth.r));
                        float3 cliff=float3(.21,.19,.15)*(.26+1.71*lode+1.19*earth);
                        float3 blend=lerp(patch*(.51+1.7*lode),cliff,slope);
                        albedo=lerp(albedo,blend,fade);
                        roughness=lerp(roughness,.8,fade);
                    }
                }
                float rainTip = 0;
                UNITY_BRANCH if (_RidgeClimate.y > .001 && _Surface < 2.5 && _FlushDeck > .5)
                {
                    float top = smoothstep(.56,.96,i.normal.y);
                    // Suppress a second rain film and drop impact on the
                    // submerged tidal bank. Keep exposed paving and roofs.
                    float skyAccess = RidgeOpenSky(i.world) * (1-tidalImmersion);
                    float waterAccess = courtExposure < 0 ? skyAccess : courtExposure;
                    float coat = top * waterAccess * _RidgeClimate.y;
                    float paved = max(step(1.5,_Surface),smoothstep(.04,.48,wetness));
                    float film = coat * lerp(.12,.82,paved);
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
                float keyFade = GetMainLightShadowFade(i.world);
                float shadow = lerp(sun.shadowAttenuation, 1, keyFade);
                float skyVisibility = _FlushDeck > .5 ? RidgeLocalSky(i.world,SafeNormalize(i.normal),sun.direction,keyFade) : 1;
                float3 ambient = ValleyAmbient(n);
                if (_FlushDeck > .5 && _Surface < 1.5)
                {
                    // Fade inside the playable rectangle so the outlying hills
                    // and waterfront districts retain the shared sky response.
                    float edge = min(55-abs(i.world.x),21-abs(i.world.z-13));
                    float skyWell = 1 - smoothstep(3,25,abs(i.world.x+20));
                    float westShade = skyWell*(1-shadow);
                    ambient *= 1 + (float3(.10,.12,.14)+westShade*float3(.51,.58,.65))*smoothstep(0,3,edge);
                    // Warm reflected daylight over the dry grass. Keep the
                    // actual building shadows, paving and wet channels intact.
                    float earthLight = dryGround*(1-shadow)*(1-smoothstep(.05,.37,wetness));
                    ambient *= 1+float3(.58,.29,.09)*earthLight*saturate(sun.color.r);
                }
                if (_ValleySun.w > .5)
                {
                    ambient = RidgeDome(ambient,n,sun.color,sun.direction,shadow,1-tidalImmersion);
                    if (HasSpray(i.edges))
                    {
                        float3 opposite = RidgeDome(ValleyAmbient(-n),-n,sun.color,sun.direction,shadow,1);
                        ambient += RidgeLeafDiffuse(opposite,i.edges.z,i.edges.w);
                    }
                    // Static relief closes only the terrestrial sky. The
                    // current seat's shadow map supplies all canopy cover.
                    skyVisibility *= terrainOpen;
                }
                // Cool reflected sky under the span, warm indirect road light
                // on the structure above. Both use the animated surface normal.
                float openSky = RidgeSkyFill(i.world,n);
                ambient *= openSky;
                ambient *= RidgeDiffuseAccess(skyVisibility,albedo,metal);
                float facingGround = saturate(.52-.52*n.y);
                float pool = (1-smoothstep(7,12,abs(i.world.x)))*(1-smoothstep(-1.7,2.5,i.world.y));
                ambient += facingGround * lerp(float3(.115,.077,.039),float3(.049,.154,.164),pool);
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
                roughness = sqrt(saturate(roughness * roughness + min(.091,.145*(dot(dx,dx)+dot(dy,dy)))));
                BRDFData finish = InitializeBRDFData(albedo, metal, 0, 1-roughness, 1, false, false);
                float nv = dot(n,v);
                float fresnel = HasSpray(i.edges) ? RidgeLeafFresnel(nv) : Pow4(1 - saturate(nv));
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
                    lit += RidgeLeafLight(albedo,n,v,sun.direction,sun.color,shadow,i.edges.z,i.edges.w);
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
                if (HasSpray(i.edges)) SprayColor(i.edges);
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
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z);
                if (HasSpray(i.edges)) SprayColor(i.edges);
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
                RidgePlantAperture(i.world, i.clip.xy, i.edges.z);
                float3 n = normalize(i.normal);
                if (HasSpray(i.edges))
                {
                    SprayColor(i.edges);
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

        // Used once after a public survey change. No camera, ward drives,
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
            };

            SurveyPoint SurveyVertex(Input v)
            {
                SurveyPoint o;
                o.world = v.local.xz;
                o.edges = v.edges;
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
                FieldLayer land = FieldMaterial(i.world,i.edges,margin,FieldFringe(outside.x),float3(1,1,1),true);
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
