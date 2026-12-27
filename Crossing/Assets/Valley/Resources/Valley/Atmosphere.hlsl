#ifndef CROSSING_ATMOSPHERE_INCLUDED
#define CROSSING_ATMOSPHERE_INCLUDED
#include "RidgeWeather.hlsl"

#ifndef CROSSING_LIGHT_PROBES
#define CROSSING_LIGHT_PROBES
TEXTURECUBE(_CrossingReflection);
SAMPLER(sampler_CrossingReflection);
#endif
TEXTURE2D(_RidgeClouds);
SAMPLER(sampler_RidgeClouds);
float4 _ValleySun;
float4 _RiverAirOrigin; // Active Ridge mirror eye XYZ and its mean plane Y.

// Weather components share one phase weight. Rain fading into night
// must not open a second sun at the midpoint of the transition.
float RidgeClearAir()
{
    return 1-saturate(_RidgeClimate.x+_RidgeClimate.z);
}

float RidgeClearDay()
{
    return saturate(RidgeClearAir()-_RidgeClimate.w);
}

// Fraction of the low beam already treated as diffuse under the
// estuary's cloud deck. Follow the same public transition over land.
float RidgeCloudReturn()
{
    return _RidgeClimate.x * (1 - saturate(_ValleySun.y));
}

// Public rain and night weights, independent of the hue of the key.
// The former rain light gave .16 of the midnight return in linear RGB.
// Film persists into the dry spell, so it is not a measure of overcast.
float3 RidgeEquipmentSky(float3 pigment, float up, float emission, float access)
{
    float phase = saturate(.16 * _RidgeClimate.x + _RidgeClimate.z);
    float dark = 1 - smoothstep(.05,.38,dot(pigment,float3(.2126,.7152,.0722)));
    float sky = saturate(.52 + .48*up) * saturate(access);
    // A negative walker emission is an active timed flash.
    float response = phase * dark * sky * (emission == 0 ? 1 : 0) * step(.5,_ValleySun.w);
    return float3(.85,.89,1) * (2.05 * response);
}

// Fill only headroom below diffuse white. Preserve HDR peaks, direct light
// and emission. Diffuse sky and reflected sky enter their own BRDF lobes.
float3 RidgeEquipmentFill(float3 incident, float3 sky, float gain)
{
    float room = saturate(1-max(incident.r,max(incident.g,incident.b)));
    return incident + room*saturate(sky*gain);
}

float3 RidgeEquipmentDiffuse(float3 ambient, float3 sky, float metal)
{
    return RidgeEquipmentFill(ambient,sky,.12+.42*metal);
}

float3 RidgeEquipmentReflection(float3 env, float3 sky, float rayY)
{
    return RidgeEquipmentFill(env,sky,.48+.52*saturate(rayY));
}

#if defined(UNIVERSAL_SHADOWS_INCLUDED)
// Probe the upper hemisphere in the current viewer's directional shadow map.
// Two comparisons at the SAME UV bracket a short interval along the light ray.
// A distant caster wins both tests, so a long evening shadow cannot also
// black out the sky. Only the first layer visible to the key is available.
float RidgeSkyBlocker(float3 centre, float radius, float3 lightDir)
{
    int layer = _MAIN_LIGHT_SHADOWS_CASCADE ? (int)ComputeCascadeIndex(centre) : 0;
    float4x4 projection = _MainLightWorldToShadow[layer];
    float3 q = mul(projection,float4(centre,1)).xyz;
    // The signed depth derivative also handles reversed Z. Staying on one
    // ray keeps both comparisons on the same cascade, including at splits.
    float depth = radius * dot(projection[2].xyz,lightDir);
    // Clipped intervals and the no-op cascade carry no evidence of cover.
    float loss = 0;
    UNITY_BRANCH if (depth != 0 && min(q.z,1-q.z) > abs(depth))
    {
        float3 stepZ = float3(0,0,depth);
        float farLight = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture,sampler_LinearClampCompare,q-stepZ);
        // A fully lit far endpoint implies an empty interval. Keep the second
        // comparison for partial coverage as well as fully shadowed endpoints.
        UNITY_BRANCH if (farLight < 1)
        {
            float nearLight = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture,sampler_LinearClampCompare,q+stepZ);
            loss = saturate(nearLight-farLight);
        }
    }
    return loss;
}

