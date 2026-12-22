#ifndef CROSSING_WALKER_POSE
#define CROSSING_WALKER_POSE

// The classifier and every vertex pass consume the same structured layout.
#if defined(CROSSING_WALKER_INDIRECT) || defined(CROSSING_WALKER_COMPUTE)
struct RidgeWalkerRow
{
    float4 WorldX, WorldY, WorldZ;
    float4 NormalX, NormalY, NormalZ;
    float4 State, Deck, Plant, Swing, Support;
    float4 PreviousX, PreviousY, PreviousZ;
    float4 PreviousGait, PreviousDeck, PreviousPlant, PreviousSwing, PreviousSupport;
};
StructuredBuffer<RidgeWalkerRow> _RidgeWalkerPoses;
#endif

#if !defined(CROSSING_WALKER_COMPUTE)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "../../Valley/Resources/Valley/RidgeCondition.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _StripeTint;
    float _HeavyFinish;
    float4 _HeavyLink;
    float4 _HeavyFoot;
    float4 _HeavySplay;
    float4 _RidgeScar;
CBUFFER_END

#if defined(CROSSING_WALKER_INDIRECT)
// Only the hardware instance index and the current bin identify a visible
// slot. Neither the display serial nor the position in a report does.
#define RIDGE_WALKER_INSTANCE_ID uint instanceID : SV_InstanceID;
#if !defined(SHADER_API_METAL)
    #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
    #include "UnityIndirect.cginc"
#endif
StructuredBuffer<uint> _RidgeWalkerVisible;
uint _RidgeWalkerFirst, _RidgeWalkerMotionClass, _RidgeWalkerPositions;
static uint ridgeWalkerSlot;
#else
#define RIDGE_WALKER_INSTANCE_ID UNITY_VERTEX_INPUT_INSTANCE_ID
UNITY_INSTANCING_BUFFER_START(WalkerInstance)
    UNITY_DEFINE_INSTANCED_PROP(float, _Stride)
    UNITY_DEFINE_INSTANCED_PROP(float, _Motion)
    UNITY_DEFINE_INSTANCED_PROP(float, _UnitSerial)
    UNITY_DEFINE_INSTANCED_PROP(float, _RidgeLoss)
    UNITY_DEFINE_INSTANCED_PROP(float4, _HeavyPlant)
    UNITY_DEFINE_INSTANCED_PROP(float4, _HeavySwing)
    UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeSupport)
    UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeDeckPose)
UNITY_INSTANCING_BUFFER_END(WalkerInstance)
#endif

float _FieldTime;

struct WalkerVertex
{
    float3 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 albedo : COLOR;
    float4 joint : TEXCOORD0;
    float4 surface : TEXCOORD1;
    float4 detail : TEXCOORD2;
    RIDGE_WALKER_INSTANCE_ID
};

void SetupWalker(WalkerVertex input)
{
    #if defined(CROSSING_WALKER_INDIRECT)
        // One command per bin, always with startInstance zero. As in
        // RidgePlantPoses, Metal already supplies the bin-local index.
        #if defined(SHADER_API_METAL)
            uint instance = input.instanceID;
        #else
            InitIndirectDrawArgs(0);
            uint instance = GetIndirectInstanceID(input.instanceID);
        #endif
        ridgeWalkerSlot = _RidgeWalkerVisible[_RidgeWalkerFirst + instance];
    #else
        UNITY_SETUP_INSTANCE_ID(input);
    #endif
}

float WalkerSerial()
{
    #if defined(CROSSING_WALKER_INDIRECT)
        return _RidgeWalkerPoses[ridgeWalkerSlot].State.w;
    #else
        return UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _UnitSerial);
    #endif
}

float WalkerLoss()
{
    #if defined(CROSSING_WALKER_INDIRECT)
        return _RidgeWalkerPoses[ridgeWalkerSlot].State.z;
    #else
        return UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _RidgeLoss);
    #endif
}

float3 WalkerWorld(float3 local)
{
    #if defined(CROSSING_WALKER_INDIRECT)
        RidgeWalkerRow row = _RidgeWalkerPoses[ridgeWalkerSlot];
        uint position = _RidgeWalkerPositions + 2 * ridgeWalkerSlot;
        row.WorldX.w = asfloat(_RidgeWalkerVisible[position]);
        row.WorldZ.w = asfloat(_RidgeWalkerVisible[position + 1]);
        return mul(float3x4(row.WorldX,row.WorldY,row.WorldZ),float4(local,1));
    #else
        return TransformObjectToWorld(local);
    #endif
}

float3 WalkerNormal(float3 local)
{
    #if defined(CROSSING_WALKER_INDIRECT)
        RidgeWalkerRow row = _RidgeWalkerPoses[ridgeWalkerSlot];
        return SafeNormalize(mul(local,float3x3(row.NormalX.xyz,row.NormalY.xyz,row.NormalZ.xyz)));
    #else
        return TransformObjectToWorldNormal(local);
    #endif
}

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

