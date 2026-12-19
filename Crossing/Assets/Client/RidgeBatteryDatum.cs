#nullable enable
using System;

namespace Crossing
{
    // The scale operator links this file directly. Only the presentation
    // needs to know the mounting datum, native roll and bearing clearance.
    internal static class RidgeBatteryDatum
    {
        internal const float PadHeight = .17f;
        internal static string Kit(bool city) => city ? "CutwaterGun" : "SundogGun";
        internal static float Bearing(float top, bool tower, bool city) =>
            tower ? top * (city ? .647f : .51f) : top * (city ? .836f : .735f);

        internal static float TubeHeight(RidgeSize size, RidgeScaleFit gun, float nativeHeight)
        {
            if (gun.Height is int h)
            {
                if (!(nativeHeight > 0)) throw new ArgumentException("Missing native gun height " + gun.Key);
                return h * .001f / nativeHeight;
            }
            bool city = size.Faction == Side.Custodians;
            return size.HeightM * (size.Kind == Hull.Tower ? city ? .0865f : .1935f : city ? .1082f : .248f);
        }

        internal static float Elevation(RidgeSize size, RidgeScaleFit gun, float nativeHeight)
        {
            bool city = size.Faction == Side.Custodians, tower = size.Kind == Hull.Tower;
            float top = size.HeightM - PadHeight;
            float y = tower && !city ? top * .705f :
                top - (city ? .479f : .197f) * TubeHeight(size,gun,nativeHeight) - .052f;
            if (gun.SocketY == 0) return y;
            y += gun.SocketY * .001f * size.ScaleY;
            if (!(y > Bearing(top,tower,city) && y < top))
                throw new ArgumentException("Elevation leaves the tower support " + gun.Key);
            return y;
        }
    }
}
