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

            var survey=RidgeMap.Reference;
            float top=RidgeLensFit.PublicHeight(.25f,survey.Scale,survey.HighGround);
            foreach(var size in RidgeScale.All)
                if(size.Kind.HasValue)
                    Require(top>=size.HeightM+survey.HighGround*.001f,
                        "Overview lost a roof on the highest surveyed ground");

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
                // Project a tall turned HQ, an off-centre Guard and the alloy
                // tray directly. Moving the ground intercept must not move the eye.
                foreach(var side in new[]{Side.Custodians,Side.FarShore})
                foreach(int bearing in new[]{0,375,900,1365})
                foreach(float gain in new[]{1f,1.3f})
                {
                    const float pitch=41;
                    float visible=1-332/Math.Max(810f,1440/aspect);
                    var yard=new RidgeLensFit.Yard(pitch,fov,aspect,visible);
                    var home=RidgeScale.For(side,Hull.Base);
                    var site=new RidgeSite(3,0,Hull.Base,0,0,bearing);
                    var ore=RidgeScale.DryOre(0);
                    var guard=RidgeScale.For(side,Hull.Patrol);
                    var boxes=new[]{
                        (X:-102f,Y:2f,Z:77f,W:.001f*site.HalfX*gain,H:home.HeightM*gain,D:.001f*site.HalfY),
                        (X:-102f,Y:1.6f,Z:63f,W:.5f*ore.WidthM,H:ore.HeightM,D:.5f*ore.DepthM*gain),
                        (X:-118f,Y:2.2f,Z:70f,W:.5f*guard.WidthM,H:guard.HeightM,D:.5f*guard.DepthM)
                    };
                    foreach(var b in boxes) yard.Include(b.X,b.Y,b.Z,b.W,b.H,b.D);
                    foreach(float floor in new[]{1f,2f,3f})
                    {
                        var pose=yard.Fit(floor);
                        double sn=Math.Sin(pitch*radians),cs=Math.Cos(pitch*radians);
                        foreach(var b in boxes)
                        for(int i=0;i<8;i++)
                        {
                            double x=b.X+((i&1)==0 ? b.W : -b.W)-pose.X;
                            double y=b.Y+((i&2)==0 ? 0 : b.H)-floor;
                            double z=b.Z+((i&4)==0 ? b.D : -b.D)-pose.Z;
                            double edge=(pose.Distance-y*sn+z*cs)*tangent;
                            Require(edge>0 && Math.Abs(x)<edge*aspect*.58001 &&
                                Math.Abs(y*cs+z*sn)<edge*(visible+.00001),"Opening yard under HUD");
                        }
                    }
                }

                foreach(bool compact in new[]{false,true})
                foreach(float halfZ in new[]{54f,181,355,.5f*RidgeMap.SurveyDimensions(compact).Height})
                foreach(float tilt in new[]{28f,41,65})
                for(int yaw=0;yaw<360;yaw+=5)
                {
                    float halfX=.5f*RidgeMap.SurveyDimensions(compact).Width;
                    float d=RidgeLensFit.Board(halfX,halfZ,top,tilt,fov,aspect,yaw);
                    Require(Fits(d,aspect,tilt,yaw,halfX,halfZ,0,top,1,1),
                        "Rotating the survey cropped a bank or a high corner");
                }
            }
        }
    }
}
