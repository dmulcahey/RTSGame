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

// A patch catching runoff on the uphill side of a tussock keeps soil.
// The opposite side sheds it. Partition each sloping shoulder between
// dry grass, moist fern beds and open grit. Unclaimed ground retains
// the ordinary bed. The same public fields feed the distant parcel,
// the registered surface scans and the rooted blade fan. The slope is
// the downhill XZ of the unit normal, elevation is metres above tide.
float MeadowFlankArea(float2 downhill,float elevation,float4 bank,float4 fold)
{
    // Leave open flats, exposed headwalls, actual boles and the tidal
    // community alone. Keep the existing soil and physical support cuts.
    return smoothstep(.12,.39,length(downhill))*(1-fold.w)
         * smoothstep(1.62,4.15,elevation)*(1-smoothstep(.63,.98,bank.g));
}

float3 MeadowFlank(float2 downhill,float4 bank,float4 fold,float2 runs,float3 hummock)
{
    float2 rise = hummock.yz*rsqrt(.18+dot(hummock.yz,hummock.yz));
    float obstruction = dot(downhill,rise);
    // Long runs follow the rock strike. A pocket can keep a mat on one
    // side of that run and expose a mineral tongue just downhill from it.
    float ledge = .58*runs.y+.42*runs.x;
    float pocket = .5*(hummock.x-.5)+obstruction+(bank.a-.5);
    float retention = smoothstep(.31,.64,ledge+.48*pocket+.18*(bank.r-fold.z));
    float damp = smoothstep(.32,.73,.52*bank.r+.24*bank.b+.31*bank.g
                          +.26*fold.y+.21*pocket);
    float wash = smoothstep(.28,.76,fold.z-.61*pocket+.17*(1-runs.y));
    return float3(retention*(1-damp),retention*damp,(1-retention)*wash);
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
float4 RidgeRockHabitat(float2 p,float3 dx,float3 dy,float freeboard)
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
    // BankRelief packs the public horizon and signed concavity into BA.
    // Inland use the measured drainage and exposed mineral. The shaded
    // crest and the rubble collecting below it are different habitats.
    float hollow = lerp(roots.a,soil.g,interior);
    float shed = lerp(roots.b,soil.b,interior);
    return float4(humidity,saturate(.22+.66*cover+.24*roots.b+.35*(roots.a-.5)),hollow,shed);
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
    float4 course; // XYZ gradient, W distance through the folded beds in metres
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
    float sectionMetres=rcp(length(climb));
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
    layers.course=float4(climb,section.y)*sectionMetres;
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

// Cross joints run only part way through a course. The host plate sets
// their throw, and individual sections taper away inside the stone.
float3 RidgeCrossJoint(float3 p,float3 dx,float3 dy,float3 axis,float pitch,float width,
                       float bend,float exposure)
{
    const float salt = 389;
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

struct RidgeCleavage
{
    float3 tilt;
    float opening, lip, value, shelf;
};

// Cleavage follows the public strike and the roll of the bed. A shear
// bends several strata together. Only a weathered stretch of the dipping
// plane actually splits. Intact rock keeps the relief of the source scan.
RidgeCleavage RidgeSplitBed(float3 p,float3 dx,float3 dy,RidgeBeds layers,
                            float3 strike,float3 across,float3 deposit,
                            float4 section,float recess)
{
    // Both deflections are in metres. Carry their gradients into the
    // bevel and its footprint. View, material detail and local hardness
    // must never slide a fracture over the rock as the camera moves.
    const float pitch=1.23, slipM=1.38, flakeM=.32;
    float3 up=float3(0,1,0);
    float3 run=.14*strike+.093*across+.047*up;
    float3 dip=.11*across-.077*up-.042*strike;
    float3 shear=ColonySlope(float2(dot(run,p),dot(dip,p))+.13*_BedrockFrame.zw);
    float rise=layers.course.w+slipM*(shear.x-.5);
    float3 slope=layers.course.xyz+slipM*(shear.y*run+shear.z*dip);
    float3 slip=.236*strike-.189*across+.087*up;
    float3 fold=ColonySlope(float2(dot(slip,p),.51*rise));
    float3 axis=slope*(1+.51*flakeM*fold.z)+flakeM*fold.y*slip;
    float station=(rise+flakeM*(fold.x-.5))/pitch;
    float id=floor(station);
    float3 upper=RainColumn(float2(id,241));
    float3 lower=RainColumn(float2(id-1,241));
    float d=frac(station)-(.23+.54*upper.x);
    float projected=abs(dot(axis,dx))+abs(dot(axis,dy));
    float pixel=max(projected,.17*max(length(dx),length(dy)))/pitch;
    float resolved=1-smoothstep(.075,.49,pixel);
    float aa=clamp(pixel*.53,.006,.104);
    float side=smoothstep(-aa,aa,d);
    float3 plate=lerp(lower,upper,side);
    // Weathering opens a dark narrow root and leaves one broader
    // projecting shelf. Filter the root by the covered area of the pixel.
    float friable=saturate(.64*deposit.z+.38*deposit.x+.29*layers.parting
                          +.36*(.64-section.y)+.46*recess);
    float width=(.012+.026*upper.z+.019*friable)/pitch;
    float root=1-smoothstep(0,width+aa,abs(d));
    // All station-dependent terms end inside the .23 margin, including
    // the tilted shoulders. An eroded-out ledge leaves no straight line
    // in either the normal or albedo where two course IDs meet.
    float gap=1-smoothstep(0,.086/pitch+aa,abs(d));
    float bevel=4*gap*(1-gap);
    // A crack runs along the strike until the rock closes again. Give
    // adjacent beds distinct runs in the same surveyed coordinates. Both
    // ends taper back into the scan before the next fracture can open.
    float3 along=normalize(float3(.85,.96*(upper.y-.62),.27));
    float runM=dot(float3(BedStation(p.xz),p.y),along)+.49*(fold.x-.5)+.31*(shear.x-.5);
    float interval=runM/(2.45+3.67*upper.z);
    float3 chip=RainColumn(float2(floor(interval),id+89));
    float start=.04+.22*chip.x, end=.96-.23*chip.y;
    float taper=.095+.11*chip.z;
    float opening=smoothstep(start,start+taper,frac(interval))
                 *(1-smoothstep(end-taper,end,frac(interval)));
    float scour=.64*fold.x+.23*(shear.x-.5)+.24*upper.y+.20*(friable-.5)
                +.12*(.5-layers.resistant)+.29*(section.z-.57)+.24*(chip.z-.5);
    float split=opening*smoothstep(.31,.78,scour);
    float stepWeight=resolved*split;
    float shoulder=stepWeight*(1-smoothstep(.071,.223,abs(d)));
    float rim=stepWeight*bevel*(1-root);
    float cut=stepWeight*root*width/(width+.59*aa);

    // A resistant rib catches light along its upper return. The lean
    // varies between beds and gradually dies inside the broad lens.
    float3 lean=.45*(plate.y-.5)*strike+.36*(plate.z-.5)*across
                +(.72*plate.x-.29)*axis;
    // Oblique joints can continue across an intact parting. A shared
    // throw carries the fracture through adjacent beds without a jump.
    float3 jointAxis=normalize(.86*strike+.31*across-.24*up);
    float throwM=.53*(shear.x-.5)+.22*(fold.x-.5)+.39*(layers.lens-.5);
    float interruption=resolved*(1-gap*split)*smoothstep(.19,.73,
        .71*(1-shear.x)+.29*layers.resistant+.31*deposit.y-.14*friable);
    const float jointPitchM=2.28, jointWidthM=.078;
    float3 joint=RidgeCrossJoint(p,dx,dy,jointAxis,jointPitchM,jointWidthM,throwM,
                                 .36+.46*deposit.y+.25*recess)*interruption;

    RidgeCleavage edge;
    edge.opening=saturate(cut+.73*joint.x);
    edge.lip=saturate(rim*(.24+.76*(1-side))+.44*joint.y);
    edge.tilt=shoulder*lean*(.32+.68*layers.resistant)
             +axis*rim*(1.07-1.78*side)-.69*joint.z*jointAxis;
    edge.value=shoulder*(plate.z-.5)*(.32+.36*layers.resistant);
    edge.shelf=saturate(edge.lip+.51*layers.parting+.39*cut);
    return edge;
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
        // The weathered cut follows the bed. The local, jittered stations
        // provide the fracture variation without a second diagonal grid.
        const float2x2 turn = float2x2(.96,.28,-.28,.96);
        float2 v = mul(turn,u), sx = mul(turn,x), sy = mul(turn,y);
        UNITY_BRANCH if (regional<1)
        {
            // The coarse bed dips with the parent rock. The corresponding
            // normal shares both its station and its filtered footprint.
            float2 bed = float2(.62,.82)/_StoneMetres;
            float layer;
            float2 relief;
            float3 ledge;
            RidgeStonePatch(u*bed+origin,x*bed,y*bed,layer,ledge,relief);
            face.outcrop += (1-regional)*share*ledge;
            // Register the erosion with the bedding before blending.
            float split,lode,wash;
            float2 edge;
            RidgePartings(u,v,sx,sy,origin,split,edge,lode,wash);
            face.section += (1-regional)*share*float4(layer,split,lode,wash);
            float2 slope = relief*float2(.62,.82)*(.69+.37*deposit.x+.28*deposit.y)
                         +mul(edge*float2(.76,1),turn)*(.17+.37*deposit.z+.21*deposit.y);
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

// The measured area of a texture footprint on a rounded shoulder can
// collapse even as the interpolated normal still points up. Attenuate
// that singular footprint only. UVs stay in the fixed dipping frame and
// the continuous survey normal owns the land cover, lighting and wear.
float3 RidgeScanBearing(float3 grade,float3 dx,float3 dy)
{
    float3 area=cross(dx,dy);
    float size2=dot(area,area);
    UNITY_BRANCH if (size2<1e-20) return grade;
    float3 bearing=area*rsqrt(size2);
    float projected=dot(bearing,grade);
    float collapsed=1-smoothstep(.23,.68,abs(projected));
    float3 upright=projected<0 ? -bearing : bearing;
    return normalize(lerp(grade,upright,collapsed));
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
    // The surveyed normal is continuous along shared edges. Keep the
    // exposed area and support for organic cover on that same surface.
    float support = saturate(grade.y);
    float cliff = 1-smoothstep(.688,.958,support);
    // On strand faces X is the sand fraction. Leave their soft deposits
    // and the actual submerged floor in charge of their respective surfaces.
    float freeboard = bank ? i.edges.z : i.world.y-_SurveyWater;
    float emergence = smoothstep(-.24,.14,freeboard);
    float exposure = emergence*(plate ? 1-smoothstep(.035,.36,i.edges.x) : cliff);
    UNITY_BRANCH if (exposure<=0) return;

    float3 bearing = RidgeScanBearing(grade,dx,dy);
    float3 mineral = albedo;
    float3 rockNormal = n;
    float finish = roughness;
    UNITY_BRANCH if (!plate || RidgeInletWall(i.edges.x))
    {
        float2 radial = float2(i.world.x<0 ? -1 : 1,1);
        BankLayer layer = BankShale(i.world,dx,dy,bearing,view,_BankAxes.xy*radial,_BankAxes.zw*radial);
        chipHeight = layer.height;
        mineral = layer.pigment;
        rockNormal = normalize(grade+layer.tilt-grade*dot(grade,layer.tilt));
        finish = layer.roughness;
    }

    float3 deposit = RockFormation(i.world.xz);
    float3 strike = float3(_BedrockFrame.x,0,_BedrockFrame.y);
    float3 crossBed = float3(strike.z,0,-strike.x);
    float3 ash = RidgeBedDip(strike,crossBed);
    // Retire the grain before an oblique pixel spans the whole filter.
    // The dipping bed and broad fractures keep their own footprints.
    float resolvable = 1-smoothstep(.25*RidgeGrainSpan,RidgeGrainSpan,max(length(dx),length(dy)));
    RidgeRockProfile face = RidgeWeatheredFace(i.world,dx,dy,bearing,strike,ash,deposit,resolvable);
    float wash = face.section.w;
    float4 habitat = RidgeRockHabitat(i.world.xz,dx,dy,freeboard);
    RidgeBeds layers = RidgeBedding(i.world,dx,dy);
    // Both the scanned facets and fitted native meshes carry linear
    // pigment. Neither the witness id nor the instance order is a
    // material selector. Neutral strand and inlets have no face paint.
    float fitted = plate && i.edges.x<-.5 && !RidgeInletWall(i.edges.x) ? 1 : 0;
    float measured = dot(i.color.rgb,float3(.25,.62,.13));
    float shadowed = fitted*(1-smoothstep(.038,.107,measured));
    float proud = fitted*smoothstep(.117,.236,measured);
    float recess = .575-chipHeight+.14*shadowed-.072*proud;
    RidgeCleavage edge = RidgeSplitBed(i.world,dx,dy,layers,strike,crossBed,deposit,face.section,recess);
    float ledge = smoothstep(.39,.73,face.section.x+.14*(layers.resistant-.5)-.28*recess);
    float seam = smoothstep(.26,.79,.36*layers.parting+.71*edge.opening
                          +1.76*recess+1.28*(.57-face.section.y)+.23*(1-ledge));
    float pocket = smoothstep(.12,.67,.56*seam+.35*(1-layers.resistant)
                            +1.7*(.57-face.section.z)+.87*recess);
    // Soil thins above a projecting bed. Where it breaks into pockets,
    // the rooting layer follows the same pockets over the rounded crest.
    if (!plate)
    {
        float breach=clamp(1.44*(ledge-pocket)-1.68*recess+.68*(layers.resistant-.5),-.91,.91);
        exposure = emergence*(cliff+cliff*(1-cliff)*breach);
    }

    // Water follows the low, open partings. Deposited iron extends a
    // short way beyond the wet core. Quartz stays on the brighter step.
    float retained = saturate(.54*habitat.x+.29*habitat.z+.19*pocket+1.48*(.40-wash));
    float foot = 1-smoothstep(.055,.88,freeboard+1.22*(wash-.40)-.38*seam-.24*pocket
                               +.27*(layers.resistant-.5)+.24*(layers.lens-.5));
    float seep = saturate(.53*seam+.41*edge.opening+.35*pocket+.19*layers.parting);
    float damp = saturate(retained+.32*seep+.22*foot-.23*edge.lip);
    float soak = saturate(foot+seep*(.28+.65*retained)+.18*damp);
    float oxide = 4*seep*(1-seep)*retained*(1-foot);
    float crystal = smoothstep(.6,.78,chipHeight+.15*(face.section.z-.575))*(1-seep);
    float quartz = crystal*smoothstep(.36,.8,ledge+.43*edge.lip);

    // Preserve the angular boundaries of the scan. Its measured RGB
    // supplies grain and mineral variation. The regional exposure uses
    // only the broad bed as the pigment scan filters away. Do not multiply
    // independent large albedo patterns over one another on the face.
    const float3 luma=float3(.25,.62,.13);
    float nearY=dot(mineral,luma);
    float scanY=dot(face.outcrop,luma);
    float3 scan=face.outcrop+mineral*(1-face.exposedArea);
    float3 stone=lerp(mineral,scan,saturate(.71+.12*_RidgeGroveStudy.w));
    float value=dot(stone,luma);
    float3 pigment=clamp((stone+.042)/(value+.042),.64,1.39);
    float variation=clamp(1+3.15*(scanY-.159*face.exposedArea)
                            +1.33*(nearY-.19)-.4*recess,.53,1.48);
    float3 gritstone=lerp(float3(.098,.073,.049),float3(.195,.148,.106),ledge);
    float3 granite=lerp(float3(.060,.071,.082),float3(.160,.164,.157),ledge);
    float3 slate=lerp(float3(.039,.051,.058),float3(.105,.126,.137),ledge);
    float3 rock=gritstone*deposit.x+granite*deposit.y+slate*deposit.z;
    rock*=lerp(1,pigment,.15+.43*deposit.x+.13*oxide);
    rock*=variation*(1+edge.value)*(.89+.22*layers.resistant);
    rock=lerp(rock,float3(.171,.087,.035)*variation,.39*oxide);
    float3 calcite=float3(.367,.353,.316);
    float seamWhite=saturate(.24*quartz+.53*edge.lip*(.38+.62*crystal))*(1-soak);
    rock=lerp(rock,calcite,seamWhite);
    // Retain the pigment and contact of the fitted ledge masters. Their
    // vertex colours survive on the same side of every measured corner.
    float3 substrate=clamp((i.color.rgb+.047)/(measured+.047),.68,1.23);
    float reflectance=clamp(.58+4.25*measured,.62,1.39);
    rock*=lerp(1,substrate*reflectance,.67*fitted);
    rock*=(1-.73*edge.opening)*(1-.23*pocket)*(1-.21*shadowed);
    rock*=lerp(1,float3(.55,.62,.68),soak*seep);

    // At inspection distance resolve the granular inclusions. The coarse
    // plane and weathered edge survive after the fine relief has retired.
    float pore=resolvable*(.4-face.grit);
    float pearl=smoothstep(.056,.19,-pore)*(1-soak)*(1-edge.opening);
    rock*=clamp(1-2.41*pore,.63,1.38);
    rock+=pearl*lerp(float3(.074,.051,.026),float3(.103,.098,.083),deposit.y);
    float polished=saturate(.73*foot+.61*seep+.31*edge.lip);
    float3 rake=.56*rockNormal+(.62+.28*seam)*face.tilt+.63*resolvable*face.gritTilt
               +edge.tilt-layers.slope*(.87+.27*deposit.z);
    rake-=grade*dot(grade,rake);
    float gain=(1-.19*polished)*rsqrt(1+.62*dot(rake,rake));
    rockNormal=normalize(grade+gain*rake);
    finish=clamp(.58*finish+.34+.087*deposit.x-.08*deposit.z*ledge
                 -.23*soak-.12*polished,.26,.91);

    // Lichen follows sheltered flake edges, including vertical pores.
    // The open seam and quartz glints stay exposed. The organic layer
    // grows over a real upward return, never down a vertical projector.
    float rim=saturate(.56*edge.shelf+.38*pocket+.31*seam+.26*habitat.y);
    float crust=smoothstep(.41,.75,rim+.18*damp+.81*recess+1.74*pore-.27*quartz);
    float rind=crust*(1-foot)*(1-edge.opening)*(1-.67*crystal);
    float3 patina=lerp(float3(.184,.163,.082),float3(.071,.108,.036),damp);
    float mineralLight=clamp(.53+3.61*dot(rock,luma)-.82*pore,.41,1.41);
    rock=lerp(rock,patina*mineralLight,rind*(.35+.28*seep));
    finish=lerp(finish,.81-.19*soak,.61*rind);

    // A talus apron belongs below an eroding cut, on gentler ground
    // collecting short runs of broken stone. Leave isolated fitted
    // blocks, vertical faces and the tidal gravel to their own material.
    float hollow=smoothstep(.35,.78,habitat.z+.28*habitat.w+.19*pocket);
    float seat=smoothstep(.43,.81,support);
    float toe=plate ? 0 : hollow*smoothstep(.61,.84,support)*(1-foot);
    float shelter=saturate(.37*habitat.y+.31*retained+.34*pocket+.29*edge.shelf+.14*shadowed);
    float cover=seat*smoothstep(.26,.77,shelter+.23*rim-.19*proud)*(1-foot);
    UNITY_BRANCH if (cover>.001 && _LitterMetres>0)
    {
        float4 leaf,fibre;
        float3 tufts;
        RidgeRootSkin(i.world,dx,dy,bearing,leaf,fibre,tufts);
        tufts-=grade*dot(grade,tufts);
        float rise=saturate(.5+2.7*(leaf.a-.416)+1.74*(fibre.z-.608));
        float pile=.21+.37*shelter+.23*habitat.y+.19*edge.shelf
                   +.46*(rise-.5)+1.12*recess+.78*pore-.21*ledge-.35*edge.opening;
        float clump=smoothstep(.29,.69,pile);
        float rootEdge=cover*4*clump*(1-clump);
        float planted=cover*clump;
        float3 soil=leaf.rgb*float3(.42,.41,.47)+float3(.013,.008,.004);
        float3 moss=CushionColour(retained,fibre.z)*(.51+.63*rise+1.19*leaf.g);
        moss*=lerp(float3(.78,.94,.82),float3(1.62,1.35,.76),rise*(1-.53*soak));
        float litter=seat*(1-smoothstep(.29,.77,retained+.36*(fibre.z-.61)+.42*(leaf.a-.42)));
        float3 skin=lerp(moss,soil,litter)*(.43+.81*fibre.z);
        rock=lerp(rock,skin,planted)*(1-.26*rootEdge)*(1-.28*edge.opening*planted);
        rockNormal=normalize(lerp(rockNormal,normalize(grade+.83*tufts),planted));
        finish=lerp(finish,max(.78,fibre.w)-.15*_RidgeClimate.y,planted);
        toe*=1-.85*planted;
    }
    UNITY_BRANCH if (toe>.01 && _BallastMetres>0)
    {
        float4 loose,relief;
        GroundBed(_Ballast,_BallastResponse,_BallastMetres,
                  i.world.xz,dx.xz,dy.xz,i.world.xz,loose,relief);
        float debris=smoothstep(.33,.62,loose.a+.21*(relief.z-.88)+.13*pocket);
        float fill=saturate(toe*(.26+.71*debris+.47*recess-.32*edge.lip));
        float3 rubble=RockSpall(loose.rgb,deposit,debris)*(.61+.72*relief.z+.36*debris);
        float3 bias=float3(relief.x,0,relief.y);
        float3 broken=normalize(grade+bias-grade*dot(grade,bias));
        rock=lerp(rock,rubble*(1-.21*retained),fill);
        rockNormal=normalize(lerp(rockNormal,broken,fill));
        finish=lerp(finish,clamp(relief.w-.17*retained,.36,.86),fill);
    }
    // Tidal darkening follows signed freeboard and trapped moisture.
    // The water still owns its reflection and the submerged roughness.
    rock *= lerp(1,float3(.34,.42,.45),foot*(.68+.32*damp));
    // Reserve high reflectance for narrow crystalline breaks. This
    // compression stays local to the diffuse mineral under every sky.
    float hot = max(0,dot(rock,float3(.25,.62,.13))-.17);
    rock *= rcp(1+hot*(1.49-.83*seamWhite));
    finish = lerp(finish,.24+.15*seam,foot*smoothstep(-.12,.06,freeboard));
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
