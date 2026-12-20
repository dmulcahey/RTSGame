#ifndef RIDGE_SURFACE_WEAR
#define RIDGE_SURFACE_WEAR

TEXTURE2D(_WearCells);
TEXTURE2D(_WearPatches);

// R8 points to a patch in the observer's linear RG atlas. Texel centres
// in the one-pixel gutter duplicate the neighbouring physical samples.
void RidgeSurfaceWear(Varying i,float2 soilUV,float2 gx,float2 gy,float wetness,
                      inout float3 albedo,inout float roughness)
{
    UNITY_BRANCH if (_WearGrid.z <= 0) return;
    float pixel = max(length(gx),length(gy));
    bool soil = (i.edges.w < -.5 && i.edges.w > -3.5) ||
                (abs(i.edges.w-21) < .1 && i.edges.z > 0);
    UNITY_BRANCH if (!soil || i.normal.y <= .68 || pixel >= .22) return;

    float2 cell = (i.world.xz-_WearGrid.xy)*_WearGrid.z;
    uint w,h;
    _WearCells.GetDimensions(w,h);
    if (any(cell < 0) || any(cell >= float2(w,h))) return;
    float slot = round(255*LOAD_TEXTURE2D(_WearCells,int2(cell)).r);
    UNITY_BRANCH if (slot < 1) return;
    float row = floor(slot/_WearGrid.w);
    float2 page = float2(slot-row*_WearGrid.w,row);
    float2 f = frac(cell);
    _WearPatches.GetDimensions(w,h);
    float2 uv = (page+f)/_WearGrid.w+(1-2*f)/float2(w,h);
    float2 wear = SAMPLE_TEXTURE2D_LOD(_WearPatches,sampler_Verge,uv,0).rg;
    UNITY_BRANCH if (max(wear.x,wear.y) <= 0) return;

    // Keep the same scanned aggregate through the public apron and the
    // working faces. Compacted paths burnish. Char catches pale grit at
    // its leading edge. The existing rain and contact lighting follow.
    float grain = SAMPLE_TEXTURE2D_GRAD(_Soil,sampler_Stone,soilUV,gx,gy).g;
    float grit = saturate(4.4*grain);
    float surface = smoothstep(.68,.94,i.normal.y)*(1-.65*wetness);
    float pressed = saturate(wear.x*(1.19+.71*grit))*surface*(1-smoothstep(.035,.115,pixel));
    float charred = smoothstep(.04,.88,wear.y*(.76+.55*grit))*surface*(1-smoothstep(.06,.22,pixel));
    // The tread compresses a dark granular centre and lifts a broken
    // rim of fines. Keep the road's existing aggregate under both.
    float3 fines = float3(.149,.099,.054)*(.51+grit);
    float rim = 4*pressed*(1-pressed)*saturate(.85-1.68*pressed)*grit;
    albedo = lerp(albedo,.36*albedo+.14*fines,pressed)+.18*rim*fines;
    albedo = lerp(albedo,float3(.023,.017,.013)+.14*albedo+.023*grit,charred);
    roughness = lerp(roughness,min(roughness,.48+.16*grit),pressed);
    roughness = lerp(roughness,.89,charred);
}
#endif
