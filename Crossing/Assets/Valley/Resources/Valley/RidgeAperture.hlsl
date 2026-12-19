#ifndef RIDGE_APERTURE_INCLUDED
#define RIDGE_APERTURE_INCLUDED

// Unit-depth view plane. Only the direct command lens receives these
// already-disclosed selections. Water, terrain and shadows keep their depth.
#include "RidgeCapacity.hlsl"
float4 _RidgeApertures[RIDGE_APERTURES];
int _RidgeApertureCount;
void RidgeAperture(float3 world)
{
    UNITY_BRANCH if (_RidgeApertureCount > 0 && _RidgeEquipment > .5)
    {
        float3 eye = TransformWorldToView(world);
        float depth = -eye.z;
        UNITY_LOOP for (int index = 0; index < _RidgeApertureCount; ++index)
        {
            float4 aperture = _RidgeApertures[index];
            float2 delta = eye.xy - aperture.xy * depth;
            if (depth > 0 && depth < aperture.z && dot(delta,delta) < aperture.w * depth * depth) discard;
        }
    }
}
#endif
