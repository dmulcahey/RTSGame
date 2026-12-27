#ifndef CROSSING_VALLEY_SEA_INCLUDED
#define CROSSING_VALLEY_SEA_INCLUDED

static const float AirToWater = .7502;

// Public soundings, drift and fetch come from ValleySea. A negative w is
// unique to the coastal mesh. The first row matches the last river row.
float SeaMix(float2 p)
{
    // Only the river mouth has a current to mix with. The two
    // back channels carry full tidal waves south of the shelf too.
    return smoothstep(0, 1, max(p.y - _Estuary.x, abs(p.x) - 22) * _Estuary.y);
}

float3 SeaSwell(float2 p, float4 channel)
{
    float fetch = saturate(-1 - channel.w);
    float shoaling = smoothstep(.10, 3.8, channel.x);
    // Resolve only long waves on the three-metre lattice. Centimetres
    // of heave at open sea fall away inside a lee and at the landing lip.
    float3 waves = Wave(p, _Estuary.zw, 19.7, .031, 1.04)
                 + Wave(p, float2(-.39,.921), 13.8, .015, .43)
                 + Wave(p, float2(.771,.637), 24.6, .011, 2.78);
    return waves * (.26 + .74*fetch) * shoaling * SeaMix(p) * (1-_Still);
}

// The three-metre grid carries only the long swell. Between its
// crests, two shorter gravity waves cross in packets. Shade their
// slopes, leaving both the displaced tide and the sounding intact.
float2 SeaChop(float2 p, float2 curl, float4 groups, float blend,
               float fetch, float depth, float pixel)
{
    float2 wind = _Estuary.zw;
    float2 along = float2(wind.y,-wind.x);
    float2 reach = float2(dot(p,along),dot(p,wind)) + .22*curl;
    float t = _ValleySeconds * (1-_Still);
    float2 packetOffset = 0;
    float gust = .5;
    UNITY_BRANCH if (_TidalCuts > .5)
    {
        // Long gusts curl the shorter crests round one another. Keep all
        // coordinates world anchored: no camera-facing normals or resets.
        float4 eddy = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
            (reach+float2(.06,.88)*t)*float2(.013,.022));
        float2 sweep = 2.7*(eddy.rg-.5) + .87*(groups.rg-.5) + .48*curl;
        gust = smoothstep(.31,.71,.62*eddy.b+.38*groups.b);
        packetOffset = along*sweep.x + wind*sweep.y;
        reach += sweep;
    }
    // Filter the capillary slopes in their own frames. Turn the second
    // gradient back through the same angle before adding the two.
    float4 chop = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (reach + float2(.05,.79)*t) * float2(.081,.201));
    float2 skew = float2(.8*reach.x-.6*reach.y,.6*reach.x+.8*reach.y);
    float2 shortWave = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (skew + float2(-.03,.52)*t) * float2(.146,.328)).rg;
    float2 a = (chop.rg-.5)*float2(.086,.184);
    float2 b = (shortWave-.5)*float2(.070,.137);
    float2 rough = a + float2(.8*b.x+.6*b.y,.8*b.y-.6*b.x);
    float2 fine = along*rough.x + wind*rough.y;
    float packet = smoothstep(.34,.66,.55*groups.b+.45*chop.b);
    float2 run = Wave(p+packetOffset,.936*wind-.352*along,1.57,.0063,1.43).yz;
    float2 crossSea = Wave(p-.63*packetOffset,.697*wind+.717*along,.79,.0029,.57).yz;
    // Withdraw each train before its crests occupy only a few pixels.
    run *= 1-smoothstep(.17,.49,pixel);
    crossSea *= 1-smoothstep(.085,.245,pixel);
    float2 crests = run*(.48+.52*packet) + crossSea*(1.41-packet);
    float scale = blend * (.24+.76*fetch) * (.42+.58*smoothstep(.18,2.4,depth));
    // Avoid a permanent cross-hatched interference grid. Each gust
    // raises one train where the other breaks down into capillary ripples.
    if (_TidalCuts > .5)
    {
        crests = run*(.12+.93*gust)*(.31+.69*packet)
               + crossSea*(.09+.82*(1-gust))*(1-.68*packet);
        scale *= .59+.70*gust;
    }
    return (.91*fine+crests) * ((.36+.84*packet)*scale);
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

// CU-N01, FS-N01. Sheltered water reveals stone and weed under the piers.
// The windward fairway absorbs the bed to a cooler blue. A visible pile
// or shallow bottom always shortens the *actual* refracted path.
float3 SeaBed(float2 p, float3 bed, float path, float inclination, float depth, float fetch, float sun,
              float daylight, float caustic, float irradiance, float sky)
{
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
    absorb += _TidalCuts * float3(.16,.13,.085) * (.42+.58*silt) *
              smoothstep(.83,3.75,min(depth,path*inclination));
    absorb += float3(.059,.061,.038) * (lifted*(1-deep));
    float3 beam = exp(-absorb*path);
    float tongue = (1-smoothstep(1.25+1.43*silt,3.31+2.81*silt,depth))
                 * smoothstep(.32,1.37,path);
    float stone = smoothstep(.25,.66,rill.b+.44*(rill.r-.5));
    float3 weed = lerp(float3(.012,.062,.054),float3(.024,.134,.113),stone);
    float3 sand = lerp(float3(.088,.191,.119),float3(.189,.311,.211),stone);
    // Most of the sand and weed is on the refracted bed. Retain a
    // faint suspended plume between the visible stones.
    scatter = lerp(scatter,lerp(weed,sand,silt*silt),.18*tongue);
    // The surface shadow covers only part of a deep scattering column.
    // Keep diffuse daylight in the volume and direct shadow on the bed.
    // Under the cloudy part of the sky, only the horizontal projection
    // of the directional beam remains sharp. Return the rest to existing
    // sky irradiance. Keep direct caustics, glint and solid casters intact.
    float cloudReturn = RidgeCloudReturn();
    float skyFraction = lerp(.5*deep, 1, cloudReturn);
    float bodyLight = lerp(sun, daylight*sky, skyFraction);
    scatter *= (.24*sky+.76*bodyLight) * (.72+.46*irradiance);
    // Only an unobstructed directional beam can form a caustic.
    float dapple = caustic * sun * sky * (1-cloudReturn) * smoothstep(.08,.58,depth) * exp(-.51*depth);
    // The opaque pass lights the receiver in air. Attenuate the
    // incoming light on its way down through the mean surface, then
    // the return along the measured bent ray. Stop at a closer hull.
    float height = min(depth,path*inclination);
    float sunY = saturate(_ValleySun.y);
    // The diffuse hemisphere enters closer to the normal than the
    // low key. Average the refracted cosine over its projected area.
    float direct = rsqrt(1-AirToWater*AirToWater*(1-sunY*sunY));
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
    swash += _TidalCuts*broken*lace*churn*(.19+.47*fetch+.21*obstruction);
    float release = .12+.88*smoothstep(.025,.105+.19*run,edge);
    foam = lerp(foam, saturate(1.14*breaker + release*(fringe + swash)), blend);
    water *= 1-blend*contact*(.18+.26*obstruction+.09*patches);
    // Subsurface bubbles follow the same breaking water.
    water += float3(.067,.128,.098) * (.90*breaker)
           * blend * (.23+.77*light) * (1-_Still);
}
#endif
