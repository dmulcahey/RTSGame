#nullable enable
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace Crossing
{
    internal sealed class ViewRig
    {
        // The desktop URP asset uses 64-bit HDR. URP inherits an offscreen
        // texture's format even for lighting *before* its SDR tone map.
        internal const GraphicsFormat SceneFormat = GraphicsFormat.R16G16B16A16_SFloat;
        internal static RenderTexture DisplayCopy(RenderTexture texture)
        {
            var previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            var display = RenderTexture.GetTemporary(texture.width, texture.height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                // Convert only the finished image to display sRGB, never the lighting input.
                GL.sRGBWrite = display.sRGB;
                Graphics.Blit(texture, display);
                return display;
            }
            catch { RenderTexture.ReleaseTemporary(display); throw; }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
        }

        internal static Texture2D ReadDisplay(RenderTexture display)
        {
            var previous = RenderTexture.active;
            var frame = new Texture2D(display.width, display.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = display;
                frame.ReadPixels(new Rect(0, 0, display.width, display.height), 0, 0, false);
                frame.Apply(false);
                return frame;
            }
            catch { UnityEngine.Object.Destroy(frame); throw; }
            finally { RenderTexture.active = previous; }
        }

        public readonly Camera Tactical, Close;
        internal Camera DeckMirror => commandMirror.Lens;
        public readonly RenderTexture Inset;
        public readonly Material Feed = new Material(Resources.Load<Shader>("Feed"));
        public bool Follow { get; private set; }
        public bool Swapped { get; private set; }
        public bool Quality { get; private set; }
        public bool Channel { get; private set; }
        public float Distance { get; private set; }
        public Vector3 Centre { get; private set; }
        public int InsetFrames { get; private set; }
        private Vector3 aim;
        private float zoom, yaw, heading = 90;
        private float relayFraming, relayVelocity;
        private static readonly Vector3 Relay = new Vector3(Drill.RelayX, 0, Drill.RelayZ) * .001f;
        private double nextInset;
        private bool cut;
        private readonly Volume lens;
        private readonly Tonemapping tone;
        private readonly RiverMirror commandMirror, closeMirror;
        private readonly RiverMirror.AirBinding mirrorAir;
        private readonly WaterDepth? waterDepth;
        private DepthOfField? depthOfField;
        private readonly ScreenSpaceAmbientOcclusionVolumeOverride? occlusion;

        private readonly ValleyScene valley;
        // Grants may cover the entire mobile roster. Sites occlude the view
        // but never open a hole. The GPU reads the same unit-depth circles.
        private readonly Vector4[] apertures = new Vector4[RidgeCapacity.Render.Apertures];
        private readonly ApertureIndex apertureIndex = new();
        private int apertureDepth;
        private static readonly int ApertureCount = Shader.PropertyToID("_RidgeApertureCount");
        private static readonly int ApertureData = Shader.PropertyToID("_RidgeApertures");
        private static readonly int PlantCut = Shader.PropertyToID("_RidgePlantAperture");
        private static readonly int PlantClearance = Shader.PropertyToID("_RidgePlantClearance");
        private Vector4 plantClearance;

        // One small uniform block for the nearest ground crew. This is a
        // screen-detail budget, independent of roster and selection sizes.
        internal const int CrewLimit=8;
        private static readonly int PlantCrew=Shader.PropertyToID("_RidgePlantCrew");
        private static readonly int PlantBounds=Shader.PropertyToID("_RidgePlantBounds");
        private static readonly int PlantCount=Shader.PropertyToID("_RidgePlantCount");
        private static readonly Vector4[] EmptyCrew=new Vector4[CrewLimit];
        private Vector4[]? plantCrew;
        private Vector4 crewBounds;
        internal int CrewCount { get; set; }

        internal void PublishCrew(Vector4[] windows,int count)
        {
            if(windows.Length!=CrewLimit || count<1 || count>CrewLimit)
                throw new System.ArgumentOutOfRangeException(nameof(count));
            var bounds=new Vector4(float.PositiveInfinity,float.PositiveInfinity,
                float.NegativeInfinity,float.NegativeInfinity);
            for(int i=0;i<count;i++)
            {
                var p=windows[i];
                // Include the feather and the maximum near-lens widening.
                float extent=2.1f*p.w;
                bounds.x=Mathf.Min(bounds.x,p.x-extent);
                bounds.y=Mathf.Min(bounds.y,p.y-extent);
                bounds.z=Mathf.Max(bounds.z,p.x+extent);
                bounds.w=Mathf.Max(bounds.w,p.y+extent);
            }
            System.Array.Clear(windows,count,CrewLimit-count);
            plantCrew=windows;
            crewBounds=bounds;
            CrewCount=count;
        }

        internal Vector4 PlantAperture { get; set; }
        internal int Apertures { get; set; }
        internal void OpenAperture(float x,float y,float near,float radius)
        {
            if(Apertures>=apertures.Length)
                throw new System.InvalidOperationException("Selection exceeds the installed aperture profile.");
            apertures[Apertures++]=new Vector4(x,y,near,radius*radius);
        }

        internal bool ThroughAperture(Vector3 hit)
        {
            for(int i=0;i<Apertures;i++)
                if(RidgeSelection.InAperture(hit,apertures[i])) return true;
            return false;
        }

        internal void SaveApertures(System.Collections.Generic.List<Vector4> destination)
        {
            for(int i=0;i<Apertures;i++) destination.Add(apertures[i]);
        }

        // As with RidgeFootingCuts, use full-precision point loads without a
        // constant-buffer size limit or a buffer binding on inactive lenses.
        // A pre-order tree lets fragments skip whole groups of circles.
        internal sealed class ApertureIndex : System.IDisposable
        {
            internal const int Leaf = 8;
            private Texture2D? map;
            private int count, written;

            internal static int Storage(int length)
            {
                if (length < 1 || length > RidgeCapacity.Render.Apertures)
                    throw new System.ArgumentOutOfRangeException(nameof(length));
                // Each split leaves at least half a leaf on each side.
                // L leaves have L-1 branches. Every node takes two texels.
                int leaves = length <= Leaf ? 1 : length / (Leaf / 2);
                int texels = checked(length + 2 * (2 * leaves - 1));
                if (texels > 1 << 24)
                    throw new System.InvalidOperationException("Inexact aperture texture offsets.");
                return texels;
            }

            internal static int Pack(System.Span<Vector4> circles,System.Span<Vector4> data)
            {
                if (data.Length < Storage(circles.Length))
                    throw new System.ArgumentException("Insufficient aperture texture storage.",nameof(data));
                return Write(circles,data,0);
            }

            private static int Write(System.Span<Vector4> circles,System.Span<Vector4> data,int node)
            {
                Vector4 lo = circles[0], hi = lo;
                for (int i=1;i<circles.Length;i++)
                {
                    lo = Vector4.Min(lo,circles[i]);
                    hi = Vector4.Max(hi,circles[i]);
                }
                data[node] = new Vector4(lo.x,lo.y,hi.x,hi.y);
                int next = node + 2;
                bool leaf = circles.Length <= Leaf;
                if (leaf)
                {
                    circles.CopyTo(data.Slice(next));
                    next += circles.Length;
                }
                else
                {
                    // Split the longer centre axis. A highly skewed group
                    // falls back to a balanced split, bounding recursion even
                    // when every actor projects to exactly the same pixel.
                    int axis = hi.x-lo.x >= hi.y-lo.y ? 0 : 1;
                    float middle = (lo[axis]+hi[axis])*.5f;
                    int split = 0;
                    for (int i=0;i<circles.Length;i++)
                    {
                        if (circles[i][axis] >= middle) continue;
                        Vector4 item = circles[i];
                        circles[i] = circles[split];
                        circles[split++] = item;
                    }
                    int minimum = Mathf.Max(Leaf/2,circles.Length/4);
                    if (split < minimum || circles.Length-split < minimum) split = circles.Length/2;
                    next = Write(circles.Slice(0,split),data,next);
                    next = Write(circles.Slice(split),data,next);
                }
                // Maximum near depth and squared radius, first texel after
                // the subtree, and number of inline circles (zero on branches).
                data[node+1] = new Vector4(hi.z,hi.w,next,leaf ? circles.Length : 0);
                return next;
            }

            internal void Upload(Vector4[] circles,int length)
            {
                int required = Storage(length);
                if (map == null || map.width*map.height < required)
                {
                    Dispose();
                    int width = Mathf.NextPowerOfTwo(Mathf.CeilToInt(Mathf.Sqrt(required)));
                    int height = Mathf.NextPowerOfTwo((required+width-1)/width);
                    map = new Texture2D(width,height,TextureFormat.RGBAFloat,false,true)
                    {
                        name = "Command apertures", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                    };
                }
                var pixels = map.GetRawTextureData<Vector4>().AsSpan();
                int used = Pack(new System.Span<Vector4>(circles,0,length),pixels);
                if (used < written) pixels.Slice(used,written-used).Clear();
                written = used;
                map.Apply(false,false);
                count = length;
            }

            internal void Bind()
            {
                Shader.SetGlobalTexture(ApertureData,map);
                Shader.SetGlobalInteger(ApertureCount,count);
            }

            internal void Unbind()
            {
                if (map == null || Shader.GetGlobalTexture(ApertureData) != map) return;
                Shader.SetGlobalInteger(ApertureCount,0);
                Shader.SetGlobalTexture(ApertureData,null);
            }

            public void Dispose()
            {
                if (map == null) return;
                Unbind();
                if (Application.isPlaying) Object.Destroy(map);
                else Object.DestroyImmediate(map);
                map = null;
                count = written = 0;
            }
        }

        // URP updates the volume stack immediately after beginCameraRendering.
        // Only the presenting lens can emit an HDR signal. The other lens,
        // mirrors and Watch retain linear lighting and no display transfer.
        private void BeginRendering(ScriptableRenderContext context, Camera camera)
        {
            if ((camera == Tactical || camera == Close) && camera.targetTexture == null)
                ConfigureOutput(tone, RidgeDisplay.Active, RidgeDisplay.PaperWhite,
                    RidgeDisplay.MinLuminance, RidgeDisplay.MaxLuminance);
            BeginApertures(context,camera);
            try { mirrorAir.Begin(camera); }
            catch { EndApertures(context,camera); throw; }
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private bool witnessedOcclusion;
#endif
        private void EndRendering(ScriptableRenderContext context,Camera camera)
        {
            try { mirrorAir.End(camera); }
            finally { EndApertures(context,camera); }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (!witnessedOcclusion && camera == Tactical && valley.WideRiver && Quality)
            {
                witnessedOcclusion = true;
                var ao = VolumeManager.instance.stack.GetComponent<ScreenSpaceAmbientOcclusionVolumeOverride>();
                int prepared = 0;
                foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                {
                    if (material && material.shader && material.shader.name == "Hidden/Universal Render Pipeline/ScreenSpaceAmbientOcclusion"
                        && material.IsKeywordEnabled("_GTAO_MODE") && material.IsKeywordEnabled("_SAMPLE_COUNT_MEDIUM")
                        && material.IsKeywordEnabled("_INTERLEAVED_GRADIENT") && material.IsKeywordEnabled("_SOURCE_DEPTH_NORMALS")) prepared++;
                }
                if (ao == null) Debug.Log("RIDGE_CONTACT missing active volume");
                else Debug.Log(System.FormattableString.Invariant($"RIDGE_CONTACT frame={Time.frameCount} mode={ao.mode} active={ao.IsActive()} prepared={prepared} samples={ao.sampleCount} method={ao.method} radius={ao.radius:R} floor={ao.minimumRadiusInPixels} intensity={ao.intensity:R} falloff={ao.falloffDistance:R} down={ao.downsample} after={ao.afterOpaque} compute={ao.useComputeShader} temporal={ao.temporalFilter} depth={ao.depthSampling}"));
            }
#endif
        }

        internal static void ConfigureOutput(Tonemapping grading, bool active, float paper, float low, float peak)
        {
            // URP divides by paper white. While a surface is switching, keep
            // the volume's own defaults for missing or contradictory metadata.
            bool range = active && low >= 0 && peak > low && !float.IsInfinity(peak);
            bool white = active && paper > 0 && !float.IsInfinity(paper)
                && (!range || (paper > low && paper <= peak));
            grading.detectPaperWhite.Override(white);
            grading.detectBrightnessLimits.Override(range);
            // ACES exposes only these three fixed output transforms. Use the
            // largest within the peak, falling back to its lowest preset.
            grading.acesPreset.Override(range && peak >= 4000 ? HDRACESPreset.ACES4000Nits :
                range && peak >= 2000 ? HDRACESPreset.ACES2000Nits : HDRACESPreset.ACES1000Nits);
        }

        private void BindApertures()
        {
            Shader.SetGlobalVector(PlantClearance,plantClearance);
            if(Apertures!=0) apertureIndex.Bind();
            if(PlantAperture.w>0) Shader.SetGlobalVector(PlantCut,PlantAperture);
            if(CrewCount>0)
            {
                Shader.SetGlobalVectorArray(PlantCrew,plantCrew!);
                Shader.SetGlobalVector(PlantBounds,crewBounds);
                Shader.SetGlobalInteger(PlantCount,CrewCount);
            }
        }

        private void UnbindApertures()
        {
            Shader.SetGlobalVector(PlantClearance,Vector4.zero);
            if(Apertures!=0) apertureIndex.Unbind();
            if(PlantAperture.w>0) Shader.SetGlobalVector(PlantCut,Vector4.zero);
            if(CrewCount>0)
            {
                Shader.SetGlobalInteger(PlantCount,0);
                Shader.SetGlobalVector(PlantBounds,Vector4.zero);
                Shader.SetGlobalVectorArray(PlantCrew,EmptyCrew);
            }
        }

        private void BeginApertures(ScriptableRenderContext context,Camera camera)
        {
            // A nested mirror or probe temporarily hides its caller's table.
            if (apertureDepth != 0)
            {
                if (apertureDepth++ == 1) UnbindApertures();
                return;
            }
            if(camera!=Tactical || (plantClearance.y<=0 && Apertures==0 && PlantAperture.w<=0 && CrewCount==0)) return;
            if(Apertures!=0) apertureIndex.Upload(apertures,Apertures);
            BindApertures();
            apertureDepth = 1;
        }

        private void EndApertures(ScriptableRenderContext context,Camera camera)
        {
            if (apertureDepth == 0) return;
            if (--apertureDepth == 0) UnbindApertures();
            else if (apertureDepth == 1) BindApertures();
        }

        // The two river mirrors inherit this exclusion from their source lens.
        internal static int ViewerMask(bool wideRiver) =>
            ~((1<<RidgePlanting.SurveyLayer) | (wideRiver ? 1<<RiverMirror.Return : 0));

        public ViewRig(Transform root, ValleyScene landscape, int renderer = -1)
        {
            valley = landscape;
            Camera Make(string name, float fov)
            {
                Camera camera = new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(root, false);
                camera.fieldOfView = fov;
                camera.nearClipPlane = .15f;
                camera.farClipPlane = FieldFar;
                camera.cullingMask &= ViewerMask(landscape.WideRiver);
                camera.clearFlags = CameraClearFlags.Skybox;
                var data = camera.GetUniversalAdditionalCameraData();
                if (renderer >= 0) data.SetRenderer(renderer);
                data.renderPostProcessing = true;
                data.allowHDROutput = true;
                data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                data.antialiasingQuality = AntialiasingQuality.High;
                camera.allowHDR = true;
                return camera;
            }
            Volume Layer(string name, int layer)
            {
                var volume = new GameObject(name).AddComponent<Volume>();
                volume.transform.SetParent(root, false);
                volume.gameObject.layer = layer;
                volume.isGlobal = true;
                volume.priority = layer + 1;
                volume.sharedProfile = Resources.Load<VolumeProfile>(name);
                if (!volume.sharedProfile) throw new System.InvalidOperationException("Missing volume " + name);
                return volume;
            }
            var lighting = Layer("RiverLight", 0);
            if (!lighting.profile.TryGet(out tone) || !tone.active || tone.mode.value != TonemappingMode.ACES)
                throw new System.InvalidOperationException("RiverLight requires its ACES grade.");
            lighting.profile.TryGet(out occlusion);
            lens = Layer("FieldLens", 24);
            lens.profile.TryGet(out depthOfField);
            if (landscape.WideRiver)
            {
                // Both profiles are instance copies. Keep the established radii,
                // near fade, quality switch and after-opaque composition. Raster
                // GTAO uses the actual terrain and walker normal passes without
                // retaining another frame's depth, motion, colour or visibility.
                if (occlusion == null || !lens.profile.TryGet(out deckOcclusion) || deckOcclusion == null)
                    throw new System.InvalidOperationException("Both Ridge lenses require a contact profile.");
                occlusion.mode = deckOcclusion.mode = ScreenSpaceAmbientOcclusionMode.GTAO;
                // Track the physical contact radius down to the smallest
                // permitted footprint. The default screen floor extends a
                // half-metre horizon across metres of open deck at command.
                occlusion.minimumRadiusInPixels = deckOcclusion.minimumRadiusInPixels = 1;
                // Resolve the centre normal and depth at the same native
                // pixel. Half-size depth reads use a half-texel offset that
                // point-sampled normals do not share at thin silhouettes.
                occlusion.downsample = deckOcclusion.downsample = false;
            }
            Tactical = Make("Command", 39);
            Close = Make("Field camera", 33);
            Close.GetUniversalAdditionalCameraData().volumeLayerMask = 1 | (1 << 24);
            commandMirror = new RiverMirror(Tactical, "A",renderer,landscape.WideRiver);
            closeMirror = new RiverMirror(Close, "B",renderer,landscape.WideRiver);
            mirrorAir = new RiverMirror.AirBinding(commandMirror,closeMirror);
            RenderPipelineManager.beginCameraRendering += BeginRendering;
            RenderPipelineManager.endCameraRendering += EndRendering;
            if (landscape.WideRiver && GraphicsSettings.TryGetRenderPipelineSettings<UniversalRendererResources>(
                out var resources) && resources.copyDepthPS)
            {
                waterDepth = new WaterDepth(Tactical, resources.copyDepthPS);
                RenderPipelineManager.beginCameraRendering += RefreshWaterDepth;
            }
            Close.farClipPlane = 260;
            Inset = CreateInset();
            SetQuality(true);
            Track(false);
            Home();
        }

        private ColorAdjustments? exposure;
        private ScreenSpaceAmbientOcclusionVolumeOverride? deckOcclusion;
        private const float FieldFar = 4300;
        // The board can sit entirely beyond the original horizon on a quarter turn.
        // Every point projects at most its distance from the pivot along the
        // view axis, even mid-orbit or panned to a corner. Use public bounds only.
        internal static float CommandReach(float distance,Vector3 focus,RidgeMap? map,float boardHeight)
        {
            if (map==null) return FieldFar;
            float x=Mathf.Abs(focus.x)+map.Margin*.001f;
            float y=Mathf.Max(Mathf.Abs(focus.y-boardHeight),Mathf.Abs(focus.y-RidgeCoast.Water*.001f));
            float z=Mathf.Max(Mathf.Abs(focus.z-(map.MainY-map.Top)*.001f),
                Mathf.Abs(focus.z-(map.MainY-map.Bottom)*.001f));
            return Mathf.Max(FieldFar,distance+new Vector3(x,y,z).magnitude);
        }

        internal static Vector4 ForegroundCone(Camera lens,float distance,float closeWeight)
        {
            if (!(distance > 0)) return Vector4.zero;
            float clearance = Mathf.Min(6f, distance * .2f);
            float reach = Mathf.Min(32f, distance * Mathf.Lerp(.86f, .65f, closeWeight));
            float radius = Mathf.Tan(.5f * Mathf.Deg2Rad * lens.fieldOfView);
            return new Vector4(clearance * clearance, reach,
                radius * Mathf.Min(1.48f,lens.aspect), radius);
        }

        public void FrameDeck(float distance,Vector3 focus,RidgeMap? map,float boardHeight,bool tracking)
        {
            float far=CommandReach(distance,focus,map,boardHeight);
            if (Tactical.farClipPlane!=far) Tactical.farClipPlane=far;
            // Apply the original field lens to the single multiplayer camera.
            var data = Tactical.GetUniversalAdditionalCameraData();
            data.volumeLayerMask = 1 | (1 << 24);
            // Feather the existing close profile as the camera descends.
            // Brightness, AO and focus should not cut at one zoom threshold.
            const float lensRange = 11;
            lens.weight = Mathf.SmoothStep(0,1,Mathf.InverseLerp(lensRange,4,distance));
            // Branches crossing the middle of the view can be well beyond
            // the near plane. Work in the focus cone, retaining peripheral
            // canopy, branches at the point of interest and the full horizon.
            // Restrict the cut to the depth of a mature woodland stand.
            // Follow uses the actor-sized, depth-tested fade only. The
            // command overview can also clear a branch against the lens.
            plantClearance = tracking ? Vector4.zero : ForegroundCone(Tactical,distance,lens.weight);
            exposure ??= lens.profile.Add<ColorAdjustments>();
            exposure.postExposure.Override(-.055f);
            // The tactical radius is larger than the entire lunar machine.
            // Scale the neighbourhood down for its individual legs and feet.
            if (deckOcclusion == null) lens.profile.TryGet(out deckOcclusion);
            if (deckOcclusion != null)
            {
                deckOcclusion.radius = Mathf.Clamp(distance * .056f, .012f, .24f);
                deckOcclusion.intensity = Mathf.Lerp(1.08f, 1.55f, Mathf.InverseLerp(.3f, 3, distance));
            }
            if (depthOfField == null) return;
            depthOfField.gaussianStart.value = distance * 1.39f;
            float end = distance * 3.25f;
            if (valley.WideRiver && lens.weight > 0 && distance > 8)
            {
                // URP enables Gaussian at any positive weight. As the lens
                // fades, extend the blur interval to the far plane so the
                // default 10–30 m blur cannot cut out at the last step.
                // The volume stack multiplies this offset by lens.weight.
                float t = Mathf.InverseLerp(8,lensRange,distance);
                float reach = end * t * t / Mathf.Max(.001f,1-t);
                end += Mathf.Min(Tactical.farClipPlane,reach) / lens.weight;
            }
            depthOfField.gaussianEnd.value = end;
        }

        public void Reflect(bool deferBinding = false)
        {
            // A failed begin callback elsewhere in URP can omit the matching end.
            mirrorAir.Clear();
            commandMirror.Prepare(valley.FixedWater,valley.SurveyWater,deferBinding);
            closeMirror.Prepare(valley.FixedWater,valley.SurveyWater,deferBinding);
        }

        internal void PublishReflections()
        {
            commandMirror.Publish();
            closeMirror.Publish();
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        internal bool ReflectionReady => commandMirror.BindingReady && closeMirror.BindingReady;
#endif

        // The water reads opaque depth for refraction, then writes the wave
        // surface to the active depth attachment. Refresh URP's existing copy
        // for close focus only after both steps. Otherwise the sharp outline
        // of the submerged bed cuts through a blurred reflection.
        private sealed class WaterDepth : CopyDepthPass
        {
            private const string Label = "Ridge water focus";
            private readonly Camera owner;
            internal WaterDepth(Camera camera, Shader copy) : base(RenderPassEvent.BeforeRenderingPostProcessing,
                copy, customPassName: Label) => owner = camera;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                // Renderers are shared with reflections. Borrow only this lens's
                // current handles. URP declares the read, write and global bind.
                if (frame.Get<UniversalCameraData>().camera != owner) return;
                var targets = frame.Get<UniversalResourceData>();
                var from = targets.activeDepthTexture;
                var to = targets.cameraDepthTexture;
                if (from.IsValid() && to.IsValid() && from != to)
                    Render(graph, frame, to, from, true, Label);
            }
        }

        private void RefreshWaterDepth(ScriptableRenderContext context, Camera camera)
        {
            if (camera != Tactical || !commandMirror.WaterInView || !lens.isActiveAndEnabled ||
                lens.weight <= 0 || depthOfField == null || !depthOfField.active || !depthOfField.IsActive()) return;
            var data = camera.GetUniversalAdditionalCameraData();
            if (data.renderPostProcessing) data.scriptableRenderer.EnqueuePass(waterDepth);
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= BeginRendering;
            RenderPipelineManager.endCameraRendering -= EndRendering;
            mirrorAir.Clear();
            if(apertureDepth==1) UnbindApertures();
            apertureIndex.Dispose();
            RenderPipelineManager.beginCameraRendering -= RefreshWaterDepth;
            waterDepth?.Dispose();
            commandMirror.Dispose();
            closeMirror.Dispose();
            Tactical.enabled = Close.enabled = false;
            Tactical.targetTexture = Close.targetTexture = null;
            Inset.Release();
            Object.Destroy(Inset);
            Object.Destroy(Feed);
        }

        internal void CutHistory()
        {
            RidgeMetalHistory.Cut(Tactical);
            RidgeMetalHistory.Cut(Close);
            RidgeMetalHistory.Cut(commandMirror.Lens);
            RidgeMetalHistory.Cut(closeMirror.Lens);
        }

        public void SetQuality(bool high)
        {
            if (Quality != high) CutHistory();
            Quality = high;
            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            if (pipeline)
            {
                pipeline.msaaSampleCount = 1;
                pipeline.maxAdditionalLightsCount = 8;
                pipeline.shadowDistance = high ? 185 : 120;
            }
            Tactical.allowMSAA = Close.allowMSAA = false;
            Tactical.GetUniversalAdditionalCameraData().antialiasing = high
                ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.FastApproximateAntialiasing;
            lens.enabled = high;
            if (occlusion != null) occlusion.intensity = high ? 1.55f : 0;
        }

        internal static RenderTexture CreateInset() => new RenderTexture(640, 360, 24, SceneFormat)
            { name = "Independent field feed", antiAliasing = 1 };

        // Assigning a camera target can allocate it even while the camera is disabled.
        // Rescue primes the feed at startup. Ridge uses only the command lens.
        internal static void PrepareInset(Camera tactical, Camera close, RenderTexture inset,
            bool wideRiver, bool follow, bool swapped)
        {
            var target = wideRiver && !follow ? null : inset;
            if (target != null && !target.IsCreated() && !target.Create())
                throw new System.InvalidOperationException("Cannot create " + target.name);
            if (target != null && (target.graphicsFormat != SceneFormat || target.sRGB))
                throw new System.InvalidOperationException("Field feed must retain linear FP16 lighting.");
            // An unbound camera renders to the display. Disable the inactive
            // lens before detaching its feed, including before the first Present.
            if (target == null) close.enabled = false;
            tactical.targetTexture = swapped ? target : null;
            close.targetTexture = swapped ? null : target;
        }

        public void Track(bool follow, bool swap = false, bool newSubject = false)
        {
            cut = cut || !Follow || newSubject;
            Follow = follow;
            Swapped = follow && swap;
            PrepareInset(Tactical, Close, Inset, valley.WideRiver, Follow, Swapped);
            Tactical.depth = Swapped ? -1 : 0;
            Close.depth = Swapped ? 0 : -1;
            nextInset = 0;
        }

        public void Home()
        {
            Channel = false;
            yaw = -6;
            aim = Centre = new Vector3(-1, 0, 3);
            zoom = Distance = 98f * Mathf.Max(1, 1.7f * Screen.height / Screen.width);
        }

        public void Survey(Drill drill)
        {
            Channel = false;
            float minX = -52, maxZ = 33, minZ = -32;
            for (int i = 0; i < drill.Units.Length; i++)
            {
                ref Walker member = ref drill.Units[i];
                minX = Mathf.Min(minX, member.X * .001f);
                minZ = Mathf.Min(minZ, member.Z * .001f);
                maxZ = Mathf.Max(maxZ, member.Z * .001f);
            }
            float height = maxZ - minZ;
            yaw = 0;
            aim = Centre = new Vector3((minX + 60) / 2, 0, (minZ + maxZ) / 2 + .05f * height);
            zoom = Distance = Mathf.Max(120, Mathf.Max((60 - minX) * 1.28f, height * 2.17f));
        }

        public void Focus(Vector3 point, float distance)
        {
            if (Swapped) Track(true);
            Channel = false;
            aim = point;
            aim.y = 0;
            zoom = Mathf.Clamp(distance, 7f, 2800f);
        }

        public void Waterline()
        {
            if (Channel) { Home(); return; }
            if (Swapped) Track(true);
            Channel = true;
            yaw = -7;
            aim = Centre = new Vector3(0, -2.05f, -2.5f);
            zoom = Distance = 18;
        }

        public void Navigate(float scroll, Vector2 pan, float turn)
        {
            yaw += turn;
            if (Channel)
            {
                // Keep the viewpoint downstream of the deck, inside the banks.
                yaw = Mathf.Clamp(yaw, -12f, 12f);
                zoom = Mathf.Clamp(zoom * Mathf.Exp(-.15f * Mathf.Clamp(scroll, -1.25f, 1.25f)), 10, 24);
                aim.x = Mathf.Clamp(aim.x + pan.x * 9, -.9f, .9f);
                aim.y = Mathf.Clamp(aim.y + pan.y * 8, -2.72f, 3.5f);
                return;
            }
            // Trackpads can deliver an entire gesture in one update.
            zoom = Mathf.Clamp(zoom * Mathf.Exp(-Mathf.Clamp(scroll, -1.25f, 1.25f) * .15f), 7f, 2800f);
            aim += Quaternion.Euler(0, yaw, 0) * new Vector3(pan.x, 0, pan.y) * Distance;
            aim.x = Mathf.Clamp(aim.x, -840, 840);
            aim.z = Mathf.Clamp(aim.z, -840, 840);
        }

        public Vector3 Ground(Vector2 screen)
        {
            Ray ray = Tactical.ScreenPointToRay(screen);
            return valley.Ground(ray);
        }

        public void Present(in Walker w, Vector3 point, bool entering)
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, .1f);
            float factor = 1 - Mathf.Exp(-dt * 15);
            Centre = Vector3.Lerp(Centre, aim, factor);
            Distance = Mathf.Lerp(Distance, zoom, factor);
            float pitch = Mathf.Lerp(29, 53, Mathf.InverseLerp(7, 90, Distance)) + 24 * Mathf.InverseLerp(100, 240, Distance);
            if (Channel) pitch = 4.6f;
            Quaternion rot = Quaternion.Euler(pitch, yaw, 0);
            Tactical.transform.SetPositionAndRotation(Centre - rot * Vector3.forward * Distance, rot);
            Tactical.nearClipPlane = Mathf.Max(.15f, Distance * .022f);
            Tactical.enabled = !Swapped;
            Close.enabled = Swapped;
            if (!Follow) return;

            FrameSubject(w, point, entering, dt);
            cut = false;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now + .0005 < nextInset) return;
            if (nextInset < now - 1.0 / 30) nextInset = now;
            nextInset += 1.0 / 30;
            (Swapped ? Tactical : Close).enabled = true;
            InsetFrames++;
        }

        private void FrameSubject(in Walker member, Vector3 point, bool entering, float dt)
        {
            float bearing = Mathf.Atan2(member.FacingX, member.FacingZ) * Mathf.Rad2Deg;
            heading = cut ? bearing : Mathf.LerpAngle(heading, bearing, 1 - Mathf.Exp(-dt * 3));
            if (!member.Alive) point = new Vector3(member.X * .001f, -1, member.Z * .001f);

            // Reveal the entrance while the walker is still in sight. Its
            // final position is the threshold, so docking needs no camera cut.
            float arrival = member.State == Phase.Garrisoned ? 1 : entering && member.Alive
                ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(16, 5, Vector3.Distance(point, Relay))) : 0;
            if (cut)
            {
                relayFraming = arrival;
                relayVelocity = 0;
            }
            else relayFraming = Mathf.SmoothDamp(relayFraming, arrival, ref relayVelocity, .29f, 3, dt);

            Vector3 focus = Vector3.Lerp(point, Relay, relayFraming);
            Vector3 lead = Quaternion.Euler(0, heading, 0) * new Vector3(2.59f, 1.57f, 3.93f);
            // Keep the tracking lens between the railings as the convoy
            // passes the bridge jacks. An outside lane otherwise puts the
            // camera inside the southern tower for part of the crossing.
            float lane = Mathf.Abs(point.z - 26) < Mathf.Abs(point.z) ? 26 : 0;
            float fromRoad = Mathf.Abs(point.z - lane);
            if (fromRoad < 5 && Mathf.Abs(point.x) < 17)
            {
                float blend = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(10, 17, Mathf.Abs(point.x))) *
                              Mathf.SmoothStep(1, 0, Mathf.InverseLerp(4, 5, fromRoad));
                float eyeZ = point.z + lead.z - lane;
                float shift = (Mathf.Clamp(eyeZ, -4.48f, 4.48f) - eyeZ) * blend;
                lead.z += shift;
                lead.y += Mathf.Abs(shift) * .34f;
            }
            Vector3 offset = Vector3.Slerp(lead, new Vector3(-17.8f, 9.15f, -12.8f), relayFraming);
            // Walkers passing the building without entering still need
            // clearance between their lens and the wall.
            float clearance = (focus + offset - Relay).sqrMagnitude;
            if (clearance < 30)
                offset = Vector3.Lerp(offset, new Vector3(-3.9f, 3.55f, -4.7f), 1 - Mathf.InverseLerp(10, 30, clearance));
            Vector3 look = focus + Vector3.up * Mathf.Lerp(.63f, 3.34f, relayFraming);
            Vector3 eye = focus + offset;
            float surface = valley.SurfaceY(eye.x, eye.z);
            if (surface > 0) offset.y = Mathf.Max(offset.y, surface - focus.y + .65f);
            Close.transform.position = focus + offset;
            Close.transform.LookAt(look);
            if (depthOfField == null) return;
            depthOfField.gaussianStart.value = Mathf.Lerp(5.7f, 27, relayFraming);
            depthOfField.gaussianEnd.value = Mathf.Lerp(17f, 55, relayFraming);
        }
    }
}
