#nullable enable
using System;

namespace Crossing
{
    // Perspective distances in metres, independent of a camera instance.
    // The headless checks use the same geometry as the player's lens.
    internal static class RidgeLensFit
    {
        private const double Degrees=Math.PI/180;

        // Catalogue and public terrain only. A hidden tower appearing at a
        // corner must never cause a change in overview framing.
        internal static float PublicHeight(float pad)
        {
            float height=0;
            foreach(var size in RidgeScale.All)
                if(size.Kind.HasValue) height=Math.Max(height,size.HeightM);
            return height+.001f*(RidgeLayout.FirstRise+RidgeLayout.FinalRise)+pad;
        }

        internal static float Board(float halfX,float halfZ,float height,float tilt,float fov,float aspect,float bearing=0)
        {
            double ux=Math.Abs(Math.Cos(bearing*Degrees)),uz=Math.Abs(Math.Sin(bearing*Degrees));
            double width=halfX*ux+halfZ*uz,depth=halfX*uz+halfZ*ux;
            double sin=Math.Sin(tilt*Degrees),cos=Math.Cos(tilt*Degrees);
            double half=Math.Max(width/aspect,depth*sin+height*cos);
            return (float)(depth*cos+height*sin+1.18*half/Math.Tan(fov*.5*Degrees));
        }

        // Fit every bearing, including the top of a working rig above
        // the nominal body, about the actual height of the camera target.
        internal static float Body(RidgeSize size,float aim,float tilt,float fov,float aspect)
        {
            float reach=.5f*(float)Math.Sqrt(size.WidthM*size.WidthM+size.DepthM*size.DepthM);
            float above=Math.Max(size.HeightM-aim,aim);
            return Volume(reach,reach,above,tilt,fov,aspect);
        }

        internal static float Volume(float halfWidth,float reach,float above,float tilt,float fov,float aspect)
        {
            double sin=Math.Sin(tilt*Degrees),cos=Math.Cos(tilt*Degrees);
            double tangent=Math.Tan(.5*fov*Degrees);
            // The highest and lowest corners have different eye depths.
            // Solve both pairs against the unobstructed portion of the HUD.
            double v=.58*tangent;
            double edge=(reach*sin+above*cos)/v+Math.Abs(reach*cos-above*sin);
            double near=Math.Abs(reach*sin-above*cos)/v+reach*cos+above*sin;
            double side=halfWidth/(.74*tangent*aspect)+reach*cos+above*sin;
            return (float)Math.Max(side,Math.Max(edge,near));
        }
    }
}
