#ifndef CROSSING_VALLEY_SEA_INCLUDED
#define CROSSING_VALLEY_SEA_INCLUDED

static const float AirToWater = .7502;

// Public depths and velocities come from the shared bed triangles.
// ValleySea stores fetch in [-2,-1]. RiverBanks uses -3 for an inlet
// and -4 for standing water. Fade only over the shared mouth vertices.
float2 InlandWater(float kind)
{
    return saturate(-kind-float2(2,3));
}

// Public constants supplied by ValleySea.Cut. The two mouths have
// different mixing lengths. Match the southern bed and current exactly
// without projecting a channel of sheltered water across open sea.
float4 _ValleyOutlet; // south outlet Z (m), inverse reach (1/m), north lip and southern wake envelope (m), zero when closed
float SeaMix(float2 p)
{
    // Only an open arm shelters the water at its receiving edge.
    float north = _ValleyOutlet.z > 0
        ? max(abs(p.y - _Estuary.x),abs(p.x) - _ValleyOutlet.z) * _Estuary.y : 1;
    float south = _ValleyOutlet.w > 0
        ? max(abs(_ValleyOutlet.x - p.y) * _ValleyOutlet.y,
              (abs(p.x) - _ValleyOutlet.w) * _Estuary.y) : 1;
    return smoothstep(0,1,min(north,south));
}

float3 SeaSwell(float2 p, float4 channel)
{
    // Surveyed creeks carry a lower, crossing wind train of their own.
    // Resolve only long crests on the two-metre lattice. At a wet/dry
    // triangle the signed sounding crosses zero inside the face; keep
    // the shallow stations fixed and use the short normal field there.
    if (channel.w <= -3)
    {
        float pool = saturate(-3-channel.w);
        float flow = saturate(length(channel.yz));
        float lift = smoothstep(.64,2.9,channel.x) * (1-_Still);
        float3 reach = Wave(p,float2(.872,.489),14.2,.017,1.6)
                     + Wave(p,float2(-.337,.942),10.6,.012,.29);
        return reach * lift * lerp(.38+.62*flow,.18,pool);
    }
    float fetch = saturate(-1 - channel.w);
    float shoaling = smoothstep(.10, 3.8, channel.x);
    // Resolve only long waves on the three-metre lattice. Centimetres
    // of heave at open sea fall away inside a lee and at the landing lip.
    float3 waves = Wave(p, _Estuary.zw, 19.7, .031, 1.04)
                 + Wave(p, float2(-.39,.921), 13.8, .015, .43)
                 + Wave(p, float2(.771,.637), 24.6, .011, 2.78);
    return waves * (.26 + .74*fetch) * shoaling * SeaMix(p) * (1-_Still);
}

// The mesh owns displacement and the contact silhouette. In a wide view
// its three analytic slopes would either cross in a rigid lattice or be
// stretched along the sparse offshore rows. Resolve the optical slope in
// metres instead. A slowly advecting wind front bends two crossing swells.
// Explicit footprints keep this inside the distant branch. Allow for the
// front's local stretch and use the broad mip's neutral gradient.
static const float SeaNearSpan = .64;
float2 SeaViewSwell(float2 p, float2 grade, float3 sea, float span,
                    float pixel, out float variance)
{
    float2 wind = _Estuary.zw;
    float2 along = float2(wind.y,-wind.x);
    float2 q = float2(dot(p,along),dot(p,wind));
    float t = _ValleySeconds * (1-_Still);
    float2 reach = float2(max(.010,.00117*pixel),0);
    float3 cell = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
        (q+float2(.29,2.07)*t)*float2(.00081,.00117),reach,reach.yx).rgb;
    float2 bend = (cell.rg-.493)*float2(21,17)+(cell.b-.468)*float2(43,-62);
    float gust = smoothstep(.348,.583,cell.b+.22*(cell.r-.493));
    const float2 longScale = float2(.0037,.0086);
    const float2 crossScale = float2(.0047,.0118);
    float2 footprint = float2(1.25*pixel,0);
    float3 swell = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
        (q+bend+float2(.32,5.52)*t)*longScale,
        footprint*longScale.y,footprint.yx*longScale.y).rgb;
    float2 oblique = float2(.8*q.x-.6*q.y,.6*q.x+.8*q.y);
    float2 counter = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
        (oblique+bend.yx*float2(-.61,.73)+float2(.47,4.17)*t)*crossScale,
        footprint*crossScale.y,footprint.yx*crossScale.y).rg;
    float2 a = (swell.rg-.493)*float2(.038,.071)+(cell.rg-.493)*float2(.018,.026);
    float2 b = (counter-.493)*float2(.032,.057);
    float2 tilt = a*(.69+.60*gust) + float2(.8*b.x+.6*b.y,.8*b.y-.6*b.x)
        * (.83+.52*smoothstep(.37,.56,swell.b));
    float energy = sea.x*(.26+.74*sea.y)*smoothstep(.10,3.8,sea.z);
    float2 slope = (along*tilt.x+wind*tilt.y)*(energy*(1-smoothstep(6,18,pixel)));
    // Crossfade by projected area, preserving slope power. Subpixel chop
    // widens the solar lobe in windy patches instead of sparkling through it.
    float blend = smoothstep(SeaNearSpan,1.61,span);
    float2 weights = normalize(float2(1-blend,blend));
    float sigma = (.007+.010*gust)*energy*weights.y;
    variance = sigma*sigma;
    return grade*weights.x+slope*weights.y;
}

