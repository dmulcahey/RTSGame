#ifndef CROSSING_RIDGE_WEATHER_INCLUDED
#define CROSSING_RIDGE_WEATHER_INCLUDED

// Public weather only. X shower strength, Y film, Z night and W dawn.
float4 _RidgeClimate;
float _RainDetail;
float4 _RainRoof[2];    // World XZ and half-widths at the two public markets
float4 _RainCeiling;

// The static public shell owns only the occluded sky lobe. Ground bounce,
// punctual lamps, probe reflections and direct solar occlusion remain separate.
TEXTURE3D(_ArcadeSky);
float4 _ArcadeBias;
float4 _ArcadeFrame[2];  // Signed inverse world dimensions, centre Y

float ArcadeSky(float3 world,float3 n)
{
    [unroll] for(int i=0;i<2;i++)
    {
        float4 frame=_ArcadeFrame[i];
        float3 centre=float3(_RainRoof[i].x,frame.w,_RainRoof[i].y);
        float3 p=(world-centre)*frame.xyz;
        UNITY_BRANCH if(frame.y>0 && all(abs(p)<.5))
        {
            float3 local=normalize(n*_ArcadeBias.xyz/frame.xyz);
            float3 q=p+.5+local*_ArcadeBias.xyz;
            float4 field=SAMPLE_TEXTURE3D_LOD(_ArcadeSky,sampler_LinearClamp,q,0);
            // First two spherical harmonic bands of the blocked sky. The
            // projected contribution from above the horizon
            // bounds the loss, including on downward-facing surfaces.
            float2 horizontal=(field.ba*255-128)/127;
            float loss=.5*(field.r+field.g*local.y+dot(horizontal,local.xz));
            return 1-clamp(loss,0,.5+.5*local.y);
        }
    }
    return 1;
}

float RidgeOpenSky(float3 world,float2 edgeRange)
{
    float open = 1;
    [unroll] for (int i=0; i<2; ++i)
    {
        float4 box = _RainRoof[i];
        float2 edge = abs(world.xz-box.xy)-box.zw;
        float gap = max(edge.x,edge.y);
        float cover = (1-smoothstep(edgeRange.x,edgeRange.y,gap)) * step(world.y,_RainCeiling[i]);
        open *= 1-cover*step(.01,box.z);
    }
    return open;
}

float RidgeOpenSky(float3 world)
{
    return RidgeOpenSky(world,float2(-.04,.02));
}

// A metre grid viewed along the direction of fall. Both the air and
// the surface use this process so a ring starts at the foot of a drop.
static const float2 RainLean = float2(.071,-.032);
static const float RainPitch = .44;
static const float RainStride = 12.0;

float2 RainCoord(float3 p)
{
    return (p.xz - p.y*RainLean) / RainPitch;
}

float3 RainColumn(float2 cell)
{
    float3 p = frac(cell.xyx * float3(.1031,.11369,.13787));
    p += dot(p,p.yxz+19.19);
    return frac((p.xxy+p.yzz)*p.zyx);
}

float FallSpeed(float code)
{
    return 6.4 + 2.4*code;
}

float RainHeight(float3 code, float seconds)
{
    return code.z*RainStride - seconds*FallSpeed(code.y);
}

// Crest and trailing dip in the actual shaded surface. Restrict support
// to the cell interior. The footprint filter blends them away before they
// alias at range. Z is short lived spray at the point of impact.
float3 RidgeRainContact(float3 p, float seconds, float pixel)
{
    float fade = 1-smoothstep(.018,.076,pixel);
    float2 grid = RainCoord(p);
    float3 code = RainColumn(floor(grid));
    float2 delta = (frac(grid)-lerp(.365,.635,code.xy))*RainPitch;
    float time = frac((p.y-RainHeight(code,seconds))/RainStride)*RainStride/FallSpeed(code.y);
    float radius = length(delta);
    float d = radius - .285*time;
    float band = max(.0055,.73*pixel);
    float wave = exp2(-pow(abs(d/band),2)) - .66*exp2(-pow(abs((d+.018)/band),2));
    float f = fade * _RidgeClimate.x * saturate(1-time*2.22);
    float2 tilt = delta/max(radius,.001) * wave * min(1,.011/band);
    float splash = (1-smoothstep(.002,max(.014,pixel),radius)) * saturate(1-time*14);
    return float3(tilt,splash) * f;
}
#endif
