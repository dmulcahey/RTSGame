#ifndef CROSSING_RIDGE_REFLECTIONS_INCLUDED
#define CROSSING_RIDGE_REFLECTIONS_INCLUDED

// URP 17.7 supplies box projection, mip filtering and probe blending. Its
// default environment is HighRidge. The field sky is a different panorama,
// oriented by the sun in Atmosphere.hlsl. Replace only the uncovered share.
// Both inputs are static. Never sample screen history or the river's lens here.
float3 RidgeReflection(float3 ray, float3 world, float2 screenUV, half roughness, float3 sky)
{
    // Keep the no-probe result defined across Metal's inlined branches.
    float3 result = sky;
    float coverage = 0;
    if (_REFLECTION_PROBE_BLENDING)
    {
    #if USE_CLUSTER_LIGHT_LOOP && CLUSTER_HAS_REFLECTION_PROBES
        // RidgeField's captures are axis-aligned. Reuse the same per-eye
        // cluster as URP rather than reconstructing probe extents on the CPU.
        ClusterIterator cells = ClusterInit(screenUV, world, 1);
        uint entry;
        [loop] while (ClusterNext(cells, entry))
        {
            uint index = entry - URP_FP_PROBES_BEGIN;
            coverage += CalculateProbeWeight(world, urp_ReflProbes_BoxMin[index], urp_ReflProbes_BoxMax[index]);
            if (coverage >= .99) break;
        }
    #else
        // Non-clustered lenses receive at most two per-object boxes.
        if (unity_SpecCube0_ProbePosition.w > 0)
            coverage = CalculateProbeWeight(world, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
        if (unity_SpecCube1_ProbePosition.w > 0)
            coverage += CalculateProbeWeight(world, unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);
    #endif
    }
    // Most playable sites are well beyond all seven local probes.
    UNITY_BRANCH if (coverage > .001)
    {
        half3 dir = (half3)ray;
        float3 local = CalculateIrradianceFromReflectionProbes(dir, world, roughness, screenUV);
        // URP stops filling from the default cube at 99% coverage.
        UNITY_BRANCH if (coverage < .99)
        {
            half mip = PerceptualRoughnessToMipmapLevel(roughness);
            half4 sampleHDR = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, dir, mip);
            float3 fallback = DecodeHDREnvironment(sampleHDR, _GlossyEnvironmentCubeMap_HDR);
            local += (1 - coverage) * (sky - fallback);
        }
        result = max(local, 0);
    }
    return result;
}

#endif
