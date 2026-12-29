#ifndef RIDGE_SURFACE_BED
#define RIDGE_SURFACE_BED

// Follow the same formations as the fitted outcrops. World XZ in metres
// throughout, including the public parcel bake. The broad transition zones
// let a weathered shoulder or fan run across several neighbouring meshes.
float2 BedStation(float2 p)
{
    return float2(dot(p,_BedrockFrame.xy),
        dot(p,float2(_BedrockFrame.y,-_BedrockFrame.x)))+_BedrockFrame.zw;
}

// Carry the greener glen into sheltered, fine soils. Exposed stone
// and dry ridges retain the shorter, seed-heavy heath. The same root
// moisture drives the distant sward, near blades and their baked base.
float4 MeadowHabit(float supply,float mineral,float4 study)
{
    // Supply already contains the catchment and near-root response.
    // Carry a continuum into the grass and the distant sward. A second
    // steep wet/dry threshold exaggerates the drainage sample spacing.
    float hold=saturate((supply-.18*mineral-.09)*1.19);
    float4 glen=float4(-.70,.76,-.40,-.65);
    float4 ridge=float4(.57,-.35,.42,.48);
    float4 habit=lerp(ridge,glen,hold);
    return lerp(habit,sign(study),saturate(abs(study)));
}

// The planting noise in bank.r is variation, not a water measurement.
// Use the actual water table, upslope catchment, mineral exposure and
// concavity for both rooted clumps and the far wash. Outside the inland
// texture, fines and proximity to the tide take over from the dry edge.
float MeadowWater(float3 soil,float4 bank,float elevation,float inland)
{
    float toe=1-smoothstep(.65,5.7,elevation);
    float pool=.52*soil.r+.37*soil.g-.16*(soil.b-.30);
    float lee=.41+.13*bank.g+.19*bank.b;
    float retained=lerp(lee,pool,saturate(inland))+.46*(bank.a-.5);
    return saturate(retained+.14*(bank.r-.5)+toe*(.74-.66*retained));
}

// Share bank ecology between rooted blades and baked ground. Retained
// rain, root litter, sheltered sky and concavity are measured in the
// public survey. Keep strike at the scale of a whole rock formation.
// The shorter turf pockets are broken by actual slope and moisture,
// without parallel contour waves through the open ground.
float4 HeathFold(float2 station,float2 slope,float4 relief)
{
    float grade=length(slope);
    float facing=dot(slope,_BedrockFrame.xy);
    float lens=sin(.014*station.x+.008*station.y+1.4*sin(.031*station.y-.006*station.x));
    float fines=relief.a-.5;
    float lee=saturate(.46+.66*fines+.28*relief.b-.46*facing);
    float seep=smoothstep(.26,.75,relief.r+.53*fines+.22*relief.g-.21*facing);
    float scarp=smoothstep(.08,.51,grade-.77*fines+.09*lens);
    float turf=smoothstep(.16,.80,.55*seep+.47*lee+.19*relief.g-.21*scarp);
    float grit=saturate(.24+.47*scarp+.31*facing-.39*fines+.23*(.5-seep));
    return float4(lens,turf,grit,smoothstep(.44,.63,grade));
}

// Same unsigned mix as ValleyTerrain.PlantMix. No time, draw
// order, viewpoint, private actor or occupancy enters the seed.
uint BladeMix(uint x)
{
    x=(x^(x>>16))*0x7feb352du;
    x=(x^(x>>15))*0x846ca68bu;
    return x^(x>>16);
}

// Moisture and light guide the colonies. An irregular age field
// joins shoots across the survey tiles without planting rows.
float3 ColonySlope(float2 p)
{
    float2 f=frac(p);
    float2 derivative=6*f*(1-f);
    f=f*f*(3-2*f);
    int2 cell=int2(floor(p));
    const uint east=0x9e3779b9u, north=0x85ebca77u;
    uint k=asuint(cell.x)*east+asuint(cell.y)*north;
    float4 v=float4(BladeMix(k)&65535u,BladeMix(k+east)&65535u,
                    BladeMix(k+north)&65535u,BladeMix(k+east+north)&65535u);
    float2 row=lerp(v.xz,v.yw,f.x);
    float2 slope=float2(lerp(v.y-v.x,v.w-v.z,f.y),row.y-row.x);
    return float3(lerp(row.x,row.y,f.y),slope*derivative)*(1./65535.);
}

float Colony(float2 p)
{
    return ColonySlope(p).x;
}

// Public survey only. On a low bank the rooted reeds keep their existing
// hummocks. Inland the open floor breaks into broad stands with shorter
// growth at their edges. Let the same field drive blades and their soil.
float MeadowReach(float above,float roots,float steep)
{
    return smoothstep(2,4.6,above)*(1-smoothstep(.08,.70,roots))*(1-steep);
}

// Carry the derivative through all three scales, treating the filtered
// survey as locally constant. Bend the small runs across the broad fold
// and move their phase with it. Avoid the metre lattice dominating every
// open slope while retaining the same three noise evaluations.
float3 MeadowRuns(float2 p,float2 station,float hollow,float lens,float reach,out float2 runs)
{
    float3 bend=ColonySlope(station*float2(.033,.087)+float2(.73*hollow,.52*lens));
    float2 bank=float2(.088,.244);
    float3 saddle=ColonySlope(station*bank+float2(.73*hollow,2.23*bend.x));
    runs=float2(bend.x,saddle.x);
    float2 along=_BedrockFrame.xy;
    float2 across=float2(along.y,-along.x);
    float2 basinSlope=along*(.033*bend.y)+across*(.087*bend.z);
    float2 bedSlope=along*(bank.x*saddle.y)+across*(bank.y*saddle.z)+2.23*saddle.z*basinSlope;
    float2 fold=float2(1.17,-.83), lateral=float2(1.38,1.97)*reach;
    float3 tuft=ColonySlope(float2(.89*p.x+.48*p.y,1.13*p.y-.51*p.x)
                           +fold*saddle.x+lateral*bend.x);
    float2 slope=float2(.89*tuft.y-.51*tuft.z,.48*tuft.y+1.13*tuft.z)
                +bedSlope*dot(fold,tuft.yz)+basinSlope*dot(lateral,tuft.yz);
    float3 broad=float3(.44*bend.x+.56*saddle.x,.44*basinSlope+.56*bedSlope);
    float3 bed=lerp(float3(tuft.x,slope),broad,reach*(.39+.29*bend.x));
    bed.yz+=(broad.x-tuft.x)*.29*reach*basinSlope;
    return bed;
}

// Short, open ground, new green growth and mature seed heads. A dry
// shoulder can ripen or thin independently. Local moisture, accumulated
// fines and the eroded mineral seam decide which side of the run survives.
float3 MeadowGrowth(float2 runs,float pocket,float water,float mineral,float turf,float reach)
{
    float vigour=.56*runs.y+.44*runs.x+.32*(pocket-.5)
                +.23*(water-.48)+.14*(turf-.5)-.19*mineral;
    float gap=1-smoothstep(.17,.44,vigour);
    float stand=smoothstep(.31,.72,vigour);
    float ripe=smoothstep(.27,.71,.47*runs.y+.34*(1-runs.x)+.53*(.49-water)
                          +.15*mineral+.13*(.5-turf));
    return float3(gap,stand*(1-ripe),stand*ripe)*reach;
}

