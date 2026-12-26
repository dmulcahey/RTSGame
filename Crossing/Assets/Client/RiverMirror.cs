#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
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
        private TargetState viewState;
        private static readonly Bounds Channel = new Bounds(new Vector3(0,ValleyFall.Water,4), new Vector3(20,3,12400));
        private static readonly Bounds Bends = new Bounds(new Vector3(0,ValleyFall.Water,0), new Vector3(70,3,800));
        private readonly bool wideRiver;
        private static readonly bool Packed = Array.IndexOf(Environment.GetCommandLineArgs(), "-river-packed-hdr") >= 0;
        private const GraphicsFormat PackedFormat = GraphicsFormat.B10G11R11_UFloatPack32;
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
            view = Target(suffix, Packed);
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
            // The active mirror must be bound for adaptive resizing before Prepare.
            // Leave Ridge's unused companion unbound until its first visible pass.
            if (!wideRiver || suffix != "B") reflected.targetTexture = view;
        }

        private static void CheckPacked()
        {
            void Check(GraphicsFormat format)
            {
                GraphicsFormatUsage required = GraphicsFormatUsage.None, missing = GraphicsFormatUsage.None;
                bool Supports(GraphicsFormatUsage usage)
                {
                    required |= usage;
                    if (SystemInfo.IsFormatSupported(format, usage)) return true;
                    missing |= usage;
                    return false;
                }

                // Query every capability, even if the first one fails.
                bool render = Supports(GraphicsFormatUsage.Render);
                bool sample = Supports(GraphicsFormatUsage.Sample);
                bool linear = Supports(GraphicsFormatUsage.Linear);
                bool blend = Supports(GraphicsFormatUsage.Blend);
                bool combined = SystemInfo.IsFormatSupported(format, required);
                Debug.Log($"RIVER SUPPORT format={format} render={render} sample={sample} linear={linear} " +
                    $"blend={blend} combined={combined} missing={missing}");
                if (format == PackedFormat && (missing != GraphicsFormatUsage.None || !combined))
                    throw new NotSupportedException($"River comparison disqualified {format}: missing={missing}, combined={combined}.");
            }
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            Check(GraphicsFormat.R16G16B16A16_SFloat);
#endif
            Check(PackedFormat);
        }

        // ValleyRiver samples only RGB with fractional LOD. Reject an unsupported
        // experiment explicitly so a substituted format cannot pass as packed HDR.
        internal static RenderTexture Target(string suffix, bool packed)
        {
            if (packed) CheckPacked();
            var target = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "Reflected radiance " + suffix, wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear, useMipMap = true, autoGenerateMips = true
            };
            if (packed) target.graphicsFormat = PackedFormat;
            return target;
        }

        // Binding a camera can create the texture before first use, including
        // when the adaptive controller rebinds the same object after a resize.
        internal struct TargetState
        {
            private (int width, int height, GraphicsFormat format) observed;

            internal void Ensure(RenderTexture target, bool packed)
            {
                bool existing = target.IsCreated();
                if (!existing && !target.Create()) throw new InvalidOperationException("Cannot create " + target.name);
                var actual = (target.width, target.height, format: target.graphicsFormat);
                if (existing && actual == observed) return;
                observed = default;
                int levels = 1;
                for (int edge = Math.Max(actual.width, actual.height); edge > 1; edge >>= 1) levels++;
                var expected = packed ? PackedFormat : GraphicsFormat.R16G16B16A16_SFloat;
                if (actual.width < 1 || actual.height < 1 || actual.format != expected || target.sRGB ||
                    !target.useMipMap || !target.autoGenerateMips || target.mipmapCount != levels ||
                    target.filterMode != FilterMode.Trilinear)
                {
                    if (!existing) target.Release();
                    throw new InvalidOperationException($"Invalid river target {actual.width}x{actual.height} " +
                        $"{actual.format}, expected linear {expected} with {levels} trilinear mips.");
                }
                observed = actual;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                var bytes = GraphicsFormatUtility.ComputeMipChainSize(actual.width, actual.height, actual.format, levels);
                Debug.Log($"RIVER TARGET {target.name} packed={packed} format={actual.format} " +
                    $"size={actual.width}x{actual.height} mips={levels} colorBytes={bytes} depth={target.depthStencilFormat}");
#endif
            }
        }

        // The river shader perturbs the lookup ray. Give the wide lens a
        // guard band beyond the outer water pixels, preserving Rescue's FOV.
        internal static float WideFieldOfView(float degrees) =>
            2 * Mathf.Rad2Deg * Mathf.Atan(1.09f * Mathf.Tan(.5f * Mathf.Deg2Rad * degrees));

        // FrameShops runs before Prepare. Reconstruct the wide envelope from
        // this frame's source lens, never the previous reflection camera.
        // The caller mirrors the boxes, so keep the source's view transform.
        internal static void PlantFrustum(Camera source,Plane[] mirror)
        {
            var projection=Matrix4x4.Perspective(WideFieldOfView(source.fieldOfView),source.aspect,
                source.nearClipPlane,source.farClipPlane);
            GeometryUtility.CalculateFrustumPlanes(projection*source.worldToCameraMatrix,mirror);
        }

        // Compose Unity's oblique projection and view with one float rounding per
        // component. Matrix4x4.operator * can round each product on IL2CPP while
        // Mono keeps wider intermediates, even for identical camera inputs.
        internal static Matrix4x4 ProjectedView(in Matrix4x4 projection, in Matrix4x4 view)
        {
            static float Dot(Vector4 row, Vector4 column) =>
                (float)((double)row.x * column.x + (double)row.y * column.y +
                        (double)row.z * column.z + (double)row.w * column.w);
            Vector4 x = view.GetColumn(0), y = view.GetColumn(1), z = view.GetColumn(2), w = view.GetColumn(3);
            var result = new Matrix4x4();
            for (int i = 0; i < 4; ++i)
            {
                Vector4 row = projection.GetRow(i);
                result.SetRow(i, new Vector4(Dot(row, x), Dot(row, y), Dot(row, z), Dot(row, w)));
            }
            return result;
        }

        // The virtual eye is below the mean surface. Only the part of a
        // reflected ray above that plane belongs to the mirror. ValleyRiver
        // supplies the other leg from the moving surface to the real eye.
        private Vector4 AirOrigin()
        {
            if (!wideRiver || !WaterInView || !source.isActiveAndEnabled || !reflected.isActiveAndEnabled ||
                reflected.targetTexture != view || Shader.GetGlobalTexture(texture) != view) return Vector4.zero;
            Vector3 origin = source.transform.position;
            if (origin.y <= ValleyFall.Water ||
                !Shader.GetGlobalVector(eye).Equals(new Vector4(origin.x,origin.y,origin.z,1))) return Vector4.zero;
            Vector3 mirror = reflected.transform.position;
            if (!mirror.Equals(ReflectedPosition(origin))) return Vector4.zero;
            return new Vector4(mirror.x,mirror.y,mirror.z,ValleyFall.Water);
        }

        private static Vector3 ReflectedPosition(Vector3 origin) =>
            new Vector3(origin.x,2 * ValleyFall.Water - origin.y,origin.z);

        // URP brackets the actual camera draw with CameraRenderingScope.
        // Identity matters: public probes can share a viewer's position.
        // Suspend a caller's binding across nested draws, including survey
        // captures, and never restore a replaced or invalidated mirror.
        internal sealed class AirBinding
        {
            internal static readonly int Id = Shader.PropertyToID("_RiverAirOrigin");
            private readonly RiverMirror command, close;
            private readonly Stack<(Camera lens, RiverMirror? mirror)> scopes = new();

            internal AirBinding(RiverMirror command, RiverMirror close)
            {
                this.command = command;
                this.close = close;
            }

            internal void Begin(Camera lens)
            {
                RiverMirror? match = lens == command.Lens ? command : lens == close.Lens ? close : null;
                if (match == null && scopes.Count == 0) return;
                scopes.Push((lens,match));
                try { Shader.SetGlobalVector(Id,match?.AirOrigin() ?? Vector4.zero); }
                catch { End(lens); throw; }
            }

            internal void End(Camera lens)
            {
                if (scopes.Count == 0) return;
                if (scopes.Pop().lens != lens) scopes.Clear();
                Shader.SetGlobalVector(Id,scopes.Count == 0 ? Vector4.zero :
                    scopes.Peek().mirror?.AirOrigin() ?? Vector4.zero);
            }

            internal void Clear()
            {
                if (scopes.Count == 0) return;
                scopes.Clear();
                Shader.SetGlobalVector(Id,Vector4.zero);
            }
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
            if (reflected.targetTexture == null) reflected.targetTexture = view;
            viewState.Ensure(view, Packed);
            Vector3 origin = source.transform.position;
            Vector3 mirror = ReflectedPosition(origin);
            // Reflecting forward AND up gives a regular right-handed camera,
            // with the horizontal image reversal encoded in its projection.
            // There is no global winding change to leak into the other camera.
            reflected.transform.SetPositionAndRotation(mirror, Quaternion.LookRotation(
                Vector3.Reflect(source.transform.forward, Vector3.up),
                Vector3.Reflect(source.transform.up, Vector3.up)));
            reflected.fieldOfView = wideRiver ? WideFieldOfView(source.fieldOfView) : source.fieldOfView;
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
            Shader.SetGlobalMatrix(clipMatrix, ProjectedView(reflected.projectionMatrix, camera));
            Shader.SetGlobalVector(eye, new Vector4(origin.x,origin.y,origin.z,1));
            Shader.SetGlobalTexture(texture, view);
            reflected.enabled = true;
        }

        public void Dispose()
        {
            // Destroy is deferred in play. Never send a final pass to the
            // display, or clear the replacement scene's globals on late unload.
            reflected.enabled = false;
            reflected.targetTexture = null;
            if (Shader.GetGlobalTexture(texture) == view)
            {
                Shader.SetGlobalVector(eye, Vector4.zero);
                Shader.SetGlobalMatrix(clipMatrix, Matrix4x4.zero);
                Shader.SetGlobalTexture(texture, null);
            }
            view.Release();
            if (Application.isPlaying)
            {
                Object.Destroy(view);
                Object.Destroy(reflected.gameObject);
            }
            else
            {
                Object.DestroyImmediate(view);
                Object.DestroyImmediate(reflected.gameObject);
            }
        }
    }
}
