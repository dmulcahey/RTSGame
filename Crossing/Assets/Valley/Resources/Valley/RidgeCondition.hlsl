#ifndef CROSSING_RIDGE_CONDITION
#define CROSSING_RIDGE_CONDITION

// A shallow press into the existing opaque sheet. All split vertices use the
// same rest position, including across material and hard-normal seams. The
// vertical envelope stays above the bed and the falloff reaches zero slope.
float3 RidgeSkinScale(float4 area)
{
    float radius = abs(area.w);
    return rcp(max(float3(radius, min(.75 * area.y, radius), radius), .001));
}

void RidgeYield(inout float3 positionOS, inout float3 normalOS, float4 area, float loss)
{
    if (loss <= 0 || area.w == 0) return;
    float3 scale = RidgeSkinScale(area);
    float3 p = (positionOS - area.xyz) * scale;
    float seat = saturate(1 - dot(p,p));
    if (seat <= 0) return;
    float depth = min(.032, .067 / scale.y) * loss * loss;
    positionOS.y -= depth * seat * seat;
    // Inverse transpose of the local Y displacement, shared by all passes.
    float3 slope = (4 * depth * seat) * p * scale;
    normalOS = SafeNormalize(normalOS - slope * (normalOS.y / (1 + slope.y)));
}

// Do not let a bullet stamp follow a camera, the world or a moving hand.
// The exposed substrate shrinks towards the same break during partial repair.
// Fine splits fade before the broad chipped edge at command distance.
void RidgeScar(float3 local, float4 area, float loss,
               inout float3 albedo, inout float metal, inout float roughness)
{
    if (loss <= 0 || area.w == 0) return;
    float3 p = (local - area.xyz) * RidgeSkinScale(area);
    float pixel = clamp(length(fwidth(p)), .012, .45);
    float d = dot(p,p);
    if (d >= 1) return;
    bool shore = area.w < 0;
    float pressure = sqrt(loss);
    float2 q = float2(p.x + .31*p.z, p.z - .31*p.x + .48*p.y);
    float tooth = abs(frac(3.6*q.x + 1.7*q.y) - .5);
    float detail = 1 - smoothstep(.046, .24, pixel);
    // The foil breaks along a pinched pleat, the ivory cuff across facets.
    float fold = q.y - .23*abs(q.x-.12) + .11*abs(q.x+.34);
    float edge = max(abs(q.x) + .27*abs(q.y), abs(fold) * (shore ? 1.84 : 1.18) + .36*abs(q.x));
    edge += .31*abs(p.y) + .19*(tooth-.25)*detail;
    float width = .22 + .58*pressure;
    float lip = edge - width;
    float slit = abs(fold + .033*(tooth-.5)) + .026*abs(q.x);
    float split = (1 - smoothstep(.014,.035+pixel,slit)) * detail;
    float rim = 1 - smoothstep(-pixel, pixel, lip);
    float back = 1 - smoothstep(-pixel, pixel, lip + (shore ? .185 : .116));
    float mask = max(rim,split) * (1 - smoothstep(.68,1,d)) * saturate(2.1*pressure);
    float ridge = lerp(.68, .33 + 1.16*tooth, detail);
    float3 exposed = shore ? float3(.92,.434,.089) : float3(.62,.57,.435);
    float3 substrate = shore ? float3(.117,.044,.014) : float3(.048,.052,.053);
    float3 material = lerp(exposed*ridge,substrate,back);
    if (shore) material += float3(.83,.33,.052) * back * (1 - smoothstep(.045,.08+pixel,abs(fold)));
    albedo = lerp(albedo, material * (1 - .87 * split), mask);
    metal = lerp(metal, shore ? .71 : lerp(.29,.66,back), mask);
    roughness = lerp(roughness, shore ? .36 + .24*split : .55 + .24*back, mask);
}

#endif
