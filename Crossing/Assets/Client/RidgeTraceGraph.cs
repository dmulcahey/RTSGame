#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.VFX;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Keep the extra package dependency out of the normal batch renderer.
    [VFXType(VFXTypeAttribute.Usage.GraphicsBuffer)]
    public partial struct RidgeTraceSample { }

    internal sealed partial class RidgeEffects
    {
        private RidgeTraceSink? traceAlternative;
        private bool selectedTraceAlternative;

        internal static Vector4 TraceProfile(uint key)
        {
            var gun = Gun.FromProfile(key);
            var tint = Color.Lerp(gun.Breech, gun.Tip, .5f);
            return new Vector4(tint.r, tint.g, tint.b, gun.Duration);
        }

        partial void PresentTraceAlternatives(NativeArray<RidgeTraceSample> authorized, int count, Bounds worldBounds, ref bool submitted)
        {
            if (!selectedTraceAlternative)
            {
                selectedTraceAlternative = true;
                var args = Environment.GetCommandLineArgs();
                bool graph = Array.IndexOf(args, "-ridgeTraceGraph") >= 0;
                bool particles = Array.IndexOf(args, "-ridgeTraceParticles") >= 0;
                if (!graph && !particles) return;
                if (graph && particles)
                {
                    Debug.LogWarning("Select one trace alternative. Keeping the mesh batch.");
                    return;
                }
                traceAlternative = graph ? new RidgeTraceGraph(root, authorized.Length)
                                         : new RidgeTraceParticles(root, authorized.Length, field.Lens);
                if (!traceAlternative.Ready)
                {
                    traceAlternative.Dispose();
                    traceAlternative = null;
                    Debug.LogWarning("Requested trace alternative unavailable. Keeping the mesh batch.");
                    return;
                }
                Debug.Log("Ridge trace alternative " + traceAlternative.GetType().Name);
            }
            if (traceAlternative == null) return;
            traceAlternative.Present(authorized, count, worldBounds);
            submitted = traceAlternative.Ready;
        }

        partial void DisposeTraceAlternatives()
        {
            traceAlternative?.Dispose();
            traceAlternative = null;
        }
    }

    // These sinks only accept the compact, already filtered snapshot. A zero count
    // is a hard cut. No match state, source identity or wall clock is consulted.
    internal abstract class RidgeTraceSink : IDisposable
    {
        protected readonly GameObject Owner;
        protected readonly int Capacity;
        protected readonly Vector4[] Profiles;
        internal bool Ready { get; private protected set; }
        internal int Count { get; private set; }
        internal Bounds WorldBounds { get; private set; }
        private bool disposed;

        protected RidgeTraceSink(Transform parent, int capacity, string label)
        {
            if (capacity <= 0 || capacity > RidgeEffects.TracePool.BatchLimit) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            Owner = new GameObject(label) { layer = parent.gameObject.layer };
            Owner.SetActive(false);
            Owner.transform.SetParent(parent, false);
            var mounts = (Hull[])Enum.GetValues(typeof(Hull));
            Profiles = new Vector4[2 * ((int)mounts[mounts.Length - 1] + 1)];
            foreach (Hull mount in mounts)
                for (uint finish = 0; finish < 2; ++finish)
                {
                    uint key = ((uint)mount << 1) | finish;
                    Profiles[key] = RidgeEffects.TraceProfile(key);
                }
        }

        internal void Present(NativeArray<RidgeTraceSample> authorized, int count, Bounds worldBounds)
        {
            if (!Ready) return;
            if (count == 0) { Clear(); return; }
            if (!authorized.IsCreated || (uint)count > (uint)Capacity || count > authorized.Length)
            {
                Clear();
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            var rows = authorized.AsReadOnlySpan();
            for (int i = 0; i < count; i++)
            {
                ref readonly var sample = ref rows[i];
                if (!(sample.Width > 0 && sample.Duration > 0 && sample.Profile < Profiles.Length &&
                      Profiles[sample.Profile].w > 0 && worldBounds.Contains(sample.Start) && worldBounds.Contains(sample.End) &&
                      (sample.End - sample.Start).sqrMagnitude > 0 && sample.Width < float.PositiveInfinity &&
                      sample.Duration < float.PositiveInfinity))
                {
                    Clear();
                    throw new ArgumentException("Invalid or expired trace snapshot.", nameof(authorized));
                }
            }
            Apply(authorized, count, worldBounds);
            WorldBounds = worldBounds;
            Count = count;
        }

        internal void Clear()
        {
            if (!Ready || Count == 0) return;
            Owner.SetActive(false);
            Reset();
            Count = 0;
            WorldBounds = default;
        }

        protected abstract void Apply(NativeArray<RidgeTraceSample> authorized, int count, Bounds worldBounds);
        protected abstract void Reset();
        protected abstract void Release();

        protected static void Retire(Object item)
        {
            if (!item) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(item); return; }
#endif
            Object.Destroy(item);
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear();
            Ready = false;
            disposed = true;
            Release();
            Retire(Owner);
        }
    }

    internal sealed class RidgeTraceGraph : RidgeTraceSink
    {
        private readonly int traces = Shader.PropertyToID("Traces"), profiles = Shader.PropertyToID("Profiles"),
            countId = Shader.PropertyToID("TraceCount"), center = Shader.PropertyToID("TraceCenter"),
            size = Shader.PropertyToID("TraceSize");
        private NativeArray<RidgeTraceSample> empty;
        private readonly GraphicsBuffer? profileData;
        private bool capacityVerified;
        internal GraphicsBuffer? Samples { get; }
        internal VisualEffect? Effect { get; }

        internal RidgeTraceGraph(Transform parent, int capacity) : base(parent, capacity, "Ridge | trace graph")
        {
            if (!SystemInfo.supportsComputeShaders || SystemInfo.maxComputeBufferInputsVertex == 0 ||
                QualitySettings.activeColorSpace != ColorSpace.Linear || Marshal.SizeOf<RidgeTraceSample>() != 48) return;
            var asset = Resources.Load<VisualEffectAsset>("RidgeTrace");
            if (!asset) return;
            Effect = Owner.AddComponent<VisualEffect>();
            Effect.visualEffectAsset = asset;
            if (!Effect.HasGraphicsBuffer(traces) || !Effect.HasGraphicsBuffer(profiles) ||
                !Effect.HasFloat("TraceSlots") || !Effect.HasFloat(countId) || !Effect.HasVector3(center) || !Effect.HasVector3(size)) return;
            try
            {
                empty = new NativeArray<RidgeTraceSample>(capacity, Allocator.Persistent);
                Samples = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, Marshal.SizeOf<RidgeTraceSample>());
                profileData = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Profiles.Length, 16);
                Samples.SetData(empty);
                profileData.SetData(Profiles);
                Effect.SetGraphicsBuffer(traces, Samples);
                Effect.SetGraphicsBuffer(profiles, profileData);
                Effect.SetFloat("TraceSlots",capacity);
                Effect.resetSeedOnPlay = false;
                Effect.startSeed = 1;
                Ready = true;
            }
            catch (Exception error)
            {
                Debug.LogWarning("Cannot bind trace graph. " + error.Message);
            }
        }

        // The graph reserves one persistent particle per batch slot. Unity pads
        // attribute storage internally, but counts, IDs and the burst use raw capacity.
        internal static bool MatchesCapacity(int compiled, int records, float burst)
        {
            int expected = RidgeEffects.TracePool.BatchLimit;
            return compiled == expected && records == expected && burst == expected;
        }

        internal void VerifyCapacity()
        {
            if (capacityVerified) return;
            var systems = new List<string>(1);
            Effect!.GetParticleSystemNames(systems);
            int compiled = systems.Count == 1 ? checked((int)Effect.GetParticleSystemInfo(systems[0]).capacity) : 0;
            float burst = Effect.GetFloat("TraceSlots");
            if (!MatchesCapacity(compiled, Samples!.count, burst))
            {
                Clear();
                throw new InvalidOperationException($"Ridge trace capacity mismatch. Graph {compiled}, " +
                    $"buffer {Samples.count}, burst {burst}, expected {RidgeEffects.TracePool.BatchLimit}.");
            }
            capacityVerified = true;
        }

        protected override void Apply(NativeArray<RidgeTraceSample> authorized, int count, Bounds worldBounds)
        {
            // An inactive or newly enabled component may not have a live system yet.
            if (!capacityVerified && Owner.activeSelf && Effect!.aliveParticleCount > 0) VerifyCapacity();
            Samples!.SetData(authorized, 0, 0, count);
            if (Count > count) Samples.SetData(empty, 0, count, Count - count);
            Effect!.SetVector3(center, worldBounds.center);
            Effect.SetVector3(size, worldBounds.size);
            Effect.SetFloat(countId, count);
            // One persistent slot per record. The output reads this frame's compact
            // prefix, so repeated publication never restarts or starves the burst.
            if (!Owner.activeSelf) Owner.SetActive(true);
        }

        protected override void Reset()
        {
            Samples!.SetData(empty, 0, 0, Count);
            Effect!.SetFloat(countId, 0);
            Effect.SetVector3(center, Vector3.zero);
            Effect.SetVector3(size, Vector3.zero);
            Effect.Reinit();
        }

        protected override void Release()
        {
            if (Effect) Effect!.visualEffectAsset = null;
            Samples?.Dispose();
            profileData?.Dispose();
            if (empty.IsCreated) empty.Dispose();
        }
    }

    internal sealed class RidgeTraceParticles : RidgeTraceSink
    {
        private readonly ParticleSystem.Particle[] live;
        private readonly Material? material;
        private readonly Camera? lens;
        internal ParticleSystem? System { get; }
        internal ParticleSystemRenderer? Renderer { get; }

        internal RidgeTraceParticles(Transform parent, int capacity, Camera? camera = null) : base(parent, capacity, "Ridge | trace particles")
        {
            lens = camera;
            live = new ParticleSystem.Particle[capacity];
            var shader = Resources.Load<Shader>("RidgeImpulse");
            if (!shader || !shader.isSupported) return;
            material = new Material(shader);
            material.SetFloat("_Ribbon", 1);
            System = Owner.AddComponent<ParticleSystem>();
            var main = System.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = capacity;
            main.startSize3D = true;
            main.startRotation3D = true;
            main.gravityModifier = 0;
            var emission = System.emission;
            emission.enabled = false;
            var shape = System.shape;
            shape.enabled = false;
            Renderer = System.GetComponent<ParticleSystemRenderer>();
            Renderer.sharedMaterial = material;
            Renderer.shadowCastingMode = ShadowCastingMode.Off;
            Renderer.receiveShadows = false;
            Renderer.lightProbeUsage = LightProbeUsage.Off;
            Renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            Renderer.renderMode = ParticleSystemRenderMode.Billboard;
            Renderer.alignment = ParticleSystemRenderSpace.World;
            Renderer.maxParticleSize = 1;
            Ready = true;
        }

        protected override void Apply(NativeArray<RidgeTraceSample> authorized, int count, Bounds worldBounds)
        {
            var rows = authorized.AsReadOnlySpan();
            for (int i = 0; i < count; ++i)
            {
                ref readonly var s = ref rows[i];
                Vector4 p = Profiles[s.Profile];
                Vector3 ray = s.End - s.Start;
                Vector3 facing = lens == null ? Vector3.forward :
                    lens.orthographic ? lens.transform.forward : s.Start - lens.transform.position;
                Vector3 up = Vector3.Cross(facing,ray);
                var orientation = up.sqrMagnitude > 1e-10f
                    ? Quaternion.LookRotation(Vector3.Cross(ray,up),up)
                    : Quaternion.FromToRotation(Vector3.right,ray.normalized);
                live[i] = new ParticleSystem.Particle
                {
                    position = (s.Start + s.End) * .5f,
                    velocity = ray.normalized,
                    startSize3D = new Vector3(ray.magnitude, s.Width, s.Width),
                    rotation3D = orientation.eulerAngles,
                    startLifetime = p.w,
                    remainingLifetime = s.Duration,
                    startColor = new Color(p.x, p.y, p.z, Mathf.Clamp01(s.Duration / p.w)),
                    randomSeed = s.Seed
                };
            }
            if (Count > count) Array.Clear(live, count, Count - count);
            if (!Owner.activeSelf)
            {
                Owner.SetActive(true);
                System!.Play(false);
                System.Pause(false);
            }
            System!.SetParticles(live, count);
            Renderer!.bounds = worldBounds;
        }

        protected override void Reset()
        {
            System!.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            System.Clear(false);
            Array.Clear(live, 0, Count);
            Renderer!.ResetBounds();
        }

        protected override void Release() { if (material) Retire(material!); }
    }
}
#endif