static const float SeaChopLimit = 2.10;
// The mesh carries the long swell. Resolve the shorter spectrum with
// WaterDetail's mip-filtered height gradients in independent wind frames.
// Use the same field in channels so no fixed-frequency crest spans a bend.
float2 SeaChop(float2 p, float2 curl, float4 groups, float blend,
               float fetch, float depth, float pixel, float2 inland, float2 flow,
               float windBias, out float3 gusts)
{
    float2 wind = _Estuary.zw;
    float2 along = float2(wind.y,-wind.x);
    float2 reach = float2(dot(p,along),dot(p,wind));
    float t = _ValleySeconds * (1-_Still);
    // A gust breaks up over several metres, independently of the fine
    // current. Keep flow as a bounded local bend, never a varying axis
    // multiplied by a large world position or elapsed time.
    float4 eddy = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (reach+float2(.06,.88)*t)*float2(.013,.022));
    float2 slip = flow*rsqrt(.16+dot(flow,flow));
    float2 current = float2(dot(slip,along),dot(slip,wind));
    float2 sweep = 2.7*(eddy.rg-.5) + .87*(groups.rg-.5) + .64*curl;
    sweep += inland.x*current*(1.37*eddy.b+.79*groups.b-1);
    // Resolved patches of rough and sheltered water, about 6–10 m
    // across. The strong return alternates between the two opposing
    // shoulders. Drift lines survive as the rest of a cove goes still.
    // Reuse this front in the short-wave field and where it meets land.
    float seam = 1-smoothstep(.011,.065,abs(groups.b-.47+.33*(eddy.r-.5)));
    float gust = smoothstep(.347,.568,eddy.b+.24*(groups.g-.5)+.091*windBias);
    float turn = smoothstep(.34,.66,.70*eddy.r+.30*groups.b+.21*(eddy.g-.5));
    float roughness = saturate(.76*gust+.22*seam+.18*max(0,windBias));

    // Broad packets take the strongest return. The two finer layers
    // cross their crests. Rotate each slope back into the same basis.
    float2 oblique = float2(.932*reach.x+.362*reach.y,.932*reach.y-.362*reach.x);
    float4 crest = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (oblique-.71*sweep+float2(.17,1.16)*t)*float2(.037,.094));
    float2 packetSlope = (crest.rg-.5)*float2(.084,.165);
    float2 broad = float2(.932*packetSlope.x-.362*packetSlope.y,
                          .362*packetSlope.x+.932*packetSlope.y);
    reach += sweep + .96*(crest.rg-.5);
    float4 chop = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (reach + float2(.05,.79)*t) * float2(.081,.201));
    float2 skew = float2(.8*reach.x-.6*reach.y,.6*reach.x+.8*reach.y);
    float2 shortWave = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (skew + float2(-.03,.52)*t) * float2(.146,.328)).rg;
    float2 a = (chop.rg-.5)*float2(.086,.184);
    float2 b = (shortWave-.5)*float2(.070,.137);
    float2 crosswind = float2(.8*b.x+.6*b.y,.8*b.y-.6*b.x);
    float packet = smoothstep(.31,.65,.47*groups.b+.32*crest.b+.21*chop.b);
    float2 rough = broad*(.53+.75*gust) + a*(.28+.92*turn)*(.58+.78*packet)
                 + crosswind*(1.19-.89*turn)*(.67+.56*(1-packet));
    // Under a headland wind fetch fades but a moving stream still
    // roughens the surface. Let calm pools keep their quieter sky.
    float running = smoothstep(.08,1.26,length(flow));
    rough += current*dot(current,rough)*(.48*running*inland.x);
    float energy = lerp(.24+.76*fetch,lerp(.39+.44*running,.17,inland.y),inland.x);
    float scale = blend*energy*(.29+.71*smoothstep(.13,1.78,depth));
    scale *= (.40+1.03*roughness)*(.51+.84*packet);
    gusts = float3(roughness,turn,smoothstep(.343,.603,.61*crest.b+.39*groups.b+.22*(crest.g-.5)));
    // The normal texture's final mips converge a little below 0.5.
    // Withdraw their residual slope when one pixel spans a whole packet.
    return (along*rough.x+wind*rough.y)*(scale*(1-smoothstep(SeaNearSpan,SeaChopLimit,pixel)));
}

