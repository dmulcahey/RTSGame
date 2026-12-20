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
        radiance *= .286/(1+.119*value);
        radiance *= lerp(.085,1,smoothstep(-.20,.025,direction.y));
    }
    else radiance = SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, lod).rgb;
    float horizon = pow(1 - saturate(direction.y), 5);
    float alignment = saturate(dot(direction, _ValleySun.xyz));
    float3 sky = radiance * float3(.92, .89, .86);
    // Wet overcast and night share one horizon with the river. The public
    // main light is still the key. Preserve the authored dry daylight.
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
        float clear = 1-max(_RidgeClimate.x,_RidgeClimate.z);
        float warm = pow(sun,10)*clear;
        sky *= lerp(1,float3(.93,.80,.74),_RidgeClimate.w*(1-saturate(d.y)));
        sky *= lerp(1,float3(.22,.29,.46),_RidgeClimate.z*(1-smoothstep(.0,.12,d.y)));
        sky = lerp(sky,sky*float3(1.09,.805,.723),warm);
        sky += float3(.18,.089,.047) * pow(sun,580) * clear;
        return sky + float3(13,7.42,3.8)*smoothstep(.999918,.999955,sun)*clear;
    }
    return sky + float3(9,6.34,3.28) * smoothstep(.99984,.99994,sun);
}

float3 LowlandPerspective(float3 color, float depth, float altitude, float3 view, float3 lightDir)
{
    float haze = saturate((depth - 8) / (170 + altitude * 4));
    float sun = pow(saturate(dot(-view, lightDir)), 5);
    float3 fog = lerp(float3(.39, .46, .51), float3(.75, .55, .37), sun);
    return lerp(color, fog, haze * haze * (1 - .82 * saturate(view.y)));
}

float3 AerialPerspective(float3 color, float3 positionWS, float3 view, float ridge)
{
    // Haze belongs to the low river valley. Preserve the overhead command
    // camera's contrast even when a large army needs a very wide field of view.
    float depth = length(positionWS - _WorldSpaceCameraPos);
    float altitude = max(0, _WorldSpaceCameraPos.y);
    float3 result = color;
    if (ridge > .5)
    {
        // Let the first inhabited ledges keep their colour. Fade the whole
        // outer valley continuously into the HDR horizon seen from this eye.
        float lengthInAir = max(0,depth-12) / (184 + 2.6*altitude);
        lengthInAir *= 1 + .68*_RidgeClimate.x + .24*_RidgeClimate.w;
        // In clear weather the dense river layer gives way to thinner
        // air. Keep the short sightlines and steep command views intact.
        // At grazing angles the longer tail separates the folded ridges
        // while still reaching the common sky at the far clip.
        float dry = 1-saturate(max(_RidgeClimate.x,max(_RidgeClimate.w,_RidgeClimate.z)));
        float open = dry*(1-smoothstep(.18,.66,abs(view.y)));
        // Keep the damp layer trapped over the distant water. Hills
        // rise through it, while their feet and the reflected skyline
        // converge. Use the same column on either side of the shore.
        float mist = smoothstep(.9,1.66,lengthInAir)*(1-smoothstep(.5,31,positionWS.y));
        open *= 1-.94*mist;
        // The high dry layer transmits more of a distant peak than
        // the wet river inversion. Keep the low crests legible through
        // the valley and dissolve the final divide before the far clip.
        float height=max(0,positionWS.y);
        float alpine=smoothstep(43,310,height);
        float incline=smoothstep(.15,.55,abs(view.y));
        float sight=lerp(1,.84-.49*alpine,
            dry*smoothstep(.93,2.8,lengthInAir)*(1-incline)*smoothstep(20,68,height));
        lengthInAir*=sight;
        float column = lengthInAir*lengthInAir;
        float thinning = .58*lengthInAir + .84*column/(1+.18*lengthInAir);
        float optical = column/(1+open*smoothstep(.19,.48,lengthInAir)*thinning);
        float air = 1 - exp2(-1.78*optical);
        air *= 1-.8*smoothstep(.18,.85,view.y);
        float3 beyond = ValleySky(-view);
        float vapor = smoothstep(69,221,depth)*(1-smoothstep(294,720,depth));
        float inversion = (1-smoothstep(4,54,positionWS.y))*vapor*open;
        float lit = saturate(dot(-view,_ValleySun.xyz));
        float3 mistLight = beyond*float3(.86,.97,1.05)+float3(.093,.074,.052)*lit*lit;
        beyond = lerp(beyond,mistLight,.36*inversion);
        air = lerp(air,1,smoothstep(3360,4270,depth));
        result = lerp(color,beyond,air);
    }
    else
    {
        result = LowlandPerspective(color, depth, altitude, view, _ValleySun.xyz);
    }
    return result;
}
#endif
