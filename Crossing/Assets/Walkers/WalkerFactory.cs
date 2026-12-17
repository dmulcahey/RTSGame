#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    /// <summary>
    /// Shared rescue walker assets. Create once per scene and reuse for every instance.
    /// Local +Z is forward. The renderer supplies cumulative travel in metres (_Stride),
    /// gait weight (_Motion, 0 to 1), zero-based ID (_UnitSerial) and simulation time (_FieldTime).
    /// </summary>
    public static class WalkerFactory
    {
        public static Mesh Make(int lod)
        {
            if (lod < 0 || lod > 2)
                throw new ArgumentOutOfRangeException(nameof(lod));

            return new WalkerMesh(lod).Build();
        }

        public static Material Paint(bool veteran)
        {
            Shader shader = Resources.Load<Shader>("CrossingWalker");
            if (!shader)
                throw new InvalidOperationException("Missing CrossingWalker shader");

            var paint = new Material(shader)
            {
                name = veteran ? "Rescue | Sunburst" : "Rescue | Glacier",
                enableInstancing = true
            };
            // Alpha flags the veteran’s ochre overhaul on the large removable skins.
            paint.SetVector("_StripeTint", veteran
                ? new Vector4(.83f, .343f, .028f, 1)
                : new Vector4(.012f, .248f, .272f, 0));
            // Share the scanned plate and its filtered mip chain with the valley.
            paint.SetTexture("_Wear", Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse"));
            return paint;
        }
    }
}
