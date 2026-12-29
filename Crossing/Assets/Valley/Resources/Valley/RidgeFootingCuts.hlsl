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
    int4 range = int4(RidgeFootingLoad(3*(int)_FootingGrid.w+bucket,width));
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
    float4 court;
};

// Packed stone opens out from a reported loading face, returning to the
// original grade in broken gravel. No projected road or remembered traffic.
// Local coordinates are metres in the plate's own frame. Opposite bays
// drain in opposite directions. No search outside the reported footprint.
float2 RidgeForecourt(float2 local, float2 halfSize, float reach)
{
    float run = abs(local.y)-halfSize.y;
    float t = saturate(run/reach);
    float radius = min(halfSize.x,.61*reach);
    float turn = t*t*(3-2*t);
    float bend = sign(local.y)*radius*(.21*turn-.055);
    float across = abs(local.x-bend);
    float width = radius*lerp(.72,1.27,turn);
    float skirt = max(.18,.21*width);
    float inside = 1-smoothstep(width-skirt,width+skirt,across);
    float sweep = smoothstep(-.18,.08,run)*(1-smoothstep(.44,1,t));
    float drain = 1-smoothstep(.0,skirt,abs(across-width));
    return sweep*float2(inside,drain);
}

// A small, smoothly interpolated grain in world metres. The four taps
// are arithmetic only: the same contact runs in the blade pass. The
// ground shader resolves the individual stones from its registered scan.
float RidgeYardGrain(float2 p)
{
    float2 cell=floor(p);
    float2 t=p-cell;
    t=t*t*(3-2*t);
    float4 k=frac((cell.x+float4(0,1,0,1))*.1031+(cell.y+float4(0,0,1,1))*.1577);
    k=frac((k+17.17)*k*13.41);
    return lerp(lerp(k.x,k.y,t.x),lerp(k.z,k.w,t.x),t.y);
}