// A depleted run exposes soil between surviving clumps. Scour reaches
// across the shoulder rather than clearing the whole of a low saddle.
float2 MeadowBreaks(float2 runs,float pocket,float moisture,float mineral,float turf)
{
    float bare=.33*(1-runs.y)+.21*(1-runs.x)+.46*(1-pocket);
    float gap=smoothstep(.35,.84,bare+.09*(.5-turf));
    float grit=smoothstep(.24,.79,.68*mineral+.43*(1-moisture)+.24*(.5-turf));
    float wash=smoothstep(.37,.80,.43*(1-runs.x)+.21*runs.y+.36*(1-pocket)+.18*(grit-turf));
    return float2(gap,grit*max(.63*gap,wash));
}

// X grassy crests, Y sheltered moss, Z fallen litter, W gravel.
// The ordinary mix follows moisture, roots and the mineral shoulder.
// Private offsets compare a sheltered dripline with a wind-scoured ride.
float4 MeadowStand(float2 runs,float pocket,float2 breaks,float water,float roots,float turf,float choice)
{
    float lee=saturate(.47*water+.31*turf+.33*roots+.21*(runs.x-.5)-.17*breaks.y);
    float shelter=lerp(lee,saturate(-choice),.74*abs(choice));
    float crown=smoothstep(.34,.77,.74*pocket+.27*runs.y+.18*(turf-.5));
    float skirt=4*crown*(1-crown);
    float grass=saturate(crown*(.74+.26*shelter)+skirt*(.15+.32*(1-shelter)));
    float moss=smoothstep(.22,.85,.59*shelter+.27*skirt+.26*turf+.18*pocket-.24*breaks.y);
    float litter=saturate((.17+.57*roots+.36*shelter+.29*(1-runs.y))*(1-.68*crown));
    float gravel=saturate((.69*breaks.y+.37*breaks.x+.31*skirt*(1-turf))
                     *(1.41-1.21*shelter)*(1-.59*roots));
    return float4(grass,moss,litter,gravel);
}
#endif

#if !defined(RIDGE_SURFACE_BED_ONLY) && !defined(RIDGE_SURFACE_WEAR)
#define RIDGE_SURFACE_WEAR
TEXTURE2D(_WearCells);
TEXTURE2D(_WearPatches);

float3 RockFormation(float2 p)
{
    // Same domain and frequencies as RidgeMap.Bedrock.Mineral. Swells run
    // through both banks and turn through broad lenses within a district.
    float2 q = BedStation(p);
    float fold = sin(dot(q,float2(.007,.0036)));
    float hinge = sin(dot(q,float2(.033,-.015)));
    float bed = sin(.018*q.y+1.56*fold+.64*hinge);
    float lens = sin(dot(q,float2(.015,.011))+1.11*sin(dot(q,float2(-.0025,.014))));
    float district = saturate(.5+.33*bed+.21*lens+.15*sin(dot(q,float2(.0048,-.0063))));
    float sand = 1-smoothstep(.24,.42,district);
    float slate = smoothstep(.58,.78,district);
    return float3(sand,1-sand-slate,slate);
}

// A chip broken from a face carries the mineral colour down through its
// scree fan, into the exposed beach and beneath the water. Keep the native
// aggregate's pigment variation and the bright edges of the scanned chips.
float3 RockSpall(float3 gravel,float3 deposit,float chips)
{
    float value = dot(gravel,float3(.25,.62,.13));
    float3 fine = deposit.x*float3(1.23,.69,.32)+deposit.y*float3(.98,.85,.71)
                + deposit.z*float3(.61,.58,.47);
    float3 chip = deposit.x*float3(1.47,1.08,.63)+deposit.y*float3(1.34,1.27,1.17)
                + deposit.z*float3(.83,.86,.82);
    return lerp(gravel,value*lerp(fine,chip,chips),.82);
}

// Read the public drainage at three physical scales. The short growth
// survey still locates roots. Its individual wet or dry cells cannot each
// be a biome. The broader catchment holds the moisture while the ground
// uphill supplies coarse material. All stations and widths are in metres.
float4 RidgeSoilProfile(float2 station,float2 downhill,float4 local,out float talus)
{
    float2 extent = ParcelExtent();
    float2 uv = station/extent;
    float grade = length(downhill);
    float2 flow = downhill*rsqrt(.012+dot(downhill,downhill));
    float2 run = float2(16,0);
    float4 region = SAMPLE_TEXTURE2D_GRAD(_Habitat,sampler_Parcels,uv,run/extent,run.yx/extent);
    float4 source = SAMPLE_TEXTURE2D_GRAD(_Habitat,sampler_Parcels,
        (station-14*flow)/extent,.58*run/extent,.58*run.yx/extent);
    // A coarse headwall supplies a fan. Fine wet silt below an open
    // meadow does not. Do not project a fan up the back of a ridge.
    float breakage = smoothstep(.23,.55,.62*source.b+.38*region.b+.32*grade);
    float toe = smoothstep(.014,.146,grade)*(1-smoothstep(.48,.73,grade));
    float runout = smoothstep(.014,.23,source.b-local.b+.19*(local.g-source.g));
    talus = breakage*toe*(.44+.56*runout);
    float4 soil = lerp(region,local,.25);
    float head = smoothstep(.09,.51,grade);
    soil.b = saturate(.63*soil.b+.16*local.b+.26*head+.17*talus);
    soil.r = saturate(.75*soil.r+.25*source.r-.11*head);
    soil.g = saturate(.68*soil.g+.32*local.g);
    soil.a = saturate(.65*soil.a+.35*source.a-.16*talus);
    return soil;
}

// Live and survey material both use this public catchment. Soil channels
// are water, hollows, exposed mineral and roots. The aerial wash and weathered
// face come from different physical scales. Never differentiate a plot mask.
struct BasinBed
{
    float reach, roots, wash, coarse, damp, sod;
};

BasinBed RidgeBasin(float2 support,float4 soil,float2 pasture,float3 sediment,float seam,float ledge)
{
    BasinBed bed;
    float crest = smoothstep(.011,.065,sediment.b+.36*(sediment.r-sediment.g));
    float grit = saturate(.5+2.6*(ledge-.23)-1.9*(seam-.23));
    float retention = saturate(.48*soil.r+.29*soil.g+.32*pasture.x-.28*soil.b);
    bed.damp = saturate(retention+.21*(1-grit)-.15*pasture.y);
    float level = support.y;
    // A low wet hollow can support a reed bed at the same elevation
    // as an exposed gravel tongue. No uniform strip at a fixed height.
    float hollow = saturate(.45*soil.g+.39*retention+.25*(1-crest)+.29*(grit-.5));
    float flood = 1-smoothstep(.16+.51*hollow,1.13+2.42*hollow,level);
    bed.reach = flood*smoothstep(-.15,.08,level);
    bed.coarse = smoothstep(.21,.81,.55*crest+.46*soil.b+.35*grit+.23*pasture.y-.31*retention);
    float growth = .47*soil.a+.29*retention+.18*soil.g+.24*pasture.x
        -.28*soil.b-.19*crest+.31*(.5-grit);
    float rise = smoothstep(.025+.17*bed.coarse,.32+.64*bed.coarse,level);
    bed.roots = smoothstep(.17,.66,growth+.22*rise)*rise*support.x;
    bed.wash = (1-bed.roots)*saturate(1-.69*support.x*rise+.55*bed.coarse);
    bed.sod = smoothstep(.10,.67,.27+.49*soil.a+.28*retention+.21*pasture.x
        -.31*soil.b-.24*bed.coarse-.16*pasture.y+.22*(grit-.5));
    return bed;
}

