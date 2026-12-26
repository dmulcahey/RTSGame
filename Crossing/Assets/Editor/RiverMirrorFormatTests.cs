#nullable enable
using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Use VerifyPrecreatedTarget for the reference alone. Verify also requires packed format support.
    // Readback waits are confined to this isolated correctness check.
    public static class RiverMirrorFormatTests
    {
        private static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        private static void RequireMetal()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal || !SystemInfo.supportsAsyncGPUReadback)
                throw new NotSupportedException("River comparison requires Metal graphics and readback.");
        }

        private static Color[] Row(RenderTexture target, int level = 0)
        {
            int width = Math.Max(1, target.width >> level);
            var request = AsyncGPUReadback.Request(target, level, 0, width, 0, 1, 0, 1,
                GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            Require(!request.hasError, $"River readback failed at level {level}.");
            return request.GetData<Color>().ToArray();
        }

        private static void Fill(RenderTexture target, Func<int, Color> value)
        {
            var source = new Texture2D(target.width, 1, TextureFormat.RGBAFloat, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var previous = RenderTexture.active;
            try
            {
                var pixels = new Color[target.width];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = value(i);
                source.SetPixels(pixels);
                source.Apply(false);
                Graphics.Blit(source, target);
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(source); }
        }

        private static void CheckRange(RenderTexture target, bool packed)
        {
            const int count = 512;
            Fill(target, x => x < count ? Color.white * (x / 16384f)
                : x == count ? new Color(-2, -1, -.5f) : new Color(5, 64, 1024));
            var pixels = Row(target);
            var maxError = Vector3.zero;
            var steps = Vector3Int.one;
            for (int x = 0; x < count; x++)
            for (int c = 0; c < 3; c++)
            {
                float v = pixels[x][c], expected = x / 16384f;
                Require(v >= (x == 0 ? 0 : pixels[x-1][c]), "Dark ramp reversed.");
                if (x > 0 && v != pixels[x-1][c]) steps[c]++;
                maxError[c] = Math.Max(maxError[c], Math.Abs(v - expected));
                // Allow one representable step in the coarsest interval below 1/32.
                Require(maxError[c] <= (packed ? (c == 2 ? 1/2048f : 1/4096f) : 1/65536f),
                    $"Dark ramp changed at {x}, channel {c}, observed {v}.");
            }
            var negative = pixels[count];
            var bright = pixels[count+1];
            Require(negative.r == (packed ? 0 : -2) && negative.g == (packed ? 0 : -1)
                && negative.b == (packed ? 0 : -.5f), "Unexpected signed range.");
            Require(bright.r == 5 && bright.g == 64 && bright.b == 1024, "Lost HDR highlight.");
            Debug.Log($"RIVER RANGE packed={packed} steps={steps} maxError={maxError.ToString("G9")} " +
                $"negative={negative} bright={bright}");
        }

        private static void CheckMips(RenderTexture target, int gain)
        {
            // A solid fill would also pass with point sampling. Every level after
            // level zero must average alternating columns and lose the previous fill.
            Fill(target, x => (x & 1) == 0 ? Color.black : new Color(2, 4, 8) * gain);
            var baseRow = Row(target);
            Require(baseRow[0].r == 0 && baseRow[1].r == 2 * gain, "Source stripe changed.");
            for (int level = 1; level < target.mipmapCount; level++)
            foreach (var pixel in Row(target, level))
                Require(pixel.r == gain && pixel.g == 2 * gain && pixel.b == 4 * gain,
                    $"Stale or missing mip {level} at gain {gain}, saw {pixel}.");

            // First pixel over the dark stripe at LOD 0.5. A nearest-level
            // sampler returns either 0 or 1 instead of mixing both levels.
            var previous = RenderTexture.active;
            var sample = RenderTexture.GetTemporary(2, 2, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            try
            {
                float step = Mathf.Sqrt(2);
                Graphics.Blit(target, sample, new Vector2(2*step/target.width, 2*step/target.height),
                    new Vector2((.5f-.5f*step)/target.width, 0));
                var value = Row(sample)[0].r / gain;
                Require(value > .25f && value < .75f, $"Fractional mip filtering failed at {value}.");
                Debug.Log($"RIVER FILTER level=0.5 fraction={value}");
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(sample); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyProjectedView()
        {
            // Basin reflection, oblique row 2 and view column 1. The products
            // rounded separately yield the adjacent lower float on ARM64.
            var projection = Matrix4x4.identity;
            projection.SetRow(2, new Vector4(0, -1.94651389f, -.692078829f, -1906.66797f));
            var view = Matrix4x4.identity;
            view.SetColumn(1, new Vector4(0, -.754709601f, -.656059086f, 0));
            static float Round(double n) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits((float)n));
            float early = Round((double)projection.m21 * view.m11) + Round((double)projection.m22 * view.m21);
            Require(BitConverter.SingleToInt32Bits(early) == 0x3ff6280d, "Lost projection rounding control.");
            Matrix4x4 result = RiverMirror.ProjectedView(projection, view);
            Require(BitConverter.SingleToInt32Bits(result.m21) == 0x3ff6280e &&
                result.m11 == view.m11 && result.m22 == projection.m22 && result.m23 == projection.m23 &&
                result.m33 == 1, "Reflected view lost precision or changed composition order.");
        }

        // One isolated -batchmode -force-metal -executeMethod for the joined
        // revision. Leave packed HDR and the live Rescue collapse to their controls.
        public static void VerifyTargetLifetimes()
        {
            VerifyProjectedView();
            VerifyDeferredTargets();
            VerifyPrecreatedTarget();
            ValleyCompositeTests.VerifyGraphics();
            Debug.Log("PASS river and public survey target lifetimes.");
        }

        // The mirror must not attenuate a second eye-to-river segment. Exercise
        // both prepared lenses and the production HLSL on Metal. A captured
        // player still has to verify the material, visibility and final blend.
        private static void VerifyReflectedAir(Camera command,Camera close,RiverMirror companion)
        {
            var probe = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Editor/RiverAirTest.compute");
            if (!probe || !probe.HasKernel("Probe")) throw new InvalidOperationException("Missing reflected air probe.");
            int kernel = probe.FindKernel("Probe");
            using var sample = new ComputeBuffer(1,2*sizeof(float));
            var result = new Vector2[1];
            probe.SetBuffer(kernel,"_AirSample",sample);
            int id = RiverMirror.AirBinding.Id;
            var previous = Shader.GetGlobalVector(id);
            var eye = Shader.GetGlobalVector("_RiverEyeA");
            var texture = Shader.GetGlobalTexture("_RiverViewA");
            var projection = Shader.GetGlobalMatrix("_RiverProjectionA");
            var survey = new GameObject("Survey camera at reflected eye").AddComponent<Camera>();
            survey.enabled = false;
            using var primary = new RiverMirror(command,"A",wideRiver:true);
            var air = new RiverMirror.AirBinding(primary,companion);
            // Independently convert the surveyed millimetres. A stale Unity
            // constant would otherwise change the mirror and its own oracle.
            const float plane = RidgeCoast.Water / 1000f;
            void Bound(Camera? camera)
            {
                Vector4 expected = Vector4.zero;
                if (camera != null)
                {
                    Vector3 p = camera.transform.position;
                    expected = new Vector4(p.x,p.y,p.z,plane);
                }
                Require(Shader.GetGlobalVector(id).Equals(expected),"Wrong mirror camera or water plane.");
            }
            float Column(Camera camera,Vector3 hit,bool reflected)
            {
                Vector3 p = camera.transform.position;
                probe.SetVector(id,Shader.GetGlobalVector(id));
                probe.SetVector("_AirEye",p);
                probe.SetVector("_AirHit",hit);
                probe.Dispatch(kernel,1,1,1);
                sample.GetData(result);
                // Intersect a ray from the hit toward the virtual lens, then
                // measure to the intersection independently of the shader.
                Vector3 first = p;
                if (reflected)
                {
                    var ray = new Ray(hit,p-hit);
                    if (hit.y <= plane) first = hit;
                    else if (new Plane(Vector3.up,-plane).Raycast(ray,out float t)) first = ray.GetPoint(t);
                    else throw new InvalidOperationException("Expected a reflected ray crossing.");
                }
                float expected = Vector3.Distance(hit,first);
                Require(Mathf.Abs(result[0].x-expected) <= .0001f + expected*2e-6f &&
                    Mathf.Abs(result[0].y-Mathf.Max(0,first.y)) < .0001f,
                    $"Wrong air segment. Expected {expected} m from {first.y}, got {result[0]}.");
                return result[0].x;
            }
            try
            {
                Shader.SetGlobalVector(id,Vector4.zero);
                command.transform.position = new Vector3(1,plane+18,-45);
                command.transform.LookAt(Vector3.up*plane);
                command.cullingMask &= ViewRig.ViewerMask(true);
                command.enabled = true;
                primary.Prepare();
                Camera a = primary.Lens, b = companion.Lens;
                survey.transform.position = a.transform.position;
                Vector3 shore = new Vector3(0,plane,80), summit = new Vector3(4,plane+12,120);
                air.Begin(command);
                Bound(null);
                Column(command,shore,false);
                air.End(command);
                air.Begin(a);
                Bound(a);
                Require(Column(a,shore,true) == 0,"A contact reflected through air twice.");
                Column(a,shore-Vector3.up*.01f,true);
                Column(a,summit,true);
                Column(a,new Vector3(0,plane+1f/1024,3500),true);
                Column(a,new Vector3(0,a.transform.position.y,100),true);
                Column(b,summit,false); // A stale origin must not clip B.
                air.Begin(b);
                Bound(b);
                Column(b,summit,true);
                air.End(b);
                Bound(a);
                try
                {
                    air.Begin(survey);
                    try
                    {
                        Bound(null);
                        Require(Column(survey,shore,false) > 100,"Missing full-distance omission control.");
                        throw new OperationCanceledException("Injected survey failure.");
                    }
                    finally { air.End(survey); }
                }
                catch (OperationCanceledException) { Bound(a); }
                air.Begin(survey);
                command.transform.position += Vector3.right;
                air.End(survey);
                Bound(null); // Stale viewer after a nested capture.
                air.End(a);
                primary.Prepare();
                air.Begin(a);
                Bound(a);
                air.Clear(); // Aborted callback sequence or scene retirement.
                Bound(null);
                close.enabled = false;
                air.Begin(b);
                Bound(null);
                air.End(b);
                close.enabled = true;
                using (var replacement = new RiverMirror(close,"B",wideRiver:true))
                {
                    replacement.Prepare();
                    air.Begin(b);
                    Bound(null); // Same eye, different owner of the published return.
                    air.End(b);
                }
                companion.Prepare();
                air.Begin(b);
                Bound(b);
                air.End(b);
                Bound(null);
                Debug.Log("PASS mirrored air paths, stale ownership, nested survey and restoration.");
            }
            finally
            {
                air.Clear();
                command.enabled = false;
                close.enabled = true;
                Object.DestroyImmediate(survey.gameObject);
                Shader.SetGlobalVector(id,previous);
                Shader.SetGlobalVector("_RiverEyeA",eye);
                Shader.SetGlobalTexture("_RiverViewA",texture);
                Shader.SetGlobalMatrix("_RiverProjectionA",projection);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyDeferredTargets()
        {
            RequireMetal();
            var inset = ViewRig.CreateInset();
            var root = new GameObject("Inactive river lens");
            var lens = root.AddComponent<Camera>();
            var command = new GameObject("Command lens").AddComponent<Camera>();
            command.enabled = false;
            int eye = Shader.PropertyToID("_RiverEyeB"), view = Shader.PropertyToID("_RiverViewB");
            int projection = Shader.PropertyToID("_RiverProjectionB");
            int wake = Shader.PropertyToID("_ValleyWake"), active = Shader.PropertyToID("_ValleyWakeOn");
            var oldEye = Shader.GetGlobalVector(eye);
            var oldView = Shader.GetGlobalTexture(view);
            var oldProjection = Shader.GetGlobalMatrix(projection);
            var oldWake = Shader.GetGlobalTexture(wake);
            float oldActive = Shader.GetGlobalFloat(active);
            int Live(string prefix) => Array.FindAll(Resources.FindObjectsOfTypeAll<RenderTexture>(),
                t => t.name.StartsWith(prefix, StringComparison.Ordinal) && t.IsCreated()).Length;
            try
            {
                ViewRig.PrepareInset(command, lens, inset, true, false, false);
                Require(!lens.enabled && lens.targetTexture == null && !inset.IsCreated(),
                    "An inactive Ridge feed was allocated.");
                ViewRig.PrepareInset(command, lens, inset, true, true, false);
                Require(lens.targetTexture == inset && command.targetTexture == null && inset.IsCreated(),
                    "First follow failed to prepare its feed.");
                ViewRig.PrepareInset(command, lens, inset, true, true, true);
                Require(command.targetTexture == inset && lens.targetTexture == null,
                    "Swapping views retained a second feed writer.");
                ViewRig.PrepareInset(command, lens, inset, true, false, false);
                Require(command.targetTexture == null && lens.targetTexture == null,
                    "The retired feed retained a writer.");
                inset.Release();
                ViewRig.PrepareInset(command, lens, inset, false, false, false);
                Require(lens.targetTexture == inset && inset.IsCreated(),
                    "Rescue no longer primes its feed.");
                lens.targetTexture = null;

                using (var rescue = new RiverMirror(lens, "B"))
                    Require(rescue.Lens.targetTexture != null, "Rescue lost its companion mirror.");
                using (var primary = new RiverMirror(command, "A", wideRiver: true))
                    Require(primary.Lens.targetTexture != null, "The adaptive controller lost mirror A before first use.");
                int companions = Live("Reflected radiance B");
                using (var mirror = new RiverMirror(lens, "B", wideRiver: true))
                {
                    mirror.Prepare();
                    Require(!mirror.Lens.enabled && mirror.Lens.targetTexture == null &&
                        Live("Reflected radiance B") == companions, "An inactive Ridge mirror was bound or allocated.");
                    lens.transform.position = new Vector3(0, 5, -8);
                    lens.transform.LookAt(Vector3.up * ValleyFall.Water);
                    lens.cullingMask &= ViewRig.ViewerMask(true) & ~(1 << 4);
                    lens.enabled = true;
                    mirror.Prepare();
                    Require(!mirror.WaterInView && mirror.Lens.targetTexture == null &&
                        Live("Reflected radiance B") == companions, "A dry lens acquired a reflection.");
                    lens.cullingMask |= 1 << 4;
                    mirror.Prepare();
                    var target = mirror.Lens.targetTexture ?? throw new InvalidOperationException("No mirror target at first use.");
                    Require(mirror.Lens.enabled && target.IsCreated() && Shader.GetGlobalTexture(view) == target,
                        "First use failed to bind the reflected target.");
                    VerifyReflectedAir(command,lens,mirror);
                    Matrix4x4 published = Shader.GetGlobalMatrix(projection);
                    Matrix4x4 expected = RiverMirror.ProjectedView(mirror.Lens.projectionMatrix, mirror.Lens.worldToCameraMatrix);
                    for (int i = 0; i < 16; ++i)
                        Require(BitConverter.SingleToInt32Bits(published[i]) == BitConverter.SingleToInt32Bits(expected[i]),
                            $"Published river projection differs from the reflected lens at index {i}.");
                    Require(mirror.Lens.GetUniversalAdditionalCameraData().renderShadows &&
                        (mirror.Lens.cullingMask & (1 << RiverMirror.Return)) != 0 &&
                        (mirror.Lens.cullingMask & ((1 << RiverMirror.Landscape) | (1 << 4) | (1 << 5) |
                                                   (1 << RidgePlanting.SurveyLayer))) == 0,
                        "Mirror shadows, terrain or exclusion layers changed.");
                    mirror.Prepare();
                    Require(mirror.Lens.targetTexture == target, "The next pass replaced its target.");
                    mirror.Lens.targetTexture = null;
                    target.Release();
                    target.width = 960;
                    target.height = 540;
                    mirror.Prepare();
                    Require(mirror.Lens.targetTexture == target && target.IsCreated() && target.mipmapCount == 10 &&
                        Shader.GetGlobalTexture(view) == target, "The resized target was not restored.");
                    lens.enabled = false;
                }
                Require(Shader.GetGlobalTexture(view) == null && Shader.GetGlobalVector(eye) == Vector4.zero &&
                    Shader.GetGlobalMatrix(projection) == Matrix4x4.zero, "A retired reflection remained published.");
                lens.enabled = true;
                using (var replacement = new RiverMirror(lens, "B", wideRiver: true))
                {
                    using (var previous = new RiverMirror(lens, "B", wideRiver: true))
                    {
                        previous.Prepare();
                        replacement.Prepare();
                    }
                    Require(Shader.GetGlobalTexture(view) == replacement.Lens.targetTexture &&
                        Shader.GetGlobalVector(eye).w == 1, "Late unload invalidated the replacement mirror.");
                }
                lens.enabled = false;

                Require(Live("Reflected radiance B") == companions, "Unloaded mirror storage is still live.");
                int before = Live("Meridian wake ");
                using (var waves = new ValleyWaves(Texture2D.blackTexture, prepare: false))
                {
                    var flat = Shader.GetGlobalTexture(wake);
                    Require(flat && flat.width == 1 && flat.height == 1 && Shader.GetGlobalFloat(active) == 0,
                        "The first frame needs a bound, inactive wake.");
                    waves.Present(-1);
                    Require(Live("Meridian wake ") == before && Shader.GetGlobalTexture(wake) == flat,
                        "An inactive collapse initialized its solver.");
                }
                Require(Shader.GetGlobalTexture(wake) == null && Shader.GetGlobalFloat(active) == 0,
                    "A retired wake remained bound.");
                var retired = new ValleyWaves(Texture2D.blackTexture, prepare: false);
                using (var replacement = new ValleyWaves(Texture2D.blackTexture, prepare: false))
                {
                    var flat = Shader.GetGlobalTexture(wake);
                    retired.Dispose();
                    Require(flat && Shader.GetGlobalTexture(wake) == flat && Live("Meridian wake ") == before,
                        "Late unload invalidated the replacement wake.");
                }
                Debug.Log("PASS deferred river targets, mirror resize, replacement and unload.");
            }
            finally
            {
                Shader.SetGlobalVector(eye, oldEye);
                Shader.SetGlobalTexture(view, oldView);
                Shader.SetGlobalMatrix(projection, oldProjection);
                Shader.SetGlobalTexture(wake, oldWake);
                Shader.SetGlobalFloat(active, oldActive);
                command.targetTexture = lens.targetTexture = null;
                Object.DestroyImmediate(command.gameObject);
                inset.Release();
                Object.DestroyImmediate(inset);
                Object.DestroyImmediate(root);
            }
        }

        // Exercise the reference independently of packed format availability.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyPrecreatedTarget()
        {
            RequireMetal();
            var target = RiverMirror.Target("precreated", false);
            var state = new RiverMirror.TargetState();
            int reports = 0;
            string last = "";
            void Record(string message, string stack, LogType type)
            {
                if (!message.StartsWith("RIVER TARGET Reflected radiance precreated ", StringComparison.Ordinal)) return;
                reports++;
                last = message;
            }
            Application.logMessageReceived += Record;
            try
            {
                foreach (int width in new[] {1280, 960})
                {
                    target.Release();
                    target.width = width;
                    target.height = width * 9 / 16;
                    Require(target.Create(), "Could not precreate the mirror.");
                    Fill(target, _ => new Color(5, 2, 4));
                    int before = reports;
                    state.Ensure(target, false);
                    state.Ensure(target, false);
                    Require(reports == before + 1 && last.Contains($"packed=False format=R16G16B16A16_SFloat size={width}x{width*9/16} "),
                        "Existing mirror was not measured exactly once at its effective size.");
                    Require(Row(target)[0].r == 5, "Checking an existing mirror discarded its contents.");
                }
                // Same object and dimensions, wrong format. A size-only cache would accept it.
                target.Release();
                target.graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
                Require(target.Create(), "Could not create the substituted mirror.");
                bool rejected = false;
                try { state.Ensure(target, false); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && reports == 2 && target.IsCreated(), "Substituted mirror passed or was reallocated.");
            }
            finally
            {
                Application.logMessageReceived -= Record;
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void Verify()
        {
            RequireMetal();
            var depth = GraphicsFormat.None;
            foreach (bool packed in new[] {false, true})
            {
                var target = RiverMirror.Target("test", packed);
                var state = new RiverMirror.TargetState();
                try
                {
                    Require(target.width == 1280 && target.height == 720 && !target.IsCreated(), "Changed initial size or lifetime.");
                    int gain = 1;
                    foreach (int width in new[] {1280, 1120, 960, 1280})
                    {
                        target.Release();
                        target.width = width;
                        target.height = width * 9 / 16;
                        state.Ensure(target, packed);
                        if (depth == GraphicsFormat.None) depth = target.depthStencilFormat;
                        Require(target.depthStencilFormat == depth && depth != GraphicsFormat.None &&
                            target.antiAliasing == 1 && !target.sRGB && target.wrapMode == TextureWrapMode.Clamp &&
                            target.filterMode == FilterMode.Trilinear && target.useMipMap && target.autoGenerateMips &&
                            target.mipmapCount == (width < 1024 ? 10 : 11) && target.graphicsFormat ==
                            (packed ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R16G16B16A16_SFloat),
                            "River descriptor changed on resize.");
                        CheckRange(target, packed);
                        CheckMips(target, gain);
                        gain *= 2;
                    }
                    if (packed)
                    {
                        target.Release();
                        target.autoGenerateMips = false;
                        try { state.Ensure(target, true); }
                        catch (InvalidOperationException) when (!target.IsCreated()) { continue; }
                        throw new InvalidOperationException("Packed mirror accepted stale mips.");
                    }
                }
                finally { target.Release(); Object.DestroyImmediate(target); }
            }
            Debug.Log("RIVER VERIFY passed control, packed, mip refresh, recovery and stale-mip rejection.");
        }
    }
}