// Four closest columns. At the neighbour switch, an omitted drop is
// at least .865 pitches away. Fade to zero inside that bound even as
// the crests follow the current. Age belongs to the falling column.
float3 SeaRain(float3 world, float2 flow, float pixel, float seconds)
{
    float fade = 1-smoothstep(.036,.086,pixel);
    if (fade <= 0) return 0;
    float2 grid = RainCoord(world);
    float2 start = floor(grid-.5);
    float2 slope = 0;
    float crest = 0;
    float band = max(.010,.60*pixel);
    [loop] for (int j=0; j<4; ++j)
    {
        float2 cell = start + float2(j&1,j>>1);
        float3 code = RainColumn(cell);
        float age;
        float2 delta = RainImpact(grid-cell,code,world.y,seconds,age);
        float life = .60+.27*code.x;
        if (age >= life) continue;
        float2 q = delta - flow * (.13*age);
        q += _Estuary.zw * (dot(q,_Estuary.zw) * (.04+.13*code.z));
        float radius = length(q);
        float front = (.26+.085*code.y)*age;
        float d = radius-front;
        float lag = min(.042+.022*code.x,.39*front);
        float2 wave = float2(d,d+lag)/band;
        float edge = min(abs(wave.x),abs(wave.y));
        if (edge >= 3) continue;
        float2 profile = exp2(-wave*wave);
        float2 direction = q/max(radius,.001);
        float energy = (.22+.84*smoothstep(.30,.90,code.y)) * smoothstep(.03,.15,age)
                     * (1-smoothstep(.31,life,age)) * (1-smoothstep(2,3,edge));
        energy *= 1-smoothstep(.69,.84,length(delta)/RainPitch);
        // Check the actual impact point as well as the receiving surface.
        energy *= RidgeOpenSky(world-float3(delta.x,0,delta.y));
        slope += direction * ((profile.x-.72*profile.y)*energy);
        // Opposing slopes cancel in the footprint, but the short,
        // steep leading face still scatters the overcast sky.
        crest += (profile.x+.16*profile.y)*energy;
    }
    float visibility = fade * _RidgeClimate.x * min(1,.021/band) * RidgeOpenSky(world);
    slope *= visibility;
    return float3(slope * rsqrt(1+1.6*dot(slope,slope)),saturate(crest*visibility));
}

// At a depth h along the refracted eye ray the incoming beam entered
// the surface at a different point. A single surface shadow across all
// depths cuts opaque wedges through the water, especially under low sun.
// Integrate the visible column only, in the current viewer's shadow map.
// Direct glints, spray and the opaque receiver retain their own shadows.
float ColumnSun(float3 surface, float2 eyeRay, float pixel, float height, float inclination,
                float direct, float3 absorb, float sun, float daylight)
{
    float result = sun;
    float resolved = (1-smoothstep(.052,.18,pixel))*smoothstep(.025,.21,height)*(1-_Still);
    UNITY_BRANCH if (resolved > 0 && daylight > 0 && MainLightShadowsAvailable() &&
                     _MainLightShadowParams.x > 0 && GetMainLightShadowFade(surface) < 1)
    {
        // Each metre of vertical drop moves the viewed point along the
        // bent ray and the light entrance back towards the key. The key
        // crosses the mean plane, the eye crosses the local wave normal.
        float2 advance = eyeRay/inclination + _ValleySun.xz*(AirToWater*direct);
        // Bound the integral by the measured bed or obstruction and three
        // optical depths. Weight both legs by Beer-Lambert transmission.
        float extinction = dot(absorb,float3(.213,.715,.072))*(direct+rcp(inclination));
        const int steps = 8;
        float stepM = min(height,3/max(.001,extinction))/steps;
        float decay = exp(-extinction*stepM);
        float weight = 1;
        float sum = .5*sun, total = .5;
        [loop] for (int j=1; j<=steps; ++j)
        {
            float3 entry = surface;
            entry.xz += advance*(stepM*j);
            float4 q = TransformWorldToShadowCoord(entry,true);
            // One bilinear depth comparison per station. Respect the
            // no-op cascade and distance fade just as the surface does.
            float seen = (BEYOND_SHADOW_FAR(q)) ? 1 :
                SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture,sampler_LinearClampCompare,q.xyz);
            float strength = saturate(_MainLightShadowParams.x)*(1-GetMainLightShadowFade(entry));
            weight *= decay;
            float w = j==steps ? .5*weight : weight;
            sum += w*daylight*lerp(1,seen,strength);
            total += w;
        }
        result = lerp(sun,sum/total,resolved);
    }
    return result;
}

