// Staged only with the disposable proof driver. Observe this lens, not a shadow or reflection camera.
#nullable disable
using UnityEngine;
namespace Crossing
{
    internal sealed class AtlasDrawWitness : MonoBehaviour
    {
        internal Camera lens;
        internal int frame = -1;
        internal static AtlasDrawWitness Arm(Renderer renderer, Camera camera)
        {
            var probe = renderer.GetComponent<AtlasDrawWitness>() ?? renderer.gameObject.AddComponent<AtlasDrawWitness>();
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