float RidgeLocalSky(float3 p, float3 normalWS, float3 lightDir, float keyFade)
{
    float visibility = 1;
    UNITY_BRANCH if (_ValleySun.w >= .5 && MainLightShadowsAvailable() &&
                     !MainLightScreenShadowsAvailable() && keyFade < 1)
    {
        // Bias probes into the outward hemisphere. Limit the half chord so
        // neither endpoint falls behind the receiver's own tangent plane.
        float3 axis = .5*(float3(0,1,0)+normalWS);
        float projected = saturate(axis.y);
        float chord = min(1,projected / max(.001,abs(dot(normalWS,lightDir))));
        // Log-spaced world metres, from low growth and feet through chassis,
        // eaves and lower crowns. These depths share one overhead axis.
        float blocked = 0, overhead = 0;
        float reach = .125;
        [unroll] for (int i=0;i<4;i++)
        {
            float loss = RidgeSkyBlocker(p+axis*reach, reach*chord, lightDir);
            blocked += loss;
            overhead = max(overhead,loss);
            reach *= 3;
        }
        // Half the cosine-weighted dome lies within 45 degrees of its axis.
        // Approximate that cap with the strongest local obstruction, so a foot
        // or an eave need not span all four depths to interrupt the skylight.
        // Use the broad mean outside the cap. Keep the lateral return and the
        // same shadow strength, fade and fully enclosed limit as before.
        float cover = .5 * (overhead + blocked * .25);
        visibility = 1 - cover * .75 * projected * (1-keyFade) * saturate(_MainLightShadowParams.x);
    }
    return visibility;
}
#endif

float3 Dusk(float3 direction, float lod)
{
    float3 radiance;
    if (_ValleySun.w > .5)
    {
        // The opening in Wasteland Clouds falls at (1228,468) in the
        // 2048 x 1024 panorama. Turn that bearing onto the actual valley
        // light, in sky, atmospheric perspective and all reflecting views.
        float2 north = normalize(_ValleySun.xz);
        float azimuth = atan2(dot(direction.xz,float2(north.y,-north.x)),
                              dot(direction.xz,north)+.00001);
        float elevation = asin(clamp(direction.y,-.99999,.99999)) - asin(_ValleySun.y);
        float2 uv = float2(.59961,.54297) + float2(azimuth*.159155,elevation*.31831);
        radiance = SAMPLE_TEXTURE2D_LOD(_RidgeClouds,sampler_RidgeClouds,uv,lod).rgb;
        float value = dot(radiance,float3(.2126,.7152,.0722));
        // Open up the illuminated folds of the panorama, rolling off the
        // bright gap around the sun. Keep the broad roughness mips and
        // the light in a shower, at night and at dawn as authored.
        float daylight = RidgeClearDay()*saturate(1-.4*lod);
        radiance *= (.286+.25*daylight)/(1+(.119+.052*daylight)*value);
        radiance *= lerp(.085,1,smoothstep(-.20,.025,direction.y));
    }
    else radiance = SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, lod).rgb;
    float horizon = pow(1 - saturate(direction.y), 5);
    float alignment = saturate(dot(direction, _ValleySun.xyz));
    float3 sky = radiance * float3(.92, .89, .86);
    // Wet overcast and night share one horizon with the river.
    float luma = dot(sky,float3(.213,.715,.072));
    sky = lerp(sky,float3(.63,.76,.92)*luma,_RidgeClimate.x*.74);
    sky *= lerp(1,float3(.26,.34,.50),_RidgeClimate.z);
    float hazePower = _ValleySun.w > .5 ? .06 : 1;
    return sky + horizon * float3(.12, .114, .103) + pow(alignment, 43) * float3(.71, .44, .175)*hazePower;
}

// Use the same radiance at the end of a sightline and at the skybox. Two
// different horizon colours left a hard contour at the end of the river.
float3 ValleySky(float3 d)
{
    float sun = saturate(dot(d, _ValleySun.xyz));
    float3 haze = lerp(float3(.31,.414,.516), float3(.825,.623,.386), pow(sun, 5));
    float3 sky = lerp(haze, Dusk(d, 0), smoothstep(-.035, .105, d.y) * .95);
    if (_ValleySun.w > .5)
    {
        float clear = RidgeClearAir();
        // The panorama carries the low sun's gold. In daylight let
        // the lit edges tend towards white as they approach the opening.
        float warm = pow(sun,10)*clear*(1-.68*RidgeClearDay());
        sky *= lerp(1,float3(.93,.80,.74),_RidgeClimate.w*(1-saturate(d.y)));
        sky *= lerp(1,float3(.22,.29,.46),_RidgeClimate.z*(1-smoothstep(.0,.12,d.y)));
        sky = lerp(sky,sky*float3(1.09,.805,.723),warm);
        sky += float3(.18,.089,.047) * pow(sun,580) * clear;
        sky += float3(13,7.42,3.8)*smoothstep(.999918,.999955,sun)*clear;
    }
    else sky += float3(9,6.34,3.28) * smoothstep(.99984,.99994,sun);
    return sky;
}

