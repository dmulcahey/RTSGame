Shader "Crossing/ValleyBlades"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry+1" }
        Pass
        {
            Name "Field blades"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Shoot
            #pragma fragment Leaf
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"

            // A page belongs to one camera. No GPU allocation per rooted shoot.
            // Public NW metres, climate and cut bits, NW grade. The
            // four float pairs hold the other eight survey height deltas.
            float4 _BladeRoots[128], _BladeBeds[128];
            float4 _BladeTides[128]; // Four row-major 4×4 wet footprints.
            float4 _BladeScale;      // Patch side, water, far and close reach.
            float4 _BladeProjection; // Focal pixels, orthographic, population tiers.
            float4 _BladeFieldBand; // Maximum field prefix and reach, current tail.
            float4 _BladeWindow;     // Smooth optical aim, window radius, command reach.
            float4 _BladeBands;      // Height quantum, signed bias, public salt, final prefix.
            float4 _RouteExtent, _BankArea, _WearGrid, _FootingGrid, _FootingShape;
            float4 _BedrockFrame;
            half4 _RidgeHeathLook; // As ValleySurface. Neutral is the production meadow.
            float _ParcelDepth;
            TEXTURE2D(_Habitat);
            TEXTURE2D(_BankFloor);
            TEXTURE2D(_WearCells);
            TEXTURE2D(_WearPatches);

            // The visible plant follows the inspected-actor cut. Its root
            // follows the same terrain cut as the ground immediately below.
            #define _FlushDeck 1.0
            #define _RidgeEquipment 0.0
            #define _Surface 3.0
            #include "RidgeAperture.hlsl"
            #undef _Surface
            #define _Surface 0.0
            #include "RidgeFootingCuts.hlsl"
            #undef _Surface
            #undef _RidgeEquipment
            #undef _FlushDeck

            struct Blade
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 root : TEXCOORD1;
                half4 normal : TEXCOORD2; // XYZ optical normal, W public terrain horizon at the root.
                half4 color : TEXCOORD3;
                half4 detail : TEXCOORD4; // Across, +distant grouping or -resolved tissue, dew, shoot phase.
                half4 habit : TEXCOORD5;  // Envelope, organ (-1 lobe, 0 blade, 1 fern, 2 pair, 3 ear, 4 herb, 5 sorrel, 6 petiole), width/length in m.
            };

            #define RIDGE_SURFACE_BED_ONLY
            #include "SurfaceWear.hlsl"
            #include "RidgeMarsh.hlsl"
            #undef RIDGE_SURFACE_BED_ONLY

            float4 Random4(uint key)
            {
                return float4(key&255u,(key>>8)&255u,(key>>16)&255u,key>>24)*(1.0/255.0);
            }

            // SurfaceWear's live observer-local page. Missing pages contain
            // neither traffic nor burns. No trail positions cross between seats.
            float Damage(float2 p)
            {
                // Keep one initialized result through every Metal branch.
                // Neither texture is bound until this observer has wear.
                float result=0;
                UNITY_BRANCH if (_WearGrid.z>0 && _WearGrid.w>0)
                {
                    float2 cell=(p-_WearGrid.xy)*_WearGrid.z;
                    uint columns=0,rows=0;
                    _WearCells.GetDimensions(columns,rows);
                    UNITY_BRANCH if(all(cell>=0) && all(cell<float2(columns,rows)))
                    {
                        float slot=round(255*LOAD_TEXTURE2D(_WearCells,int2(cell)).r);
                        UNITY_BRANCH if(slot>=1 && slot<_WearGrid.w*_WearGrid.w)
                        {
                            uint width=0,height=0;
                            _WearPatches.GetDimensions(width,height);
                            UNITY_BRANCH if(width>0 && height>0)
                            {
                                float row=floor(slot/_WearGrid.w);
                                float2 page=float2(slot-row*_WearGrid.w,row);
                                float2 f=frac(cell);
                                float2 uv=(page+f)/_WearGrid.w+(1-2*f)/float2(width,height);
                                float2 wear=SAMPLE_TEXTURE2D_LOD(_WearPatches,sampler_LinearClamp,uv,0).rg;
                                result=saturate(max(1.53*wear.x,2.7*wear.y));
                            }
                        }
                    }
                }
                return result;
            }

            float Glade(float code,float2 uv)
            {
                uint k=(uint)code;
                float4 light=float4(k&31u,(k>>5)&31u,(k>>10)&31u,(k>>15)&31u);
                return lerp(lerp(light.x,light.y,uv.x),lerp(light.z,light.w,uv.x),uv.y)*(2./31.)-1;
            }

            // Poly Haven grass_medium_02 a–e, Rico Cilliers, CC0. The outer
            // silhouette uses the 90th percentile reach and rise in metres at
            // the tip (xy) and half geodesic length (zw) of each tuft's cards.
            // Exposed rides carry short a/b leaves and longer d on a rim.
            // Sheltered c/e tufts open out into the intervening moss.
            float4 GrassTuft(float rideMix,float shelter,float rimGrowth,float weathering)
            {
                float4 shortLeaf=lerp(float4(.0671,.1244,.0307,.0645),float4(.0886,.1001,.0448,.0561),weathering);
                float4 rimLeaf=lerp(shortLeaf,float4(.1342,.1704,.0552,.1048),rimGrowth);
                float4 tall=lerp(float4(.1260,.1720,.0534,.1080),float4(.1827,.3285,.0702,.1824),shelter);
                return lerp(tall,rimLeaf,rideMix);
            }

            // Linear diffuse, sampled through the native UVs with leaf coverage
            // and triangle area weights. Preserve the colour break at the bend.
            float3 GrassTint(float t,float dryMix)
            {
                float3 foot=lerp(float3(.22044,.25857,.09823),float3(.45558,.31024,.19025),dryMix);
                float3 mid=lerp(float3(.23960,.28180,.11089),float3(.45965,.30861,.19170),dryMix);
                float3 end=lerp(float3(.25038,.27332,.10495),float3(.48163,.32355,.20810),dryMix);
                return mid+max(0.0,1-2*t)*(foot-mid)+max(0.0,2*t-1)*(end-mid);
            }

            // A dry rim against a surveyed stone or a wet half-metre cell
            // traps seed and fine debris. Measure from the nearest shared
            // edge within the existing footprint. The centre of that stone
            // remains excluded by the public root test in Shoot.
            float PocketRim(uint mask,uint2 cell,float2 uv)
            {
                if(mask==0u) return 0;
                uint bit=1u<<(cell.x+4u*cell.y);
                float2 q=frac(4*uv);
                float d=1;
                if(cell.x>0u && (mask&(bit>>1u))!=0u) d=min(d,q.x);
                if(cell.x<3u && (mask&(bit<<1u))!=0u) d=min(d,1-q.x);
                if((mask&(bit>>4u))!=0u) d=min(d,q.y);
                if((mask&(bit<<4u))!=0u) d=min(d,1-q.y);
                return 1-smoothstep(.09,.98,d);
            }

            // One established three-shoot bud supports a woodland sorrel.
            // Nine triangles total. The three inclined leaflets meet above a
            // shared petiole. All four parts share its wind and retirement.
            Blade Sorrel(float3 root,float3 ground,float4 seed,float2 weather,
                float bankHorizon,float amount,float damp,float cold,float vigor,
                uint slot,uint corner)
            {
                Blade o=(Blade)0;
                uint sector=corner/3u;
                uint v=corner%3u;
                float heading=6.2831853*seed.z;
                float2 lee=float2(cos(heading),sin(heading));
                float stalkM=.067+.077*seed.x+.040*vigor;
                float3 up=normalize(lerp(float3(0,1,0),ground,.34));
                float2 lean=lee*(.13+.21*seed.w)+.34*weather;
                float3 head=stalkM*normalize(up+float3(lean.x,0,lean.y));
                float3 n,delta,color;
                float u,t;
                float radius=.032+.016*seed.w+.012*vigor;
                float phase=(floor(seed.y*255)+.5)*(1./256.);
                if(slot==0u)
                {
                    // One narrow strip and a tapered second plane. Keep the
                    // tip on the shared junction as the crown sways.
                    bool endPoint=sector==0u ? v==2u : (sector==1u ? v!=0u : v==2u);
                    float2 rib=sector==2u ? lee.yx*float2(-1,1) : lee;
                    float side=v==1u || (sector==0u && v==2u) ? 1 : -1;
                    float3 axis=float3(rib.x,0,rib.y);
                    n=normalize(cross(head,axis)+.048*up);
                    float width=endPoint ? .00073 : .00127;
                    delta=(endPoint ? head : -.008*up)+axis*(side*width);
                    u=side;
                    t=endPoint ? 1 : 0;
                    color=lerp(float3(.049,.043,.012),float3(.095,.160,.023),t);
                }
                else
                {
                    uint tri=(slot-1u)*3u+sector;
                    uint leaf=tri>>1u;
                    bool second=(tri&1u)!=0u;
                    float turn=heading+2.0943951*leaf+.18*(frac(seed.x+.618034*leaf)-.5);
                    float2 dir=float2(cos(turn),sin(turn));
                    float3 wing=normalize(cross(up,float3(dir.x,0,dir.y)));
                    float3 axis=cross(wing,up);
                    float lift=.32*seed.w-.11+.21*(frac(.381966*leaf+seed.y)-.5);
                    u=second ? (v==1u ? 1 : -1) : (v==0u ? -1 : 1);
                    t=second ? (v==0u ? 0 : 1) : (v==2u ? 1 : 0);
                    // Absolute width, including at the base. A heart-shaped
                    // notch and a narrow attachment are cut in Leaf.
                    float reach=radius*(.84+.16*frac(.7548777*leaf+seed.w));
                    delta=head+reach*((axis+up*lift)*t+wing*(.57*u));
                    n=normalize(up-lift*axis-.28*u*wing);
                    float age=frac(.618034*leaf+seed.w);
                    color=lerp(float3(.033,.092,.021),float3(.171,.259,.036),
                        saturate(.44*vigor+.24*age+.43*t));
                    color*=.74+.35*seed.x;
                }
                o.root=root;
                o.world=root+delta*amount;
                o.clip=TransformWorldToHClip(o.world);
                o.normal=half4(n,bankHorizon);
                float frost=cold*damp*smoothstep(.35,1,t);
                o.color=half4(lerp(color*(1-.25*damp),float3(.64,.72,.78),frost),t);
                o.habit=half4(1,slot==0u ? 6 : 5,radius*.57,stalkM);
                o.detail=half4(u,0,damp*(1-frost),phase);
                return o;
            }

            Blade Shoot(uint vertex : SV_VertexID, uint patchIndex : SV_InstanceID)
            {
                Blade o=(Blade)0;
                float4 anchor=_BladeRoots[patchIndex];
                uint id=vertex/9u, corner=vertex%9u, slot=id&3u, tuft=id>>2;
                uint quadrant=tuft&3u;
                o.clip=float4(2,2,2,1);
                UNITY_BRANCH if((((uint)anchor.z>>(20u+quadrant))&1u)!=0u) return o;
                // Decode the actual two-metre triangle under this shoot.
                // Four subcells retain a common diagonal and shared edges.
                uint4 packed=(uint4)_BladeBeds[patchIndex];
                float4 odd=anchor.w+((float4)(packed&4095u)-_BladeBands.y)*_BladeBands.x;
                float4 even=anchor.w+((float4)(packed>>12u)-_BladeBands.y)*_BladeBands.x;
                float4 h=quadrant==0u ? float4(anchor.w,odd.x,odd.y,even.y) :
                         quadrant==1u ? float4(odd.x,even.x,even.y,odd.z) :
                         quadrant==2u ? float4(odd.y,even.y,even.z,odd.w) :
                                        float4(even.y,odd.z,odd.w,even.w);
                float stepM=.5*_BladeScale.x;
                float2 tile=float2(quadrant&1u,quadrant>>1u);
                float2 nw=anchor.xy+float2(tile.x,-tile.y)*stepM;
                uint2 coordinate=asuint((int2)round(nw*2));
                uint baseSeed=BladeMix((uint)_BladeBands.z^BladeMix(coordinate.x)^
                                       BladeMix(coordinate.y+0x7f4a7c15u));
                // A distant fan represents a separate rooted patch. Sharing
                // four blades at one point left an even array of bare gaps.
                // Only flowering stems need their petal triangles to agree.
                bool distant=(float)id<_BladeProjection.z;
                uint cluster=tuft>>2u;
                bool bud=!distant && slot<3u && (BladeMix(baseSeed^cluster^0x95e97abdu)&255u)<74u;
                uint rank=cluster*4u+(bud ? 0u : slot);
                uint key=BladeMix(baseSeed+(rank+1u)*0x9e3779b9u);
                float4 colony=Random4(key);
                // Deform the nested distribution using two independent
                // drifts. The roots stay put as higher tiers come and go.
                float2 uv=frac(Random4(baseSeed).xy+rank*float2(.75487767,.56984029)
                               +.271*(colony.xy-.5));
                uv=frac(uv+.125*float2(uv.y*(1-uv.y),uv.x*(1-uv.x))*(colony.zw*2-1));
                uint2 parcel=(uint2)(uv*4);
                uint tide=(uint)_BladeTides[patchIndex][quadrant];
                UNITY_BRANCH if(((tide>>(parcel.x+parcel.y*4u))&1u)!=0u) return o;
                float2 p=nw+float2(uv.x,-uv.y)*stepM;
                float y=uv.x>uv.y ? dot(float3(1-uv.x,uv.x-uv.y,uv.y),h.xyw)
                                  : dot(float3(1-uv.y,uv.y-uv.x,uv.x),h.xzw);
                float2 rise=uv.x>uv.y ? float2(h.y-h.x,h.y-h.w) : float2(h.w-h.z,h.x-h.z);
                float3 ground=normalize(float3(-rise.x,stepM,-rise.y));
                float above=y-_BladeScale.y;
                float3 root=float3(p.x,y,p.y);
                float d=distance(_WorldSpaceCameraPos,root);
                float ppm=_BladeProjection.x/(_BladeProjection.y>.5 ? 1 : max(.1,d));
                // Keep ranked roots identical through the distance bands.
                // A clump's mid-distance leaves persist until their projected
                // area drops, instead of losing the entire field at one radius.
                float rankEnd=16*floor((float)id*(1./16));
                float reach=distant ? _BladeScale.z :
                    (float)id<_BladeProjection.w ? _BladeWindow.w : _BladeScale.w;
                float field=1-smoothstep(_BladeProjection.z,_BladeFieldBand.x,rankEnd);
                float fade=saturate((_BladeFieldBand.z-rankEnd)/max(16,.24*_BladeFieldBand.z));
                if(!distant) reach+=max(0,_BladeFieldBand.y-reach)*field*fade;
                float amount=1-smoothstep(.76*reach,reach,d);
                // The last cohorts roll out continuously as their projected
                // footprint or the remaining view allowance shrinks.
                float order=rankEnd;
                float tail=min(.19*_BladeBands.w,192);
                if(!distant)
                {
                    float available=lerp(_BladeBands.w,_BladeFieldBand.z,smoothstep(.76*_BladeWindow.w,_BladeWindow.w,d));
                    // The outside prefix only spends spare allowance. Never
                    // let its upper bound clip a near, already issued cohort.
                    amount*=saturate((available-order)/min(max(16,tail),max(16,.19*available)));
                }
                float rim=_BladeWindow.z;
                float2 q=max(abs(p-_BladeWindow.xy)-.77*rim,0);
                amount*=1-smoothstep(.10*rim,.23*rim,length(q));
                amount*=smoothstep(4,8,ppm);
                // Thin the stand by complete rooted plants as its projected
                // density falls. Lowering all tips together produced a band
                // of dark stubble across the command/field transition. Each
                // stable key owns its whole fan, including the flower cup.
                // At half density retain one third at full height, one
                // third in transition and one third retired.
                float retire=.125+.75*((float)((key^(key>>16u))&65535u)*(1./65535.));
                amount=smoothstep(retire-.125,retire+.125,amount);
                amount*=smoothstep(.776,.84,ground.y)*smoothstep(.001,.068,above);
                UNITY_BRANCH if(amount<=0) return o;

                float2 station=(p+_RouteExtent.zw)/float2(_RouteExtent.x,_ParcelDepth);
                // Use moisture, drainage and exposed mineral. Do not inherit
                // parcel wear or the old prospective rut multiplier in alpha.
                float3 soil=SAMPLE_TEXTURE2D_LOD(_Habitat,sampler_LinearClamp,station,0).rgb;
                float2 bankUV=(p-_BankArea.xy)/_BankArea.zw;
                float4 bank=SAMPLE_TEXTURE2D_LOD(_BankFloor,sampler_LinearClamp,bankUV,0);
                float tidal=1-smoothstep(.54,4.15,above);
                float2 rimMetres=min(station,1-station)*float2(_RouteExtent.x,_ParcelDepth);
                float inland=smoothstep(0,14,min(rimMetres.x,rimMetres.y));
                float edge=max(tidal,1-inland);
                bank.r=MeadowWater(soil,bank,above,inland);
                float light=Glade(anchor.z,.5*(tile+uv));
                float shade=saturate(-light+.34*bank.b+.18*bank.g);
                float opening=saturate(light);
                float hollow=lerp(soil.g,bank.a,edge);
                // Match the broad seed and sedge belts on ValleySurface. Warp
                // the shorter hummocks across the strike, then split their
                // margins into ribbon-like runs of flowers. No tile phase.
                float2 strike=_BedrockFrame.xy;
                float2 bed=BedStation(p);
                // The exact triangle still seats the plant. Blend the two
                // surveyed edge slopes across it for habitat, otherwise
                // a whole aspect changes along the triangle diagonal.
                float2 bedRise=float2(lerp(h.y-h.x,h.w-h.z,uv.y),lerp(h.x-h.z,h.y-h.w,uv.x));
                float2 downhill=-bedRise*rsqrt(stepM*stepM+dot(bedRise,bedRise));
                float exposure=saturate(.5+1.62*dot(downhill,strike));
                float raised=smoothstep(1.5,15,above);
                // Outside the inland map a repeated row of dry soil used
                // to bleach even sheltered bank plants. Follow the local
                // bank moisture and fine sediment on that side of the join.
                float supply=lerp(.61*soil.r+.39*soil.g,.72*bank.r+.28*bank.a,edge);
                float4 heather=HeathFold(bed,downhill,bank);
                float lens=heather.x;
                float4 look=MeadowHabit(supply,lerp(soil.b,heather.z,edge),_RidgeHeathLook);
                float2 runs;
                float lowland=MeadowReach(above,bank.g,heather.w);
                float3 patchSlope=MeadowRuns(p,bed,hollow,lens,lowland,runs);
                float3 flankBed=MeadowFlankArea(downhill,above,bank,heather)
                                *MeadowFlank(downhill,bank,heather,runs,patchSlope);
                float flankRoots=flankBed.x+flankBed.y;
                float bend=runs.x, saddle=runs.y;
                float pocket=patchSlope.x;
                float2 spread=-patchSlope.yz;
                spread*=rsqrt(.18+dot(spread,spread));
                float tuftCore=smoothstep(.24,.77,pocket+.23*(saddle-.5)+.14*(bend-.5));
                float age=saturate(.71*saddle+.46*pocket+.19*colony.w-.18);
                // The broad damp bank is not a flooded reed bed. Restrict
                // emergent canes to low, sheltered toes. Fine sediment in
                // hollows carries them slightly higher than on bare slopes.
                float seep=1-smoothstep(.24+.19*hollow,.77+.27*hollow+.12*pocket,above);
                seep*=smoothstep(.80,.955,ground.y);
                float wet=saturate(lerp(supply,bank.r,edge)
                                   +.26*tidal+.35*seep+.27*(hollow-.5)+.23*(pocket-.5));
                // Carry living canes only where the same depositional lobe
                // feeds the mature reed. Surface wetness alone filled every
                // gap in the native stand with a second row of tall blades.
                float2 shoal=MarshGrowth(p,above,ground.y,hollow,pocket);
                float marsh=shoal.x;
                float channel=smoothstep(.39,.76,.65*wet+.38*seep+.18*hollow);
                float reed=marsh*channel*seep*(1-.65*shade);
                // A gravel bar carries grasses in its damp interstices. The
                // fines channel is a sediment measurement, not a rock mask.
                // Keep the exposed coarse patches and the toes of the banks
                // different, even along one reach of the river.
                float bedRock=saturate(.58*heather.z+.42*(1-bank.a));
                float raw=lerp(soil.b,bedRock,edge);
                float mineral=saturate(raw+.92*(1-ground.y)-.23*reed);
                float seam=smoothstep(.24,.64,mineral)*smoothstep(.29,.74,pocket+.22*hollow);
                // A mixed grass margin lies between dry seed and wet
                // rush. The shared habitat response already contains
                // moisture, so keep its influence on each shoulder broad.
                float maturity=.19*(saddle-.5)+.23*(.5-pocket)+.13*(bend-.5);
                float basin=.45*supply+.28*heather.y+.22*bank.r+.14*(1-raised)-.09*exposure;
                float cool=smoothstep(.12,.87,basin+.13*(bank.a-.5)+.10*look.y-.47*maturity);
                float dry=smoothstep(.11,.91,.29+.15*raised+.16*exposure+.11*lens-.25*supply
                    +.15*(.5-heather.y)-.11*shade+.11*look.x+maturity);
                dry*=1-.63*max(cool,seep);
                float sedge=saturate(.53*smoothstep(.12,.92,wet+.12*shade+.12*seam)+.47*cool);
                // Wind-exposed heath runs with the grain of the slope.
                // Cool hummocks, tawny tops and rusty bilberry sit either
                // side of moist dark drainage paths.
                float margin=1-abs(light);
                float crest=smoothstep(2.8,17,above)*(1-.74*shade)*(1-.78*reed);
                float wash=saturate(.59*bend+.41*saddle+.19*(pocket-.5));
                float heath=smoothstep(.42,.74,.52*wash+.33*seam+.28*age+.27*pocket-.14*hollow)
                            *crest;
                float straw=smoothstep(.32,.74,.46*(1-wash)+.28*age+.19*opening+.36*dry-.18*shade)
                            *(1-.7*seep);
                float stand=smoothstep(.25,.77,.22*bend+.38*saddle+.23*pocket+.38*heather.y+.11*hollow-.13);
                float flood=smoothstep(.17,.83,.45*wet+.34*bend+.49*pocket+.21*hollow-.22*shade);
                float levee=smoothstep(.11,.65,above)*(1-smoothstep(1.7,5.8,above))*flood;
                // Coarse substrate can support a nearly closed mat. Separate
                // an eroding cut from a stony but sheltered shoulder.
                float nurse=saturate(.58*bank.g+.23*bank.b+.24*bank.a+.36*heather.y);
                float scour=.17+.54*heather.z-.34*heather.y+.43*heather.w+.17*exposure
                    +.18*(.5-pocket)-.16*bank.r-.09*cool+.11*look.w;
                float exposed=max(heather.w,mineral*smoothstep(.29,.84,scour));
                // Moisture alone cannot locate a tree. Use the surveyed
                // light, stem litter and relief. Break up the deep duff
                // around boles while retaining the wet rim of the hollow.
                float wood=smoothstep(.14,.84,.63*shade+.59*bank.g+.23*bank.b-.19*opening);
                float duff=wood*smoothstep(.31,.74,.64*(1-pocket)+.26*bank.g+.18*(1-saddle)-.14*wet);
                // This is scarcity of soil on a stony shoulder. Individual
                // bare rock interiors belong in the public root mask.
                float thinSoil=smoothstep(.36,.78,.46*heather.z+.31*mineral+.36*(1-pocket)
                             +.16*exposure-.31*heather.y-.15*wet)*(1-reed)
                             *smoothstep(.26,.68,.60*mineral+.57*heather.w+.22*wood);
                float cover=.48+.13*opening-.11*shade+.17*wet+.34*reed+.43*(pocket-.39)
                            +.26*nurse+.17*seam+.13*margin+.47*(stand-.31)+.47*levee;
                // Colonies thin by losing shoots. Scaling every member down
                // on the same gradient left the entire creek bank mown flat.
                // Keep a short first flush in a grassy opening. At the
                // woodland edge it gives way to the actual ground material.
                float mat=smoothstep(.12,.84,.42*wet+.56*hollow+.31*pocket+.22*shade+.26*stand);
                float fringe=smoothstep(.008,.31,above)*(1-.69*seep+.46*marsh*seep);
                // Moisture retained along a fold carries a loose overstorey
                // of fescue above shorter green blades. Keep the channels
                // of exposed grit and the deep duff around actual roots.
                float swale=smoothstep(.26,.80,.44*stand+.20*mat+.27*saddle
                            +.21*tuftCore+.19*nurse+.11*opening-.21*duff-.28*thinSoil);
                // A shared patch of fine soil feeds the whole rootstock.
                // Gravel in a sheltered pocket used to thin it twice, once
                // as exposed mineral and again as thin soil. Retain bare
                // stone, steep faces and open silt between the tussocks.
                float rootstock=smoothstep(.22,.79,.43*tuftCore+.21*stand+.27*nurse
                    +.19*margin+.23*wet+.18*seam-.21*duff)
                    *(1-seep)*(1-smoothstep(.68,.96,exposed));
                // A pocket can retain soil on a mineral shoulder. Keep
                // the headwall and the physical triangle and cut masks.
                float bare=max(heather.w,exposed*(1-.62*rootstock)*(1-flankRoots));
                // Follow the same stem litter as the ground underneath.
                // A damp fold carries a ribbon of ferns. Break the ribbon
                // into individual beds, leaving the collars of trees and
                // the eroding side of a rock to the litter and scree.
                // The low flooded reed community has a separate envelope.
                float collarLitter=smoothstep(.63,.98,bank.g);
                float coppice=saturate(wood+.28*shade+.26*bank.g)*(1-seep);
                float runner=smoothstep(.36,.75,.51*saddle+.28*bend+.24*wet+.17*hollow
                    -.21*collarLitter-.19*mineral);
                float refuge=smoothstep(.27,.76,.45*runner+.33*tuftCore+.23*pocket
                    +.14*wet-.24*duff-.14*thinSoil-.11*collarLitter);
                float firstGrowth=(.28+.38*mat+.23*rootstock)*fringe;
                cover=saturate(max(cover,firstGrowth));
                // Same public catchment and fixed planting points through
                // the study. The field sets the company that grows on a
                // hummock, without moving a single root or mask.
                float2 breaks=MeadowBreaks(runs,pocket,bank.r,lerp(soil.b,heather.z,edge),heather.y);
                float region=RidgeStudyAt(p,1);
                float4 tuftBed=MeadowStand(runs,pocket,breaks,bank.r,bank.g,heather.y,region);
                float3 growthBed=MeadowGrowth(runs,pocket,bank.r,lerp(soil.b,heather.z,edge),
                                              heather.y,lowland)*(1-coppice);
                // A tussock keeps an upright heart in a dry opening. The
                // dripline carries ferns along its lee, with last year's
                // leaves behind them. Grit thins a stand from below.
                float crownSeat=smoothstep(.16,.68,tuftBed.x+.19*wet-.19*thinSoil-.12*collarLitter);
                float skirtSeat=saturate(4*tuftBed.x*(1-tuftBed.x));
                float driftSeat=saturate(.73*tuftBed.y+.36*skirtSeat+.23*runner-.31*duff);
                float grassBed=(.11+.68*crownSeat+.21*skirtSeat)*(1-.27*tuftBed.w);
                float forestBed=saturate(.055+.66*refuge+.37*driftSeat+.27*crownSeat-.29*tuftBed.z);
                // Drip lines are not the centres of the trees. Accumulate
                // lime-green fans in crescents around lit gaps. Their
                // interiors keep dark, low litter and old folded leaves.
                // Ripened grass runs along the dry side, with real breaks
                // across the stony washes. All ranks share a world seed.
                float rootEdge=4*bank.g*(1-bank.g);
                float stoneToe=PocketRim(tide,parcel,uv)*smoothstep(.56,1.63,above);
                float wetRim=saturate(.67*rootEdge+.59*stoneToe+.37*margin+.26*bank.b);
                float breakLine=smoothstep(.31,.78,.51*breaks.x+.44*breaks.y
                    +.28*(1-saddle)+.24*thinSoil-.18*wetRim);
                // Damp ground sustains a run, but only part of the run
                // carries a mature crown. The finer, metre-scale pockets
                // split the dripline into colonies. Sheltered stone toes
                // trap runners while stems leave a collar of old leaves.
                float rhizome=smoothstep(.39,.70,.60*pocket+.20*saddle+.20*bend+
                    .12*(wet-.5)+.17*stoneToe+.08*rootEdge-.19*collarLitter-.11*thinSoil);
                float fernRun=smoothstep(.32,.76,.45*wetRim+.39*wet+.21*tuftBed.y+
                    .13*wood-.19*duff-.26*exposed-.045)*rhizome*(1-seep)*(1-breakLine);
                fernRun=max(fernRun*(1-flankBed.x),flankBed.y);
                float mulch=smoothstep(.34,.83,.61*bank.g+.42*wood+.24*tuftBed.z-
                    .31*pocket-.18*driftSeat);
                float catchment=saturate(.69*wood+.26*bank.g+.22*stoneToe);
                mulch=max(mulch,catchment*(1-.94*fernRun))*(1-seep)*(1-bare);
                float rimMat=saturate(fernRun+.46*mulch+.31*stoneToe);
                float colonyCover=max(lerp(grassBed,forestBed,coppice),rimMat);
                colonyCover*=1-.77*breakLine*(1-.71*mulch);
                colonyCover*=1-(.56+.18*collarLitter)*coppice*(1-fernRun);
                // Hold a connected heart in the green runs. On their
                // washed sides lose complete roots, leaving a few strays
                // among the low stones. No change to the submitted prefix.
                colonyCover=lerp(colonyCover,.91,.58*growthBed.y+.32*growthBed.z);
                colonyCover*=1-.86*growthBed.x*(1-rimMat);
                // Redistribute the same seeded fans into connected mats
                // and leave the downhill tongues of loose gravel open.
                colonyCover=max(colonyCover*(1-flankBed.z),flankRoots);
                cover*=lerp(colonyCover,1,seep);
                // Remove whole shoots from washed gravel. Keep a few
                // strays beside the main fan and leave uphill roots alone.
                cover*=lerp(1.0,.014+.79*marsh*marsh,shoal.y);
                cover*=(1-bare)*(1-.22*duff)*(1-.37*thinSoil*(1-rootstock));
                cover*=1-.18*(1-tuftCore)*(1-.74*wood)*(1-reed);
                UNITY_BRANCH if(cover<=0) return o;
                amount*=smoothstep(-.04,.04,cover-colony.z);
                amount*=1-Damage(p);
                UNITY_BRANCH if(amount<=.001) return o;

                float cold=RidgeColdBelt(y);
                float damp=saturate(_RidgeClimate.y);
                float ripe=saturate(.51*age+.66*(1-wet)+.36*colony.w-.27-.23*shade);
                // The flowering drift has its own catchment-scale boundary.
                // Amber in the wet meadow, violet and cream on the dry verge.
                float drift=Colony(bed*float2(.118,.41)+float2(.45*wet,1.84*saddle+.38*pocket));
                float rimGrowth=1-smoothstep(.07,.31,abs(.56*bend+.44*heather.y+.22*(saddle-.5)-.52));
                float bloom=smoothstep(.48,.78,.54*drift+.39*rimGrowth+.21*seam+.12*heath)
                            *saturate(.61+.42*opening+.13*margin)*(1-.89*shade)*(1-reed)*(1-cold);
                // Moist, open pockets sustain a band of broad basal leaves.
                // Tussocks ripen on the shoulder above it. Both fields are in
                // surveyed metres and share the bend with the underlying soil.
                float bankShade=saturate(.71*wood+.42*shade+.18*seam);
                float brake=smoothstep(.33,.74,.47*saddle+.26*bend+.29*wet
                          +.28*bankShade+.16*pocket-.23*thinSoil-.26*duff-.13)
                          *(1-reed);
                float understory=lerp(saturate(driftSeat+.29*refuge-.33*tuftBed.w),1,seep);
                brake=max(brake*understory,fernRun);
                float hay=smoothstep(.42,.79,.48*(1-saddle)+.29*rimGrowth
                        +.26*age+.26*dry+.18*exposure-.36*wet-.13*wood)
                        *(1-.84*brake)*(1-reed)*(1-cold);
                hay=max(hay,flankBed.x*dry*(1-cold));
                // Break the meadow into separate flowering runs. The lee of a
                // stone and the side of a hollow receive the first flowers.
                float colonyEdge=1-smoothstep(.04,.26,abs(bend+.32*(saddle-.5)
                                 +.16*(pocket-.5)-.53));
                float flush=smoothstep(.32,.76,.52*colonyEdge+.31*drift+.23*seam
                           +.24*margin+.15*opening-.34*duff-.25*thinSoil-.23*shade)
                           *(1-.88*wood)*(1-reed)*(1-cold);
                bloom=saturate(max(bloom*(.49+.51*colonyEdge),flush))
                    *lerp(1-.88*max(fernRun,mulch),1,seep);
                float4 cohort=Random4(BladeMix(key^0xa9841c4fu));
                // Last year's culms remain on the wet bank. The root water
                // table alone says very little about their age. Catch a mat
                // of spent leaves against shoulders and in sheltered pockets,
                // then let new spears rise through openings in that mat.
                // These fields do not affect rooted sites or their budgets.
                float4 study=clamp(_RidgeHeathLook,-1,1);
                float bankLife=saturate(.49*tidal+.33*seep+.31*levee+.19*reed);
                float wrack=smoothstep(.29,.78,.49*drift+.33*(1-saddle)+.19*(1-pocket)
                    +.18*(.5-hollow)+.11*study.x+.09*study.z);
                float driftBed=smoothstep(.24,.79,.51*(1-bend)+.38*drift+.24*(1-tuftCore)
                    +.25*(.5-bank.a)+.30*study.w-.15*study.y);
                float lodge=driftBed*saturate(.14+.46*bankLife+.27*wrack+.19*duff+.14*exposure+.24*study.w);
                float oldStand=saturate(.06+.52*wrack+.11*bankLife+.13*dry+.12*duff
                    +.12*wood+.11*lodge-.10*tuftCore-.14*study.y+.17*study.w);
                bool flower=bud && cohort.x<bloom;
                bool petal=flower && (slot==1u || slot==2u);
                // Moist hollows form continuous patches. Leave dry shoulders
                // to bunch grass and the flood line to sedges. Reuse a bud
                // only as a whole so wear, water and construction stay exact.
                float carpet=smoothstep(.30,.78,.48*bankShade+.39*refuge+.25*wet
                     +.23*drift+.15*duff-.15*collarLitter-.18*thinSoil-.16*exposure);
                float sorrelBank=saturate(coppice+.38*refuge)*(1-seep)*(1-reed);
                float matting=carpet*sorrelBank*(1-bare)*(1-.63*cold);
                // A stand of sorrel catches the dappled light in the
                // openings between the much larger arching fronds.
                float sorrelPatch=saturate(matting*(.87+.51*region))*(1-.91*fernRun);
                UNITY_BRANCH if(bud && !flower && cohort.z<sorrelPatch)
                {
                    float flutter=sin(dot(p,float2(.66,.43))+1.76*_ValleySeconds);
                    float2 driftWind=float2(.139,.057)*(flutter+.26*_RidgeClimate.x)*(1-.73*wood);
                    return Sorrel(root,ground,cohort,driftWind,bank.b*RidgeHorizonSpan(p,_BankArea),
                        amount,damp,cold,carpet,slot,corner);
                }
                // The persistent outer prefix owns independent roots. A
                // single compact flower spike uses its own three triangles,
                // without borrowing another shoot or shifting any seeds.
                bool raceme=distant && cohort.y<(.055+.18*flush)*bloom;
                uint member=petal ? 0u : slot;
                float4 stem=Random4(BladeMix(key+(member+1u)*0x9e3779b9u));
                // Ripe sprays gather in the lee of an exposed tuft. Keep
                // the flowering slots on their shared stem, even in wind.
                float earBed=smoothstep(.25,.75,.23*drift+.31*dry+.27*age+.25*tuftCore
                             +.16*opening+.22*reed-.32*wood-.14*seep+.23*study.z-.20*lodge);
                // Choose one crown for all three members before assigning
                // seed heads. A seeded clump keeps its central spear. The
                // inspection prefix fills the gaps with small new shoots,
                // without growing another mature canopy over the first.
                bool newLeaf=(float)id>=_BladeProjection.w;
                bool fieldFan=(float)id<_BladeFieldBand.x;
                float bracken=max(fernRun,(.10+.55*rhizome)*brake+.19*stoneToe*rootstock);
                bracken*=1-reed;
                bool fernCrown=bud && !flower && cohort.y<(newLeaf ? .26 : .87)*bracken;
                bool head=!flower && !raceme && !fernCrown && member==0u &&
                    cohort.y<(.055+.45*earBed+.38*reed)*(.48+.39*stand+.13*swale);
                bool spray=raceme || head;
                bool stalk=spray || flower;
                float spike=stalk ? 1 : 0;
                // The long leaves use a folded strip. Short companion
                // leaves share a heel on plants at the base of a tussock.
                uint leafId=corner/3u, vtx=corner%3u;
                // Keep pioneers on the damp margins. Use the permanent
                // rank of the shoot, never the camera's current tier.
                float pioneer=fieldFan ? .36 : newLeaf ? .015 : .094;
                bool frond=fernCrown || (!bud && !stalk && stem.z<pioneer*bracken*(1-.42*thinSoil));
                float fern=frond ? 1 : 0;
                // Height, opening and fall belong to the same rooted shoot.
                float unfurled=saturate(.62*stem.w+.48*age+.20*nurse);
                float cushion=saturate(.33*mat+.34*nurse+.28*stand+.21*pocket-.39*exposed);
                // Long moist runs break into hummocks. A deep heart carries
                // tall, overlapping leaves. Keep the drier seams low and
                // grassy, even when both sides are under the same canopy.
                float heart=smoothstep(.29,.79,.52*tuftCore+.38*drift+.21*margin
                           +.29*wet+.16*bankShade-.25*duff-.24*thinSoil-.22);
                float verge=1-smoothstep(.09,.38,abs(.65*drift+.35*pocket-.50));
                float herbBed=smoothstep(.29,.72,.25*bend+.32*drift+.26*wet+.25*wood
                    +.17*shade+.28*heart-.26*exposure-.25*thinSoil-.16*duff);
                float herbChance=herbBed*(.07+.31*heart+.16*verge)*(1-.83*reed)*(1-.53*exposed);
                float broadleaf=lerp(driftSeat*(1-.67*crownSeat)*(1-.54*tuftBed.w),1,seep);
                // At the bole, a share of the rooted understorey is
                // last season's curled leaves. Reuse an entire three-
                // triangle blade, never add an overlay or a second draw.
                bool fallen=!stalk && !frond && !bud && frac(cohort.z+.691*stem.y)<.74*mulch;
                bool rosette=fallen || (!stalk && !frond && cohort.y<herbChance*broadleaf);
                float herb=rosette ? 1 : 0;
                // Use each nine-vertex allowance for either a low fan or
                // an arch with a real shoulder. A rosette is a family of
                // curved leaves on neighbouring roots and shared buds,
                // never a repeated three-point stamp on every root.
                bool grass=!stalk && !frond && !rosette;
                float tillerChance=newLeaf ? .31+.43*cushion : .22+.38*rootstock+.21*cushion-.25*reed;
                bool tiller=grass && !fieldFan && stem.x<tillerChance;
                bool paired=tiller && stem.w>.29;
                float lowFan=saturate(.07+.17*swale+.45*crownSeat+.28*skirtSeat-.17*wood-.41*reed);
                bool basal=grass && !newLeaf && !tiller && stem.y<lowFan*tuftCore;
                bool fan=(tiller && !paired) || basal;
                // This choice uses the seeded plant, never the lens. At a
                // tier change an existing blade cannot turn into three.
                uint budSeed=key+(fan ? member*0x94d049bbu : 0u);
                float4 vane=fan ? Random4(BladeMix(budSeed+(leafId+1u)*0x7f4a7c15u)) : stem;
                float shoulder=fan ? (float)leafId-1.0 : 0;
                float paper=smoothstep(.31,.71,oldStand+.42*(cohort.x-.5)+.31*(vane.z-.5)
                            +.11*abs(shoulder)-.23*rootstock)*(1-fern)*(1-spike)*(1-herb);
                float laid=lodge*(.27+.73*paper)*(1-spike)*(1-fern)*(1-herb);
                float spear=smoothstep(.25,.80,.51*tuftCore+.24*swale+.20*age+.25*cohort.z
                            -.27*lodge-.21*paper+.13*study.y);
                float yaw=6.2831853*cohort.w+2.3999632*member+.51*stem.y;
                float sweep=4.10*bend+1.63*saddle+.82*downhill.y;
                float angle=yaw+(.37+.34*stand)*sin(sweep-yaw)
                           +shoulder*(.86+.61*vane.x)+.48*(vane.z-.5);
                // Curl away from the centre of each clump. The three
                // members of a shared crown mature at different angles.
                float reachOut=saturate(.54*unfurled+.35*stem.y+.31*(1-tuftCore));
                if(fernCrown) reachOut=member==0u ? .07+.32*stem.w : .58+.37*stem.y;
                if(rosette || fernCrown) angle=yaw+.87*(stem.w-.5)+.43*(pocket-.5);
                float2 axis=float2(cos(angle),sin(angle));
                float arch=(.32+.45*stem.z+.15*sedge+.21*age)*(1-(.31+.29*spear)*reed)
                         +.19*paper+.29*laid;
                arch=arch*(.76+.42*vane.y)+.11*abs(shoulder);
                if(tiller) arch+=.12+.16*abs(shoulder);
                // Let dense shelves carry a connected upper layer. Short
                // moss and pioneer grass take over at the broken margins.
                float crown=saturate(.49*swale+.22*tuftCore+.24*stem.w+.18*age-.24*wood);
                float sward=.28+.12*age+.14*sedge+.10*opening+.055*margin+.19*stand+.13*nurse;
                sward+=(.055+.18*crown)*(1-reed)*(1-.72*thinSoil);
                // Low arching sedges, old crossing straps and tall live reed
                // heads overlap. Keep a long leaf even where it lies flat.
                float cane=(.18+.44*spear+.23*cohort.z+.28*spike)*(.55+.45*tuftCore);
                // A short green floor leaves room for elevated fronds, flower
                // stems and warm panicles to catch light above it.
                sward*=lerp(1-.49*brake,1+.39*hay+.23*flush,spike);
                float lengthM=(sward+reed*cane)*(.74+.37*stem.w)*(1-.18*shade)*(1-.22*exposed);
                lengthM*=1+(.19*spear-.09+.15*paper)*(1-reed)*(1-spike);
                lengthM*=fan ? (.76+.41*vane.w)*(1-(.12+.19*vane.y)*abs(shoulder)) : 1;
                float mature=lerp(.81,1.22,tuftCore)+.16*dry+.05*opening;
                lengthM*=lerp(mature,1,reed);
                // Seed-bearing culms rise just above their own tussock.
                // Keep every member of a cupped flower on its shared stem.
                float lift=spray ? .11+.21*stem.z : .24*spike;
                lengthM=min(2.22,lengthM*(1+lift)*(.82+.28*cohort.z));
                // Field panicles clear the tuft by a few hand spans.
                // Reserve the long cane for rushes. All six petals share
                // the stem's root, cohort and reach through the whole arc.
                float meadowReach=.29+.18*cohort.z+.20*swale+.13*tuftCore+.10*spike;
                lengthM=min(lengthM,lerp(meadowReach,2.22,reed));
                // Patches read as velvet at range, individual shoots close
                // up. Shorter shaded leaves accumulate between the tussocks.
                float young=(!stalk && !frond && newLeaf) ? 1 : 0;
                float juvenile=.37+.25*colony.z+.17*cushion+.20*stem.y;
                lengthM*=lerp(1,min(1,juvenile),young);
                lengthM*=1-.12*heath*(1-spike);
                // Individual stalks rise through a lower, connected mat.
                // Short, opening leaves run down the outer slope of each
                // clump while the central spears stand above the crown.
                float mantleGrowth=saturate(.47*rootstock+.28*tuftCore+.24*stem.y+.22*spear);
                if(grass)
                {
                    // Yielding short growth threads between taller waves
                    // of living sedge and last season's curling flags.
                    float middle=lerp(.57,.97,saturate(.61*heart+.49*mantleGrowth+.21*verge));
                    lengthM*=lerp(middle,1,max(reed,.74*paper));
                }
                float nest=saturate(.23*duff+.27*thinSoil+wood*(.06+.13*fern+.09*(1-pocket)));
                lengthM*=1-nest*(1-.57*spike);
                // The low leaves spread beyond their petiole, while the
                // sheltered centre carries a younger, more upright leaf.
                float folded=1-reachOut;
                if(rosette) lengthM=(.18+.10*cohort.z+.16*vane.y+.19*heart+.10*verge)
                    *(1-.33*young)*(1-.38*nest);
                if(frond) lengthM=(.24+.24*unfurled+.16*rootstock+.11*cohort.x)
                    *(.64+.32*rhizome+.17*brake)*(1-.34*nest)*(newLeaf ? .54+.31*stem.y : 1);
                // Use the same root key through every prefix. Smooth edge
                // weights leave the wet toe, native herbs and ferns alone.
                // Use the measured leaf arc throughout the ordinary meadow.
                // The study can favour either growth form, never enable it.
                float meadowMix=1-seep;
                float tuftMix=grass ? meadowMix : 0;
                float shelter=saturate(.67*crownSeat+.22*tuftCore+.21*wet+.16*cohort.x-.18*thinSoil);
                float skirt=saturate(.65*skirtSeat+.23*crownSeat+.28*drift-.17*dry-.19*wood);
                float ageFlag=saturate(.48*dry+.46*paper+.33*age+.26*exposure-.29*wet);
                float shortGrass=saturate(.31+.35*dry+.23*exposure+.27*thinSoil+.26*tuftBed.w
                    +.17*ageFlag-.28*wet-.46*crownSeat-.18*tuftBed.y);
                shortGrass=lerp(shortGrass,1,growthBed.x);
                float sunTussock=smoothstep(.22,.77,.46*skirtSeat+.42*stand+.35*straw+
                    .19*wetRim-.34*shade-.21*breakLine)*(1-seep);
                shelter=lerp(shelter,1,sunTussock);
                float rideMix=lerp(shortGrass*(1-.84*sunTussock),saturate(region),.74*abs(region));
                float4 tuftArc=GrassTuft(rideMix,shelter,skirt,ageFlag);
                float stature=.53+.19*vane.w+.11*stem.y+.08*cohort.z+.20*crownSeat;
                stature*=1-.24*young-.18*nest-.14*abs(shoulder);
                tuftArc*=stature;
                // Seed heads keep their petals together. An inland culm
                // emerges a short distance above its own stand. True reeds
                // retain their native reach only at the wet toe.
                if(stalk)
                {
                    float headReach=.10+.065*cohort.z+tuftArc.y;
                    lengthM=lerp(lengthM,min(lengthM,headReach),meadowMix);
                }
                float swell=sin(dot(p,float2(.66,.43))+1.76*_ValleySeconds);
                float gust=sin(dot(p,float2(.24,-.37))-_ValleySeconds*1.08);
                // Shared sweep in the exposed upper storey. An outer leaf
                // bends away from its clump, a young inner one stays higher.
                // Keep ribbon width perpendicular to the resulting lean.
                // Share the canopy's travelling wave. The slower cross gust
                // moves the live outer leaves, with much less lift under the
                // standing culms. Each flower uses its whole stalk's phase.
                float2 wind=float2(.149,.057)*(.79*swell+.27*gust+.31*_RidgeClimate.x)
                           +float2(-.031,.083)*(gust-.17*swell)*(.54+.37*age);
                wind*=.87+.38*stem.x-.58*laid;
                float spill=(.22+.39*(1-tuftCore))*(1-.67*reed)*(1-.48*spike);
                float bearing=spray ? .71+.19*age : 1-.43*spike;
                float2 lean=axis*(arch*bearing)+spread*spill+.31*downhill
                           +float2(.19,.077)*(1-.84*wood)*(.55+.65*age);
                lean*=1-.19*crown;
                // Lay the older fans across one another in whole swaths.
                // The local facet determines where the lower edge comes to
                // rest. Do not move the socket along the bank or into water.
                float2 sweepDir=strike*(2*saddle-1)+float2(1.1,.41)+.69*downhill;
                lean=lerp(lean,.75*axis+.98*sweepDir+.36*spread,.73*laid);
                if(rosette)
                {
                    lean=axis*(.47+.64*reachOut)+.37*spread+.18*downhill;
                    wind*=.32+.16*folded;
                }
                if(frond)
                {
                    lean=axis*(.25+1.04*reachOut+.12*stem.x)+.17*spread+.25*downhill;
                    wind*=.31+.19*reachOut;
                }
                // Older stems bow out over the water. Keep shoots in the
                // protected crown upright, while the edge fans downhill.
                lean+=downhill*reed*(.35+.56*(1-tuftCore)+.32*spike);
                float2 ribAxis=lean+.16*axis;
                ribAxis*=rsqrt(max(1e-6,dot(ribAxis,ribAxis)));
                float2 ribbon=float2(-ribAxis.y,ribAxis.x);
                float2 flex=lean+wind*(1-.62*shade);
                flex*=min(1,.94/max(.001,lengthM*length(flex)));

                float collar=lerp(.39+.21*stem.x+.08*age,.32+.25*vane.x,laid);
                if(frond || rosette) collar=.36+.17*stem.x+.08*folded;
                collar=lerp(collar,.5,tuftMix);
                float t=fan ? (vtx==2u ? 1 : 0) :
                    (corner==8u ? 1 : (corner==0u || corner==1u || corner==4u) ? 0 :
                    lerp(collar,.62+.12*stem.z-.04*reed,spike));
                if(petal) t=1;
                float side=fan ? (vtx==0u ? -1 : 1) :
                    (corner==0u || corner==2u || corner==3u || corner==6u ? -1 : 1);
                // Keep a sheath around the fine side shoots. At the eye
                // the stems transmit less than the grass around them.
                float grouped=1-smoothstep(21,81,ppm);
                float resolved=smoothstep(57,158,ppm);
                float tissue=petal ? 0 : smoothstep(81,158,ppm)*(1-.48*spike);
                float fiber=lerp(1,.72+.30*juvenile,young);
                float filamentM=(.0051+.0053*vane.y+.0024*sedge+.0019*cushion+.0016*reed)*fiber;
                float halfPixels=1.16+.57*vane.z+.27*reed+.18*stand+.27*mat+.27*rootstock;
                halfPixels*=1+.24*laid+.13*paper+.09*(1-spear);
                halfPixels=lerp(halfPixels,1.08+.52*vane.z,resolved);
                float bladeWidth=clamp(halfPixels/max(1,ppm),filamentM,.070+.019*sedge);
                // A fork needs room for two leaves at command scale. Its
                // footprint used to be capped below that of a single blade.
                // All organs stay inside the existing 96 mm page allowance.
                if(paired) bladeWidth=min(.088,bladeWidth*(1.81+.33*tuftCore));
                if(frond) bladeWidth=min(.096,lengthM*(.090+.038*stem.y+.019*unfurled));
                // A broad dock leaf opens over dark litter, thinner
                // leaves stand at its fringe. Fade distant packets of
                // grass into the meadow without widening every blade.
                if(rosette) bladeWidth=(.033+.023*vane.w+.018*heart+.013*verge)*(1-.27*young);
                if(grass) bladeWidth*=lerp(1,.57+.16*wet+.13*sedge,grouped*(1-laid));
                if(fan) bladeWidth*=.69+.19*reed;
                if(grass) bladeWidth*=1-seep*(.31+.23*spear);
                // Area per metre of connected blade gives the physical width.
                // Group a few fibres under projection. No upright cards as
                // wide as the tuft is tall at the outer command tier.
                float filmWidth=lerp(0.001656,0.002599,shelter);
                float halfWidth=max(.5*filmWidth,(.56+.32*vane.z+.21*crownSeat)/max(1.0,ppm));
                halfWidth=min(halfWidth*(paired ? 1.43 : 1),.14*tuftArc.y+.014*tuftArc.x);
                bladeWidth=lerp(bladeWidth,min(bladeWidth,halfWidth),tuftMix);
                if(flower) bladeWidth=clamp(.62/max(1,ppm),.0028+.0021*stem.y,.013);
                if(spray) bladeWidth=lerp(.008+.006*stem.y,.011+.010*stem.y,grouped)
                    *(raceme ? 1+.41*flush : 1+.25*reed);
                // Carry the living leaf through the midrib. Daughter
                // leaves share a broad sheath before the blades part.
                // The slender heel opens at the collar. A fan carries the
                // spread of several leaves when its individual ribs merge.
                float heel=lerp(.56+.19*vane.x,.91,resolved);
                float mantle=fan ? .86+.14*grouped : t==0 ? heel : .72+.24*vane.x+.04*laid;
                if(rosette) mantle=t==0 ? .16 : 1;
                if(paired) mantle=t==0 ? .67 : 1;
                if(frond) mantle=t==0 ? .18 : 1;
                if(flower) mantle=.84-.27*t;
                if(spray) mantle=t==0 ? .42 : 1;
                if(t==1) mantle=0;
                float width=bladeWidth*mantle;
                // Bend the centreline perpendicular to its heel-to-tip
                // chord. The two segments share the available curvature
                // instead of putting all the droop above the collar.
                // With bow*|flex| <= .48 the centreline turns at most
                // 2*atan(.24) on level soil, even under a full gust.
                float pull=dot(flex,flex);
                float archLoad=.89+.79*age+.21*damp+.29*fern-.57*spike;
                float endRise=.26+.74/(1+archLoad*pull);
                // Older blades arch over the heel before turning down.
                endRise=lerp(endRise,.13+.16*vane.y,.84*laid);
                if(rosette) endRise=.23+.20*vane.x+.40*folded;
                // A loaded sedge hangs low while the youngest spear
                // rises out of the sheath. No change to the lean limit.
                float load=(.36+.32*damp+.32*wet)*reachOut;
                float nod=(fern+herb)*load;
                float bow=min(.31+.23*vane.x+.08*age+.04*damp+.18*nod,.48*rsqrt(max(.0001,pull)));
                float bendAt=bow*(1-t);
                float2 lateral=flex*t*(1-bendAt*endRise);
                float vertical=t*(endRise+bendAt*pull);
                // A mature frond inclines at the shoulder and nods beyond
                // it. Keep the heel, ground clearance and reach limits.
                float fallWeight=(fern+herb)*(.07+.27*load+.09*unfurled);
                if(grass && !fan) fallWeight=.16*load*sedge*(1-reed)*(1-laid);
                float fall=min(max(0,endRise-.15),fallWeight*smoothstep(.13,1.19,pull));
                vertical-=fall*t*t*t;
                float roll=(vane.w-.5)*(1.08+.89*laid)*t*(1-.46*fern)*(1-spike);
                roll+=(vane.x-.5)*nod*mantle;
                float2 crossBlade=(ribbon+ribAxis*roll)*rsqrt(1+roll*roll);
                // Fit a quadratic through the measured shoulder and tip.
                // Actual root position, triangle seating, budget, gust and
                // sleeve masks are shared across the whole distribution.
                float2 curve=4*tuftArc.zw-2*tuftArc.xy;
                float2 tuftTip=t*(tuftArc.xy+(1-t)*curve);
                float2 breeze=wind*(1-.62*shade);
                float2 sweepAt=ribAxis*tuftTip.x+breeze*(t*tuftTip.y);
                float2 offset=lerp(lateral*lengthM,sweepAt,tuftMix)+crossBlade*(side*width);
                float baseSlope=dot(offset,rise)/stepM;
                float riseAt=lerp(vertical*lengthM,tuftTip.y,tuftMix);
                lengthM=lerp(lengthM,tuftArc.y,tuftMix);
                float3 delta=float3(offset.x,riseAt+baseSlope*(1-t),offset.y);
                delta.y=max(delta.y,baseSlope+.14*lengthM*t);
                float3 n=normalize(ground+float3(ribAxis.x,.29,ribAxis.y)*(.71-.43*t)
                                     +float3(crossBlade.x,0,crossBlade.y)*(.29*mantle*side));
                // At inspection the upright heel receives light across
                // the blade. Its arched end faces the sky. Orient for the
                // actual bend, including the side shoots and rolled edges.
                float2 outward=float2(-crossBlade.y,crossBlade.x);
                float slopeAt=bow*(1-2*t);
                float rake=endRise+slopeAt*pull-3*fall*t*t;
                float skyFace=.14+max(0,-dot(outward,flex))*(1-slopeAt*endRise);
                float2 slopeAtT=(tuftArc.xy+(1-2*t)*curve)/max(.02,tuftArc.y);
                rake=lerp(rake,slopeAtT.y,tuftMix);
                float2 alongBlade=ribAxis*slopeAtT.x+breeze*(tuftTip.y/max(.02,tuftArc.y)+t*slopeAtT.y);
                skyFace=lerp(skyFace,.14+max(0.0,-dot(outward,alongBlade)),tuftMix);
                float3 sheet=float3(outward.x*rake,skyFace,outward.y*rake)
                            +float3(crossBlade.x,0,crossBlade.y)*(.17*side*mantle);
                // Preserve a portion of the true inclined sheet at command
                // distance. A pressed fan catches sky and the underside of
                // a live spear transmits light even before its ribs resolve.
                float facing=(.24+.34*laid+.19*spear+.11*reed)*(1-spike);
                if(frond || rosette) facing=.56+.23*reachOut;
                n=lerp(n,sheet,lerp(facing,1,tissue));
                // Fold the broad leaf across its vein along the whole arc.
                n+=float3(crossBlade.x,0,crossBlade.y)*((.31*herb+.18*fern)*side*mantle);

                // Wet feet and new tissue are independent. Live leaves shift
                // from olive to cool sedge, while a littered hollow carries
                // weathered blades, split flax and rust along the same roots.
                float pool=saturate(.46*cool+.31*sedge+.22*reed+.10*shade+.15*nurse-.09*ripe);
                float flax=saturate(.58*dry+.12*straw+.11*exposed+.14*ripe+.10*age
                                  -.15*pool-.15*shade+.18*(cohort.z-.5));
                float seed=saturate(.22*straw+.21*age+.28*flax+.13*opening+.16*look.z-.18*shade-.17*pool);
                float growth=smoothstep(.18,.78,.38*wet+.43*pocket+.25*stand+.12*young
                                      -.22*exposure-.19*age+.13*(stem.x-.5));
                // Even a dry tussock shelters new basal leaves. Let the
                // exposed culms and tips ripen without bleaching the whole
                // crown, then turn cooler in moist, tree-shaded pockets.
                float basalLeaf=rootstock*(1-spike)*(1-.67*paper);
                float fresh=saturate(.43*growth+.33*pool+.29*young+.24*spear-.36*flax
                                    +basalLeaf*(.50-.32*t));
                float3 sheath=lerp(float3(.098,.098,.033),float3(.042,.079,.023),fresh);
                float3 flag=lerp(float3(.232,.219,.066),float3(.128,.201,.052),fresh);
                flag=lerp(flag,float3(.129,.160,.054),wood*(.34+.38*growth));
                flag+=float3(.027,.022,.006)*(.24+young)*pocket*(1-.77*wood);
                float3 living=lerp(sheath,flag,saturate(.09+.93*t+.08*young));
                float scald=smoothstep(.39,.88,.39*flax+.31*ripe+.37*exposure+.24*thinSoil
                             +.23*seed+.24*(vane.w-.5)-.31*shade);
                float dryLeaf=max(paper,scald*(1-.72*young))*(1-.91*basalLeaf*(1-t));
                float copper=saturate(.31*heath+.42*bankLife+.37*drift+.41*cohort.w-.32*ripe);
                float3 rind=lerp(float3(.159,.119,.055),float3(.104,.061,.027),copper);
                float3 strawColor=lerp(float3(.364,.273,.131),float3(.233,.142,.066),copper);
                float3 spent=lerp(rind,strawColor,t)*(1-.19*laid-.15*wood);
                // The same swale carries dark last-season growth and a top
                // layer of lime tips. Keep highlights tied to the lit fronds.
                float summer=hay*(1-fern)*(1-.69*young);
                living=lerp(living,living*float3(.61,.81,1.08),brake);
                spent=lerp(spent,float3(.58,.351,.083)*(.27+.73*t),summer);
                float3 color=lerp(living,spent,max(dryLeaf,summer*(.21+.71*t)));
                color=lerp(color,float3(.340,.245,.091),seed*t*(.24+.26*spike));
                // A sheltered green flush and a weathered, open ride share
                // the measured live and dry sheets. Outer stems weather
                // together, with young leaves emerging beneath the straw.
                float sunCure=saturate(.27*ripe+.23*ageFlag+.31*dryLeaf+.23*hay
                    +.15*stem.y-.31*growth-.24*young-.19*shade);
                float dryEdge=skirtSeat*(1-.69*wet)+.28*tuftBed.z;
                float dryMix=lerp(saturate(.49*sunCure+.48*dryEdge),
                    saturate(.23+.74*sunCure+.21*rimGrowth),rideMix);
                dryMix+=.39*(1-dryMix)*t*t*ageFlag;
                dryMix=lerp(dryMix*(1-.83*growthBed.y),.89,growthBed.z*(.31+.69*t));
                float3 measured=GrassTint(t,dryMix);
                color=lerp(color,measured*(.47+.42*t+.13*opening+.15*crownSeat),tuftMix);
                // Allow standing fern blades to weather along the same
                // fringe. Keep the native fern fans as the taller, brighter
                // layer, with dark bronze and green beneath.
                float3 fernColor=lerp(float3(.029,.069,.022),float3(.088,.158,.043),t);
                float curlLight=saturate(.53*tuftCore+.43*cohort.z+.38*growth-.18*shade);
                fernColor=lerp(fernColor,float3(.19,.29,.059),folded*t*curlLight);
                float bronze=smoothstep(.54,.87,.43*reachOut+.33*oldStand+.39*cohort.x-.28*wet);
                color=lerp(color,lerp(fernColor,spent*.62,max(dryLeaf,bronze*t)),fern);
                if(rosette)
                {
                    float tip=saturate(.05+.65*t+.15*folded+.19*vane.w);
                    float3 late=lerp(float3(.033,.068,.022),float3(.105,.168,.034),tip);
                    float3 early=lerp(float3(.055,.092,.021),float3(.191,.257,.054),tip);
                    color=lerp(late,early,saturate(.41*young+.39*growth+.30*folded));
                    color=lerp(color,float3(.295,.160,.055),
                        smoothstep(.66,.93,ripe+.22*drift-.42*folded)*t);
                }
                // Keep the colour of a spray continuous through the
                // shared collar. The flowering spike takes a trace of
                // the local petals, weathered seed a mix of oat and rust.
                float3 petals=lerp(float3(.363,.143,.571),float3(.835,.764,.542),
                                   smoothstep(.38,.70,bend+.19*dry+.11*cohort.z));
                petals=lerp(petals,float3(.898,.440,.052),smoothstep(.43,.69,wet+.12*cool));
                // Cluster a species by watershed rather than drawing every
                // flower from the same warm end of the soil gradient.
                float purple=smoothstep(.31,.68,.63*saddle+.26*drift+.21*heath-.19*wet);
                petals=lerp(petals,lerp(float3(.813,.703,.381),float3(.443,.135,.603),purple),
                            .93*flush);
                if(spray)
                {
                    float3 husk=lerp(float3(.206,.132,.039),float3(.452,.347,.159),.58*age+.42*stem.x);
                    if(raceme) husk=lerp(husk,petals,.18+.77*flush);
                    else husk=lerp(husk,float3(.694,.453,.169),.84*hay);
                    float3 plume=lerp(float3(.162,.026,.044),float3(.433,.246,.110),
                                     smoothstep(.41,.86,.56*age+.44*cohort.z));
                    husk=lerp(husk,plume,reed);
                    // The shoulder vertex is still a green stem. Carry
                    // the flower colour only on its short final segment.
                    color=lerp(color,husk,.91*smoothstep(.75,.99,t));
                }
                // The sheath near the soil sees a partial sky. Preserve the
                // live colour along the first segment and confine heel shade
                // to the rooted end in Leaf, including on single triangles.
                float bundled=grouped*(.41+.59*field)*(1-.83*fern);
                float contact=lerp(.83+.39*t,.90+.21*t,bundled);
                float occlusion=.17*wood+.28*cushion+.17*duff+.21*laid;
                // Tuck the older, lower layer under the new flush. Draw
                // contrast from the shared light, with no emissive colour.
                float lower=saturate(.49*heart+.30*wood+.26*reachOut+.15*young);
                float access=1-occlusion*(1-t)*(.39+.11*tissue);
                access*=1-lower*(.39-.31*t)*(1-spike);
                float lime=saturate(.57*heart+.29*wet+.33*folded-.21*paper);
                color*=lerp(float3(.85,.94,1.07),float3(1.11,1.09,.91),lime)*(.95+.12*t);
                color*=contact*access*(.76+.28*cohort.z+.14*stand+.11*vane.z)*(1-.12*shade);
                // Anchor the petiole in the same surveyed triangle. The
                // rib arches above both tips. Its edges turn up off the
                // surface and lie still in the lee, independent of gusts.
                UNITY_BRANCH if(fallen)
                {
                    float spanM=.073+.119*stem.y+.042*drift;
                    float curl=4*t*(1-t);
                    float2 wing=float2(-axis.y,axis.x);
                    bladeWidth=spanM*(.18+.14*stem.z);
                    float2 leaf=spanM*t*axis+wing*(side*mantle*bladeWidth+
                        spanM*.13*curl*(stem.x-.5));
                    // Include the same heel inset as the live stems. Rest
                    // the far tip on the slope and lift only the fold.
                    float riseM=dot(leaf,rise)/stepM+.012-.002*t+
                        curl*(.012+.012*stem.x)+.009*side*mantle*(stem.z-.5);
                    delta=float3(leaf.x,riseM,leaf.y);
                    lengthM=spanM;
                    n=normalize(ground+float3(wing.x,0,wing.y)*(.26*side)
                            +float3(axis.x,0,axis.y)*(.31*(2*t-1)));
                    color=lerp(float3(.044,.028,.016),float3(.244,.135,.039),
                        saturate(.57*cohort.x+.36*drift+.32*t-.35*wet));
                    color*=.64+.36*curl;
                }
                float organ=rosette ? 4 : spray ? 3 : (paired ? 2 : fern);
                UNITY_BRANCH if(petal)
                {
                    // Six overlapping cups. Encode local lobe coordinates
                    // in the existing strip channels. No new fan, instance
                    // or interpolator is needed to round each silhouette.
                    uint wedge=(slot-1u)*3u+corner/3u;
                    uint edgeId=corner%3u;
                    float variation=frac(cohort.y+.618034*wedge);
                    float theta=angle+1.04719755*wedge+.18*variation+(edgeId==1u ? -.64 : .64);
                    float2 ray=float2(cos(theta),sin(theta));
                    float radius=(.015+.021*cohort.z)*(.87+.22*variation)
                                *(1+flush*(.16+.51*grouped));
                    float cup=.19+.37*cohort.x+.17*variation;
                    if(edgeId!=0u)
                        delta+=radius*float3(ray.x,cup-.61*dot(ray,flex),ray.y);
                    n=normalize(float3(flex.x,.93,flex.y)-cup*float3(ray.x,0,ray.y));
                    color=petals*(.84+.22*variation);
                    mantle=edgeId==0u ? 0 : 1;
                    side=edgeId==1u ? -1 : 1;
                    organ=-1;
                }
                o.world=root+delta*amount;
                o.world.y-=.010+.009*(1-t);
                o.root=root;
                o.clip=TransformWorldToHClip(o.world);
                o.normal=half4(n,bank.b*RidgeHorizonSpan(p,_BankArea));
                float frost=cold*damp*smoothstep(.45,.94,t);
                o.color=half4(lerp(color*(1-.21*damp),float3(.65,.73,.79),frost),t);
                float dew=saturate(.71*damp+.58*wet*(.41+.59*shade))*(1-frost)*(1-.62*paper);
                // Decouple apron thinning from the stem.x tillering choice.
                // Keep the phase centred in one of 256 exact half bins.
                float phase=(floor(frac(vane.x+cohort.w)*256)+.5)*(1./256.);
                o.detail=half4(mantle*side,(fan ? grouped : 0)-tissue,dew,phase);
                o.habit=half4(mantle,organ,bladeWidth,lengthM);
                return o;
            }

            // Follow each pinna from the rachis to a swept, tapering point.
            // The two ranks mature a fraction of a pitch apart. The first
            // few pairs open above a bare stipe and gather into a fine apex.
            // Return cut distance, pigment, local fold and thin edge.
            float4 BrackenPinna(float t,float across,float phase,float lengthM,
                                float acrossPx,float alongPx,float tissue)
            {
                float u=abs(across);
                float side=step(0,across);
                float pairs=clamp(9+14*lengthM+4*phase,11,24);
                float arc=u*(.10+.24*phase+.29*t+.32*u);
                float row=t*(pairs-3.1*(1-t))-arc+side*(.24+.23*phase);
                float pin=frac(row+.5)-.5;
                float lobe=frac(floor(row+.5)*(.618+.095*phase)+phase+.43*side);
                float opening=smoothstep(.092+.064*phase,.31+.12*phase,t);
                float reach=opening*(.72+.27*lobe)*(1-.23*t*t);
                float along=min(1.16,u/max(.018,reach));
                // Curl the fine teeth toward each pinna's tip. Merge them
                // before the teeth or the row spacing approach one pixel.
                float spacing=(pairs-3.1+6.2*t)*alongPx;
                float teeth=5+2.8*lobe;
                float fine=1-smoothstep(.16,.43,max(teeth*acrossPx,2*spacing));
                float saw=abs(2*frac(teeth*along-.74*abs(pin)+.27*step(0,pin)) - 1);
                float sinus=smoothstep(.22,.94,saw)*fine*saturate(6*along);
                // Keep light between overlapping leaves and a rounded
                // shoulder on each pinna. Vary the spacing on each rank.
                float span=(.26+.14*lobe)*(.69+.31*saturate(5*along))*(1-along*along*along);
                float vein=1-smoothstep(.012,.059,abs(pin));
                float edge=span*(1-.53*sinus)-abs(pin);
                // At command distance several pairs share a pixel. Keep
                // their grouped outline with a shorter run of lobes that
                // also fades before its spacing drops below two pixels.
                // A straight opaque ribbon here left bright star shapes.
                float groups=4.6+2.3*phase;
                float teethRead=1-smoothstep(.19,.49,groups*alongPx);
                float scallop=abs(2*frac(groups*t-.21*u+.37*side+phase)-1);
                float trim=smoothstep(.28,.94,scallop)*teethRead;
                float foldedWing=opening*(.83-.22*t*t-.25*trim);
                float resolved=1-smoothstep(.25,.62,spacing);
                float lamina=lerp(foldedWing-u,edge,resolved);
                float stalk=max(.038+.053*(1-t),tissue*min(.24,.71*acrossPx));
                float apex=smoothstep(.84,.976,t);
                float shaft=lerp(stalk,.47,apex);
                float mask=max(shaft-u,lamina);
                float spine=1-smoothstep(.31*stalk,stalk,u);
                float tissueEdge=(1-smoothstep(.012,.15,edge))*(1-spine)*resolved;
                float leaf=.79+.33*lobe+.18*along+.13*vein-.18*sinus;
                float tone=lerp(lerp(1.02-.24*trim,leaf,resolved),1.24,spine);
                float fold=saturate(4*along)*clamp(pin*4,-1,1)*(.35+.21*lobe);
                return float4(mask,tone,lerp(.37*trim,fold,resolved),tissueEdge);
            }

            half4 Leaf(Blade i) : SV_Target
            {
                float px=fwidth(i.detail.x);
                float alongPx=fwidth(i.color.a);
                RidgePlantAperture(i.world,i.clip.xy,0);
                // Only the actual reported foundation and installed sill.
                // The suggested dock service bend never suppresses growth.
                RidgeFoundation foot=RidgeCutGround(i.root);
                if(foot.pad.x>=1 || (foot.landing.w>0 && abs(foot.landing.x)<foot.landing.z &&
                   foot.landing.y<0)) discard;
                float t=i.color.a,phase=i.detail.w;
                // Thin rooted shoots across the observed work apron. The
                // two worn faces open earlier than the sheltered sides.
                // Every petal shares its stalk's stable phase, including
                // through a camera cut. No second walk of the footing map.
                float yardLoad=max(.73*foot.pad.x+1.29*foot.pad.z,1.22*foot.court.x+.43*foot.court.y);
                // The core of a reported work face is compacted all the
                // way through. A residual four percent left lone spikes.
                float pressure=smoothstep(.09,.79,yardLoad);
                clip(phase-pressure);
                float across=clamp(i.detail.x/max(i.habit.x,.025),-1,1);
                float fern=(i.habit.y>.5 && i.habit.y<1.5) ? 1 : 0;
                float grouped=max(0,i.detail.y);
                float tissue=max(0,-i.detail.y);
                float enough=1-smoothstep(.21,.66,px);
                // The triangle tips are real silhouettes. Vary their rolled
                // edges and break up the fronds only at resolved scale.
                float fold=across+t*(.64-.72*phase+tissue*(.96-1.92*phase))*(1-t);
                // Beyond the leaflet sampling limit all of these terms
                // are identically zero and the narrowest stem stays whole.
                float rib=clamp(fold,-1,1);
                float3 pigment=i.color.rgb*(1+.25*rib);
                float3 optical=i.normal.xyz;
                float leafEdge=0;
                float glint=0,beadMask=0;
                UNITY_BRANCH if(i.habit.y>4.5)
                {
                    pigment=i.color.rgb;
                    if(i.habit.y<5.5)
                    {
                        // A rounded pair of shoulders and a notch at the
                        // tip. Filter the split before its two halves merge.
                        float fl=abs(across);
                        float flute=1-smoothstep(.06,.29,fl);
                        float tip=1-.16*flute*enough;
                        float2 bulge=float2((t-.61)/.42,(fl-.34)/.60);
                        float lobe=1-dot(bulge,bulge);
                        float attach=(.075+.95*t)-fl;
                        float margin=min(tip-t,max(lobe,min(attach,.57-t)));
                        clip(lerp(.08,margin,smoothstep(.06,.53,enough)));
                        float seam=1-smoothstep(.018,.091,fl);
                        float ribs=abs(frac(6*t-2.28*fl+.19*phase)-.5);
                        float veins=(1-smoothstep(.025,.17,ribs))*
                            (1-smoothstep(.027,.11,alongPx));
                        float foldLine=seam+.49*veins;
                        pigment*=.90+.12*fl+.13*t+.24*enough*foldLine;
                        leafEdge=enough*(1-smoothstep(.012,.129,margin));
                        glint=(.35+.25*fl)*enough;
                    }
                }
                else if(i.habit.y<0)
                {
                    float radius=i.habit.x;
                    float2 oval=float2(i.detail.x*1.86,(radius-.49)*2.0);
                    float lobe=max(1-dot(oval,oval),.23-radius);
                    clip(lerp(.22,lobe,enough));
                    float disc=1-smoothstep(.15,.27,radius);
                    float3 throat=float3(.405,.164,.013)*(.77+.23*phase);
                    pigment=lerp(i.color.rgb*(.75+.33*radius+.11*rib),throat,disc*enough);
                }
                else if(i.habit.y>3.5)
                {
                    // A pinched petiole opens into a bent lamina. Shape it
                    // in the local envelope of the two joined segments so
                    // a narrow point continues past the widest shoulder.
                    float along=saturate((t-.11)*1.16);
                    float span=4*along*(1-along);
                    float bend=(phase-.5)*.23*span;
                    float flank=abs(across-bend);
                    float width=lerp(.19,.76+.11*phase,smoothstep(.02,.36,along));
                    width*=1-.30*smoothstep(.62,.99,along);
                    float split=abs(frac((5+3*phase)*t+phase-.55*flank)-.5);
                    float ribs=(1-smoothstep(.026,.16,split))*(1-smoothstep(.03,.11,alongPx));
                    float vein=1-smoothstep(.016,.081+.13*px,flank);
                    float edge=width-flank-.065*ribs*enough*span;
                    float outline=1-smoothstep(.55,1.27,px);
                    clip(lerp(.22,edge,outline));
                    leafEdge=enough*(1-smoothstep(.005,.14,edge))*(1-vein);
                    float ridges=vein+.31*ribs*span;
                    float3 wing=SafeNormalize(cross(i.world-i.root,i.normal.xyz));
                    optical+=wing*enough*((across-bend)*.31-.12*ribs);
                    pigment=i.color.rgb*(.88+.19*across+.28*enough*ridges);
                    pigment+=float3(.031,.026,.004)*(enough*vein+.59*leafEdge);
                    glint=enough*span*(.56+.35*phase);
                }
                else if(i.habit.y>2.5)
                {
                    // One tapered envelope houses both the stalk and
                    // its nodding spike. Keep the stem attached below
                    // the kernels as they merge into a distant silhouette.
                    float flank=abs(i.detail.x);
                    float shaft=clamp(.33*px,.13,.42);
                    float band=t*(18+15*phase)-.78*flank+.47*step(0,across);
                    float grain=1-abs(frac(band)-.5)*2;
                    float husk=smoothstep(.60+.08*phase,.73+.05*phase,t)*(1-smoothstep(.82,.99,t));
                    float spread=husk*lerp(.66+.22*phase,.44+.51*grain,enough);
                    clip(max(shaft,spread)-flank);
                    pigment*=.87+.25*husk+.20*enough*husk*grain;
                }
                else if(enough>0 || fern>.5)
                {
                    float margin=.99-abs(fold);
                    float outline=enough;
                    glint=1-smoothstep(.01+.09*enough,.24,abs(rib+.19-.38*phase));
                    pigment=i.color.rgb*(1+.13*rib+.17*enough*glint);
                    UNITY_BRANCH if(fern>.5)
                    {
                        // Keep the stipe narrow through command range even
                        // as individual leaflets merge. Suppress tiny teeth
                        // independently from the shape of the entire frond.
                        outline=1-smoothstep(.71,1.47,px);
                        float4 pinna=BrackenPinna(t,across,phase,i.habit.w,
                            px/max(.08,i.habit.x),alongPx,tissue);
                        margin=pinna.x;
                        float3 wing=SafeNormalize(cross(i.world-i.root,i.normal.xyz));
                        optical+=outline*pinna.z*(cross(i.normal.xyz,wing)-wing*across*.61);
                        leafEdge=enough*pinna.w;
                        pigment*=lerp(1,pinna.y,outline);
                        glint*=.55;
                    }
                    else if(i.habit.y>1.5)
                    {
                        // A daughter leaf peels off the collar and runs
                        // out before the main tip. Keep each attachment
                        // continuous as the neighbouring blades overlap.
                        float bladeSide=across*(phase<.5 ? -1 : 1);
                        float splitDepth=smoothstep(.12,.58,t);
                        float shorter=.68+.23*abs(phase*2-1);
                        float tip=1-smoothstep(shorter-.28,shorter,t);
                        float mother=.56-.17*splitDepth-abs(bladeSide+.40*splitDepth);
                        float child=min(3*(shorter-t),.37*tip-abs(bladeSide-(.22+.41*splitDepth)));
                        margin=max(mother,child);
                        // Each half rolls away from its own rib. Their shared
                        // sleeve hides the split as it falls below one pixel.
                        float keel=bladeSide<0 ? bladeSide+.40*splitDepth : bladeSide-.22-.41*splitDepth;
                        pigment*=1+enough*(.19-.38*abs(keel))*splitDepth;
                    }
                    clip(lerp(.18,margin,outline));
                    // Dew tracks the vein, never a screen coordinate. Merge
                    // droplets into a quieter sheen at command distance.
                    // Constrain each drop physically even on a very tall cane.
                    // A proportion of the whole stem made centimetre-long streaks.
                    float2 bead=float2(rib-.18+.36*phase,t-.56-.26*phase)*max(float2(1,36),i.habit.zw*float2(125,98));
                    beadMask=1-smoothstep(.015,.086+min(.19,px*.21),dot(bead,bead));
                }
                // Filter the contact along the blade. A subpixel leaf still
                // represents the lit stand, not a dark stripe at the ground.
                float heelShade=(1-smoothstep(.01,.22+.07*tissue,t))*
                    (1-smoothstep(.13,.49,alongPx));
                pigment*=1-heelShade*(.29+.18*tissue);
                float3 view=GetWorldSpaceNormalizeViewDir(i.world);
                float3 n=SafeNormalize(optical);
                Light sun=GetMainLight(TransformWorldToShadowCoord(i.world,false),true,false);
                sun.color *= RidgeSunWindow(i.world,sun.direction);
                float shadowFade=GetMainLightShadowFade(i.world);
                float shade=lerp(sun.shadowAttenuation,1,shadowFade);
                float3 sky=lerp(float3(.10,.091,.078),float3(.205,.294,.382),.5+.5*n.y);
                sky=lerp(sky,clamp(SampleSH(n),.045,.89),.35);
                sky*=lerp(1,float3(.50,.58,.72),_RidgeClimate.z);
                sky=RidgeDome(sky,n,sun.color,sun.direction,shade,1);
                float horizon=i.normal.w;
                sky+=RidgeBankReturn(sun.color,sun.direction,n,horizon);
                sky*=RidgeSkyFill(i.world,n);
                // A directional chord can already include the surveyed
                // hillside. Do not darken the same obstruction twice.
                float opening=min(1-horizon,RidgeBladeAccess(i.world,sun.direction,shadowFade));
                sky*=RidgeDiffuseAccess(opening,pigment,0);
                float3 beam=sun.color*RidgeBeam();
                float3 direct=beam*shade;
                // A command-scale fan carries both sides of the leaf. Keep
                // the porous stand on the same masked sky and sun as the
                // resolved lamina below. Neither term survives a closed sky
                // and shadowed key. Only the sky term gets local occlusion.
                float nl=dot(n,sun.direction);
                float back=saturate(dot(-view,sun.direction));
                float thinStand=(.26+.36*t)*(1-.24*fern);
                float diffuse=.31831*saturate(.22+.78*nl);
                float through=thinStand*(.13+.34*back*back)*saturate(.61-.63*nl);
                float huskRatio=(pigment.r-pigment.g)/max(.025,pigment.r+pigment.g);
                float3 scatter=lerp(float3(.94,1,.54),float3(1,.73,.39),smoothstep(.04,.24,huskRatio));
                float3 radiance=sky*(1+scatter*(thinStand*.28));
                radiance+=direct*(diffuse+scatter*through);
                float3 color=pigment*radiance;
                UNITY_BRANCH if(tissue>0)
                {
                    // Orient the optical normal to either side of the
                    // sheet. Use the same thin-leaf response as the trees.
                    // The lower hemisphere sees reflected earth, the
                    // upright part sees more of the sky on both sides.
                    // Reuse the masked sky and its single dome sample.
                    float3 face=dot(n,view)<0 ? -n : n;
                    float incident=dot(face,sun.direction)*saturate(dot(face,view)*8);
                    float3 below=sky*lerp(RidgeBankAlbedo,1,1-saturate(n.y));
                    // A rolled, overlapping grass blade transmits a
                    // fraction of the light of an exposed broadleaf.
                    // Shade both optical paths with the original masks.
                    float thin=.19+.30*t+.13*fern+.16*leafEdge;
                    float3 fill=sky+thin*RidgeLeafDiffuse(below,t,1);
                    float wrap=saturate((incident+.20)/1.20);
                    float3 blade=pigment*(fill+direct*(.31831*wrap));
                    blade+=thin*RidgeLeafLight(pigment,face,view,sun.direction,beam,shade,t,1);
                    color=lerp(color,blade,tissue);
                }
                float3 halfDir=SafeNormalize(sun.direction+view);
                float sheen=dot(halfDir,n);
                float spec=Pow4(saturate(lerp(sheen,abs(sheen),tissue)));
                float dew=i.detail.z*t*(.05*spec+.24*beadMask*(1-.86*grouped)*enough);
                dew+=enough*glint*spec*t*(.018+.082*i.detail.z);
                color+=(direct+sky*.22)*dew;
                return half4(AerialPerspective(color,i.world,view,1),1);
            }
            ENDHLSL
        }
    }
}
