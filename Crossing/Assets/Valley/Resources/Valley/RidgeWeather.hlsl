#ifndef CROSSING_RIDGE_WEATHER_INCLUDED
#define CROSSING_RIDGE_WEATHER_INCLUDED

// Public weather only. X shower strength, Y film, Z night and W dawn.
float4 _RidgeClimate;
float _ValleySeconds; // Public field clock shared by geometry, sky, and the river.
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
    float visible=1;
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
            visible=1-clamp(loss,0,.5+.5*local.y);
            break;
        }
    }
    return visible;
}

// Two point-loaded texels per continuous run. Count, highest edge and
// lateral extent all refer to the current viewer. Public surveys clear them.
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/AreaLighting.hlsl"
TEXTURE2D(_DeckRoofs);
float4 _DeckBounds;

bool NearDeck(float3 p)
{
    return _DeckBounds.x>0 && p.y < _DeckBounds.y && abs(p.x) < _DeckBounds.z;
}

// The Core library enables its sphere approximation on this target. Clip
// the actual quadrilateral at the receiver horizon before using its edge
// integral, including when only one corner is above the tangent plane.
float3 DeckForm(float4x3 corners,float3 n)
{
    float4 side=mul(corners,n);
    float3 form=0;
    if (all(side>=0)) form=PolygonFormFactor(corners,float3(0,0,1),4);
    else if (any(side>0))
    {
        // Rotate to the first front vertex after an outside vertex. A convex
        // panel has one contiguous run of one, two or three front vertices.
        float4x3 q=corners;
        if (side.y>0 && side.x<=0)
        {
            q=float4x3(corners[1],corners[2],corners[3],corners[0]);
            side=side.yzwx;
        }
        else if (side.z>0 && side.y<=0)
        {
            q=float4x3(corners[2],corners[3],corners[0],corners[1]);
            side=side.zwxy;
        }
        else if (side.w>0 && side.z<=0)
        {
            q=float4x3(corners[3],corners[0],corners[1],corners[2]);
            side=side.wxyz;
        }
        // Intersections are directions, normalized in PolygonFormFactor.
        float3 start=side.x*q[3]-side.w*q[0];
        if (side.y<=0)
        {
            float3 end=side.x*q[1]-side.y*q[0];
            form=PolygonFormFactor(float4x3(start,q[0],end,start),start,3);
        }
        else if (side.z<=0)
        {
            float3 end=side.y*q[2]-side.z*q[1];
            form=PolygonFormFactor(float4x3(start,q[0],q[1],end),start,4);
        }
        else
        {
            float3 last=side.z*q[3]-side.w*q[2];
            form=PolygonFormFactor(float4x3(start,q[0],q[1],q[2]),last,5);
        }
    }
    return form;
}

