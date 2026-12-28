#ifndef RIDGE_APERTURE_INCLUDED
#define RIDGE_APERTURE_INCLUDED

// Unit-depth view plane. Only the direct command lens receives these
// already-disclosed selections. Water, terrain and shadows keep their depth.
#include "RidgeCapacity.hlsl"
TEXTURE2D(_RidgeApertures);
int _RidgeApertureCount;

// One inspected actor on the direct lens. xy and radius are in the same
// unit-depth plane as the structure cuts. z stops at the actor, so a rear
// crown survives even when it projects over the same pixel. The wood tag
// comes from the native limb vertices, never interpolated equipment alpha.
float4 _RidgePlantAperture;

// Direct orbit camera only. Near radius squared, depth to stop, and
// horizontal and vertical half angles expressed as tangents.
// ValleyBlades defines _Surface as a macro to share just the actor cut.
// Keep the procedural grass intact right up to its own near plane.
float4 _RidgePlantClearance;
// A trunk and all its attached sprays share the planting origin. Test
// that vertical line once per vertex, rather than fading an image-space
// ellipse through unrelated branches. Roots near or behind the inspected
// subject stay intact. Never suppress a whole visible ground-level plant.
float RidgeForegroundStand(float3 root)
{
    float4 sight = _RidgePlantClearance;
    if (sight.y < 8) return 0;
    float3 foot = TransformWorldToView(root);
    float3 up = mul((float3x3)UNITY_MATRIX_V, float3(0,1,0));
    // Where a vertical trunk crosses the eye's central horizontal plane.
    if (up.y < .32 || foot.y >= 0) return 0;
    float stem = -foot.y / up.y;
    float z = -foot.z - up.z * stem;
    float baseDepth = max(-foot.z, .01);
    float halfWidth = 2.4 + .39 * sight.z * max(z,0);
    float gap = abs(foot.x + up.x * stem);
    bool offFoot = -foot.y > .84 * sight.w * baseDepth;
    return offFoot && z > -1.5 && z < sight.y && gap < halfWidth ? 1 : 0;
}

// A compact screen-space group, published only for the direct camera.
// Keep the inspected actor on its original independent path. The extra
// openings never affect the procedural ground cover, water or shadows.
#if !defined(_Surface)
float4 _RidgePlantCrew[8];
float4 _RidgePlantBounds;
int _RidgePlantCount;
#endif

float RidgePlantCoverage(float4 area, float2 eye, float depth)
{
    if (area.w <= 0 || depth >= area.z) return 0;
    float2 delta = eye.xy - area.xy * depth;
    float radius = area.w * depth;
    // Let near-camera branches recede farther than those touching the
    // vehicle. Use the same stationary screen-door fringe in colour,
    // depth and normals, including when temporal filtering is disabled.
    float nearLens = 1 - depth / area.z;
    radius *= 1 + .40 * nearLens * nearLens;
    float r2 = radius * radius;
    float amount = 1 - smoothstep(r2, 2.25 * r2, dot(delta, delta));
    amount *= smoothstep(0, .25 * area.w * area.z, area.z - depth);
    return amount;
}

void RidgePlantAperture(float3 world, float2 pixel, float limb, float stand = 0)
{
    float4 area = _RidgePlantAperture;
    UNITY_BRANCH if (_FlushDeck > .5 && _RidgeEquipment < .5 &&
                     (_Surface == 3 || (_Surface == 2 && limb < -.999)))
    {
        #if !defined(_Surface)
            // The direct passes share one decision. Catch an overhanging
            // twig even when its parent is entirely out of the frame.
            if (stand > .5) discard;
            float4 sight = _RidgePlantClearance;
            UNITY_BRANCH if (sight.y > 0)
            {
                float3 local = TransformWorldToView(world);
                float z = -local.z;
                UNITY_BRANCH if (z > 0 && z < sight.y)
                {
                    float2 q = local.xy / max(z * sight.zw,.001);
                    float width = lerp(.29,.08,smoothstep(.46,1,z/sight.y));
                    if (dot(local,local) < .69 * sight.x || dot(q,q) < width * width) discard;
                }
            }
        #endif
        #if !defined(_Surface)
            if (area.w <= 0 && _RidgePlantCount <= 0) return;
        #else
            if (area.w <= 0) return;
        #endif
        float3 eye = TransformWorldToView(world);
        float depth = -eye.z;
        if (depth <= 0) return;
        float amount = RidgePlantCoverage(area,eye.xy,depth);
        #if !defined(_Surface)
            // Reject branches outside the whole group before the per-body
            // depth test. Rear foliage still occludes more distant subjects.
            UNITY_BRANCH if (_RidgePlantCount > 0 && all(eye.xy >= _RidgePlantBounds.xy * depth) &&
                             all(eye.xy <= _RidgePlantBounds.zw * depth))
            {
                UNITY_LOOP for (int j = 0; j < _RidgePlantCount; ++j)
                    amount = max(amount,RidgePlantCoverage(_RidgePlantCrew[j],eye.xy,depth));
            }
        #endif
        if (amount > InterleavedGradientNoise(floor(pixel), 0)) discard;
    }
}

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
