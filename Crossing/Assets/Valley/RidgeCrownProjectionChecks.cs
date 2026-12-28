#nullable enable
#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // Independent corner enumeration, including the world wind box.
        // These are mathematical controls, not a rendered comparison.
        internal static void CheckHorizonScale()
        {
            const float fov=39,aspect=1920f/1080;
            float ty=Mathf.Tan(fov*.5f*Mathf.Deg2Rad),tx=ty*aspect;
            float my=Mathf.Tan(RiverMirror.WideFieldOfView(fov)*.5f*Mathf.Deg2Rad),mx=my*aspect;
            float direct=540/ty,reflected=360/my;
            float footprint=Mathf.Max(direct*(1+tx*tx+ty*ty),reflected*(1+mx*mx+my*my));
            static void Need(bool ok,string value)
            {
                if(!ok) throw new InvalidOperationException("Crown span control failed for "+value);
            }

            void Witness(float distance,float pitch,Vector3 half,float shear,float elevation,
                bool expected,string label)
            {
                var origin=new Vector3(0,ValleyFall.Water,0);
                var centre=origin+Vector3.up*elevation;
                var rotation=Quaternion.Euler(pitch,0,0);
                var eye=origin-rotation*Vector3.forward*distance;
                var matrix=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,rotation,Vector3.one).inverse;
                var both=new CrownProjection(matrix,.004f,tx,ty,mx,my);
                var pose=Matrix4x4.Translate(centre);
                pose.m01=shear;
                pose.m22=.97f;
                float Screen(bool water,float margin)
                {
                    float focal=water ? reflected : direct;
                    var lo=Vector2.one*float.PositiveInfinity;
                    var hi=Vector2.one*float.NegativeInfinity;
                    static Vector3 Signs(int i)=>new((i&1)==0 ? -1:1,(i&2)==0 ? -1:1,(i&4)==0 ? -1:1);
                    for(int i=0;i<64;i++)
                    {
                        var p=pose.MultiplyPoint3x4(Vector3.Scale(Signs(i),half))+Signs(i>>3)*margin;
                        if (water) p.y=2*ValleyFall.Water-p.y;
                        Vector3 local=Quaternion.Inverse(rotation)*(p-eye);
                        if (!(local.z>0)) return float.PositiveInfinity;
                        var pixel=new Vector2(local.x,local.y)*(focal/local.z);
                        lo=Vector2.Min(lo,pixel);
                        hi=Vector2.Max(hi,pixel);
                    }
                    return Mathf.Max(hi.x-lo.x,hi.y-lo.y);
                }
                float a=Screen(false,WindMargin),b=Screen(true,WindMargin);
                Need(expected==(a<=MaxSpanPixels && b<=MaxSpanPixels),label+" independent corners");
                var padded=new Bounds(centre,2*(half+Vector3.one*WindMargin));
                if(shear==0)
                {
                    bool stand=both.FitsStand(padded,footprint,footprint,3,MaxSpanPixels);
                    Need(!stand || expected,label+" aggregate outside source envelope");
                    if(expected) Need(stand,label+" missing distant stand");
                    Need(!both.FitsStand(padded,footprint,footprint,3,SprayPixels+1) &&
                        !both.FitsStand(padded,footprint,0,3,MaxSpanPixels),label+" invalid group optics");
                }
                Need(both.Fits(centre,half,pose,footprint)==expected,label+" selection");
                Need(!both.Fits(centre,half,pose,0),label+" missing scale");
                float main=direct*(1+tx*tx+ty*ty),water=reflected*(1+mx*mx+my*my);
                bool Direct(float scale)=>both.Fits(centre,half,pose,scale,0,1);
                bool Mirror(float scale)=>both.Fits(centre,half,pose,0,scale,2);
                Need(Direct(main)==(a<=MaxSpanPixels) && Mirror(water)==(b<=MaxSpanPixels) &&
                    both.Fits(centre,half,pose,main,water,3)==expected,label+" actual target extents");
                Need(!both.Fits(centre,half,pose,main,0,3) && !both.Fits(centre,half,pose,0,water,3) &&
                    !both.Fits(centre,half,pose,main,water,0) && !Direct(float.PositiveInfinity) &&
                    !Mirror(float.NaN),label+" incomplete viewport");
                if (expected)
                {
                    var box=new Bounds(centre,2*(half+Vector3.one*WindMargin));
                    Need(!FitsViewer(box,eye,footprint,MaxSpanPixels),label+" old sphere already sufficient");
                    Need(!both.Fits(centre,half,pose,2*footprint),label+" larger target");
                }
                if(label=="mirror") Need(a<MaxSpanPixels && b>MaxSpanPixels,"mirror-only rejection");
                if(label=="wind") Need(Screen(false,0)<MaxSpanPixels && a>MaxSpanPixels,"wind-only rejection");
            }

            Witness(3420,60,new(1,5,1),0,5,true,"whole");
            Witness(2020,60,new(1,2.4f,1),0,4,true,"half");
            Witness(2020,60,new(1,2.4f,1),2,4,false,"shear");
            Witness(2020,60,new(2.55f,1,1),0,4,false,"wind");
            Witness(2020,90,Vector3.one,0,-1880,false,"mirror");
            Witness(905,41,new(.75f,.38f,.65f),0,.6f,true,"low ground");
            Witness(905,41,new(.75f,.38f,.65f),1.8f,.6f,false,"tilted ground");
            Witness(35,60,Vector3.one,0,2,false,"command");
            Witness(5.9f,60,Vector3.one,0,2,false,"inspection");
            // A thin top and stem project to less than the full box at
            // 905 m. Either native mesh may extend the far upper branch.
            var tree=new[]{new Vector3(0,-5.6f,0),new Vector3(0,5.6f,0),
                new Vector3(-1.75f,-2.5f,0),new Vector3(1.75f,-2.5f,0),
                new Vector3(0,-2.5f,-1.75f),new Vector3(0,-2.5f,1.75f)};
            var extra=new[]{new Vector3(0,5.6f,1.75f)};
            var bounds=new Bounds(Vector3.zero,new Vector3(3.5f,11.2f,3.5f));
            var focus=Vector3.up*ValleyFall.Water;
            var facing=Quaternion.Euler(41,0,0);
            var position=focus-facing*Vector3.forward*905;
            var optics=new CrownProjection(Matrix4x4.Scale(new Vector3(1,1,-1))*
                Matrix4x4.TRS(position,facing,Vector3.one).inverse,.004f,tx,ty,mx,my);
            var model=Matrix4x4.Translate(focus);
            var thin=new CrownProfile(bounds,tree,tree);
            float mainScale=direct*(1+tx*tx+ty*ty),waterScale=reflected*(1+mx*mx+my*my);
            bool Accepted(CrownProfile profile)=>optics.FitsMiddle(profile,model,mainScale,waterScale,3);
            Need(!optics.Fits(focus,bounds.extents,model,footprint*MaxSpanPixels/SprayPixels) &&
                Accepted(thin),"middle taper");
            Need(!optics.FitsMiddle(thin,model,mainScale,waterScale,3,SprayPixels+1) &&
                !optics.FitsMiddle(thin,model,mainScale,waterScale,3,float.NaN),"invalid hysteresis");
            Need(!Accepted(new CrownProfile(bounds,tree,extra)) &&
                !Accepted(new CrownProfile(bounds,extra,tree)) &&
                !Accepted(new CrownProfile(bounds,tree,default)),"both middle meshes");
            Need(!optics.FitsMiddle(thin,model,mainScale,waterScale*2,3) &&
                optics.FitsMiddle(thin,model,mainScale,waterScale*2,1) &&
                !optics.FitsMiddle(thin,model,mainScale,0,3) &&
                !optics.FitsMiddle(thin,model,float.NaN,waterScale,3) &&
                !optics.FitsMiddle(thin,model,mainScale,waterScale,0),"middle mirror and missing scale");
            Debug.Log("CURRENT CROWN independent corners pass whole+half+scale+shear+wind+mirror+near+taper");
        }
    }
}
#endif
