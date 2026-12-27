#ifndef RIDGE_SURFACE_WEAR
#define RIDGE_SURFACE_WEAR

TEXTURE2D(_WearCells);
TEXTURE2D(_WearPatches);

// CU-N01. The footing and optional service bend are independent reported
// records. Follow the dry receiver and reuse its registered aggregate.
void RidgeLanding(float2 position,float4 yard,float4 service,float2 footprint,float gap,float height,float3 grade,
                  float3 sand,float3 shale,BankGrain grains,float2 dx,float2 dy,float2 offset,
                  float moisture,inout float3 albedo,
                  inout float3 n,inout float roughness,inout float metal,inout float wetness)
{
    float aa = max(.002,max(footprint.x,footprint.y));
    float inland = yard.y, across = abs(yard.x);
    float side = across-yard.z;
    float wall = max(side,inland);
    float grain = saturate(.51+2.4*(shale.r-.23)+2.8*(sand.g-.091));
    float drift = .93*(grain-.5)+.56*(moisture-.5);

    // Only the reported wheel run continues past the paved sill. Short
    // precast sleepers spread the load across the two bearings. Break
    // their far ends back to grit on the measured bend. Never invent a
    // road on an unserved or unseen shore, even next to a second pad.
    float coupled = service.z>0 && yard.w>0 && abs(inland-service.y)<.01 ? 1 : 0;
    float retreat = .55*sign(service.x)+.43*drift;
    float spread = 1-smoothstep(1.86,6.4,inland);
    float support = lerp(.63*service.w,service.w,spread);

    // The wearing course rounds the shell and opens at the service sill.
    // Cast edges break through compressed fines, then native shingle.
    float returnEdge = length(max(0,float2(side-1.04,inland-.79)))-1.28;
    float sill = length(max(0,float2(across-yard.w+.93,inland-1.16)))-1.07;
    float edge = min(returnEdge,sill)+.57*drift;
    float skirt = 1-smoothstep(.36,2.94,edge+drift);
    float firm = 1-smoothstep(-.61,.23,edge+.39*drift);
    // Loose pale grit follows the real wet edge out of the return.
    // Preserve raised ribs and let grass through the trailing margin.
    float throat = 2.18+1.38*(1-smoothstep(1.7,8.7,side));
    float wash = abs(gap-throat+.56*drift);
    float shoulder = (1-smoothstep(.69,2.66,wash+drift))*smoothstep(.45,2.34,side)
                   * (1-smoothstep(8.76,15.3,side))*(1-smoothstep(-1.2,0,inland));
    float landing = (yard.w>0 ? 1 : 0)*smoothstep(-.18,0,wall)*(1-smoothstep(1.24,2.54,height));

    // The worn centre follows the same measured bend as plant clearance.
    // There is no projected road on an unconnected bank.
    float track = abs(service.x);
    float run = service.z>0 ? (1-smoothstep(-.76,1.19,track-service.w+.48*drift))
        * (1-smoothstep(service.z-5.6,service.z,service.y)) : 0;
    float earth = max(run,max(skirt,shoulder)*landing);
    // The landing's spatial index ends eight metres inland. The paired
    // bearing fades out before that edge and before the surveyed run ends.
    float extent = min(7.5,service.z);
    float seat = coupled*run*smoothstep(.35,1.15,inland)
               * (1-smoothstep(extent-2,extent,inland+max(0,retreat)))
               * (1-smoothstep(-.19,.18,track-support+.29*drift));
    earth *= smoothstep(.26,.69,height)*smoothstep(.16,.91,gap)*smoothstep(.81,.97,grade.y);
    UNITY_BRANCH if (earth<=0) return;

    // Both wheels follow the same steering correction along the reported
    // bend. A shared lateral shift translates the axle instead of changing
    // its gauge. Each bearing still yields to its own local ground.
    float station = service.y*.213;
    float2 segment = float2(floor(station),floor(.5*service.z));
    float3 scuff = lerp(RainColumn(segment),RainColumn(segment+float2(1,0)),
        smoothstep(0,1,frac(station)));
    float steering = .438*sign(service.x)*(scuff.x-.5);
    float wander = .079*(moisture-.5)+.113*(grains.rise-.5)+steering;
    float lane = track-.81+wander;
    float flank = abs(lane);
    float blur = min(.17,aa*.53);
    float breadth = .67+.56*scuff.z+.35*grains.basin;
    float hollow = 1-smoothstep(.048*breadth,.237*breadth+blur,flank);
    float ridge = 1-smoothstep(.019,.13+blur,abs(flank-.245*breadth));
    // A raised, stony bearing interrupts the rut. In low patches, soft
    // sediment retains a wider impression and a wet, compressed floor.
    float catchment = .54*grains.basin+.41*moisture+.31*scuff.y
        -.24*grains.rise-.33*grains.chips;
    float broken = smoothstep(.286,.849,catchment);
    // Let the adjacent substrate show through at the unworked shoulders.
    // A missing service and the structural landing have no such margin.
    float margin = smoothstep(.55,1.05,(track+.29*drift)/max(.1,service.w));
    float islands = smoothstep(.32,.82,.73*grains.rise+.43*(1-moisture)+.21*(scuff.z-.5));
    earth *= 1-.78*margin*islands*run*(1-firm*landing);
    float wheel = hollow*broken*run;
    float berm = ridge*run*(1-.51*hollow)*broken;
    float chips = saturate(grains.chips*(1+.54*berm-.81*wheel));
    float3 fines = float3(.096,.081,.067)+grains.binder*float3(.94,.95,.96);
    float3 gravel = lerp(fines,grains.flint*1.18,chips);
    float3 clay = grains.binder*float3(.79,.66,.59);
    float worn = saturate(.62*wheel+.37*grains.basin+.17*(1-grain)-.33*berm);
    float3 aggregate = lerp(gravel,clay,worn*(1-chips))*(1+.094*berm);
    // The riverbed carries through the service cut. At the margin,
    // loose aggregate enters from the verge in fans. Traffic crushes
    // the centre and sorts raised stones onto the lip of each bearing.
    // Use public survey data only. Live tracks are handled separately.
    float pebble = 0;
    float seal = 0;
    float voids = grains.basin;
    float2 substrate = grains.slope;
    float friction = .84*grains.roughness;
    UNITY_BRANCH if (_BallastMetres>0 && firm*landing<1)
    {
        float4 stone,bed;
        GroundBed(_Ballast,_BallastResponse,_BallastMetres,position,dx,dy,stone,bed);
        float fan = saturate(.32+.61*margin+.33*berm+.31*(scuff.x-.5)+.24*(moisture-.5));
        pebble = smoothstep(.31,.72,stone.a+.21*(fan-.5)+.19*(grain-.5));
        float strength = saturate(.54+.27*fan+.24*pebble-.46*wheel)*(1-chips);
        float pocket = saturate(.63*grains.basin+.58*(1-stone.a)+.84*(.88-bed.z));
        voids = lerp(voids,pocket,strength);
        // Preserve the large scale variation of the binder under the
        // scan and the angular flakes in relief above it. Fines retain
        // moisture in the shade, while expelled grit dries on the rim.
        float3 face = stone.rgb*(1.04+.54*grains.rise+.37*pebble+.23*berm);
        face *= (.34+.66*bed.z)*(1-.26*pocket);
        // Loose dark scree dominates the edges. On the driven crown
        // the binder shows between dry stones, except where the tyre
        // has pressed clay back over them. Keep breaks on high spots.
        float road = run*(1-margin);
        float bearing = smoothstep(.18,.82,broken+.33*(pocket-.5));
        seal = run*hollow*bearing*(1-chips)*(1-.72*pebble);
        float crest = saturate(road*(.63+.28*grain)+.63*berm)*(1-seal);
        float3 dressed = lerp(face,gravel,.39*crest*(1-.61*pebble));
        aggregate = lerp(aggregate,dressed,strength);
        float3 compacted = lerp(clay,face,.46+.27*pocket);
        aggregate = lerp(aggregate,compacted*.62,seal);
        substrate = lerp(substrate,bed.xy*(1+.26*pebble),strength)*(1-.42*seal);
        friction = lerp(friction,bed.w,strength);
        float torn = smoothstep(.43,.95,.37*grains.basin+.74*pocket+.31*(1-scuff.z));
        earth *= 1-.86*torn*margin*run*(1-.71*pebble)*(1-firm*landing);
    }
    float2 course = abs(frac((yard.xy+float2(0,.44))/float2(3.2,2.65)+.5)-.5)*float2(3.2,2.65);
    float joint = Stripe(min(course.x,course.y),.014,aa);
    float3 concrete = float3(.276,.223,.164)*(.56+.49*grain+.87*shale);
    // Stagger the expansion joints through the run. Concrete survives
    // first along each wheel bearing and fractures out into the ballast.
    float handover = saturate(.16*service.y+.19*drift);
    float gapToSlab = abs(frac(.62*service.y+.12*sign(service.x)+.34)-.5)/.62;
    float rim = Stripe(gapToSlab,.032,aa);
    float peg = smoothstep(.33,.85,.47*grains.rise+.46*grains.basin+.31*handover);
    float blocks = seat*(1-smoothstep(.36,.61,abs(track-.83)-.21*spread+.16*drift))
                 * (1-handover*peg);
    float slab = max(firm,blocks)*landing;
    float topping = blocks*(1-firm)*landing;
    joint = lerp(joint,rim,topping);
    float spall = saturate(joint*(.61+.88*drift)+.49*chips+.23*peg);
    // Different pours weather differently. Metric aggregate still belongs
    // to the bed, while the same gauged tyres cross the sill and track.
    float aggregateWear = smoothstep(.03,.64,grain+.36*grains.rise);
    concrete = lerp(concrete*.77,concrete*float3(.64,.74,.89),aggregateWear);
    concrete *= 1-.54*spall;
    concrete += grains.flint*.53*chips;
    float3 finish = lerp(aggregate,concrete*(1-.38*joint),slab)*(1-.14*wheel*slab);
    // The actual bay has a worn edge on either side of the roller gate.
    // Wrap each line inward at its stop, keeping the threshold unobstructed.
    float edgeOffset = across-yard.w-.16;
    float turn = max(Stripe(edgeOffset,.074,aa)*(1-smoothstep(1.81,1.88+aa,inland)),
                     Stripe(inland-1.81,.071,aa)*(1-smoothstep(.36,.44+aa,abs(edgeOffset+.32))));
    float paint = turn*smoothstep(.68,.95,inland)*smoothstep(.21,.56,grain+.19*grains.rise)
                * (1-.81*spall)*firm*landing;
    finish = lerp(finish,float3(.69,.386,.079),paint);

    // Galvanised grate, restrained rails and a wider catch basin at
    // each tide end. Resolve the bars to their actual area at distance.
    float along = side>inland ? inland : yard.x;
    float channel = wall-.425;
    float basin = (1-smoothstep(.28,.31+aa,abs(gap-1.46)))*smoothstep(1.2,1.9,-inland);
    float span = .117+.156*basin;
    float grate = Stripe(channel,span,aa)*smoothstep(1.07,1.23,gap)*landing;
    float rail = Stripe(abs(channel)-span+.023,.019,aa);
    float iron = lerp(Stripe(frac(along*11)-.5,.235,aa*11),.47,smoothstep(.019,.061,aa));
    float3 steel = float3(.96,.91,.83)*(.108+.152*iron+.27*rail)*(.73+.43*grain);
    finish = lerp(finish,steel,grate);
    finish *= 1-.37*(1-smoothstep(0,.31,wall))*landing;

    // Reconstruct the transverse gradient from the reported signed
    // offset. Suppress it across aperture boundaries and degenerate quads.
    float det = dx.x*dy.y-dx.y*dy.x;
    float2 axis = float2(offset.x*dy.y-offset.y*dx.y,offset.y*dx.x-offset.x*dy.x);
    axis *= sign(det)/max(abs(det),1e-9);
    float slope = dot(axis,axis);
    axis *= 1-smoothstep(1.32,2.4,slope);
    float wallSlope = smoothstep(.02,.131*breadth,flank)*(1-smoothstep(.131*breadth,.246*breadth,flank));
    float2 profile = -.27*axis*sign(service.x*lane)*run*broken*wallSlope;
    float pool = smoothstep(.56,.87,.87*voids+.46*wheel+.13*moisture-.35*berm-.23*pebble)
        *(1-.89*chips)*(1-slab);
    // Ponded rain joins low points along the compressed band. The
    // native wet BRDF handles sky return, leaving raised grit rough.
    pool = max(pool,seal*smoothstep(.14,.65,voids+.16*moisture)*(1-slab));
    // Low spots collect a broken sheen around the drain. Keep the
    // shoulders and rougher aggregate visible under the same sky.
    float low = saturate(.41*grains.basin+.31*voids+.28*moisture+.17*joint);
    float catchmentFilm = smoothstep(.36,.68,low+.21*wheel-.29*chips)*(1-grate);
    pool = max(pool,slab*catchmentFilm);
    float rain = _RidgeClimate.y;
    float damp = saturate(.061+.19*grate+rain*(.104+.66*pool+.17*slab*joint));
    float polish = saturate(.06+.19*wheel+.16*slab+.81*pool*rain+.47*grate);
    float cover = earth*lerp(.96,1,slab);
    albedo = lerp(albedo,finish*(1-.28*pool*rain),cover);
    metal = lerp(metal,(.34+.14*rail)*grate,cover);
    roughness = lerp(roughness,lerp(friction,.242,polish),cover);
    wetness = lerp(wetness,damp,cover);
    float3 baseNormal = normalize(grade);
    float2 exposedGrains = grains.slope*(.12+.34*spall)*(1-grate);
    float2 tilt = lerp(profile+substrate*(1-.37*wheel),exposedGrains,slab)*(1-.82*pool*rain);
    float3 bias = float3(tilt.x,0,tilt.y);
    float3 courseNormal = normalize(baseNormal+bias-baseNormal*dot(baseNormal,bias));
    n = normalize(lerp(n,courseNormal,cover*(.88-.19*slab)));
}

