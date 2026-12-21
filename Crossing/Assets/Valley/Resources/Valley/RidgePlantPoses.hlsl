#ifndef CROSSING_PLANT_POSES_INCLUDED
#define CROSSING_PLANT_POSES_INCLUDED

// Matrix4x4 uploads are four explicit columns, including signed nonuniform
// axes and the translation. No camera or index ordering assumptions here.
struct PlantPose
{
    float4 right, up, forward, origin;
};
struct PlantNormals
{
    float4 x, y, z;
};
StructuredBuffer<PlantPose> _PlantPoses;
uint _PlantFirst;

#ifdef CROSSING_PLANT_INDIRECT
#define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
#include "UnityIndirect.cginc"
StructuredBuffer<PlantNormals> _PlantNormals;

#if defined(SHADER_API_METAL)
StructuredBuffer<uint> _PlantRows;
#endif

uint PlantIndex(uint instance)
{
#if defined(SHADER_API_METAL)
    return _PlantRows[_PlantFirst + instance];
#else
    InitIndirectDrawArgs(0);
    return _PlantFirst + GetIndirectInstanceID(instance);
#endif
}

float3 PlantPosition(uint id, float3 local)
{
    PlantPose p = _PlantPoses[id];
    return p.right.xyz * local.x + p.up.xyz * local.y + p.forward.xyz * local.z + p.origin.xyz;
}

float3 PlantNormal(uint id, float3 normal)
{
    PlantNormals n = _PlantNormals[id];
    return SafeNormalize(n.x.xyz * normal.x + n.y.xyz * normal.y + n.z.xyz * normal.z);
}
#endif
#endif