// CU-N01, FS-N01. Sheltered water reveals stone and weed under the piers.
// The windward fairway absorbs the bed to a cooler blue. A visible pile
// or shallow bottom always shortens the *actual* refracted path.
float3 SeaBed(float3 world, float2 eyeRay, float pixel, float3 bed, float path, float inclination,
              float depth, float fetch, float2 inland, float2 basin, float3 banks, float sun, float daylight, float caustic, float irradiance, float sky)
{
    float2 p = world.xz;
    float deep = smoothstep(.85,6.5,depth);
    float exposure = .31+.69*fetch;
    float open = deep * exposure;
    // Suspended fines filter the long channel path. The scoured
    // shelf transmits more of its actual wet stone and gravel.
    float3 channel = lerp(float3(.64,.29,.39),float3(.77,.365,.245),exposure);
    float3 scatter = lerp(float3(.037,.115,.078),float3(.008,.063,.056),deep);
    scatter = lerp(scatter,float3(.006,.041,.085),open);
    // Ground the shallow banks in the same wind as the chop. These
    // ribbons of sand and weed stay fixed to the shelf as the ripples
    // pass over it. Only change the colour scattered into a water column.
    // Contact on a pile or hull still follows the real, shorter path.
    float2 wind = _Estuary.zw;
    float2 across = float2(dot(p,float2(wind.y,-wind.x)),dot(p,wind));
    float drift = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,across*float2(.009,.0047)).b;
    float4 rill = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        across*float2(.042,.02) + float2(.12,-.21)*drift);
    // The current combs fine silt seaward from the curved gravel bars.
    // Break the plumes up with the same two wind-aligned samples.
    float silt = smoothstep(.37,.585,.53*drift+.47*rill.b+.21*(rill.g-.5));
    // Clear water over the scoured shelf. Both the downward and
    // the return legs encounter the same wind-sorted suspended fines.
    // The deep channel retains its open-water extinction.
    // Rain and wind suspend more fines in open water. Keep the
    // shallows readable, then attenuate the long path over the outer
    // bar. An opaque pile never borrows the full depth below its foot.
    float suspension = deep * lerp(.25+.28*silt,1,deep);
    float lifted = _RidgeClimate.x * (.29+.71*fetch) * (.66+.34*silt);
    float3 absorb = lerp(float3(.217,.077,.089),channel,suspension);
    // Scattered daylight survives over the contact, but an open channel
    // must attenuate even a bright gravel bed. Keep the optical path short
    // on a visible obstruction instead of colouring a hull like deep water.
    absorb += float3(.16,.13,.085) * (.42+.58*silt) *
              smoothstep(.83,3.75,min(depth,path*inclination));
    // Gravel shows through the clear tips of a submerged spur. Darker
    // pockets begin in the slots between them, well before the fairway.
    // Use the same stationary rills as the drifting silt, never a second
    // shoreline contour or the depth behind a nearer obstruction.
    float pocket = smoothstep(.26,1.88,min(depth,path*inclination))
                 * (1-smoothstep(2.7,5.7,depth)) * (.68+.32*rill.b);
    absorb += float3(.161,.148,.094) * pocket;
    scatter = lerp(scatter,float3(.012,.073,.078),.62*pocket);
    // Separate the clear scoured bars from deeper, silty cuts in the
    // same shoal. Apply the extra extinction to both light paths. At a
    // hull or stone the shorter depth still wins and the seam stays clear.
    float height = min(depth,path*inclination);
    float mineral = smoothstep(.31,.63,.68*rill.r+.32*drift-.24*(rill.g-.5));
    float apron = smoothstep(.17,.96,height)*(1-smoothstep(2.61,5.38,height))*(1-_Still);
    float clear = (1-silt)*mineral;
    absorb *= 1+apron*(.53*silt-.52*clear);
    scatter = lerp(scatter,lerp(float3(.004,.047,.051),float3(.018,.129,.098),clear),.71*apron);
    // Blue-green light through the scoured channel and amber-green
    // light through wooded pools. Keep the same silt field through the mouth.
    UNITY_BRANCH if (inland.x > 0)
    {
        // CutTides reaches its full sounding 4.17 m from the bank.
        // Use local settling and water colour to distinguish the long
        // reaches of equal depth. Neither changes the sounded surface.
        // Preserve clear gravel at the contact, cooler scoured troughs
        // under running water and a darker tannin return from still pools.
        float load = saturate(.69*basin.x + .36*silt + .11*(1-basin.y)
                            + .15*_RidgeClimate.x - .10);
        float fan = smoothstep(.31,.72,.56*load+.44*silt+.19*(rill.r-.50));
        float shelf = 1-smoothstep(.16,1.09+1.24*fan,height);
        float3 stream = lerp(float3(.004,.043,.065),float3(.031,.144,.111),load);
        float3 pool = lerp(float3(.009,.037,.033),float3(.064,.104,.040),load);
        float3 gravel = lerp(float3(.029,.153,.121),float3(.221,.182,.070),fan);
        float3 peat = lerp(float3(.043,.112,.061),float3(.158,.136,.047),fan);
        float3 volume = lerp(stream,pool,inland.y);
        float3 shallows = lerp(gravel,peat,inland.y);
        scatter = lerp(scatter,lerp(volume,shallows,shelf),inland.x);
        // Fines change transmission on both legs. A sheltered bank
        // can clear between fans even in an otherwise turbid reach.
        float3 loss = lerp(float3(.93,.44,.34),float3(.91,.48,.74),inland.y);
        loss += float3(.31,.26,.29)*load + float3(.13,.16,.24)*(fan*shelf);
        // A washed gravel tongue shows its sunlit floor. Behind it,
        // humic colour collects in the sheltered pocket. Apply the same
        // attenuation to the direct beam and the actual refracted path.
        // The surveyed depth controls the offshore end of either lobe.
        float gravelRun = saturate(.83*banks.x+.41*banks.y);
        float peatRun = banks.z*(1-gravelRun);
        float settling = smoothstep(.032,.26,height);
        float3 clearTint = lerp(float3(.032,.176,.159),float3(.076,.246,.182),mineral);
        float3 peatTint = lerp(float3(.049,.064,.039),float3(.148,.113,.049),rill.b);
        scatter = lerp(scatter,clearTint,gravelRun*settling*inland.x);
        scatter = lerp(scatter,peatTint,peatRun*settling*inland.x);
        loss = lerp(loss,float3(.39,.175,.22),gravelRun);
        loss += peatRun*float3(.29,.31,.16);
        float veil = smoothstep(.035,.96-.54*fan,height);
        absorb = lerp(absorb,loss,inland.x*veil);
    }
    absorb += float3(.059,.061,.038) * (lifted*(1-deep));
    float3 beam = exp(-absorb*path);
    float tongue = (1-smoothstep(1.25+1.43*silt,3.31+2.81*silt,depth))
                 * smoothstep(.32,1.37,path);
    float stone = smoothstep(.25,.66,rill.b+.44*(rill.r-.5));
    float3 weed = lerp(float3(.012,.062,.054),float3(.024,.134,.113),stone);
    float3 sand = lerp(float3(.088,.191,.119),float3(.189,.311,.211),stone);
    // Most of the sand and weed is on the refracted bed. Retain a
    // faint suspended plume between the visible stones.
    scatter = lerp(scatter,lerp(weed,sand,silt*silt),.18*tongue*(1-.81*inland.x));
    // Diffuse light fills the column as suspended fines remove the beam.
    // Preserve a direct shadow on the actual bed and on surface glints.
    float cloudReturn = RidgeCloudReturn();
    float sunY = saturate(_ValleySun.y);
    float direct = rsqrt(1-AirToWater*AirToWater*(1-sunY*sunY));
    float beamLight = ColumnSun(world,eyeRay,pixel,height,inclination,direct,absorb,sun,daylight);
    float skyFraction = lerp(lerp(.5*deep,.56,1-beam.g),1,cloudReturn);
    float bodyLight = lerp(beamLight,daylight*sky,skyFraction);
    scatter *= (.24*sky+.76*bodyLight) * (.72+.46*irradiance);
    // Only an unobstructed directional beam can form a caustic.
    float dapple = caustic * sun * sky * (1-cloudReturn) * smoothstep(.08,.58,depth) * exp(-.51*depth);
    // The opaque pass lights the receiver in air. Attenuate the
    // incoming light on its way down through the mean surface, then
    // the return along the measured bent ray. Stop at a closer hull.
    // The diffuse hemisphere enters closer to the normal than the
    // low key. Average the refracted cosine over its projected area.
    float diffuse = 2/(1+sqrt(1-AirToWater*AirToWater));
    float descent = height * lerp(direct,diffuse,cloudReturn);
    float3 incident = exp(-absorb*descent);
    return lerp(scatter, bed * incident * (1 + 1.34*dapple), beam);
}

