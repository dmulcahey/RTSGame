#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // URP has no contact-driven river solver. Reuse PhysX entries and the
    // river's shore/flow map, and keep all evolving fields on the GPU.
    internal sealed class ValleyWaves : IDisposable
    {
        private const int Width = RiverBanks.Width, Height = RiverBanks.Height;
        private const int Hz = 90, End = 9 * Hz;
        private static readonly int Wake = Shader.PropertyToID("_ValleyWake");
        private static readonly int WakeOn = Shader.PropertyToID("_ValleyWakeOn");
        private static readonly int Source = Shader.PropertyToID("_Source");
        private static readonly int Target = Shader.PropertyToID("_Target");
        private static readonly int Range = Shader.PropertyToID("_ContactRange");
        private readonly int[] offsets = new int[End + 1];
        private readonly Texture2D flat = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
        private readonly RenderTexture[] fields = new RenderTexture[3];
        private Texture2D? pendingBanks;
        private ComputeShader? solver;
        private GraphicsBuffer? contacts;
        private int clear, advance, resolve, firstTick;
        private int tick = -1;

        public ValleyWaves(Texture2D banks, bool prepare)
        {
            flat.SetPixel(0, 0, Color.clear);
            flat.Apply(false, true);
            // Both shaders sample the flat texture even when the wake is off.
            Publish(false);
            if (prepare) Prepare(banks);
            else pendingBanks = banks;
        }

        private void Prepare(Texture2D banks)
        {
            var source = Resources.Load<ComputeShader>("Valley/ValleyWake");
            if (source == null || !SystemInfo.supportsComputeShaders ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.LoadStore))
            {
                Debug.LogWarning("ValleyWake unavailable. Dynamic water displacement disabled.");
                return;
            }

            Vector4[] strikes = Schedule(ValleyCollapse.Motion);
            if (strikes.Length == 0) return;
            while (offsets[firstTick + 1] == 0) firstTick++;
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i] = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "Meridian wake " + i,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                if (fields[i].Create()) continue;
                ReleaseSolver();
                Debug.LogWarning("Unable to allocate the Meridian wake textures.");
                return;
            }
            solver = Object.Instantiate(source);
            clear = solver.FindKernel("ClearField");
            advance = solver.FindKernel("Advance");
            resolve = solver.FindKernel("Resolve");
            contacts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, strikes.Length, 4 * sizeof(float));
            contacts.SetData(strikes);
            solver.SetBuffer(advance, "_Contacts", contacts);
            solver.SetTexture(advance, "_Banks", banks);
            solver.SetTexture(resolve, Target, fields[2]);
            solver.SetVector("_Grid", new Vector4(1f / Width, 1f / Height, Width / 20f, 1f / Hz));
            if (!ValleyScene.PrimeEffects) return;
            // Run all three Metal kernels once during setup. Two hitches in
            // the first sample coincided with fracture and initial contact.
            // Do not publish the dummy field to either gameplay camera.
            solver.SetTexture(clear, Target, fields[0]);
            solver.Dispatch(clear, Width / 8, Height / 8, 1);
            solver.SetVector(Range, Vector4.zero);
            solver.SetTexture(advance, Source, fields[0]);
            solver.SetTexture(advance, Target, fields[1]);
            solver.Dispatch(advance, Width / 8, Height / 8, 1);
            solver.SetTexture(resolve, Source, fields[1]);
            solver.SetFloat("_Envelope", 0);
            solver.Dispatch(resolve, Width / 8, Height / 8, 1);
        }

        // Integrate narrow girders, wider deck edges and the rolling plate
        // separately. Weight each sample by the length of rail it represents.
        private Vector4[] Schedule(ValleyFall fall)
        {
            var hits = new List<(int tick, Vector4 stamp)>();
            void Hit(ValleyFall.Track track, Vector3 local, float radius, float weight)
            {
                if (!track.TryEntry(local, out ValleyFall.Entry entry)) return;
                int at = Mathf.CeilToInt(entry.Time * Hz);
                if (at >= End) return;
                float strength = weight * Mathf.Clamp(entry.Speed / 7f, .18f, 1.32f);
                hits.Add((at, new Vector4(entry.Point.x, entry.Point.z, 1 / (radius * radius), strength)));
                offsets[at + 1]++;
            }
            foreach (ValleyFall.Track track in fall.Tracks)
            {
                if (track.Kind != ValleyFall.Part.Deck)
                {
                    Hit(track, Vector3.zero, .16f, .31f);
                    continue;
                }
                for (int i = 0; i <= 16; i++)
                {
                    float x = Mathf.Lerp(-1.93f, 1.93f, i / 16f);
                    float weight = i == 0 || i == 16 ? .5f : 1;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Hit(track, new Vector3(x, -1.52f, side * 5.11f), .30f, .32f * weight);
                        Hit(track, new Vector3(x, -.17f, side * 4.81f), .43f, .25f * weight);
                    }
                    if ((i & 1) != 0) continue;
                    for (int row = -3; row <= 3; row++)
                        Hit(track, new Vector3(x, -.17f, row * 1.2f), .62f, .105f * weight);
                }
            }
            hits.Sort((a, b) => a.tick.CompareTo(b.tick));
            for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
            var stamps = new Vector4[hits.Count];
            for (int i = 0; i < hits.Count; i++) stamps[i] = hits[i].stamp;
            return stamps;
        }

        public void Present(float observedAge)
        {
            // Ridge normally never receives a Rescue collapse. Attempt the same
            // setup once on first use, including the unsupported-device fallback.
            if (observedAge >= 0 && pendingBanks is { } banks)
            {
                pendingBanks = null;
                Prepare(banks);
            }
            if (solver == null) return;
            int goal = Mathf.FloorToInt(observedAge * Hz);
            if (goal < firstTick || goal >= End)
            {
                if (tick >= 0) Publish(false);
                tick = -1;
                return;
            }
            if (tick == goal) return;
            bool starting = tick < 0;
            if (starting || goal < tick)
            {
                tick = firstTick - 1;
                solver.SetTexture(clear, Target, fields[tick & 1]);
                solver.Dispatch(clear, Width / 8, Height / 8, 1);
            }
            while (tick < goal)
            {
                tick++;
                solver.SetVector(Range, new Vector4(offsets[tick], offsets[tick + 1], 0, 0));
                solver.SetTexture(advance, Source, fields[(tick - 1) & 1]);
                solver.SetTexture(advance, Target, fields[tick & 1]);
                solver.Dispatch(advance, Width / 8, Height / 8, 1);
            }
            solver.SetFloat("_Envelope", Mathf.SmoothStep(0, 1, (End - tick) / (1.5f * Hz)));
            solver.SetTexture(resolve, Source, fields[tick & 1]);
            solver.Dispatch(resolve, Width / 8, Height / 8, 1);
            if (starting) Publish(true);
        }

        private void Publish(bool active)
        {
            Shader.SetGlobalTexture(Wake, active ? (Texture)fields[2] : flat);
            Shader.SetGlobalFloat(WakeOn, active ? 1 : 0);
        }

        private static void Retire(Object asset)
        {
            if (Application.isPlaying) Object.Destroy(asset);
            else Object.DestroyImmediate(asset);
        }

        private void ReleaseSolver()
        {
            contacts?.Dispose();
            contacts = null;
            if (solver != null) Retire(solver);
            solver = null;
            foreach (RenderTexture field in fields)
            {
                if (!field) continue;
                field.Release();
                Retire(field);
            }
            Array.Clear(fields, 0, fields.Length);
        }

        public void Dispose()
        {
            pendingBanks = null;
            Texture current = Shader.GetGlobalTexture(Wake);
            if (current == flat || (fields[2] != null && current == fields[2]))
            {
                Shader.SetGlobalFloat(WakeOn, 0);
                Shader.SetGlobalTexture(Wake, null);
            }
            ReleaseSolver();
            Retire(flat);
        }
    }
}
