// Staged only with the disposable proof driver. Observe this lens, not a shadow or reflection camera.
#nullable disable
using UnityEngine;
namespace Crossing
{
    internal sealed class AtlasDrawWitness : MonoBehaviour
    {
        internal Camera lens;
        internal int frame = -1;
        void OnWillRenderObject()
        {
            if (Camera.current == lens) frame = Time.frameCount;
        }
    }
}