// The loader first spreads from the door to the five actual stands. A
// return from either end sweeps round the nearest corner to the side
// muster. Short unconnected fronts never grow a lane towards a deposit.
// Channels: compressed bed, broken stone, worn runs, disturbed ground.
float4 RidgeLoadingBed(float2 local,float2 halfSize,float4 bay,float apronReach,float drift,float grit,float fill)
{
    float span=bay.x, pitch=bay.y, stop=bay.z;
    float2 q=abs(local);
    float2 beyond=q-halfSize;
    // Ground Y increases opposite to the forward texture axis.
    bool linked=local.y*bay.w<0;
    float end=linked ? abs(bay.w) : stop*1.58;
    float turn=smoothstep(-.18,stop,beyond.y);
    float front=smoothstep(-.12,.20,beyond.y)*(1-smoothstep(end-.43*stop,end+stop,beyond.y));
    float spread=lerp(.44*span,span,turn);
    float gate=q.x-spread;
    float rim=gate-stop*(.64+.51*drift+.24*grit);
    float slab=1-smoothstep(-.27*stop,.54*stop,rim);
    float drive=front*slab;
    float side=smoothstep(-.12,.34,beyond.x)*(1-smoothstep(.59*stop,2.89*stop,beyond.x));
    float face=q.y-pitch*(.89+.38*drift);
    float wing=side*(1-smoothstep(-.3*stop,stop,face));
    float chip=max(front*(1-smoothstep(.09,.75,abs(rim))),
                   side*(1-smoothstep(.12,.72,abs(face-.22))));

    // Two gently converging contacts on each stand. Leave high aggregate
    // between them and drag fines into the wheel ruts only where worked.
    float centre=min(spread,pitch*floor(.5+q.x/pitch));
    float lane=abs(q.x-centre+(.12*drift+.05*grit)*front);
    float tyre=1-smoothstep(.049,.19,abs(lane-lerp(.13,.27,turn)));
    float mark=1-smoothstep(.17,.56,lane);
    float tread=drive*(linked ? .33*mark+.53*tyre : .24*mark);
    float stone=drive*(1-mark)*(.37+.34*grit);
    float bed=max(drive*(.43+.12*drift+.16*mark),.47*wing);
    float fringe=max(drive,.75*wing);

    // ApronReach spans the first muster rank and a delivery half-width.
    // Keep a scuffed crescent on each flank of a reported structure.
    // Break its edges in world space, avoiding a mirrored perimeter and
    // leaving live turf between the worn arc and the foundation.
    float rankM=max(stop,apronReach-span);
    float bendIn=1-smoothstep(.19,1.36,q.y/max(.1,pitch));
    float sweep=beyond.x-rankM+pitch*(.24*drift+.11*grit+.34*(1-bendIn));
    float arc=length(float2(sweep,max(0,q.y-pitch*(1.23+.24*drift))));
    float shoulderWidth=stop*(.87+.29*fill+.19*drift)+.39*pitch;
    float scuff=(1-smoothstep(.31*shoulderWidth,shoulderWidth+.45,arc))*smoothstep(0,stop,beyond.x);
    float pressEdge=1-smoothstep(.07,.32,abs(abs(sweep)-.24*pitch));
    float pressed=scuff*saturate(.62+.71*grit+.29*drift);
    bed=max(bed,scuff*(.51+.23*fill+.22*grit));
    chip=max(chip,scuff*(1-pressed)*(.55+.38*drift));
    tread=max(tread,pressed*(.18+.49*pressEdge));
    fringe=max(fringe,scuff);

    UNITY_BRANCH if (linked)
    {
        // Keep the five brake marks. The outer deliveries fan into loose
        // ballast on the fill side and a shorter scuffed turn on hard ground.
        // No unit positions or path reservations contribute to the apron.
        float reach=length(max(0,beyond));
        float flare=saturate(-beyond.x/max(.01,halfSize.x-span));
        float wingTurn=saturate(-beyond.y/max(pitch,halfSize.y));
        float corner=1-abs(2*flare-1);
        float bend=stop*(1.30+.59*drift+.21*grit+.41*fill)
            +flare*min(1.45,.26*end)+corner*(.28+.55*fill);
        float offset=reach-bend;
        float fan=smoothstep(span-.44,span+1.24,q.x);
        float turnEnd=smoothstep(.08,.82,wingTurn-.31*drift-.16*grit);
        float decay=1-turnEnd;
        float branch=fan*decay*smoothstep(.20,pitch,q.y);
        float fanWidth=.58+.33*drift+.24*grit+.46*fill+.31*flare;
        float border=abs(offset)-fanWidth;
        float way=branch*(1-smoothstep(-.33,.56,border));
        float stoneLip=branch*(1-smoothstep(.04,.78,abs(border-.19)));
        float slip=lerp(.26,.44,flare)+.07*drift;
        float rut=1-smoothstep(.056,.28,abs(abs(offset+.1*grit)-slip));
        float exposure=smoothstep(-.31,.39,drift+.53*grit+.23*flare-.18*fill);
        float press=rut*decay*exposure;
        fringe=max(fringe,way*(.56+.25*grit+.29*exposure));
        bed=max(bed,way*(.29+.15*grit+.22*press+.18*fill));
        tread=max(tread,way*(.09+.58*press));
        chip=max(chip,max(stoneLip*(.54+.49*fill),way*(1-press)*(.39+.57*grit)));
    }
    float shoulder=chip*saturate(.73+.83*grit+.35*drift);
    return saturate(float4(bed,max(shoulder,stone),tread,max(fringe,.73*shoulder)));
}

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
    float4 bay=RidgeFootingLoad(2*(int)_FootingGrid.w+slot,width);
    UNITY_BRANCH if (bay.x>0)
    {
        UNITY_BRANCH if (edge>=abs(size.w)) return;
        float drift=RidgeYardGrain(world.xz*.31)-.5;
        float grit=RidgeYardGrain(world.zx*1.32)-.5;
        float fill=saturate((size.z-world.y)*2.8);
        float4 transfer=RidgeLoadingBed(local,size.xy,bay,abs(size.w),drift,grit,fill);
        // Only the wall joint stays continuous. Ballast breaks through
        // along the filled side, with tufts returning between low stones.
        float toe=bay.z*(.63+.36*fill+.57*drift+.29*grit);
        float sill=1-smoothstep(.08,max(.33,toe),edge);
        float marginStone=(1-smoothstep(.06,.62,abs(edge-toe)))*saturate(.42+.89*grit+.49*drift);
        transfer.y=max(transfer.y,marginStone);
        transfer.w=max(transfer.w,.58*marginStone);
        transfer*=smoothstep(0,.13,apron);
        float body=saturate(max(sill,max(transfer.w,.8*transfer.y)));
        float occlusion=max(bed,(.22+.43*fill)*(1-smoothstep(.01,.58,edge)));
        hit.pad=max(hit.pad,float3(body,occlusion,transfer.x));
        hit.court=max(hit.court,transfer);
    }
    else
    {
        hit.pad = max(hit.pad,float3(apron,bed,work*apron));
        hit.court = max(hit.court,float4(RidgeForecourt(local,size.xy,abs(size.w)),0,0));
    }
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