// The same registered fibre, cavity and dry roughness follow a soil
// shelf onto the sides of a cut. Blend the three projections by the
// smooth survey normal. Use the same physical patch size on
// every axis, including the steep sides of an exposed bed.
void RidgeRootSkin(float3 p,float3 dx,float3 dy,float3 grade,
                   out float4 pigment,out float4 response,out float3 tilt)
{
    float3 w = grade*grade;
    w = max(0,w*w-.002);
    w /= max(.001,w.x+w.y+w.z);
    pigment = 0;
    response = 0;
    tilt = 0;
    UNITY_BRANCH if (w.y>0)
    {
        float4 leaf,fibre;
        GroundBed(_Litter,_LitterResponse,_LitterMetres,p.xz,dx.xz,dy.xz,p.xz,leaf,fibre);
        pigment = w.y*leaf;
        response = w.y*fibre;
        tilt = w.y*float3(fibre.x,0,fibre.y);
    }
    UNITY_BRANCH if (w.x>0)
    {
        float4 leaf,fibre;
        GroundBed(_Litter,_LitterResponse,_LitterMetres,p.zy,dx.zy,dy.zy,p.zy,leaf,fibre);
        pigment += w.x*leaf;
        response.zw += w.x*fibre.zw;
        tilt += w.x*float3(0,fibre.y,fibre.x);
    }
    UNITY_BRANCH if (w.z>0)
    {
        float4 leaf,fibre;
        GroundBed(_Litter,_LitterResponse,_LitterMetres,p.xy,dx.xy,dy.xy,p.xy,leaf,fibre);
        pigment += w.z*leaf;
        response.zw += w.z*fibre.zw;
        tilt += w.z*float3(fibre.x,fibre.y,0);
    }
    tilt -= grade*dot(grade,tilt);
}

// On vertical receivers, a fitted plate is -1 and a developed wall
// starts at -2. Split between the tags so interpolation around -1 cannot
// miss both native stone samplers or enter the wall projection.
bool RidgeInletWall(float setback)
{
    return setback < -1.5;
}

// Read the same public moisture and rooting potential as the low growth.
// Inland and coastal charts overlap. Feather only at their real borders
// so a wet wood continues onto the cut without stamping two-metre cells.
float2 RidgeRockHabitat(float2 p,float3 dx,float3 dy,float freeboard)
{
    float2 reach = float2(max(3.5,max(length(dx.xz),length(dy.xz))),0);
    float4 roots = float4(.5,0,0,.5);
    float4 soil = float4(.5,.27,.30,.5);
    float2 bank = p-_BankArea.xy;
    float2 border = min(bank,_BankArea.zw-bank);
    float coast = smoothstep(0,6,min(border.x,border.y));
    float2 inland = p+_RouteExtent.zw;
    float2 span = ParcelExtent();
    border = min(inland,span-inland);
    float interior = smoothstep(0,14,min(border.x,border.y));
    UNITY_BRANCH if (coast>0)
    {
        float2 uv = rcp(_BankArea.zw);
        float4 bankFloor = SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,
            bank*uv,reach*uv,reach.yx*uv);
        roots = lerp(roots,bankFloor,coast);
    }
    UNITY_BRANCH if (interior>0)
    {
        soil = SAMPLE_TEXTURE2D_GRAD(_Habitat,sampler_Parcels,
            inland/span,reach/span,reach.yx/span);
    }
    // As on the adjoining grass, bank R is variation. Derive supply from
    // catchment, horizon, fines and distance above the actual water table.
    float humidity = MeadowWater(soil.rgb,roots,freeboard,interior);
    float cover = max(roots.g,interior*soil.a);
    return float2(humidity,saturate(.22+.66*cover+.24*roots.b+.35*(roots.a-.5)));
}

// A bed persists across the ledge, supporting cut and fallen blocks.
// Fold metres of differing resistance along the surveyed strike. The
// banks share this 3D field, including the far divide and its reflection.
// Its analytic slope affects bedding relief only. It never moves the
// sample stations or substitutes a triangle normal for the survey.
struct RidgeBeds
{
    float lens, resistant, parting;
    float3 slope;
};

RidgeBeds RidgeBedding(float3 p,float3 dx,float3 dy)
{
    float3 strike=float3(_BedrockFrame.x,0,_BedrockFrame.y);
    float3 across=float3(strike.z,0,-strike.x);
    float3 up=float3(0,1,0);
    float2 q=BedStation(p.xz);
    // Broad rolls are tens of metres wide. Branching thin beds rise
    // and die out on their flanks. Use elevation in both local axes so
    // a vertical cut never carries an extrusion of its plan-view soil.
    float3 roll=ColonySlope(float2(.023*q.x+.012*p.y,.049*q.y-.018*p.y));
    float3 gradient=roll.y*(.023*strike+.012*up)+roll.z*(.049*across-.018*up);
    float3 along=.072*strike+.016*across+.029*up;
    float3 climb=.36*up-.19*across+.052*strike;
    float2 section=float2(.072*q.x+.016*q.y+.029*p.y,
                          .36*p.y-.19*q.y+.052*q.x)+float2(.43,2.84)*(roll.x-.5);
    along+=.43*gradient;
    climb+=2.84*gradient;
    float3 rib=ColonySlope(section);
    float footprint=max(abs(dot(climb,dx))+abs(dot(climb,dy)),
                        abs(dot(along,dx))+abs(dot(along,dy)));
    float response=1-smoothstep(.18,1.05,footprint);
    float soft=lerp(.28,.094,response);
    float bed=lerp(.5,rib.x,response)+.34*(roll.x-.5);
    RidgeBeds layers;
    layers.lens=roll.x;
    layers.resistant=smoothstep(.51-soft,.51+soft,bed);
    layers.parting=response*(1-smoothstep(.013,.93*soft,abs(bed-.41)));
    // d(height)/d(position) of a rounded step, in world space. Its
    // edge catches the light whichever way the section is exposed.
    float phase=saturate((bed-.51+soft)/(2*soft));
    float3 tilt=response*(rib.y*along+rib.z*climb)+.34*gradient;
    layers.slope=(.29*phase*(1-phase)/soft)*tilt;
    return layers;
}

