#if UNITY_EDITOR
#nullable enable
using UnityEngine;

namespace Crossing
{
    // Only on the shared CU watch. Reuse the glazed arcs of both
    // public lifts. The wide opening faces the traverse cheek on the gallery,
    // while the three-panel east car fits between the guides. The one-step
    // glass LOD remains separate from both opaque groups and their condition.
    internal static class RidgeTowerAssembly
    {
        internal const float GalleryZ = -.245f, GalleryAspect = .815f;
        internal const float WindowFloor = .314f, WindowCeiling = .521f, WindowRadius = .844f;
        internal const float FrontYaw = -30f, LiftZ = -.505f, LiftRadius = .134f;
        internal const float CabinFloor = 1.136f, CabinCeiling = 1.484f;
        internal const float ServiceReelX = 1.61f;

        internal static void Glaze(Transform head, Transform? fixedSupport = null)
        {
            Pane(head, RidgeGlass.PublicCar, GalleryZ, 0, 180, WindowFloor, WindowCeiling, WindowRadius, GalleryAspect);
            if (fixedSupport != null)
                Pane(fixedSupport, RidgeGlass.EastCar, LiftZ, FrontYaw, -144, CabinFloor, CabinCeiling, LiftRadius, 1f);
        }

        private static void Pane(Transform parent, string kit, float centreZ, float yaw,
                                 float opening, float bottom,
                                 float top, float radius, float aspect)
        {
            var pane = RidgeKit.Place(parent, kit, Vector3.zero, RidgeGlass.Clear);
            var bounds = pane.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
            float width = radius / Mathf.Max(Mathf.Abs(bounds.min.x), Mathf.Abs(bounds.max.x));
            float height = (top - bottom) / bounds.size.y;
            var turn = Quaternion.Euler(0, yaw, 0);
            pane.localScale = new Vector3(width, height, width * aspect);
            pane.localPosition = turn * new Vector3(0, bottom - bounds.min.y * height, centreZ);
            pane.localRotation = turn * Quaternion.Euler(0, opening, 0);
            RidgeGlass.Finish(pane);
        }
    }
}
#endif
