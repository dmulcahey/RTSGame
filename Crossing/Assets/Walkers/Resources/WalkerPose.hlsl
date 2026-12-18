#ifndef CROSSING_WALKER_POSE
#define CROSSING_WALKER_POSE

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _StripeTint;
    float _HeavyFinish;
    float4 _HeavyLink;
    float4 _HeavyFoot;
CBUFFER_END

UNITY_INSTANCING_BUFFER_START(WalkerInstance)
    UNITY_DEFINE_INSTANCED_PROP(float, _Stride)
    UNITY_DEFINE_INSTANCED_PROP(float, _Motion)
    UNITY_DEFINE_INSTANCED_PROP(float, _UnitSerial)
UNITY_INSTANCING_BUFFER_END(WalkerInstance)

float _FieldTime;

struct WalkerVertex
{
    float3 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 albedo : COLOR;
    float4 joint : TEXCOORD0;
    float4 surface : TEXCOORD1;
    float4 detail : TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

float2 RotatePlane(float2 value, float2 cosineSine)
{
    return value * cosineSine.x + float2(-value.y, value.x) * cosineSine.y;
}

// Rotate an entire rigid part around its hinge. The displacement vectors have
// the same length, so the dot and determinant give the exact planar rotation.
void FitLink(inout float3 p, inout float3 n, float2 rest, float2 moved,
             float2 from, float2 to)
{
    float2 turn = float2(dot(from, to), from.x * to.y - from.y * to.x) / dot(from, from);
    p.yz = moved + RotatePlane(p.yz - rest, turn);
    n.yz = RotatePlane(n.yz, turn);
}

float2 ChassisPoint(float2 yz, float2 tilt, float bounce)
{
    return float2(.737 + bounce, 0) + RotatePlane(yz - float2(.737, 0), tilt);
}

void PoseWalker(inout float3 p, inout float3 n, float4 joint)
{
    if (joint.w > 1.5)
        return;

    float travelMeters = UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _Stride);
    float weight = saturate(UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _Motion));
    float serial = UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _UnitSerial);
    float seed = frac(serial * .618034);
    // Heavy uses -1 and -2 for its two articulated levels. The shared
    // positive value 2 remains the nonmoving tactical silhouette.
    bool heavy = joint.w < 0;
    float travelCycle = heavy ? _HeavyFoot.z : .96;
    float cycle = frac(travelMeters / travelCycle + seed);
    float idle = sin(1.69 * _FieldTime + 2.0 * PI * seed);
    float strideAngle = cycle * 2.0 * PI;
    // The load frame stays damped at speed. The upper and lower links absorb
    // most of the vertical movement, while the deck pitches into each stride.
    float bounce = lerp(.0017 * idle, .0033 * cos(strideAngle * 2.0 - .27), weight);
    float sway = .007 * sin(strideAngle - .3) * weight;
    float pitch = lerp(.0028 * idle, .017 + .0047 * sin(2.0 * strideAngle), weight);
    float2 tilt = float2(cos(pitch), sin(pitch));
    if (joint.x < 1.5)
    {
        if (joint.x > .5)
        {
            // A servo dwells at both ends of a sweep. While travelling the
            // stabilizer keeps the optical bench approximately level.
            float sweep = sin(_FieldTime * (1.09 + .117 * seed) + 2.0 * PI * seed);
            float scan = (.166 - .145 * weight) * sweep * (1.45 - .45 * sweep * sweep);
            float2 turn = float2(cos(scan), sin(scan));
            float2 pivot = float2(0, .307);
            p.xz = pivot + RotatePlane(p.xz - pivot, turn);
            n.xz = RotatePlane(n.xz, turn);
            float2 gimbal = float2(tilt.x, -tilt.y);
            float2 mount = float2(1.031, .307);
            p.yz = mount + RotatePlane(p.yz - mount, gimbal);
            n.yz = RotatePlane(n.yz, gimbal);
        }
        p.yz = ChassisPoint(p.yz, tilt, bounce);
        n.yz = RotatePlane(n.yz, tilt);
        p.x += sway;
        return;
    }

    float fore = joint.y;
    float side = joint.z;
    float2 hip = float2(.737, .329 * fore);
    float2 knee = float2(.425, .548 * fore);
    float2 ankle = float2(.089, .382 * fore);
    if (heavy)
    {
        float2 mirror = float2(1, fore);
        hip = _HeavyLink.xy * mirror;
        knee = _HeavyLink.zw * mirror;
        ankle = _HeavyFoot.xy * mirror;
    }

    // Diagonal trot. The planted half-cycle moves back exactly as far as the
    // machine travels. Lift and pitch both approach zero smoothly at contact.
    float phase = frac(cycle + (side * fore < 0 ? .5 : 0));
    float swing = saturate(phase * 2.0 - 1.0);
    float arc = 4.0 * swing * (1.0 - swing);
    float travel = travelCycle * (.25 - phase + swing * swing * (3.0 - 2.0 * swing));
    float lift = weight * arc * arc;
    float2 footTravel = float2(.083 * lift * (1.095 - .19 * swing), weight * travel);
    if (joint.x > 3.5 && joint.x < 4.5)
    {
        float toe = .68 * (.48 - swing) * lift;
        float2 roll = float2(cos(toe), sin(toe));
        p.yz = ankle + footTravel + RotatePlane(p.yz - ankle, roll);
        n.yz = RotatePlane(n.yz, roll);
        return;
    }

    float2 upper = knee - hip;
    float2 lower = ankle - knee;
    float2 newHip = ChassisPoint(hip, tilt, bounce);
    float2 newAnkle = ankle + footTravel;
    float2 delta = newAnkle - newHip;
    float d2 = dot(delta, delta);
    // Heavy lower links use a sliding piston between two rigid bearings.
    // Keep the elbow bent at long reach and stop compression at its collar.
    float lowerSquared = dot(lower,lower);
    if (heavy)
    {
        float extension = max(0, length(delta) - length(ankle - hip));
        float piston = length(lower) + extension;
        lowerSquared = piston * piston;
    }
    float projection = .5 + .5 * (dot(upper, upper) - lowerSquared) / d2;
    float bend = sqrt(max(0.0, dot(upper, upper) / d2 - projection * projection));
    float2 newKnee = newHip + delta * projection + float2(delta.y, -delta.x) * (fore * bend);

    p.x += sway * saturate((p.y - ankle.x) / (hip.x - ankle.x));
    if (joint.x < 2.5)
        FitLink(p, n, hip, newHip, upper, newKnee - newHip);
    else if (heavy)
    {
        float2 axis = normalize(lower);
        float2 moved = normalize(newAnkle - newKnee);
        if (joint.x < 3.5)
            FitLink(p,n,knee,newKnee,axis,moved);
        else
            FitLink(p,n,ankle,newAnkle,axis,moved);
    }
    else if (joint.x < 3.5)
        FitLink(p, n, knee, newKnee, lower, newAnkle - newKnee);
    else
    {
        // Fit the two fixed-length halves of the shock along the same changing
        // axis. The polished shaft slides into the barrel as the knee compresses.
        float2 anchor = float2(.722, .145 * fore);
        float2 newAnchor = ChassisPoint(anchor, tilt, bounce);
        float2 axis = normalize(knee - anchor);
        float2 newAxis = normalize(newKnee - newAnchor);
        if (joint.x < 5.5)
            FitLink(p, n, anchor, newAnchor, axis, newAxis);
        else
            FitLink(p, n, knee, newKnee, axis, newAxis);
    }
}

struct WalkerDepth
{
    float4 positionCS : SV_POSITION;
    float3 normalWS : TEXCOORD0;
};

WalkerDepth DepthVertex(WalkerVertex input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    PoseWalker(input.positionOS, input.normalOS, input.joint);
    WalkerDepth output;
    output.positionCS = TransformObjectToHClip(input.positionOS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    return output;
}

half4 EmptyFragment() : SV_Target
{
    return 0;
}
#endif
