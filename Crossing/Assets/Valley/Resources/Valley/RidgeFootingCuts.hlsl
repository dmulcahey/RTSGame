#ifndef RIDGE_FOOTING_CUTS
#define RIDGE_FOOTING_CUTS
// Set only on the current valley's two ground materials. The index map is
// nearest-cell data, never filtered, and every edge is tested in local metres.
TEXTURE2D(_FootingCuts);

void RidgeCutOne(float3 world, int slot, inout float3 contact)
{
    float4 axis = LOAD_TEXTURE2D(_FootingCuts,int2(slot,0));
    float4 size = LOAD_TEXTURE2D(_FootingCuts,int2(slot,1));
    float2 d = world.xz - axis.xy;
    float2 local = float2(dot(d,axis.zw),dot(d,float2(-axis.w,axis.z)));
    float2 left = (1 - abs(local) / size.xy) * _FootingShape.xy - _FootingShape.z;
    if (size.w > 0 && world.y >= size.z - .03 && min(left.x,left.y) >= 0 && left.x + left.y >= _FootingShape.w)
        clip(-1);

    // Distance in world metres to the nearest point of this plate.
    // The two long working faces collect more wear near their centres.
    float2 margin = abs(local)-size.xy;
    float edge = length(max(0,margin));
    float apron = saturate(1-edge/max(.001,abs(size.w)));
    float work = smoothstep(-.16,.13,margin.y)*(1-smoothstep(.34,.94,abs(local.x)/size.x));
    float bed = exp2(-6.5*edge)*saturate(8*apron);
    contact = max(contact,float3(apron,bed,work*apron));
}

float3 RidgeCutGround(float3 world)
{
    float3 contact = 0;
    UNITY_BRANCH if (_FootingGrid.w > 0 && _FlushDeck > .5 && _Surface < 1.5)
    {
        int2 cell = int2(floor((world.xz-_FootingGrid.xy)*_FootingGrid.z));
        uint width, height;
        _FootingCuts.GetDimensions(width,height);
        if (all(cell >= 0) && cell.x < (int)width && cell.y < (int)height-2)
        {
            int4 entries = int4(LOAD_TEXTURE2D(_FootingCuts,cell + int2(0,2)));
            if (entries.w < 0)
            {
                UNITY_LOOP for (int i=0;i<(int)_FootingGrid.w;i++) RidgeCutOne(world,i,contact);
            }
            else if (entries.x > 0)
            {
                RidgeCutOne(world,entries.x-1,contact);
                if (entries.y > 0) RidgeCutOne(world,entries.y-1,contact);
                if (entries.z > 0) RidgeCutOne(world,entries.z-1,contact);
                if (entries.w > 0) RidgeCutOne(world,entries.w-1,contact);
            }
        }
    }
    return contact;
}
#endif
