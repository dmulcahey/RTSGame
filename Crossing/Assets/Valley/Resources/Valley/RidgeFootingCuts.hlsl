#ifndef RIDGE_FOOTING_CUTS
#define RIDGE_FOOTING_CUTS
// Set only on the current valley's two ground materials. The index map is
// nearest-cell data, never filtered, and every edge is tested in local metres.
TEXTURE2D(_FootingCuts);

void RidgeCutOne(float3 world, int slot)
{
    float4 axis = LOAD_TEXTURE2D(_FootingCuts,int2(slot,0));
    float4 size = LOAD_TEXTURE2D(_FootingCuts,int2(slot,1));
    float2 d = world.xz - axis.xy;
    float2 local = float2(dot(d,axis.zw),dot(d,float2(-axis.w,axis.z)));
    float2 left = (1 - abs(local) / size.xy) * _FootingShape.xy - _FootingShape.z;
    if (world.y >= size.z - .03 && min(left.x,left.y) >= 0 && left.x + left.y >= _FootingShape.w)
        clip(-1);
}

void RidgeCutGround(float3 world)
{
    UNITY_BRANCH if (_FootingGrid.w > 0 && _FlushDeck > .5 && _Surface < 1.5)
    {
        int2 cell = int2(floor((world.xz-_FootingGrid.xy)*_FootingGrid.z));
        uint width, height;
        _FootingCuts.GetDimensions(width,height);
        if (any(cell < 0) || cell.x >= (int)width || cell.y >= (int)height-2) return;
        int4 entries = int4(LOAD_TEXTURE2D(_FootingCuts,cell + int2(0,2)));
        if (entries.x == 0) return;
        if (entries.w < 0)
        {
            UNITY_LOOP for (int i=0;i<(int)_FootingGrid.w;i++) RidgeCutOne(world,i);
            return;
        }
        RidgeCutOne(world,entries.x-1);
        if (entries.y > 0) RidgeCutOne(world,entries.y-1);
        if (entries.z > 0) RidgeCutOne(world,entries.z-1);
        if (entries.w > 0) RidgeCutOne(world,entries.w-1);
    }
}
#endif