// Extra erosion is local to a physical broken surface. Resolve dipping
// fracture sets across the exposed face, including loose cap stones. The
// signed distance is measured in world metres so tilted and stretched
// instances share the same cut. Individual sections taper into the bed.
float3 RockBreak(float3 p,float3 dx,float3 dy,float3 axis,float pitch,float width,
                 float bend,float salt,float exposure)
{
    float station = (dot(p,axis)+bend)/pitch;
    float block = floor(station);
    float3 pick = RainColumn(float2(block,salt));
    // Adjacent plates end at different cross joints. Keep a physical
    // uncut bridge at each end of a fracture. The broad stone texture
    // breaks through between them instead of a ruled grid on every wall.
    float3 tangent = normalize(cross(axis,abs(axis.y)<.81 ? float3(0,1,0) : float3(0,0,1)));
    float3 nearFace = cross(tangent,axis);
    float3 along = normalize(tangent+nearFace*(1.39*pick.z-.69));
    float lengthM = (3.6+5.4*pick.y)*pitch;
    float ridge = dot(p,along)/lengthM+pick.x;
    float sectionID = floor(ridge);
    float progress = ridge-sectionID;
    float3 chip = RainColumn(float2(block+.37*salt,sectionID-.83*salt));
    float inset = .080+.24*chip.x;
    float end = 1-.065-.24*chip.y;
    float opening = smoothstep(inset,inset+.13,progress)
                  *(1-smoothstep(end-.11,end,progress));
    float phase = progress-.5;
    float drift = phase*(chip.x-.5)*.34+(.18-abs(phase-.13))*(chip.y-.5)*.19;
    float offset = .25+.5*(.46*pick.x+.54*chip.z)+clamp(drift,-.065,.065);
    float distanceM = (station-block-offset)*pitch;
    // The widest shoulder ends at .18 pitch. Keep both ends flat even
    // after covering a full pixel. Turn entire unresolved seams back into
    // the scanned mineral rather than sparkling on grazing angles.
    float footprint = max(abs(dot(dx,axis))+abs(dot(dy,axis)),
                          .19*(abs(dot(dx,along))+abs(dot(dy,along))));
    float halfWidth = width*(.49+.38*pick.y+.39*chip.y)*(.42+.58*opening);
    float coverage = (1-smoothstep(.033,.146,footprint/pitch))*
        smoothstep(.028,.59,exposure+.47*(pick.z-.5)+.38*(chip.x-.5))*opening;
    float lip = min(.18*pitch,2.78*halfWidth+.6*footprint);
    float groove = 1-smoothstep(0,lip,abs(distanceM));
    float apex = 1-smoothstep(.06*halfWidth,min(.16*pitch,1.09*halfWidth+.57*footprint),abs(distanceM));
    float bevel = 4*groove*(1-groove);
    float shoulder = bevel*(1-apex)*(.44+.56*saturate(distanceM*9+.5));
    return coverage*float3(apex+.27*(1-apex)*groove,shoulder,
                           bevel*clamp(distanceM/max(.003,.68*halfWidth),-1,1));
}

// Maximum physical scale (metres) of the fines carried by exposed rock.
static const float RidgeGrainSpan = .05;

// Bed, fracture, inclusion, moisture. The old plan view projected the
// moisture field along the entire height of a wall. All four now share a
// dipping orthonormal frame fixed to this survey. The grade selects which
// sections contribute, never the coordinates within any one section.
struct RidgeRockProfile
{
    float4 section;
    float3 tilt;
    float grit;
    float3 gritTilt;
    float3 outcrop;
    float exposedArea;
};

// Same fixed triangular cells on the ridge, a fitted ledge and a cut.
// Rotate the scan and both footprints together. Undo the rotation of
// each signed slope before weighting. Never blend texture coordinates.
void RidgeStonePatch(float2 uv,float2 dx,float2 dy,out float height,out float3 pigment,out float2 tilt)
{
    float2 cell;
    float upper;
    float3 weights = PatchWeights(uv,1.08,cell,upper);
    weights = max(0,weights*weights-.009);
    weights *= rcp(weights.x+weights.y+weights.z);
    height = 0;
    pigment = 0;
    tilt = 0;
    [loop] for (int c=0;c<3;c++)
    {
        float w = weights[c];
        UNITY_BRANCH if (w<=0) continue;
        float2 key = cell+(c==0 ? float2(upper,upper) :
            (c==1 ? float2(1-upper,upper) : float2(upper,1-upper)));
        float2x2 basis = PatchRotation(key);
        float2 station = mul(basis,uv)+RainColumn(key+float2(31,-73)).xy;
        float2 gx = mul(basis,dx), gy = mul(basis,dy);
        height += w*SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,station,gx,gy).r;
        pigment += w*SAMPLE_TEXTURE2D_GRAD(_Stone,sampler_Stone,station,gx,gy).rgb;
        float2 relief = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,station,gx,gy)).xy;
        tilt += w*mul(relief,basis);
    }
}

// Sample a second fracture direction in the dipping face. The same crack
// used to repeat every 3.4 by 4.6 metres across an entire wall. Outcrops
// share strike, but individual partings have local spacing, dip and phase.
// Place their transitions on the other bed so they do not track a repeat
// of the scan. Every plane, including the tilt, uses one rigid frame.
void RidgePartings(float2 alongBed,float2 section,float2 dx,float2 dy,float2 origin,
                   out float split,out float2 edge,out float seam,out float wash)
{
    float2 cell;
    float upper;
    float3 blend = PatchWeights(alongBed+origin,.179,cell,upper);
    split = seam = wash = 0;
    edge = 0;
    [loop] for (int j=0;j<3;j++)
    {
        float share = blend[j];
        UNITY_BRANCH if (share<=0) continue;
        float2 key = cell+(j==0 ? float2(upper,upper) :
            (j==1 ? float2(1-upper,upper) : float2(upper,1-upper)));
        float3 phase = RainColumn(key+float2(-47,83));
        float3 pressure = RainColumn(key+float2(19,-17));
        float2 axis = normalize(float2(1,1.14*(pressure.x-.5)));
        float2x2 basis = float2x2(axis.x,-axis.y,axis.y,axis.x);
        float spacing = .79+.42*pressure.z;
        float2 cut = float2(.219,.294)*spacing;
        float2 station = mul(basis,section*cut)+phase.xy;
        float2 gx = mul(basis,dx*cut), gy = mul(basis,dy*cut);
        split += share*SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,station,gx,gy).r;
        float2 slope = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,station,gx,gy)).xy;
        edge += share*spacing*mul(slope,basis);
        float2 lens = float2(.079,.093)*(.83+.34*pressure.y);
        seam += share*SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,
            section*lens+phase.yz,dx*lens,dy*lens).r;
        float2 bleed = float2(.104,.152)*spacing;
        wash += share*SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,
            section*bleed+phase.zx,dx*bleed,dy*bleed).r;
    }
}

