#nullable enable
using System;
using System.Collections.Generic;
using Crossing;

internal static class LayoutChecks
{
    internal static void Run()
    {
        var points = new List<float[]>();
        void Exact((float x, float y) result, double x, double y)
        {
            if (Math.Abs(result.x - x) > .001 || Math.Abs(result.y - y) > .001)
                throw new InvalidOperationException($"Pointer mapped to {result} instead of ({x}, {y})");
            points.Add(new[] { result.x, result.y });
        }

        // Real macOS screenshot coordinates, with title bar removed where present.
        Exact(WindowLayout.RenderPixels(361d/1920, (1144d-565)/1080, 960, 540, 1920, 1080), 361, 579);
        Exact(WindowLayout.RenderPixels(1, 1, 881, 524, 1762, 1048), 1762, 1048);
        // 4128x2586 native space with 132 display pixels of padding per edge.
        Exact(WindowLayout.RenderPixels(3892d/4128, 1-224d/2586, 2064, 1293, 1920, 1080),
            3892 / 2.15, 1080 - 92 / 2.15);
        Exact(WindowLayout.RenderPixels(99d/4128, 1-1830d/2586, 2064, 1293, 1920, 1080),
            99 / 2.15, 1080 - (1830-132) / 2.15);
        Exact(WindowLayout.RenderPixels(.5, .5, 2064, 1293, 1920, 1080), 960, 540);
        Exact(WindowLayout.RenderPixels(.5, 0, 2064, 1293, 1920, 1080), 960, -132 / 2.15);
        // Ultra-wide, 16:9 image horizontally centered inside 2560x1080 points.
        Exact(WindowLayout.RenderPixels(320d/2560, .5, 2560, 1080, 1920, 1080), 0, 540);
        Exact(WindowLayout.RenderPixels(1, .5, 2560, 1080, 1920, 1080), 2240, 540);
        Scenario.ObserveOutcome("render-pixel-mapping", new { Points = points });
        Console.WriteLine("PASS Retina mouse, resized surface, full screen, pillarbox and black bar rejection");
    }
}
