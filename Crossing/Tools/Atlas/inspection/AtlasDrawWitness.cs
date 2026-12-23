// Staged only with the disposable proof driver. Observe this lens, not a shadow or reflection camera.
#nullable disable
using UnityEngine;
namespace Crossing
{
    internal sealed class AtlasDrawWitness : MonoBehaviour
    {
        internal Camera lens;
        internal int frame = -1;
        // Installing a render callback can move the renderer off the GPU
        // Resident Drawer. The effect outlives the stop that requested it.
        internal static int Installations { get; private set; }
        internal static AtlasDrawWitness Arm(Renderer renderer, Camera camera)
        {
            if (!renderer.TryGetComponent(out AtlasDrawWitness probe))
            {
                probe = renderer.gameObject.AddComponent<AtlasDrawWitness>();
                Installations++;
            }
            probe.lens = camera;
            probe.frame = -1;
            return probe;
        }
        internal static string PathOf(Transform t, Transform anchor) =>
            t == anchor ? t.name : PathOf(t.parent, anchor) + "/" + t.name + "[" + t.GetSiblingIndex() + "]";

        void OnWillRenderObject()
        {
            if (Camera.current == lens) frame = Time.frameCount;
        }
    }
}