void SeaWash(float blend, float fetch, float depth, float visibleDepth,
             float shorePath, float patches, float2 swellSlope,
             float groups, float4 ripple, float light, inout float3 water, inout float foam)
{
    // The displaced swell rises where its slope points upwind.
    // Resolve its gentle 0.1 to 0.7% grades. Soundings limit the wash but
    // cannot synchronize breakers along an entire depth contour.
    float front = smoothstep(.001,.007,dot(swellSlope,_Estuary.zw));
    float rim = 1-smoothstep(.74,3.38,min(depth,visibleDepth));
    // Use the existing broad eddies and crosswind cell seams. The
    // lengthwise river strands alone would comb a whole bar into stripes.
    float pockets = smoothstep(.41,.58,.62*groups + .38*ripple.z);
    float lace = saturate(.17 + .50*patches + .58*ripple.w);
    float shore = rim * fetch * pockets;
    // A low harbour swell lifts a bar without whitening the entire
    // shoal. Let the filtered short crests break up its rising face.
    float rise = smoothstep(.002,.018,dot(ripple.xy,_Estuary.zw));
    float breaker = shore * front * lace * (.18+.82*rise);
    // A thin dark film stays against the wet face. Let the same
    // broken wave groups carry bubbles out across the shallow toe
    // and curl back against obstructions, leaving clear gaps.
    float edge = min(depth,shorePath);
    float run = .38*patches + .37*pockets + .25*rise;
    float contact = 1-smoothstep(.018,.32,shorePath);
    float obstruction = smoothstep(.018,.32,depth-shorePath);
    float fringe = contact * (.037+.14*fetch+.19*obstruction) * pockets * lace;
    float toe = 1-smoothstep(.06,.38+.62*run,edge);
    // Keep a narrow dark seam directly against the wet face. A wave
    // riding up a stone throws a broken return out beyond the seam.
    float face = obstruction * (1-smoothstep(.06,.58+.54*run,shorePath));
    float backwash = face * smoothstep(.28,.73,run) * (.32+.68*front) * pockets;
    float swash = (.23+.57*fetch) * lace
                * (toe*rise + face*(.42*rise+.36*front*pockets) + .62*backwash);
    // A fractured shoulder throws broken tongues of return wash into the
    // pockets between stones. The visible face limits the extension.
    float churn = smoothstep(.19,.67,.52*rise+.29*patches+.19*ripple.w);
    float broken = 1-smoothstep(.086,.44+.77*run,min(shorePath,visibleDepth));
    float thrown = smoothstep(.35,.71,.48*patches+.28*rise+.24*ripple.w);
    float seam = smoothstep(.026,.104,shorePath)
               * (1-smoothstep(.12,.31+.27*run,shorePath));
    swash += (broken*lace*churn*(.19+.47*fetch+.21*obstruction)
                       + seam*thrown*(.43+.31*front+.18*fetch));
    float release = .12+.88*smoothstep(.025,.105+.19*run,edge);
    foam = lerp(foam, saturate(1.14*breaker + release*(fringe + swash)), blend);
    water *= 1-blend*contact*(.18+.26*obstruction+.09*patches);
    // Subsurface bubbles follow the same breaking water.
    water += float3(.067,.128,.098) * (.90*breaker)
           * blend * (.23+.77*light) * (1-_Still);
}
#endif