// Rain scatters a broad patch of the actual cloud deck. Lift the
// bearing into the sky by the key elevation, continuously through the
// horizon. Main and reflected views see the same lobe. The roughest
// surface mip carries its radiance without projecting the solar disc.
float3 RidgeRainLight(float3 ray)
{
    float elevation = length(float2(ray.y,_ValleySun.y));
    return Dusk(normalize(float3(ray.x,elevation,ray.z)),7.);
}

float RidgeLowAir(float down)
{
    return 1.-.8*smoothstep(.18,.85,down);
}

float3 LowlandPerspective(float3 color, float depth, float altitude, float3 view, float3 lightDir)
{
    float haze = saturate((depth - 8) / (170 + altitude * 4));
    float sun = pow(saturate(dot(-view, lightDir)), 5);
    float3 fog = lerp(float3(.39, .46, .51), float3(.75, .55, .37), sun);
    return lerp(color, fog, haze * haze * (1 - .82 * saturate(view.y)));
}

float2 ValleyAirColumn(float3 eye, float3 positionWS)
{
    float depth = length(positionWS - eye);
    float altitude = max(0, eye.y);
    // The virtual eye is below the plane. Intersect the actual segment,
    // including grazing rays, without dividing by the ray's near-zero slope.
    // The clip bias may expose a narrow band *below* the plane: no air there.
    float plane = _RiverAirOrigin.w;
    if (eye.y < plane && all(eye == _RiverAirOrigin.xyz))
    {
        float above = max(0,positionWS.y - plane);
        depth *= above / (above + (plane - eye.y));
        altitude = max(0,plane);
    }
    return float2(depth,altitude);
}

float3 AerialPerspective(float3 color, float3 positionWS, float3 view, float ridge)
{
    // Haze belongs to the low river valley. Preserve the overhead command
    // camera's contrast even when a large army needs a very wide field of view.
    float2 columnInAir = ValleyAirColumn(_WorldSpaceCameraPos,positionWS);
    float depth = columnInAir.x;
    float altitude = columnInAir.y;
    float3 result = color;
    if (ridge > .5)
    {
        // Let the first inhabited ledges keep their colour. Fade the whole
        // outer valley continuously into the HDR horizon seen from this eye.
        float lengthInAir = max(0,depth-12) / (184 + 2.6*altitude);
        lengthInAir *= 1 + .68*_RidgeClimate.x + .24*_RidgeClimate.w;
        // Let the near quadratic falloff approach a gentler linear optical
        // depth in clear air. The same distance law crosses the shoreline.
        // Keep denser air at the foot of the terraces than on the ridges.
        // Only the downward command view needs the overhead treatment.
        // An upward ray should stay clear as a high peak fills the frame.
        float open = RidgeClearDay()*(1-smoothstep(.18,.66,view.y));
        float thinning = 3.75 + 1.6*smoothstep(0,84,positionWS.y)
                              + 6.2*smoothstep(55,350,positionWS.y);
        float column = lengthInAir*lengthInAir;
        float optical = column/(1+open*max(0,lengthInAir-.12)*thinning);
        float air = 1 - exp2(-1.78*optical);
        air *= RidgeLowAir(view.y);
        // Scatter broad skylight and a warmer forward lobe through the
        // valley. Projecting the clear sky directly onto the haze drew
        // clouds and even the solar disc through the mountains. Converge
        // to the exact sky only as the last divide fades out.
        float end = smoothstep(3360,4270,depth);
        float lit = saturate(dot(-view,_ValleySun.xyz));
        float forward = lit*lit;
        float3 beyond = lerp(float3(.22,.315,.49),float3(.90,.704,.508),forward*forward);
        float diffuse = open*(1-end);
        float rain = _ValleySun.w>.5 ? _RidgeClimate.x*(1.-end) : 0.;
        if (diffuse < 1 && rain < 1) beyond = lerp(ValleySky(-view),beyond,diffuse);
        if (rain > 0 && air > 0) beyond = lerp(beyond,RidgeRainLight(-view),rain);
        air = lerp(air,1,end);
        result = lerp(color,beyond,air);
    }
    else
    {
        result = LowlandPerspective(color, depth, altitude, view, _ValleySun.xyz);
    }
    return result;
}
#endif