// A moving leaf and its adjacent fixed bed can hide the same directions
// from below. Project the leaf onto the bed from the receiver. Along its
// length t, the projected distance from the hinge is k*t/(h+rise*t).
// Clip that interval and the lateral edges before removing the overlap.
void DeckOverlap(int row,float3 p,float3 hinge,float3 axis,float3 lateral,float width,float3 n,out float overlap)
{
    overlap=0;
    float bank=sign(axis.y);
    float3 along=bank*float3(lateral.z,0,-lateral.x);
    float3 lift=axis*(2*bank);
    float h=hinge.y;
    float k=dot(lift*h-hinge*lift.y,along);
    int next=row+(k<0 ? -1 : 1)*(bank<0 ? -1 : 1);
    if (next<0 || next>=(int)_DeckBounds.x) return;
    float4 bed=LOAD_TEXTURE2D(_DeckRoofs,int2(0,next));
    float4 span=LOAD_TEXTURE2D(_DeckRoofs,int2(1,next));
    float3 offset=bed.xyz-p-hinge;
    if (abs(offset.y)>.001 || abs(dot(offset,lateral))>.001 || abs(bed.w-width)>.001 ||
        abs(abs(dot(span.xyz,along))-span.w)>.001) return;
    float centre=dot(offset,along)*sign(k);
    float a=max(0,centre-span.w), b=centre+span.w;
    float farEdge=abs(k)/(h+lift.y);
    if (b<=a || a>=farEdge) return;
    float lo=a*h/(abs(k)-a*lift.y);
    float hi=b>=farEdge ? 1 : b*h/(abs(k)-b*lift.y);
    float z=dot(hinge,lateral);
    float2 sideCut=max(0,float2(z,-z)-width)*lift.y/h;
    float slope=sideCut.x+sideCut.y;
    if (slope>2*width) hi=min(hi,2*width/slope);
    if (hi<=lo) return;
    float3 start=hinge+lift*lo, end=hinge+lift*hi;
    float4x3 clipped=float4x3(start-lateral*(width-sideCut.x*lo),start+lateral*(width-sideCut.y*lo),
                             end+lateral*(width-sideCut.y*hi),end-lateral*(width-sideCut.x*hi));
    float3 d=bed.xyz-p;
    float edge=max(abs(dot(d,along))-span.w,abs(z)-width);
    float weight=1-smoothstep(width,2*width,edge);
    overlap=abs(dot(DeckForm(clipped,n),n))*weight;
}

// Use URP's projected solid angle. U is the longitudinal half-axis, V is
// the perpendicular half-width. The winding points toward the upper sky.
float DeckLight(float3 p, float3 n)
{
    float loss=0;
    UNITY_BRANCH if (NearDeck(p))
    {
        [loop] for (int i=0;i<(int)_DeckBounds.x;i++)
        {
            float4 bed=LOAD_TEXTURE2D(_DeckRoofs,int2(0,i));
            float3 d=bed.xyz-p;
            // Most visible points are on or above the road itself.
            if (d.y<=0 && bed.y>=_DeckBounds.y) continue;
            float4 extent=LOAD_TEXTURE2D(_DeckRoofs,int2(1,i));
            float3 u=extent.xyz;
            if (abs(d.z)>abs(u.z)+3*bed.w) continue;
            float3 right=u/extent.w;
            float3 across=normalize(float3(-u.z,0,u.x));
            // Only the part above the horizon can hide sky. A replacement
            // leaf pivots about its hinge. Avoid projecting an edge through p.
            float side=dot(cross(across,right),d);
            if (d.y+abs(u.y)<=0 || abs(side)<=.001) continue;
            float edge=max(abs(dot(d,right))-extent.w,abs(dot(d,across))-bed.w);
            if (edge>=2*bed.w) continue;
            if (d.y<abs(u.y))
            {
                float visible=saturate(.5+.5*d.y/abs(u.y));
                d+=sign(u.y)*u*(1-visible);
                u*=visible;
            }
            float3 v=across*bed.w;
            float4x3 corners=float4x3(d-u-v,d-u+v,d+u+v,d+u-v);
            // Both faces of a raised metal leaf block the sky.
            float3 f=sign(side)*DeckForm(corners,n);
            float blocked=max(0,dot(f,n));
            UNITY_BRANCH if (u.y!=0 && d.y>abs(u.y)+.001 && blocked>0)
            {
                float3 hinge=d-sign(u.y)*u;
                float overlap;
                DeckOverlap(i,p,hinge,u,across,bed.w,n,overlap);
                blocked=max(0,blocked-overlap);
            }
            loss+=blocked*(1-smoothstep(bed.w,2*bed.w,edge));
        }
    }
    return 1-clamp(loss,0,.5+.5*n.y);
}

float RidgeSkyFill(float3 world,float3 n)
{
    return min(ArcadeSky(world,n),DeckLight(world,n));
}