// Gait packs travel, motion weight, damage and simulation display time.
// The motion pass also evaluates this same solver at the previous sample.
void PoseWalkerAt(inout float3 p, inout float3 n, float4 joint, float4 gait, float4 deck,
                  float4 pads, float4 plant, float4 flight)
{
    if (joint.x == 0)
        RidgeYield(p,n,_RidgeScar,gait.z);
    if (joint.w > 1.5)
        return;

    float travelMeters = gait.x;
    float weight = saturate(gait.y);
    float serial = WalkerSerial();
    float seed = frac(serial * .618034);
    // Heavy uses -1 and -2 for its two articulated levels. The shared
    // positive value 2 remains the nonmoving tactical silhouette.
    bool heavy = joint.w < 0;
    float travelCycle = _HeavyFoot.z;
    float cycle = frac(travelMeters / travelCycle + seed);
    // Command-scale cells reuse this actor's socket pose in every pass.
    // Its pitch cosine is always positive. Zero keeps the full procedural
    // path for inspection, carriers and actors without a fitted socket.
    UNITY_BRANCH if (deck.x == 0)
    {
        float idle = sin(1.69 * gait.w + 2.0 * PI * seed);
        float strideAngle = cycle * 2.0 * PI;
        float pitch = lerp(.0028 * idle, .017 + .0047 * sin(2.0 * strideAngle), weight);
        deck.xy = float2(cos(pitch), sin(pitch));
        deck.z = lerp(.0017 * idle, .0033 * cos(strideAngle * 2.0 - .27), weight);
        deck.w = .007 * sin(strideAngle - .3) * weight;
    }
    float2 tilt = deck.xy;
    float bounce = deck.z;
    float sway = deck.w;
    if (joint.x < 1.5)
    {
        if (joint.x > .5)
        {
            // A servo dwells at both ends of a sweep. While travelling the
            // stabilizer keeps the optical bench approximately level.
            float sweep = sin(gait.w * (1.09 + .117 * seed) + 2.0 * PI * seed);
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
    // Master-space support for each leg, fore first then aft, positive
    // side first in each pair. Zero on the field and legacy machines.
    float support = fore > 0 ? (side > 0 ? pads.x : pads.y) : (side > 0 ? pads.z : pads.w);
    float2 hip = float2(.737, .329 * fore);
    float2 knee = float2(.425, .548 * fore);
    float2 ankle = _HeavyFoot.xy * float2(1, fore);
    if (heavy)
    {
        float2 mirror = float2(1, fore);
        hip = _HeavyLink.xy * mirror;
        knee = _HeavyLink.zw * mirror;
    }

    // Diagonal trot. The planted half-cycle moves back exactly as far as the
    // machine travels. Lift and pitch both approach zero smoothly at contact.
    float phase = frac(cycle + (side * fore < 0 ? .5 : 0));
    float swing = saturate(phase * 2.0 - 1.0);
    float arc = 4.0 * swing * (1.0 - swing);
    float travel = travelCycle * (.25 - phase + swing * swing * (3.0 - 2.0 * swing));
    float lift = weight * arc * arc;
    float2 footTravel = float2(support + _HeavyFoot.w * lift * (1.095 - .19 * swing), weight * travel);
    float lateral = 0;
    float2 soleTurn = float2(1,0);
    bool planted = abs(plant.w) >= 1;
    if (planted)
    {
        float signPair = side * fore * sign(plant.w);
        float4 stepPose = signPair > 0 ? plant : flight;
        // Rotate the planted plane in physical metres before returning
        // to authored link coordinates. Legacy carriers supply no ratio.
        float2 axes = float2(flight.w < 0 ? -flight.w : 1.0, 1.0);
        float angle = stepPose.z;
        soleTurn = float2(sqrt(saturate(1-angle*angle)),angle);
        float ankleX = _HeavySplay.x + (fore > 0 ? _HeavySplay.y : _HeavySplay.z);
        float2 pivot = float2(side * ankleX, ankle.y);
        float2 offset = stepPose.xy + RotatePlane(pivot * axes,soleTurn) / axes - pivot;
        lateral = offset.x;
        lift = signPair > 0 ? 0 : abs(plant.w)-1;
        footTravel = float2(support + _HeavyFoot.w * lift,offset.y);
        if (joint.x > 3.5 && joint.x < 4.5)
        {
            p.xz = RotatePlane(p.xz * axes,soleTurn) / axes + stepPose.xy;
            n.xz = RotatePlane(n.xz / axes,soleTurn) * axes;
            p.y += footTravel.x;
            return;
        }
    }
    if (joint.x > 3.5 && joint.x < 4.5)
    {
        float toe = (heavy ? _HeavySplay.w : .68) * (.48 - swing) * lift;
        float2 roll = float2(cos(toe), sin(toe));
        p.yz = ankle + footTravel + RotatePlane(p.yz - ankle, roll);
        n.yz = RotatePlane(n.yz, roll);
        return;
    }

    float2 newHip = ChassisPoint(hip, tilt, bounce);
    float2 newAnkle = ankle + footTravel;
    float2 movedOrigin = 0;
    float2 fromPlane = float2(1, 0);
    float2 lean = float2(1, 0);
    float2 axle = float2(_HeavySplay.x * side, newHip.x);
    if (heavy)
    {
        // The feet plant on straight tracks. The leg rotates in the vertical
        // plane joining the two bearings, whose yaw changes as the hip sways.
        float2 origin = float2(side * _HeavySplay.x, hip.y);
        float spread = side * (fore > 0 ? _HeavySplay.y : _HeavySplay.z);
        float2 rest = float2(ankle.y - hip.y, spread);
        float2 moved = float2(newAnkle.y - newHip.y, spread + lateral - sway);
        float2 intoPlane = fore * normalize(rest);
        fromPlane = fore * normalize(moved) * float2(1, -1);
        movedOrigin = origin + float2(sway, newHip.y - hip.y);
        p.xz = RotatePlane(p.xz - origin, intoPlane);
        n.xz = RotatePlane(n.xz, intoPlane);
        // Keep signed fore/aft distance for the existing two-link solver.
        knee.y = (knee.y - hip.y) / intoPlane.x;
        ankle.y = fore * length(rest);
        newAnkle.y = fore * length(moved);
        hip.y = 0;
        newHip.y = 0;
    }
    else if (planted)
    {
        // A light ankle can pass directly below its hip. Tilt the sagittal
        // plane sideways about the hip, keeping the knee facing forwards
        // through zero fore-aft separation and on reversals.
        float2 span = float2(newHip.x - newAnkle.x, lateral - sway);
        lean = normalize(span);
        newAnkle.x = newHip.x - length(span);
    }
    float2 upper = knee - hip;
    float2 lower = ankle - knee;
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

    if (!heavy && !planted) p.x += sway * saturate((p.y - ankle.x) / (hip.x - ankle.x));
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
        if (planted)
        {
            // The shock mounts 38 mm inboard of both bearings. Fit its
            // own plane to the transformed knee and the chassis anchor.
            float2 drop = (newHip.x - newKnee.x) * lean;
            drop.x += newAnchor.x - newHip.x;
            lean = normalize(drop);
            newKnee.x = newAnchor.x - length(drop);
            axle = float2(.357 * side, newAnchor.x);
        }
        float2 axis = normalize(knee - anchor);
        float2 newAxis = normalize(newKnee - newAnchor);
        if (joint.x < 5.5)
            FitLink(p, n, anchor, newAnchor, axis, newAxis);
        else
            FitLink(p, n, knee, newKnee, axis, newAxis);
    }
    if (heavy)
    {
        p.xz = movedOrigin + RotatePlane(p.xz, fromPlane);
        n.xz = RotatePlane(n.xz, fromPlane);
    }
    else if (planted)
    {
        p.xy = axle + RotatePlane(p.xy - axle, lean) + float2(sway, 0);
        n.xy = RotatePlane(n.xy, lean);
    }
}

void PoseWalker(inout float3 p, inout float3 n, float4 joint)
{
#if defined(CROSSING_WALKER_INDIRECT)
    RidgeWalkerRow row = _RidgeWalkerPoses[ridgeWalkerSlot];
    // Policy comes from the mesh actually drawn. A mirror or a cheaper
    // caster can use a different articulation class for the same actor.
    float weight = _RidgeWalkerMotionClass == 2 ? 0 : row.State.y;
    float4 gait = float4(row.State.x,weight,row.State.z,_FieldTime);
    float4 deck = _RidgeWalkerMotionClass == 1 ? row.Deck : 0;
    float4 support = _RidgeWalkerMotionClass == 2 ? 0 : row.Support;
    PoseWalkerAt(p,n,joint,gait,deck,support,row.Plant,row.Swing);
#else
    float4 gait = float4(UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _Stride),
                         UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _Motion),
                         UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _RidgeLoss), _FieldTime);
    PoseWalkerAt(p,n,joint,gait,UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _RidgeDeckPose),
                 UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _RidgeSupport),
                 UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _HeavyPlant),
                 UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, _HeavySwing));
#endif
}

struct WalkerDepth
{
    float4 positionCS : SV_POSITION;
    float3 normalWS : TEXCOORD0;
};

WalkerDepth DepthVertex(WalkerVertex input)
{
    SetupWalker(input);
    PoseWalker(input.positionOS, input.normalOS, input.joint);
    WalkerDepth output;
    output.positionCS = TransformWorldToHClip(WalkerWorld(input.positionOS));
    output.normalWS = WalkerNormal(input.normalOS);
    return output;
}

half4 EmptyFragment() : SV_Target
{
    return 0;
}
#endif // !CROSSING_WALKER_COMPUTE
#endif
