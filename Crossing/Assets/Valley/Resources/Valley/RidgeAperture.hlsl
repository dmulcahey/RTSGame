#ifndef RIDGE_APERTURE_INCLUDED
#define RIDGE_APERTURE_INCLUDED

// Unit-depth view plane. Only the direct command lens receives these
// already-disclosed selections. Water, terrain and shadows keep their depth.
#include "RidgeCapacity.hlsl"
TEXTURE2D(_RidgeApertures);
int _RidgeApertureCount;

// Full precision, power-of-two rows. Offsets are exact integers written
// with the tree and leaves by ViewRig.ApertureIndex.
float4 RidgeApertureLoad(uint address, uint width)
{
    return LOAD_TEXTURE2D(_RidgeApertures,uint2(address & (width-1u),address / width));
}

void RidgeAperture(float3 world)
{
    UNITY_BRANCH if (_RidgeApertureCount > 0 && _RidgeApertureCount <= RIDGE_APERTURES && _RidgeEquipment > .5)
    {
        float3 eye = TransformWorldToView(world);
        float depth = -eye.z;
        if (depth <= 0) return;
        uint width, height;
        _RidgeApertures.GetDimensions(width,height);
        uint next = 0u;
        uint end = (uint)RidgeApertureLoad(1u,width).z;
        UNITY_LOOP while (next < end)
        {
            float4 bounds = RidgeApertureLoad(next,width);
            float4 node = RidgeApertureLoad(next+1u,width);
            // Distance to the rectangle of centres is a lower bound on the
            // distance to every child. Keep tangencies for the exact test.
            float2 gap = max(0.0,max(bounds.xy*depth-eye.xy,eye.xy-bounds.zw*depth));
            if (depth >= node.x || dot(gap,gap) > node.y * depth * depth)
            {
                next = (uint)node.z;
                continue;
            }
            next += 2u;
            UNITY_LOOP for (uint i = 0u; i < (uint)node.w; ++i)
            {
                float4 aperture = RidgeApertureLoad(next+i,width);
                float2 delta = eye.xy - aperture.xy * depth;
                if (depth < aperture.z && dot(delta,delta) < aperture.w * depth * depth) discard;
            }
            next += (uint)node.w;
        }
    }
}
#endif