// Intersect the same slanted column used by the drop and its contact ring.
static const float2 RainLean = float2(.071,-.032);
float DeckRain(float3 world,float2 fade)
{
    float open=1;
    UNITY_BRANCH if (NearDeck(world))
    {
        float3 sky=float3(RainLean.x,1,RainLean.y);
        [loop] for(int i=0;i<(int)_DeckBounds.x;i++)
        {
            float4 bed=LOAD_TEXTURE2D(_DeckRoofs,int2(0,i));
            float4 extent=LOAD_TEXTURE2D(_DeckRoofs,int2(1,i));
            float3 u=extent.xyz/extent.w;
            float3 v=normalize(float3(-u.z,0,u.x));
            float3 up=cross(v,u);
            float3 d=bed.xyz-world;
            // A real deck is horizontal. A repair leaf remains below vertical.
            float incidence=dot(up,sky);
            if (incidence<=0) continue;
            float height=dot(up,d)/incidence;
            if (height<=0) continue;
            d-=sky*height;
            float gap=max(abs(dot(d,u))-extent.w,abs(dot(d,v))-bed.w);
            open=min(open,smoothstep(fade.x,fade.y,gap));
        }
    }
    return open;
}

float RidgeOpenSky(float3 world,float2 edgeRange)
{
    float open = DeckRain(world,edgeRange);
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

// The divide rises through the existing cold belt. Only the public
// shower and its retained film supply fresh cover. No inferred seasons,
// elapsed wall time, local occupancy or accumulating per-unit history.
float RidgeColdBelt(float height)
{
    return smoothstep(104,242,height);
}

// Rain on painted works and moving machines. Use their registered wear
// scans, so runnels move with a part. Raised faces drain first. Settled
// material interrupts both the specular lobe and the exposed metal.
float RidgeWeatherCoat(float height, float up, float exposure, float grain, float soil,
    inout float3 pigment, inout float metal, inout float roughness)
{
    float load = exposure * _RidgeClimate.y;
    float cold = RidgeColdBelt(height);
    float water = load*(1-cold);
    float rivulet = smoothstep(.28,.72,grain);
    float facing = smoothstep(-.48,.08,up);
    float tray = smoothstep(.20,.92,up+.15*(grain-.5));
    float sides = facing*(.06+.38*rivulet)*(.42+.58*_RidgeClimate.x);
    float gloss = water*lerp(sides,.72+.22*grain,tray);
    float silt = water*soil*rivulet;
    float snow = load*cold*tray*(.67+.33*rivulet);
    pigment *= 1-.26*gloss*(1-.53*metal);
    roughness = lerp(roughness,min(roughness,.16+.13*(1-grain)),gloss);
    pigment = lerp(pigment,float3(.092,.052,.027)*(.66+.50*grain),silt);
    roughness = lerp(roughness,.54-.21*gloss,silt);
    pigment = lerp(pigment,float3(.73,.79,.83)*(.78+.24*grain),snow);
    roughness = lerp(roughness,.82,snow);
    metal *= 1-saturate(silt+snow);
    return gloss;
}

// A metre grid viewed along the direction of fall. Both the air and
// the surface use this process so a ring starts at the foot of a drop.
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

// Local XZ distance and elapsed seconds since this column struck
// a surface at y. Keep the vertex emitter's centre and flight clock.
float2 RainImpact(float2 local, float3 code, float y, float seconds, out float age)
{
    age = frac((y-RainHeight(code,seconds))/RainStride)*RainStride/FallSpeed(code.y);
    return (local-lerp(.365,.635,code.xy))*RainPitch;
}

// Crest and trailing dip in the actual shaded surface. Restrict support
// to the cell interior. The footprint filter blends them away before they
// alias at range. Z is short lived spray at the point of impact.
float3 RidgeRainContact(float3 p, float seconds, float pixel)
{
    float fade = 1-smoothstep(.018,.076,pixel);
    float2 grid = RainCoord(p);
    float3 code = RainColumn(floor(grid));
    float time;
    float2 delta = RainImpact(frac(grid),code,p.y,seconds,time);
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
