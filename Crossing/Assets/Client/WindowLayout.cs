#nullable enable
using System;

namespace Crossing
{
    // AppKit uses points and Unity uses render pixels. Unity aspect-fits its
    // selected render size into the content view in native full-screen mode.
    // Coordinates outside the playable rectangle must stay outside the image.
    internal static class WindowLayout
    {
        internal static (float x, float y) RenderPixels(double u, double v, double width, double height,
            int pixelsWide, int pixelsHigh)
        {
            if (width <= 0 || height <= 0 || pixelsWide <= 0 || pixelsHigh <= 0) return (-1, -1);
            double scale = Math.Min(width / pixelsWide, height / pixelsHigh);
            return ((float)((u - .5) * width / scale + pixelsWide * .5),
                    (float)((v - .5) * height / scale + pixelsHigh * .5));
        }
    }
}
