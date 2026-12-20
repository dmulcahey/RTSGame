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
              float daylight, float caustic, float irradiance)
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
    float silt = smoothstep(.366,.58,.71*drift+.29*rill.b+.09*(rill.g-.5));
    float tongue = (1-smoothstep(1.28+2.9*silt,4.52+2.3*silt,depth))
                 * smoothstep(.32,1.46,path);
    float stone = smoothstep(.25,.66,rill.b+.44*(rill.r-.5));
    float3 weed = lerp(float3(.011,.042,.039),float3(.021,.094,.068),stone);
    float3 sand = lerp(float3(.065,.14,.091),float3(.121,.237,.168),stone);
    scatter = lerp(scatter,lerp(weed,sand,silt*silt),.88*tongue);
    // The surface shadow covers only part of a deep scattering column.
    // Keep diffuse daylight in the volume and direct shadow on the bed.
    float bodyLight = lerp(sun, daylight, .5*deep);
    scatter *= (.24+.76*bodyLight) * (.72+.46*irradiance);
    float dapple = caustic * sun * smoothstep(.08,.58,depth) * exp(-.51*depth);
    return lerp(scatter, bed * (1 + 1.34*dapple), beam);
}

void SeaWash(float blend, float fetch, float depth, float visibleDepth,
             float shorePath, float patches, float threads, float4 silk,
             float4 rafts, float light, inout float3 water, inout float foam)
{
    // A torn swash travels up the shallow side of the public depth ramp.
    // A rock or quay in the depth buffer catches a tighter, darker meniscus.
    // Quiet water between groups keeps the reflection legible at command zoom.
    float contact = 1-smoothstep(.018,.32,shorePath);
    float rim = 1-smoothstep(.11,2.02,min(depth,visibleDepth));
    float t = _ValleySeconds * (1-_Still);
    float surge = .5+.5*sin(3.47*depth + 2.21*t + 3.7*rafts.b + 1.24*silk.b);
    float front = smoothstep(.69,.96,surge) * (.12+.88*patches);
    float bubbles = smoothstep(.40,.73,.51*silk.b + .42*rafts.b + .17*silk.a);
    float lacing = saturate(.39*threads + .42*bubbles + .32*silk.a);
    float shore = rim * (.12+.88*fetch) * (.17+.83*bubbles);
    float breaker = shore * (.12+.88*front) * lacing;
    float fringe = contact * (.025+.15*fetch) * (.08+.92*bubbles);
    foam = lerp(foam, saturate(.90*breaker + fringe), blend);
    water *= 1-blend*contact*(.12+.11*patches);
    water += float3(.041,.079,.073) * (shore*.29+breaker*.62)
           * blend * (.23+.77*light) * (1-_Still);
}
#endif
