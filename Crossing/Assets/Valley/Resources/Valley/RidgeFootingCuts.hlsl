#ifndef RIDGE_FOOTING_CUTS
#define RIDGE_FOOTING_CUTS
// Set only on the current valley's two ground materials. The index map is
// nearest-cell data, never filtered, and every edge is tested in local metres.
TEXTURE2D(_FootingCuts);

// _FootingGrid holds the bucket mask, cells per page edge, inverse cell
// size and observed pad count. Each page starts with its signed coordinates.
float4 RidgeFootingLoad(int address, uint width)
{
    // Only packed texel offsets reach this point. The writer caps them at
    // 2^24-1 and allocates power-of-two rows. Page keys stay signed.
    uint texel = (uint)address;
    return LOAD_TEXTURE2D(_FootingCuts,uint2(texel & (width-1u),texel / width));
}

int RidgeFootingPage(int2 page, int side, uint width)
{
    uint h = (uint)page.x*0x9e3779b1u ^ (uint)page.y*0x85ebca77u;
    int bucket = (int)((h ^ (h >> 16)) & (uint)_FootingGrid.x);
    int4 range = int4(RidgeFootingLoad(2*(int)_FootingGrid.w+bucket,width));
    if (range.z == 0 || all(range.xy == page)) return range.z;

    // Only colliding pages in this bucket, sorted by X then Z.
    // The nonempty half-open interval contains whole page records. Divide
    // its positive length once, then bisect page numbers, not addresses.
    int stride = 1+((side*side) >> 2);
    uint span = (uint)(range.w-range.z);
    int lo = 1, hi = (int)(span / (uint)stride);
    UNITY_LOOP while (lo < hi)
    {
        int mid = lo + ((hi-lo) >> 1);
        int address = range.z+mid*stride;
        int2 key = int2(RidgeFootingLoad(address,width).xy);
        if (all(key == page)) return address;
        if (key.x < page.x || (key.x == page.x && key.y < page.y)) lo = mid+1;
        else hi = mid;
    }
    return 0;
}

struct RidgeFoundation
{
    float3 pad;
    float4 landing;
    float4 service;
    float toLip;
};

void RidgeCutOne(float3 world, int slot, uint width, inout RidgeFoundation hit)
{
    float4 axis = RidgeFootingLoad(slot*2,width);
    float4 size = RidgeFootingLoad(slot*2+1,width);
    float2 d = world.xz - axis.xy;
    float2 local = float2(dot(d,axis.zw),dot(d,float2(-axis.w,axis.z)));
    // An installed dock shares the observed grid, never the excavation
    // test. Keep the nearest bearing when adjacent yards overlap.
    UNITY_BRANCH if (size.w==0)
    {
        // Separate sparse record for a verified service bend. The cubic
        // offset matches RidgeSettlements.DriveOffset and strand clearance.
        if (size.x<0)
        {
            float inland = -local.y;
            float across = local.x-size.z*smoothstep(-size.x,size.y,inland);
            if (inland>0 && inland<size.y && abs(across)<1.6-size.x &&
                (hit.service.z==0 || abs(across)<abs(hit.service.x)))
            {
                hit.service = float4(across,inland,size.y,-size.x);
                if (hit.landing.w==0) hit.toLip = inland;
            }
            return;
        }
        float clearance = max(abs(local.x)-size.x,-local.y);
        float prior = max(abs(hit.landing.x)-hit.landing.z,hit.landing.y);
        if (local.y<size.y && (hit.landing.w==0 || clearance<prior))
        {
            hit.landing = float4(local.x,-local.y,size.x,size.z);
            hit.toLip = size.y-local.y;
        }
        return;
    }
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
    hit.pad = max(hit.pad,float3(apron,bed,work*apron));
}

RidgeFoundation RidgeCutGround(float3 world)
{
    RidgeFoundation hit = (RidgeFoundation)0;
    UNITY_BRANCH if (_FootingGrid.w > 0 && _FlushDeck > .5 && _Surface < 1.5)
    {
        uint width, height;
        _FootingCuts.GetDimensions(width,height);
        int side = (int)_FootingGrid.y;
        int2 cell = int2(floor(world.xz*_FootingGrid.z));
        int2 page = int2(floor((float2)cell / (float)side));
        int head = RidgeFootingPage(page,side,width);
        if (head > 0)
        {
            // Signed floor above guarantees each local coordinate in [0,side).
            int2 inPage = cell-page*side;
            int channel = inPage.y*side + inPage.x;
            int entry = (int)RidgeFootingLoad(head+1+(channel >> 2),width)[channel & 3];
            if (entry > 0) RidgeCutOne(world,entry-1,width,hit);
            else if (entry < 0)
            {
                // Exactly this cell's candidates, including the fifth and beyond.
                float4 ids = RidgeFootingLoad(-entry,width);
                int count = (int)ids.x;
                UNITY_LOOP for (int i=1;i<=count;i++)
                {
                    if ((i & 3) == 0) ids = RidgeFootingLoad(-entry+(i >> 2),width);
                    RidgeCutOne(world,(int)ids[i & 3]-1,width,hit);
                }
            }
        }
    }
    return hit;
}
#endif
