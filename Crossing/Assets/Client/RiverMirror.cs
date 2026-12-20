#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    // URP's cubemap probes supply distant radiance, but a nearby moving girder
    // must stay attached to its reflection as the viewer moves. A second URP
    // camera per active view supplies that parallax using normal camera passes.
    internal sealed class RiverMirror : IDisposable
    {
        private readonly Camera source, reflected;
        internal Camera Lens => reflected;
        internal bool WaterInView { get; private set; }
        // Keep the detailed public terrain in the direct lenses and its
        // coarser sibling in the river. Both exclude UI and private probes.
        internal const int Landscape=13, Return=14;
        private readonly Plane[] planes = new Plane[6];
        private readonly int clipMatrix, eye, texture;
        private readonly RenderTexture view;
        private static readonly Bounds Channel = new Bounds(new Vector3(0,-4,4), new Vector3(20,3,12400));
        private static readonly Bounds Bends = new Bounds(new Vector3(0,-4,0), new Vector3(70,3,800));
        private readonly bool wideRiver;
        internal static readonly bool Lit = Array.IndexOf(Environment.GetCommandLineArgs(), "-river-lit") >= 0;
        private static readonly bool Disabled = Lit || Array.IndexOf(Environment.GetCommandLineArgs(), "-river-no-mirror") >= 0;

        internal static void Configure()
        {
            bool screen = Lit && Array.IndexOf(Environment.GetCommandLineArgs(), "-river-lit-base") < 0;
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
                return;
            bool found = false;
            foreach (var renderer in pipeline.rendererDataList)
            foreach (var feature in renderer.rendererFeatures)
            {
                if (feature is not ScreenSpaceReflectionRendererFeature reflections) continue;
                reflections.SetActive(screen);
                Debug.Log($"RIVER CONTROL lit={Lit} SSR={reflections.isActive} planar={!Disabled}");
                found = true;
            }
            if (screen && !found) throw new InvalidOperationException("Screen-space reflection comparison unavailable");
        }

        internal RiverMirror(Camera original, string suffix, int renderer = -1, bool wideRiver = false)
        {
            this.wideRiver = wideRiver;
            source = original;
            clipMatrix = Shader.PropertyToID("_RiverProjection" + suffix);
            eye = Shader.PropertyToID("_RiverEye" + suffix);
            texture = Shader.PropertyToID("_RiverView" + suffix);
            reflected = new GameObject("River reflection " + suffix).AddComponent<Camera>();
            reflected.transform.SetParent(source.transform.parent, false);
            reflected.enabled = false;
            reflected.depth = suffix == "A" ? -12 : -14;
            reflected.clearFlags = CameraClearFlags.Skybox;
            reflected.allowHDR = true;
            reflected.allowMSAA = false;
            var data = reflected.GetUniversalAdditionalCameraData();
            if (renderer >= 0) data.SetRenderer(renderer);
            data.renderPostProcessing = false;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.volumeLayerMask = 0;
            data.renderShadows = true;
            view = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "Reflected radiance " + suffix, wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear, useMipMap = true, autoGenerateMips = true
            };
            reflected.targetTexture = view;
        }

        internal void Prepare(Bounds? sea = null)
        {
            reflected.enabled = false;
            WaterInView = false;
            Shader.SetGlobalVector(eye, Vector4.zero);
            if (!source.isActiveAndEnabled || (source.cullingMask & (1 << 4)) == 0) return;
            GeometryUtility.CalculateFrustumPlanes(source, planes);
            // Both water surfaces share one elevation and the same authorized
            // camera. The sea may fill the frame while the river is offscreen.
            if (!GeometryUtility.TestPlanesAABB(planes, Channel) &&
                !(wideRiver && GeometryUtility.TestPlanesAABB(planes, Bends)) &&
                !(sea.HasValue && GeometryUtility.TestPlanesAABB(planes, sea.Value))) return;
            WaterInView = true;
            if (Disabled) return;
            if (!view.IsCreated()) view.Create();
            Vector3 origin = source.transform.position;
            Vector3 mirror = origin;
            mirror.y = 2 * ValleyFall.Water - mirror.y;
            // Reflecting forward AND up gives a regular right-handed camera,
            // with the horizontal image reversal encoded in its projection.
            // There is no global winding change to leak into the other camera.
            reflected.transform.SetPositionAndRotation(mirror, Quaternion.LookRotation(
                Vector3.Reflect(source.transform.forward, Vector3.up),
                Vector3.Reflect(source.transform.up, Vector3.up)));
            // Leave a guard band for perturbed rays. Matching the lens FOV
            // exactly places the outer water pixels in the mirror's fade to
            // sky even on a flat surface. Preserve the Rescue comparison.
            reflected.fieldOfView = wideRiver
                ? 2 * Mathf.Rad2Deg * Mathf.Atan(1.09f * Mathf.Tan(.5f * Mathf.Deg2Rad * source.fieldOfView))
                : source.fieldOfView;
            reflected.aspect = source.aspect;
            reflected.nearClipPlane = source.nearClipPlane;
            reflected.farClipPlane = source.farClipPlane;
            reflected.cullingMask = source.cullingMask & ~((1 << 4) | (1 << 5));
            if (wideRiver && (source.cullingMask & (1<<Landscape))!=0)
                reflected.cullingMask=(reflected.cullingMask & ~(1<<Landscape)) | (1<<Return);
            reflected.ResetProjectionMatrix();
            Matrix4x4 camera = reflected.worldToCameraMatrix;
            Vector3 normal = camera.MultiplyVector(Vector3.up).normalized;
            Vector3 cut = camera.MultiplyPoint(Vector3.up * (ValleyFall.Water - .075f));
            Vector4 plane = new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, cut));
            reflected.projectionMatrix = reflected.CalculateObliqueMatrix(plane);
            // Sample the rendered texture in Unity's normalized texture space.
            // The graphics-device orientation is part of the target's projection.
            Shader.SetGlobalMatrix(clipMatrix, reflected.projectionMatrix * camera);
            Shader.SetGlobalVector(eye, new Vector4(origin.x,origin.y,origin.z,1));
            Shader.SetGlobalTexture(texture, view);
            reflected.enabled = true;
        }

        public void Dispose()
        {
            reflected.targetTexture = null;
            view.Release();
            Object.Destroy(view);
            Object.Destroy(reflected.gameObject);
            Shader.SetGlobalVector(eye, Vector4.zero);
        }
    }
}
