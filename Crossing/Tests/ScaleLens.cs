#nullable enable
using System;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Project the eight physical corners independently of the player's
        // distance calculation. Both a turned actor and an orbiting overview
        // can put a high corner closer to the eye than the supporting foot.
        internal static void ScaleLens()
        {
            const float fov=39;
            const double radians=Math.PI/180;
            double tangent=Math.Tan(.5*fov*radians);
            bool Fits(double range,double aspect,double tilt,double yaw,double width,double depth,
                double low,double high,double horizontal,double vertical)
            {
                double sin=Math.Sin(tilt*radians),cos=Math.Cos(tilt*radians);
                double dir=Math.Cos(yaw*radians),side=Math.Sin(yaw*radians);
                for(int i=0;i<8;i++)
                {
                    double right=(i&1)==0 ? width : -width;
                    double away=(i&2)==0 ? depth : -depth;
                    double up=(i&4)==0 ? low : high;
                    double x=right*dir+away*side;
                    double z=away*dir-right*side;
                    double near=range+cos*z-sin*up;
                    if(!(near>0 && Math.Abs(x)<near*tangent*aspect*horizontal &&
                        Math.Abs(cos*up+sin*z)<near*tangent*vertical)) return false;
                }
                return true;
            }

            float top=RidgeLensFit.PublicHeight(.25f);
            foreach(var size in RidgeScale.All)
                if(size.Kind.HasValue)
                    Require(top>=size.HeightM+(RidgeLayout.FirstRise+RidgeLayout.FinalRise)*.001f,
                        "Overview lost a roof on the highest shelf");

            foreach(float aspect in new[]{4f/3,1.6f,16f/9})
            {
                foreach(var size in RidgeScale.All)
                {
                    if(size.Kind is not (Hull.Base or Hull.Depot or Hull.Tower or Hull.Worker or Hull.Scout
                        or Hull.Patrol or Hull.Heavy)) continue;
                    foreach(float pitch in new[]{12f,28,41,43,48,65})
                    {
                        float height=size.HeightM;
                        float d=RidgeLensFit.Body(size,height*.5f,pitch,fov,aspect);
                        for(int yaw=0;yaw<360;yaw+=5)
                            Require(Fits(d,aspect,pitch,yaw,.5*size.WidthM,.5*size.DepthM,-.5*height,.5*height,
                                .74001,.58001),"Inspection cropped a turned body or covered it with the HUD");
                    }
                }
                foreach(bool compact in new[]{false,true})
                foreach(float halfZ in new[]{54f,181,355})
                foreach(float tilt in new[]{28f,41,65})
                for(int yaw=0;yaw<360;yaw+=5)
                {
                    float halfX=.5f*RidgeMap.WidthMetres(compact);
                    float d=RidgeLensFit.Board(halfX,halfZ,top,tilt,fov,aspect,yaw);
                    Require(Fits(d,aspect,tilt,yaw,halfX,halfZ,0,top,1,1),
                        "Rotating the survey cropped a bank or a high corner");
                }
            }
        }
    }
}
