#ifndef CROSSING_ATMOSPHERE_INCLUDED
#define CROSSING_ATMOSPHERE_INCLUDED

#ifndef CROSSING_LIGHT_PROBES
#define CROSSING_LIGHT_PROBES
TEXTURECUBE(_CrossingReflection);
SAMPLER(sampler_CrossingReflection);
#endif
float4 _ValleySun;

float3 Dusk(float3 direction, float lod)
{
    float3 radiance = SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, lod).rgb;
    float horizon = pow(1 - saturate(direction.y), 5);
    float alignment = saturate(dot(direction, _ValleySun.xyz));
    float3 sky = radiance * float3(.92, .89, .86);
    return sky + horizon * float3(.12, .114, .103) + pow(alignment, 43) * float3(.71, .44, .175);
}

float3 AerialPerspective(float3 color, float3 positionWS, float3 view)
{
    // Haze belongs to the low river valley. Preserve the overhead command
    // camera's contrast even when a large army needs a very wide field of view.
    float depth = length(positionWS - _WorldSpaceCameraPos);
    float altitude = max(0, _WorldSpaceCameraPos.y);
    float haze = saturate((depth - 8) / (170 + altitude * 4));
    float sun = pow(saturate(dot(-view, _ValleySun.xyz)), 5);
    float3 air = lerp(float3(.39, .46, .51), float3(.75, .55, .37), sun);
    return lerp(color, air, haze * haze * (1 - .82 * saturate(view.y)));
}
#endif