// Crossing a weathered bed exposes the same lithology on either side of a
// flake. The axes are unit vectors in metres. Keep the registered near
// scans. At landscape scale the repeated first harmonics of even a filtered
// scan can dominate a whole cliff. Offset neighbouring sections of each
// bed in its own fixed plane before blending, including its normal.
RidgeRockProfile RidgeWeatheredFace(float3 p,float3 dx,float3 dy,float3 grade,
                                   float3 strike,float3 dip,float3 deposit,float detail)
{
    float3 along = normalize(strike-dip*dot(strike,dip));
    float3 across = cross(dip,along);
    float3 support = abs(float3(dot(grade,across),dot(grade,along),dot(grade,dip)));
    float3 weights = smoothstep(.26,.94,support);
    weights *= weights;
    weights *= rcp(weights.x+weights.y+weights.z);
    // The short pixel dimension in metres keeps an edge-on view of a
    // nearby wall from switching to the regional bed. Fade over a broad
    // interval before the shortest fissures fall below a few pixels.
    float pixel = length(cross(dx,dy))*rsqrt(max(1e-16,max(dot(dx,dx),dot(dy,dy))));
    float regional = smoothstep(.072,.62,pixel);
    RidgeRockProfile face = (RidgeRockProfile)0;
    face.exposedArea = 1-regional;
    [loop] for (int plane=0;plane<3;plane++)
    {
        float share = weights[plane];
        UNITY_BRANCH if (share<=0) continue;
        float3 a = plane==1 ? across : along;
        float3 b = plane==2 ? across : dip;
        float2 u = float2(dot(p,a),dot(p,b));
        float2 x = float2(dot(dx,a),dot(dx,b));
        float2 y = float2(dot(dy,a),dot(dy,b));
        float2 origin = float2(.37,.81)*plane;
        const float2x2 turn = float2x2(.60,.80,-.80,.60);
        float2 v = mul(turn,u), sx = mul(turn,x), sy = mul(turn,y);
        UNITY_BRANCH if (regional<1)
        {
            // The coarse bed dips with the parent rock. The corresponding
            // normal shares both its station and its filtered footprint.
            float2 bed = float2(.141,.166);
            float layer;
            float2 relief;
            float3 ledge;
            RidgeStonePatch(u*bed+origin,x*bed,y*bed,layer,ledge,relief);
            face.outcrop += (1-regional)*share*ledge;
            // A second, oblique parting cuts the bed. Rotate its signed
            // slopes back into the same basis as the layer before blending.
            float split,lode,wash;
            float2 edge;
            RidgePartings(u,v,sx,sy,origin,split,edge,lode,wash);
            face.section += (1-regional)*share*float4(layer,split,lode,wash);
            float2 slope = relief*float2(.72,.85)*(.47+.82*deposit.x+.19*deposit.y)
                         +mul(edge*float2(.76,1),turn)*(.44+.68*deposit.z+.26*deposit.y);
            face.tilt += (1-regional)*share*(a*slope.x+b*slope.y);
        }
        UNITY_BRANCH if (regional>0)
        {
            // Regional outcrops span several metres of the same dipping
            // formation. Select phases by a shared triangular lattice.
            // Camera motion changes only the footprint, never a station.
            float2 cell;
            float upper;
            float3 coverage = PatchWeights(u,.061,cell,upper);
            [loop] for (int j=0;j<3;j++)
            {
                float amount = coverage[j]*regional*share;
                UNITY_BRANCH if (amount<=0) continue;
                float2 corner = cell+(j==0 ? float2(upper,upper) :
                    (j==1 ? float2(1-upper,upper) : float2(upper,1-upper)));
                float3 seed = RainColumn(corner+float2(23,-41)+plane*float2(53,11));
                // Keep each section rigid. Random phase and spacing break
                // up both crossed fundamentals of the native height scan.
                float scale = .76+.48*seed.z;
                float2 bed = float2(.024,.047)*scale;
                float2 uv = u*bed+seed.xy;
                float layer = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,uv,x*bed,y*bed).r;
                float2 relief = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_StoneBump,sampler_Stone,uv,x*bed,y*bed)).xy;
                float2 cut = float2(.041,.067)*scale;
                float split = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,
                    v*cut+seed.yz,sx*cut,sy*cut).r;
                float2 lens = float2(.023,.033)*scale;
                float lode = SAMPLE_TEXTURE2D_GRAD(_StoneHeight,sampler_Stone,
                    v*lens+seed.zx,sx*lens,sy*lens).r;
                float wash = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,
                    u*.053+seed.zy,x*.053,y*.053).r;
                face.section += amount*float4(layer,split,lode,wash);
                face.tilt += amount*(a*(.45*relief.x)+b*(.81*relief.y));
            }
        }
        // The soil scan includes two large erosion pits. On a cliff those
        // holes used to repeat every 78 cm across the plates AND the rock
        // behind them. Only its fine aggregate belongs here. Remove the
        // local mean over a five-centimetre footprint. Leave larger joints,
        // weathering and colour to the world-space mineral beds above.
        UNITY_BRANCH if (detail>0)
        {
            // As for BankStone, give adjacent stations distinct rigid
            // rotations. Carry both gradients and the registered slope
            // through each rotation, including across lattice edges.
            const float repeats = 1.28;
            float2 pit = v*repeats+origin;
            float2 cell;
            float upper;
            float3 areas = PatchWeights(pit,1.36,cell,upper);
            areas = max(0,areas*areas-.004);
            areas *= rcp(areas.x+areas.y+areas.z);
            float2 radius = float2(RidgeGrainSpan*repeats,0);
            float2 grains = 0;
            float relief = 0;
            [loop] for (int k=0;k<3;k++)
            {
                float fraction = areas[k];
                UNITY_BRANCH if (fraction<=0) continue;
                float2 key = cell+(k==0 ? float2(upper,upper) :
                    (k==1 ? float2(1-upper,upper) : float2(upper,1-upper)));
                float2x2 rotation = PatchRotation(key);
                float2 station = mul(rotation,pit)+RainColumn(key+float2(71,29)).xy;
                float2 gx = mul(rotation,sx)*repeats;
                float2 gy = mul(rotation,sy)*repeats;
                float grain = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,station,gx,gy).r;
                float mean = SAMPLE_TEXTURE2D_GRAD(_SoilHeight,sampler_Stone,station,radius,radius.yx).r;
                relief += fraction*(grain-mean);
                float2 slope = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_SoilBump,sampler_Stone,
                    station,gx,gy)).xy;
                grains += fraction*mul(slope,rotation);
            }
            face.grit += share*(.4+clamp(relief,-.115,.15));
            float2 tilt = mul(grains,turn);
            face.gritTilt += share*(a*tilt.x+b*tilt.y);
        }
    }
    return face;
}

