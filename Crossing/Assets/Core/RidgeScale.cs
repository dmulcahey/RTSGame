#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Millimetres. Source is the authored reference frame, including the working
    // envelope when the mesh folds. Width/Depth/Height are the resolved dimensions.
    // Y in the simulation is south. Unity uses Y for height and -Z for south.
    public readonly struct RidgeSize
    {
        public readonly string Key;
        public readonly Side? Faction;
        public readonly Hull? Kind;
        public readonly int SourceWidth, SourceDepth, SourceHeight, Width, Depth, Height;
        public int HalfX => (Width + 1) / 2;
        public int HalfY => (Depth + 1) / 2;
        public float WidthM => Width * .001f;
        public float DepthM => Depth * .001f;
        public float HeightM => Height * .001f;
        public float ScaleX => (float)Width / SourceWidth;
        public float ScaleY => (float)Height / SourceHeight;
        public float ScaleZ => (float)Depth / SourceDepth;
        public bool Unchanged => SourceWidth == Width && SourceDepth == Depth && SourceHeight == Height;

        public RidgeSize(string key, Side? side, Hull? kind, int sourceWidth, int sourceDepth, int sourceHeight,
            int width, int depth, int height)
        {
            if (string.IsNullOrWhiteSpace(key) || side.HasValue != kind.HasValue ||
                sourceWidth <= 0 || sourceDepth <= 0 || sourceHeight <= 0 ||
                width <= 0 || depth <= 0 || height <= 0 ||
                width == int.MaxValue || depth == int.MaxValue || height == int.MaxValue)
                throw new ArgumentException("A design needs a key and positive physical dimensions.");
            Key = key; Faction = side; Kind = kind;
            SourceWidth = sourceWidth; SourceDepth = sourceDepth; SourceHeight = sourceHeight;
            Width = width; Depth = depth; Height = height;
        }
        public RidgeSize Resized(int width, int depth, int height) =>
            new RidgeSize(Key, Faction, Kind, SourceWidth, SourceDepth, SourceHeight, width, depth, height);
    }

    public static class RidgeScale
    {
        // Older callers and saved fixtures always see the immutable default.
        // New match owners retain a snapshot and pass it to dependent readers.
        public static RidgeScaleSnapshot Default { get; } =
            new(RidgeScaleData.Designs(), Array.Empty<RidgeScaleFit>(), RidgeCapacity.Default);

        public static RidgeScaleSnapshot Resolve(params RidgeScaleEdit[] edits) => Default.With(edits);
        public static IReadOnlyList<RidgeSize> All => Default.All;
        public static RidgeSize Get(string key) => Default.Get(key);
        public static RidgeSize DryOre(int type) => Default.DryOre(type);
        public static RidgeSize WetOre => Default.WetOre;
        public static RidgeSize For(Side side,Hull kind) => Default.For(side,kind);
        public static RidgeSize Site(Hull kind) => Default.Site(kind);
        public static int Sweep(Hull kind) => Default.Sweep(kind);
        public static int Wall(Hull kind) => Default.Wall(kind);
        public static int Service(Hull kind) => Default.Service(kind);
        public static int Gap(Hull a,Hull b) => Default.Gap(a,b);

        // Joint excursion beyond the measured travel box. Round the swept
        // diameter outwards in 100 mm steps so each edit also updates traffic.
        public static int Sweep(RidgeSize size)
        {
            int movement = size.Kind switch
            {
                Hull.Worker or Hull.Scout => 120,
                Hull.Patrol => 80,
                Hull.Heavy => 100,
                _ => 0
            };
            long d = (long)size.Width * size.Width + (long)size.Depth * size.Depth;
            return (int)Math.Ceiling((Math.Sqrt(d) * .5 + movement) / 50) * 50;
        }
    }
}
