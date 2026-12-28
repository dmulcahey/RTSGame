#ifndef CROSSING_RIDGE_MARSH_INCLUDED
#define CROSSING_RIDGE_MARSH_INCLUDED

// Public bed strike in metres. Keep in register with ValleyTerrain.MarshBed.
// Water interpolates the field on its survey triangles. The emergent grass
// samples it at each fixed root so the bed stays put under moving waves.
float SiltTongue(float2 p)
{
    float s = dot(p,_BedrockFrame.xy) + _BedrockFrame.z;
    float t = dot(p,float2(_BedrockFrame.y,-_BedrockFrame.x)) + _BedrockFrame.w;
    float fold = sin(.076*s-.04*t+.73*sin(.129*t));
    float wind = RidgeStudyAt(p,3);
    float ribs = RidgeStudyAt(p,2);
    float tongue = sin(.31*s+.149*t+1.67*fold+1.82*wind+.70*ribs);
    float curl = sin(.27*t-.43*s+1.62*tongue-.74*wind);
    return .48*tongue+.37*curl-.15*fold;
}

// Open shingle tongues fork around quieter low shelves. Follow the
// strike across the tide. x runout, y wind scour, z sediment trap.
// The field is fixed on the public survey, independent of wave motion.
float3 MarshSorting(float2 p, float silt, float wind)
{
    float2 q = float2(dot(p,_BedrockFrame.xy),dot(p,float2(_BedrockFrame.y,-_BedrockFrame.x)))+_BedrockFrame.zw;
    float rill = sin(.64*q.x-.29*q.y-2.36*silt+.78*sin(.29*q.y+.24*q.x));
    float spur = sin(.23*q.x+.43*q.y+1.69*rill+.64*silt);
    float scour = smoothstep(.06,.91,.51-.51*silt+.21*spur+.44*wind);
    float trap = smoothstep(.12,.85,.49+.63*silt-.22*rill-.38*wind);
    float runout = smoothstep(.09,.89,.29+.51*scour+.31*rill+.18*spur-.23*trap);
    return float3(runout,scour,trap);
}

// Sort a broad gravel fan, the high-water mark and the narrow wet
// return separately. The open face is wider on a low shelf, but a
// near-horizontal plain must never turn into an unbounded beach.
float2 MarshShore(float3 bars, float incline, float hollow, float grains)
{
    float grade = clamp(incline,.085,.53);
    float terrace = 1-smoothstep(.38,.74,incline);
    float fan = bars.x*terrace;
    float run = .18+.43*hollow+.36*bars.y+3.84*fan;
    float crest = min(1.57,.058+.12*hollow+grade*run*(.74+.40*grains));
    float wet = .032+min(crest*.68,.044+.29*hollow+.14*bars.z+.18*fan);
    return float2(crest,wet);
}

// A fan of new shoots extends out of the mature plume stand. Gravel
// cuts through the entire fan. The reach up the beach varies with the
// hummock, so the dry grass does not form a second narrow perimeter.
float2 MarshGrowth(float2 p,float above,float shelf,float hollow,float pocket)
{
    float2 growth = 0;
    UNITY_BRANCH if (above < 1.62)
    {
        float silt = SiltTongue(p);
        float3 bars = MarshSorting(p,silt,RidgeStudyAt(p,3));
        float stock = silt+.38*(pocket-.5)+.28*(hollow-.5)+.36*bars.z-.23*bars.y;
        growth.x = smoothstep(.12,.72,stock);
        float grade = sqrt(saturate(1-shelf*shelf))/max(.28,shelf);
        float crest = MarshShore(bars,grade,hollow,pocket).x;
        float reach = max(crest,.72+.35*hollow+.46*(1-pocket));
        float washed = 1-smoothstep(.54*crest,crest,above);
        growth.y = max(washed,1-smoothstep(.14*reach,reach,above))*smoothstep(.68,.94,shelf);
    }
    return growth;
}

#endif
