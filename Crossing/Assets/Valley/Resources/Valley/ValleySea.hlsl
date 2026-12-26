#ifndef CROSSING_VALLEY_SEA_INCLUDED
#define CROSSING_VALLEY_SEA_INCLUDED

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

// A wind front crosses the inlet independently of the advected current.
// Filter short facets in the mip chain rather than driving extra vertices.
float2 SeaChop(float2 p, float2 curl, float4 ripples, float4 groups,
               float blend, float fetch, float depth)
{
    float2 wind = _Estuary.zw;
    float2 along = float2(wind.y,-wind.x);
    float2 reach = float2(dot(p,along),dot(p,wind));
    float t = _ValleySeconds * (1-_Still);
    float4 chop = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
        (reach + float2(.043,.73)*t + .23*curl) * float2(.067,.259));
    float spread = saturate(.35 + .75*groups.b + .35*(chop.b-.5));
    float2 rough = float2(.073,.19)*(chop.rg-.5) + .26*ripples.xy;
    float scale = blend * (.24+.76*fetch) * (.42+.58*smoothstep(.18,2.4,depth));
    return (along*rough.x + wind*rough.y) * spread * scale;
}

// CU-N01, FS-N01. Sheltered water reveals stone and weed under the piers.
// The windward fairway absorbs the bed to a cooler blue. A visible pile
// or shallow bottom always shortens the *actual* refracted path.
float3 SeaBed(float2 p, float3 bed, float path, float depth, float fetch, float sun,
              float daylight, float caustic, float irradiance, float sky)
{
    float deep = smoothstep(.85,6.5,depth);
    float open = deep * (.31+.69*fetch);
    float3 absorb = lerp(float3(.64,.29,.39),float3(.77,.365,.245),open);
    float3 beam = exp(-absorb*path);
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
    float tongue = (1-smoothstep(1.25+1.43*silt,3.31+2.81*silt,depth))
                 * smoothstep(.32,1.37,path);
    float stone = smoothstep(.25,.66,rill.b+.44*(rill.r-.5));
    float3 weed = lerp(float3(.012,.062,.054),float3(.024,.134,.113),stone);
    float3 sand = lerp(float3(.088,.191,.119),float3(.189,.311,.211),stone);
    scatter = lerp(scatter,lerp(weed,sand,silt*silt),.91*tongue);
    // The surface shadow covers only part of a deep scattering column.
    // Keep diffuse daylight in the volume and direct shadow on the bed.
    // Under the cloudy part of the sky, only the horizontal projection
    // of the directional beam remains sharp. Return the rest to existing
    // sky irradiance. Keep direct caustics, glint and solid casters intact.
    float cloudReturn = RidgeCloudReturn();
    float skyFraction = lerp(.5*deep, 1, cloudReturn);
    float bodyLight = lerp(sun, daylight*sky, skyFraction);
    scatter *= (.24*sky+.76*bodyLight) * (.72+.46*irradiance);
    float dapple = caustic * sun * smoothstep(.08,.58,depth) * exp(-.51*depth);
    return lerp(scatter, bed * (1 + 1.34*dapple), beam);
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
    // The unbent eye ray meets a hull, pile or rock before the surveyed
    // bed. Catch broken flecks on that edge even on a deep, quiet berth.
    float contact = 1-smoothstep(.018,.32,shorePath);
    float obstruction = smoothstep(.018,.32,depth-shorePath);
    float fringe = contact * (.037+.14*fetch+.19*obstruction) * pockets * lace;
    // Long swells flatten at the lip. A rising short wave can still
    // break on the shallow toe or a nearer visible face. Limit the wash
    // to centimetres of water and let the filtered ripples leave gaps.
    float toe = 1-smoothstep(.06,.56,min(depth,shorePath));
    // At a pile, hull or ledge the direct ray stops short of the
    // sounding. Only that visible face can catch a second pulse.
    float face = obstruction * (1-smoothstep(.06,.78,shorePath));
    float swash = (.23+.57*fetch) * lace
                * (toe*rise + face*(.42*rise+.36*front*pockets));
    foam = lerp(foam, saturate(1.14*breaker + fringe + swash), blend);
    water *= 1-blend*contact*(.07+.09*patches);
    // Subsurface bubbles follow the same breaking water.
    water += float3(.067,.128,.098) * (.90*breaker)
           * blend * (.23+.77*light) * (1-_Still);
}
#endif
