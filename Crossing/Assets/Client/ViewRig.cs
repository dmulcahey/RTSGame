#nullable enable
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace Crossing
{
    internal sealed class ViewRig
    {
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
        private readonly RiverMirror commandMirror, closeMirror;
        private readonly WaterDepth? waterDepth;
        private DepthOfField? depthOfField;
        private readonly ScreenSpaceAmbientOcclusionVolumeOverride? occlusion;

        private readonly ValleyScene valley;
        // The selection buffer and RidgeAperture.hlsl share one render limit.
        // Generation checks that it covers every controllable mobile.
        private readonly Vector4[] apertures = new Vector4[RidgeCapacity.Render.Apertures];
        private static readonly int ApertureCount = Shader.PropertyToID("_RidgeApertureCount");
        private static readonly int ApertureData = Shader.PropertyToID("_RidgeApertures");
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

        private void BeginApertures(ScriptableRenderContext context,Camera camera)
        {
            if(camera!=Tactical || Apertures==0) return;
            Shader.SetGlobalVectorArray(ApertureData,apertures);
            Shader.SetGlobalInteger(ApertureCount,Apertures);
        }

        private void EndApertures(ScriptableRenderContext context,Camera camera)
        {
            if(camera==Tactical && Apertures>0) Shader.SetGlobalInteger(ApertureCount,0);
        }

        public ViewRig(Transform root, ValleyScene landscape, int renderer = -1)
        {
            valley = landscape;
            Camera Make(string name, float fov)
            {
                Camera camera = new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(root, false);
                camera.fieldOfView = fov;
                camera.nearClipPlane = .15f;
                camera.farClipPlane = 4300;
                if (landscape.WideRiver) camera.cullingMask &= ~(1<<RiverMirror.Return);
                camera.clearFlags = CameraClearFlags.Skybox;
                var data = camera.GetUniversalAdditionalCameraData();
                if (renderer >= 0) data.SetRenderer(renderer);
                data.renderPostProcessing = true;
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
            lighting.profile.TryGet(out occlusion);
            lens = Layer("FieldLens", 24);
            lens.profile.TryGet(out depthOfField);
            Tactical = Make("Command", 39);
            Close = Make("Field camera", 33);
            Close.GetUniversalAdditionalCameraData().volumeLayerMask = 1 | (1 << 24);
            commandMirror = new RiverMirror(Tactical, "A",renderer,landscape.WideRiver);
            closeMirror = new RiverMirror(Close, "B",renderer,landscape.WideRiver);
            RenderPipelineManager.beginCameraRendering += BeginApertures;
            RenderPipelineManager.endCameraRendering += EndApertures;
            if (landscape.WideRiver && GraphicsSettings.TryGetRenderPipelineSettings<UniversalRendererResources>(
                out var resources) && resources.copyDepthPS)
            {
                waterDepth = new WaterDepth(resources.copyDepthPS);
                RenderPipelineManager.beginCameraRendering += RefreshWaterDepth;
            }
            Close.farClipPlane = 260;
            Inset = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32)
            { name = "Independent field feed", antiAliasing = 1 };
            Inset.Create();
            SetQuality(true);
            Track(false);
            Home();
        }

        private ColorAdjustments? exposure;
        private ScreenSpaceAmbientOcclusionVolumeOverride? deckOcclusion;
        public void FrameDeck(float distance)
        {
            // Apply the original field lens to the single multiplayer camera.
            var data = Tactical.GetUniversalAdditionalCameraData();
            data.volumeLayerMask = 1 | (1 << 24);
            // Feather the existing close profile as the camera descends.
            // Brightness, AO and focus should not cut at one zoom threshold.
            const float lensRange = 11;
            lens.weight = Mathf.SmoothStep(0,1,Mathf.InverseLerp(lensRange,4,distance));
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

        public void Reflect()
        {
            Bounds? sea = valley.SeaBounds;
            commandMirror.Prepare(sea);
            closeMirror.Prepare(sea);
        }

        // The water reads opaque depth for refraction, then writes the wave
        // surface to the active depth attachment. Refresh URP's existing copy
        // for close focus only after both steps. Otherwise the sharp outline
        // of the submerged bed cuts through a blurred reflection.
        private sealed class WaterDepth : CopyDepthPass
        {
            private const string Label = "Ridge water focus";
            internal WaterDepth(Shader copy) : base(RenderPassEvent.BeforeRenderingPostProcessing,
                copy, customPassName: Label) { }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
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
            RenderPipelineManager.beginCameraRendering -= BeginApertures;
            RenderPipelineManager.endCameraRendering -= EndApertures;
            if(Apertures>0) Shader.SetGlobalInteger(ApertureCount,0);
            RenderPipelineManager.beginCameraRendering -= RefreshWaterDepth;
            waterDepth?.Dispose();
            commandMirror.Dispose();
            closeMirror.Dispose();
            Tactical.targetTexture = Close.targetTexture = null;
            Inset.Release();
            Object.Destroy(Inset);
            Object.Destroy(Feed);
        }

        public void SetQuality(bool high)
        {
            Quality = high;
            Application.targetFrameRate = high ? 60 : 120;
            QualitySettings.vSyncCount = 0;
            var pipeline = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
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

        public void Track(bool follow, bool swap = false, bool newSubject = false)
        {
            cut = cut || !Follow || newSubject;
            Follow = follow;
            Swapped = follow && swap;
            Tactical.targetTexture = Swapped ? Inset : null;
            Close.targetTexture = Swapped ? null : Inset;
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
