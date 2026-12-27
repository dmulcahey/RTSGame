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

    // Neutral, world-scale Patrol bore 0 only. Signed millimetres in the
    // actor frame (+X right, +Y up, +Z forward). Pivot is relative to the
    // actor's ground anchor, port to the pivot. Animation,
    // recoil and hit resolution do not belong in the scale catalogue.
    internal readonly struct RidgeMountGeometry
    {
        // Transit records both the generated neutral fit and the model
        // that uses it. Advance this revision for changes to the chassis
        // bounds, rounding, admission or bore solution. Legacy scales omit it.
        internal const int AimRevision = 2;

        // Grounded alone also binds tread and contact geometry. Keep
        // earlier flight profiles on the exact original launch identity.
        internal static string Identity(RidgeCombatRules rules) => rules switch
        {
            RidgeCombatRules.Transit or RidgeCombatRules.Braced => RidgeScaleData.PatrolGeometry,
            RidgeCombatRules.Grounded => RidgeScaleData.GroundedGeometry,
            _ => throw new ArgumentOutOfRangeException(nameof(rules))
        };

        internal readonly int PivotRight, PivotUp, PivotForward, PortRight, PortUp, PortForward;

        // Neutral undeployed chassis, all yaws and native LODs. Outward
        // peak mm and inward fall per metre measured by test_patrol_chassis_support.
        // These are physical limits, independent of any weapon balance rule.
        private const int PeakCU = 1236;
        private const int DropCU = 722;
        private const int PeakFS = 769;
        private const int DropFS = 268;
        internal readonly double MaxFallPerRun, MaxRisePerRun;
        private bool CanAim => PortForward > 0 && PortRight == 0 && PivotRight == 0 &&
            MaxFallPerRun > 0 && MaxRisePerRun > 0;

        internal RidgeMountGeometry(RidgeSize size)
        {
            this = default;
            if (size.Kind != Hull.Patrol || !RidgeScaleData.PatrolFrame(size)) return;
            bool cu = size.Faction == Side.Custodians;
            // The CU sliding tube must still project beyond its breech.
            if (cu && (long)size.Depth * RidgeScaleData.PatrolReach * 1000 * size.SourceWidth <=
                (long)size.Width * RidgeScaleData.PatrolBreech * RidgeScaleData.PatrolRadial * RidgeScaleData.PatrolStock)
                return;
            // The authored socket and stock scale precede any field edit.
            // The CU barrel slides to a fraction of total depth. The FS
            // rail reaches a hard stop. Round each signed offset once.
            int Fit(int mm, int target, int source) =>
                Nearest((long)mm * RidgeScaleData.PatrolStock * target, 1000L * source);
            int up = Fit(cu ? RidgeScaleData.PatrolClipUp : RidgeScaleData.PatrolSeatUp,
                         size.Height, size.SourceHeight);
            int rise = Fit(cu ? RidgeScaleData.PatrolCUUp : RidgeScaleData.PatrolFSUp,
                           size.Height, size.SourceHeight);
            int reach = cu ? Nearest((long)RidgeScaleData.PatrolReach * size.Depth, 1000)
                : Math.Min(RidgeScaleData.PatrolStop, Fit(RidgeScaleData.PatrolFSForward, size.Depth, size.SourceDepth));
            if (up <= 0 || rise <= 0 || reach <= 0) return;
            PivotRight = PortRight = 0;
            PivotUp = up;
            PivotForward = cu ? Fit(RidgeScaleData.PatrolClipForward, size.Depth, size.SourceDepth) : 0;
            PortUp = rise;
            PortForward = reach;

            // In source mm, gap = seat + port height - vertex height.
            // Every vertex satisfies radius <= gap / drop. The norm is
            // convex so the same holds over triangle interiors. Scale each
            // axis conservatively, then allow half a mm for each rounded
            // seat and port height and each final muzzle coordinate.
            int peak = cu ? PeakCU : PeakFS;
            int gap = cu ? RidgeScaleData.PatrolClipUp + RidgeScaleData.PatrolCUUp - peak
                         : RidgeScaleData.PatrolSeatUp + RidgeScaleData.PatrolFSUp - peak;
            double vertical = RidgeScaleData.PatrolStock * .001 * size.Height / size.SourceHeight;
            double radial = RidgeScaleData.PatrolStock * .001 *
                Math.Max((double)size.Width / size.SourceWidth, (double)size.Depth / size.SourceDepth);
            double low = vertical * gap - 1.5;
            if (low <= 0) return;
            // The ratio is smallest at the minimum gap. The longitudinal
            // seat rounds once, then the muzzle rounds on two map axes.
            double run = radial * gap * 1000 / (cu ? DropCU : DropFS) + .5 + Math.Sqrt(.5);
            MaxFallPerRun = low / run;
            // With positive pitch, the lowest point is the rotated bore
            // origin. Its height must clear the peak and the port must
            // remain forward of the pivot's vertical axis.
            double above = Math.Max(0, vertical * peak + .5 - up);
            MaxRisePerRun = (double)reach / rise;
            if (above > 0)
                MaxRisePerRun = Math.Min(MaxRisePerRun, Math.Sqrt((rise-above)*(rise+above))/above);
        }

        // Deterministic nearest millimetre. Midpoints round away from zero.
        private static int Nearest(long numerator, long denominator) =>
            checked((int)((numerator + Math.Sign(numerator) * (denominator / 2)) / denominator));

        // Coordinates are east, south, elevation. The chassis fixes the
        // seat, not the yaw of the traversing head. This checks the neutral
        // bore centreline only. Deployment, moving poses and world contacts
        // are separate, as are any tighter limits on a particular weapon.
        internal bool TryAim(in RidgeFlightSweep.Segment stationToAim, int faceX, int faceY,
            out RidgeFlightSweep.Segment bore)
        {
            bore = default;
            if (!CanAim || faceX == 0 && faceY == 0) return false;
            double shift = PivotForward / Math.Sqrt((double)faceX*faceX + (double)faceY*faceY);
            double ox = faceX*shift, oy = faceY*shift;
            double x = (double)stationToAim.TX - stationToAim.X - ox;
            double y = (double)stationToAim.TY - stationToAim.Y - oy;
            double z = (double)stationToAim.TZ - stationToAim.Z - PivotUp;
            double flat = x*x+y*y, length = flat+z*z;
            double along = length - (double)PortUp*PortUp;
            if (flat <= 0 || along <= (double)PortForward*PortForward) return false;

            // Sight elevates the whole neutral offset. Subtract the angle
            // of the socket from the angle of the target without atan2.
            double run = Math.Sqrt(flat), depth = Math.Sqrt(along);
            double sin = (z*depth-run*PortUp)/length;
            double cos = (run*depth+z*PortUp)/length;
            if (cos <= 0 || sin <= -MaxFallPerRun*cos || sin >= MaxRisePerRun*cos) return false;
            double scale = (PortForward*cos-PortUp*sin)/run;
            double mx = stationToAim.X + Math.Round(ox+x*scale,MidpointRounding.AwayFromZero);
            double my = stationToAim.Y + Math.Round(oy+y*scale,MidpointRounding.AwayFromZero);
            double mz = (double)stationToAim.Z + PivotUp +
                        Math.Round(PortUp*cos+PortForward*sin,MidpointRounding.AwayFromZero);
            if (mx < int.MinValue || mx > int.MaxValue || my < int.MinValue || my > int.MaxValue ||
                mz < int.MinValue || mz > int.MaxValue) return false;
            // A sub-mm remainder may collapse or reverse on the map grid.
            double dx = stationToAim.TX-mx, dy = stationToAim.TY-my, dz = stationToAim.TZ-mz;
            double remaining = Math.Sqrt(dx*dx+dy*dy);
            if (dx*x+dy*y <= 0 || dz <= -MaxFallPerRun*remaining || dz >= MaxRisePerRun*remaining)
                return false;
            bore = new RidgeFlightSweep.Segment((int)mx,(int)my,(int)mz,
                stationToAim.TX,stationToAim.TY,stationToAim.TZ);
            return true;
        }

        internal static bool TryPatrol(RidgeScaleSnapshot scale, Side side, out RidgeMountGeometry mount)
        {
            mount = default;
            if (scale == null || side > Side.FarShore) return false;
            var candidate = side == Side.Custodians ? scale.PatrolCU : scale.PatrolFS;
            if (!candidate.CanAim) return false;
            mount = candidate;
            return true;
        }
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