// The fitted plates and their exposed substrate share fracture planes,
// runnels and mineral veins. Only the very fine grain has view parallax.
void RidgeUplandStone(Varying i, float3 dx, float3 dy, float3 view, float chipHeight,
                      inout float3 albedo, inout float3 n, inout float roughness,
                      inout float dryGround)
{
    bool bank = abs(i.edges.w-21)<.1;
    bool plate = bank && i.edges.y<.5;
    bool field = i.edges.w<-.5 && i.edges.w>-3.5;
    UNITY_BRANCH if (!bank && !field) return;
    float3 grade = normalize(i.normal);
    // The surveyed normal is continuous along shared edges. A derivative
    // facet is constant on either side of the triangle diagonal and must
    // never select a material, a projection or the extent of a moss bed.
    float support = saturate(grade.y);
    float cliff = 1-smoothstep(.688,.958,support);
    // On strand faces X is the sand fraction. Leave their soft deposits
    // and the actual submerged floor in charge of their respective surfaces.
    float freeboard = bank ? i.edges.z : i.world.y-_SurveyWater;
    float emergence = smoothstep(-.24,.14,freeboard);
    float exposure = emergence*(plate ? 1-smoothstep(.035,.36,i.edges.x) : cliff);
    UNITY_BRANCH if (exposure<=0) return;

    float3 mineral = albedo;
    float3 rockNormal = n;
    float finish = roughness;
    UNITY_BRANCH if (!plate || RidgeInletWall(i.edges.x))
    {
        float2 radial = float2(i.world.x<0 ? -1 : 1,1);
        BankLayer layer = BankShale(i.world,dx,dy,grade,view,_BankAxes.xy*radial,_BankAxes.zw*radial);
        chipHeight = layer.height;
        mineral = layer.pigment;
        rockNormal = normalize(grade+layer.tilt);
        finish = layer.roughness;
    }

    float3 deposit = RockFormation(i.world.xz);
    float3 strike = float3(_BedrockFrame.x,0,_BedrockFrame.y);
    float3 crossBed = float3(strike.z,0,-strike.x);
    float3 up = float3(0,1,0);
    float3 ash = RidgeBedDip(strike,crossBed);
    // Retire the grain before an oblique pixel spans the whole filter.
    // The dipping bed and broad fractures keep their own footprints.
    float resolvable = 1-smoothstep(.25*RidgeGrainSpan,RidgeGrainSpan,max(length(dx),length(dy)));
    RidgeRockProfile face = RidgeWeatheredFace(i.world,dx,dy,grade,strike,ash,deposit,resolvable);
    float wash = face.section.w;
    float2 habitat = RidgeRockHabitat(i.world.xz,dx,dy,freeboard);
    RidgeBeds layers = RidgeBedding(i.world,dx,dy);
    // Both the scanned facets and fitted native meshes carry linear
    // pigment. Neither the witness id nor the instance order is a
    // material selector. Neutral strand and inlets have no face paint.
    float fitted = plate && i.edges.x<-.5 && !RidgeInletWall(i.edges.x) ? 1 : 0;
    float measured = dot(i.color.rgb,float3(.25,.62,.13));
    float shadowed = fitted*(1-smoothstep(.038,.107,measured));
    float proud = fitted*smoothstep(.117,.236,measured);
    float recess = .575-chipHeight+.14*shadowed-.072*proud;
    float lamination = layers.resistant-.5;
    float bed = face.section.x+.28*(face.section.z-.575)+.25*(wash-.40)-.12*recess
                +.18*lamination-.084*layers.parting;
    float split = face.section.y+.29*(face.section.z-.575)-.15*(face.section.x-.575)-.21*recess;
    float seam = face.section.z+.26*(face.section.y-.575)+.38*(wash-.40)-.17*recess;
    float joint = 1-smoothstep(.362,.515,seam);
    float cut = 1-smoothstep(.37,.533,split);
    float weakLayer = 1-smoothstep(.395,.541,bed);
    float pocket = dot(deposit,float3(weakLayer,joint,cut));
    float ledge = smoothstep(.505,.729,bed);
    float flake = smoothstep(.555,.735,split);
    float quartz = smoothstep(.641,.782,seam+.32*(bed-.575));
    // Resistant lips break the soil on shoulders. Old erosion pockets
    // admit humus farther down the slope. Leave beaches and plates alone.
    if (!plate)
    {
        float breach=clamp(1.64*(ledge-pocket)-2*recess+1.22*lamination,-.93,.93);
        exposure = emergence*(cliff+cliff*(1-cliff)*breach);
    }

    // Where a joint meets a softer bed, retained water leaches iron
    // across the fracture and leaves the projecting mineral lip dry.
    float channel = smoothstep(.23,.76,.55*joint+.34*cut+.37*pocket+3.1*(.40-wash)
                              +.32*layers.parting+.25*shadowed-.12*proud);
    float damp = saturate(.07+.49*habitat.x+.23*channel+.31*pocket
                         +1.76*(.40-wash)-.16*quartz);
    // Wicking follows joints and the drainage above ordinary high water.
    float foot = 1-smoothstep(.055,.88,freeboard+1.36*(wash-.40)-.54*channel-.19*pocket
                              +.32*lamination+.24*(layers.lens-.5));
    float soak = saturate(foot+.51*damp+.25*channel+.22*joint-.14*quartz);
    float oxide = smoothstep(.23,.71,.41*cut+.39*channel+.31*damp+.21*weakLayer)
                  *(1-.76*joint)*(1-foot);
    // Retain chips and dark pits at the native scan scale without
    // multiplying an entire face by the graphite tint a second time.
    float value = dot(mineral,float3(.25,.62,.13));
    float grain = clamp(.38+3.74*value-.42*recess,.42,1.42);
    float crystal = smoothstep(.60,.78,chipHeight)*smoothstep(.14,.33,value);
    float thread = crystal*smoothstep(.34,.79,flake+.43*ledge)*(1-.73*damp);
    float3 iron = float3(.194,.091,.039);
    float3 calcite = float3(.544,.463,.34);

    // Porous sandstone has broad buff beds, red ferruginous partings
    // and pale calcite on the more resistant lips.
    float3 sandstone = lerp(float3(.128,.092,.064),float3(.231,.173,.121),ledge);
    sandstone = lerp(sandstone,iron,.78*oxide);
    sandstone = lerp(sandstone,calcite,.42*ledge*flake+.23*thread);
    sandstone *= (1-.37*weakLayer)*(1-.16*joint);

    // Granite breaks across the bedding. Separate warm feldspar bodies,
    // pale quartz and small dark mica inclusions at the scale of the scan.
    float feldspar = smoothstep(.402,.669,seam+.30*(bed-.575));
    float2 contact = BedStation(i.world.xz);
    float intrusion = dot(contact,float2(.026,-.013));
    float country = dot(contact,float2(.0075,.016));
    float rose = smoothstep(-.24,.46,sin(country+.58*sin(.37*intrusion))+.3*(seam-.50));
    float3 granite = lerp(lerp(float3(.062,.079,.088),float3(.182,.094,.060),rose),
                          lerp(float3(.255,.257,.227),float3(.32,.196,.144),rose),feldspar);
    float mica = 1-smoothstep(.378,.53,chipHeight+.27*(seam-.575));
    granite = lerp(granite,float3(.048,.046,.041),.51*mica);
    granite = lerp(granite,float3(.385,.382,.353),saturate(.60*quartz+.54*thread));
    granite = lerp(granite,float3(.188,.107,.054),.48*oxide);
    // Intrusive seams run through the outcrop, across loose joints and
    // down to the water. Subtle pale margins pick out the cooled contact.
    float cutline = intrusion+.54*sin(dot(contact,float2(.003,.018)))+
        .12*sin(.04*contact.x+.057*contact.y)+.008*i.world.y;
    float fracture = abs(sin(cutline))+.031*(flake-.5);
    float exposed = smoothstep(.17,.63,rose+.43*seam);
    float dark = (1-smoothstep(.041,.089,fracture))*exposed;
    float contactRim = smoothstep(.034,.075,fracture)*(1-smoothstep(.082,.147,fracture));
    granite = lerp(granite,calcite,.46*contactRim*exposed*ledge);
    float3 basalt = lerp(float3(.023,.027,.027),float3(.083,.094,.087),seam+.19*crystal);
    granite = lerp(granite,basalt,dark*.93);
    granite *= (1-.47*joint)*(1-.12*cut);

    // The flint-grey cleavage sheds loose soil. Thin discoloured flakes
    // survive beside the fresh breaks and deeper, wet seams.
    float3 slate = lerp(float3(.054,.064,.068),float3(.163,.186,.176),flake);
    slate = lerp(slate,float3(.219,.147,.060),oxide*ledge*.61);
    slate = lerp(slate,calcite,.39*thread+.11*flake*quartz);
    slate *= (1-.49*cut)*(1-.19*joint);
    float3 rock = (deposit.x*sandstone+deposit.y*granite+deposit.z*slate)*lerp(grain,1,.43*face.exposedArea);
    // Resolve broken lenses from the dipping scans already used for
    // cracks and relief. The weak bed only carries a dark seam where it
    // intersects a cross-joint. A resistant quartz edge breaks the seam.
    float span = max(length(dx),length(dy));
    float continuity = smoothstep(.30,.69,.35*bed+.48*seam+.31*chipHeight-.18*joint);
    float lensBed = .53*bed+.34*seam+.13*split+.24*(wash-.4);
    float ledgeEdge = smoothstep(.429,.676,lensBed+.06*quartz-.071*joint);
    float stratum = lerp(.52,ledgeEdge,1-smoothstep(.59,2.8,span));
    float sharp = 1-smoothstep(.13,.71,span);
    float intrusionEdge = split+.47*(seam-.56)-.34*(bed-.57)+.43*(wash-.4);
    float sheet = smoothstep(.46,.69,intrusionEdge)*smoothstep(.17,.68,channel+.29*joint);
    float seamWhite = (1-smoothstep(.008,.057,abs(intrusionEdge-.62)))*
        smoothstep(.57,.79,seam+.14*crystal-.19*cut)*sharp;
    float ripple = sharp*continuity*(flake-.54)*(.11+.087*deposit.z);
    float3 darkBed = lerp(float3(.047,.055,.059),float3(.091,.075,.056),deposit.x);
    float3 fabric = darkBed*grain*(.63+.55*flake+.16*quartz);
    float fresh = saturate(.17*thread+.29*crystal+.28*quartz+.27*flake);
    float mantle = saturate(.11+.29*(1-stratum)+.37*sheet+.13*channel-.17*fresh);
    float weight = saturate(.90+.10*_RidgeGroveStudy.w-.21*deposit.z);
    rock = lerp(rock,fabric,weight*mantle);
    rock *= clamp(.89+.16*stratum+ripple-.09*weakLayer,.63,1.17);
    rock = lerp(rock,calcite,.37*seamWhite*(1-.77*damp));
    rock *= lerp(1,float3(.56,.62,.65),soak*(.28+.72*channel));

    // Break through the broad folded pigment with three independent
    // families. A joint dies out with distance along the fault. Chipped
    // granite, open shale and softer beds weather at different spacings.
    float3 schist = normalize(.56*up+.17*strike-.86*crossBed);
    float3 jointNormal = normalize(.93*strike+.34*up+.21*crossBed);
    float deviation = .75*(seam-.58)+.42*(bed-.57)+.12*(chipHeight-.57);
    // Warp all three joint sets by common bed-scale pressure. The dip
    // changes slowly across the outcrop. Shorter flakes die in hard rock.
    float buckle = .86*(layers.lens-.5)+.21*lamination+
                   .13*sin(.39*i.world.y-.34*contact.x+.17*contact.y);
    float ravel = .29*(split-.53)+.63*(wash-.40)+.25*(chipHeight-.49);
    float3 strata = RockBreak(i.world,dx,dy,ash,1.49,.064,
        deviation+.35*buckle+.31*ravel,241,.61+.53*(seam-.46)-.55*joint);
    float3 fissile = RockBreak(i.world,dx,dy,schist,.68,.026,
        .47*deviation-.25*buckle+.13*(bed-.61),199,.44+.83*(split-.51)+.21*oxide);
    float3 rift = RockBreak(i.world,dx,dy,jointNormal,2.68,.105,
        .77*ravel+.39*(bed-.56)+.49*buckle,389,
        .37+.61*(seam-.4)+.35*cut);
    float3 fault = dot(deposit,float3(.97,.19,.28))*strata+
        dot(deposit,float3(.12,.21,.84))*fissile+
        dot(deposit,float3(.37,.93,.32))*rift;
    float cavity=saturate(fault.x);
    float shadowBreak=saturate(cavity+.14*joint+.08*cut);
    float3 shear=strata.z*ash*(.24+.42*deposit.x)
        +fissile.z*schist*(.17+.47*deposit.z)+rift.z*jointNormal*(.28+.49*deposit.y);
    // Expose a thin fresh break or a ferruginous edge above a shadowed root.
    float paleLip=saturate(fault.y)*(1-soak*.76);
    float3 margin=lerp(float3(.151,.089,.037),calcite,.25+.64*quartz);
    rock=lerp(rock,margin,paleLip*continuity*(.25+.33*flake));
    // Break the continuous soft waxy film into chipped faces. Retain
    // the colour of the parent rock and the value of the dipped scan.
    // The exposed area was integrated in the same projection as the bump.
    // Fade out proportionately when the footprint exceeds the local scan.
    float stoneY = dot(face.outcrop,float3(.25,.62,.13));
    float3 rockTint = (face.outcrop+.043*face.exposedArea)/max(.001,stoneY+.043*face.exposedArea);
    float mass = saturate(.81+.32*_RidgeGroveStudy.w-.34*soak);
    float lower = -.41*face.exposedArea;
    float upper = .55*face.exposedArea;
    float chips = clamp(4.6*(stoneY-.159*face.exposedArea),lower,upper);
    rock *= (1+mass*chips)*lerp(1,clamp(rockTint,.68,1.24),.59*mass*face.exposedArea);
    // Laminae split along the dipping fault, then peter out in the
    // tougher intrusions. Keep their edge on the exposed side of the cut.
    float3 splitAxis = normalize(ash+.19*crossBed*deposit.z+.093*strike);
    float parting = .081*(seam-.57)+.044*(split-.54)+.16*buckle+.083*ravel;
    float3 lamina = RockBreak(i.world,dx,dy,splitAxis,.328,.014,parting,117,
        dot(deposit,float3(.61,.08,.82))+.15*weakLayer-.37*joint);
    float cleft = saturate(shadowBreak+.61*lamina.x)*(.39+.61*continuity);
    float glint = saturate((.38*lamina.y+.17*fault.y)*(1-cleft)*(1-soak));
    rock = lerp(rock,lerp(margin,calcite,.53),glint);
    // Keep fresh breaks cool, the softer pockets warm and iron-rich.
    // Moderate pigment by the actual bed, then recover the native
    // chip-scale separation that survives the transfer at each tier.
    float ledgeFace=saturate(layers.resistant+.21*quartz-.26*channel);
    float3 cleavage=lerp(float3(.73,.72,.69),float3(1.04,1.12,1.19),ledgeFace);
    float3 oxidised=lerp(cleavage,float3(1.14,.88,.68),oxide*(1-ledgeFace));
    rock*=oxidised;
    float3 substrate=clamp((i.color.rgb+.047)/(measured+.047),.68,1.23);
    float reflectance=clamp(.58+4.25*measured,.62,1.39);
    rock*=lerp(1,substrate*reflectance,.67*fitted);
    float incision=layers.parting*(.33+.36*joint+.29*channel);
    rock*=(1-.69*cleft)*(1-.57*incision)*(1-.21*shadowed);
    shear += splitAxis*lamina.z*.54;
    shear *= 1.18+.24*deposit.z;
    shear+=layers.slope*(.71+.43*deposit.z);
    // Grain in shadow survives diffuse lighting. Keep an unbroken
    // extension over bevels at centimetre scale and withdraw before
    // those grains can alias in a moving command view.
    UNITY_BRANCH if(resolvable>0)
    {
        float grit=face.grit;
        float cement=clamp(.18+2.04*grit,.53,1.43);
        float darkGrain=1-smoothstep(.235,.381,grit);
        float pearl=smoothstep(.448,.603,grit)*(1-soak)*(1-cavity);
        float3 crystalBed=rock*cement*(1-darkGrain*(.26+.36*deposit.y));
        crystalBed+=pearl*lerp(float3(.078,.056,.028),float3(.104,.099,.084),deposit.y);
        rock=lerp(rock,crystalBed,resolvable);
    }

    // Project the combined slopes once. Keep broad fractures in scale
    // with their mineral even on the bevels of tilted, planted fragments.
    float3 tilt = face.tilt*(1.01+.58*cut+.34*weakLayer)
                +face.gritTilt*(.77*resolvable);
    // Groove height rises on its positive side. Subtract this tangential
    // gradient. The receiving normal continues to own the base slope.
    tilt -= shear;
    // Keep sub-grain and sheet tilt subordinate to the scanned plane.
    // Summing two independent high-frequency normals at full strength
    // gave wet banks the same rounded highlights as dry projecting ribs.
    float polished=saturate(.75*foot+.57*channel+.34*incision);
    float3 rake = rockNormal+tilt;
    rake -= grade*dot(grade,rake);
    float gain = (.91-.26*polished)*rsqrt(1+.72*dot(rake,rake));
    rockNormal = normalize(grade+gain*rake);
    finish = clamp(.55*finish+.32+.11*deposit.x+.06*joint-.10*deposit.z*flake
                   -.15*soak-.16*polished,.27,.93);

    // Colonising lichen follows the rock's own dipping scans and their
    // gradients. A leaf bed projected down the face would repeat its twigs
    // every _LitterMetres and erase the mineral normal through the joint.
    float pore = lerp(0,.4-face.grit,resolvable);
    float shelf = smoothstep(.35,.91,support+.13*joint-.09*deposit.z*flake);
    float catchment = .44*pocket+.28*channel+.21*cut+.48*cleft;
    float hollow = smoothstep(.24,.82,catchment+1.71*recess+.83*pore);
    float shelter = saturate(.51*shelf+.47*hollow+.14*habitat.y+.12*shadowBreak);
    float nursery = .38*habitat.y+.39*damp+.16*channel+.16*habitat.x-.19*quartz;
    float crust = smoothstep(.17,.53,nursery+.17*flake+.47*(bed-.575))*(1-foot);
    float catchLip = smoothstep(.29,.65,.45*stratum+.26*channel+.23*hollow+.21*habitat.x);
    // Rock retains its normal under the thin crust. Fresh breaks, quartz
    // and the deepest open cracks interrupt the colonies. Only the damp
    // shoulder of a fracture supports the softer green fringe.
    float seep = smoothstep(.29,.79,.36*hollow+.35*channel+.46*damp+.18*catchLip);
    float islands = smoothstep(.37,.73,.32*catchLip+.24*weakLayer+.25*seep
                     +.16*joint+.92*recess+1.67*pore-.28*quartz-.32*paleLip);
    float rind = crust*islands*(1-.78*cleft)*(1-.59*crystal);
    float3 patina = lerp(float3(.182,.157,.091),float3(.056,.087,.032),seep);
    float mineralLight = clamp(.53+3.87*dot(rock,float3(.25,.62,.13))-.85*pore,.36,1.48);
    rock = lerp(rock,patina*mineralLight,rind*(.44+.29*seep));
    finish = lerp(finish,.81-.19*soak,.61*rind);

    // A recess can retain water even on a vertical face. Loose litter
    // needs an upward seat and turf spreads only as far as that support.
    // Use the smooth survey grade throughout, including on sloping caps.
    float seat = smoothstep(.35,.75,support)*lerp(shelf,1,.43*hollow);
    float mat = smoothstep(.32,.81,nursery+.18*shelf+.14*hollow);
    // Moss reaches the edge of a moist fracture. Its vertical core stays
    // bare. Exposed lips shed litter while neighbouring shelves keep it.
    float retention=saturate(.44*habitat.y+.33*hollow+.34*layers.parting
                             +.39*(1-layers.resistant)-.31*proud+.21*shadowed);
    float cover = saturate(mat+.35*catchLip*shelter+.69*(retention-.4))*seat*(1-foot);
    UNITY_BRANCH if (cover>0 && _LitterMetres>0)
    {
        float4 leaf,fibre;
        float3 tufts;
        RidgeRootSkin(i.world,dx,dy,grade,leaf,fibre,tufts);
        float rim = saturate(.5+2.7*(leaf.a-.416)+1.74*(fibre.z-.608));
        // Seat the raised organic layer in low mineral pockets. Expose
        // the protruding lips through it and shade the short contact edge.
        float pile = .25+.31*shelter+.24*damp+.35*(rim-.5)
                   +.85*recess+.78*pore-.22*ledge-.23*quartz+.14*catchLip;
        float clump = smoothstep(.33,.74,pile+.44*(retention-.43)-.37*cleft);
        float rootEdge = cover*4*clump*(1-clump);
        float planted = cover*clump;
        float3 soil = leaf.rgb*float3(.42,.41,.47)+float3(.013,.008,.004);
        float3 moss = CushionColour(damp,fibre.z)*(.44+.64*rim+1.1*leaf.g);
        moss *= lerp(float3(.80,.92,.84),float3(1.49,1.24,.77),rim*(1-.46*soak));
        float litter = shelf*(1-smoothstep(.28,.76,damp+.36*(fibre.z-.61)+.42*(leaf.a-.42)));
        float3 skin = lerp(moss,soil,litter)*(.43+.81*fibre.z);
        rock = lerp(rock,skin,planted)*(1-.19*rootEdge)*(1-.28*cleft*planted);
        float3 cushion = normalize(grade+.83*tufts);
        rockNormal = normalize(lerp(rockNormal,cushion,planted));
        float nap = max(.78,fibre.w)-.15*_RidgeClimate.y;
        finish = lerp(finish,nap,planted);
    }
    // Tidal darkening follows signed freeboard and trapped moisture.
    // The water still owns its reflection and the submerged roughness.
    rock *= lerp(1,float3(.34,.42,.45),foot*(.68+.32*damp));
    // Reserve high reflectance for narrow crystalline breaks. This
    // compression stays local to the diffuse mineral under every sky.
    float hot = max(0,dot(rock,float3(.25,.62,.13))-.17);
    rock *= rcp(1+hot*(1.49-.83*seamWhite));
    finish = lerp(finish,.24+.15*joint,foot*smoothstep(-.12,.06,freeboard));
    albedo = lerp(albedo,rock,exposure);
    n = normalize(lerp(n,rockNormal,exposure));
    roughness = lerp(roughness,finish,exposure);
    dryGround *= 1-exposure;
}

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
        GroundBed(_Ballast,_BallastResponse,_BallastMetres,position,dx,dy,position,stone,bed);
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