// R8 points to a patch in the observer's linear RG atlas. Texel centres
// in the one-pixel gutter duplicate the neighbouring physical samples.
void RidgeSurfaceWear(Varying i,float2 soilUV,float2 gx,float2 gy,float wetness,
                      inout float3 albedo,inout float roughness)
{
    UNITY_BRANCH if (_WearGrid.z <= 0) return;
    float pixel = max(length(gx),length(gy));
    bool soil = (i.edges.w < -.5 && i.edges.w > -3.5) ||
                (abs(i.edges.w-21) < .1 && i.edges.z > 0);
    UNITY_BRANCH if (!soil || i.normal.y <= .68 || pixel >= .22) return;

    float2 cell = (i.world.xz-_WearGrid.xy)*_WearGrid.z;
    uint w,h;
    _WearCells.GetDimensions(w,h);
    if (any(cell < 0) || any(cell >= float2(w,h))) return;
    float slot = round(255*LOAD_TEXTURE2D(_WearCells,int2(cell)).r);
    UNITY_BRANCH if (slot < 1) return;
    float row = floor(slot/_WearGrid.w);
    float2 page = float2(slot-row*_WearGrid.w,row);
    float2 f = frac(cell);
    _WearPatches.GetDimensions(w,h);
    float2 uv = (page+f)/_WearGrid.w+(1-2*f)/float2(w,h);
    float2 wear = SAMPLE_TEXTURE2D_LOD(_WearPatches,sampler_Verge,uv,0).rg;
    UNITY_BRANCH if (max(wear.x,wear.y) <= 0) return;

    // Keep the same scanned aggregate through the public apron and the
    // working faces. Compacted paths burnish. Char catches pale grit at
    // its leading edge. The existing rain and contact lighting follow.
    float grain = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,soilUV,gx,gy).g;
    float grit = saturate(4.4*grain);
    float surface = smoothstep(.68,.94,i.normal.y)*(1-.65*wetness);
    float pressed = saturate(wear.x*(1.19+.71*grit))*surface*(1-smoothstep(.035,.115,pixel));
    float charred = smoothstep(.04,.88,wear.y*(.76+.55*grit))*surface*(1-smoothstep(.06,.22,pixel));
    // The tread compresses a dark granular centre and lifts a broken
    // rim of fines. Keep the road's existing aggregate under both.
    float3 fines = float3(.149,.099,.054)*(.51+grit);
    float rim = 4*pressed*(1-pressed)*saturate(.85-1.68*pressed)*grit;
    albedo = lerp(albedo,.36*albedo+.14*fines,pressed)+.18*rim*fines;
    albedo = lerp(albedo,float3(.023,.017,.013)+.14*albedo+.023*grit,charred);
    roughness = lerp(roughness,min(roughness,.48+.16*grit),pressed);
    roughness = lerp(roughness,.89,charred);
}
#endif
