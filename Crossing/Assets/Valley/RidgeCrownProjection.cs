#nullable enable
using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // An enclosing box gives a fir its widest branches at the tip and
        // root too. Store eight height bands over BOTH actual meshes. A
        // triangle joining two bands stays inside the projected vertex hull
        // when all vertices are in front of the camera. Empty bands impose
        // no artificial branches. One weakly held profile per native pair.
        private sealed class CrownProfile
        {
            private static readonly ConditionalWeakTable<Mesh,ConditionalWeakTable<Mesh,CrownProfile>> cache=new();
            private const int Bands=8;
            internal readonly Bounds[] Sections;
            internal static CrownProfile Read(Mesh source,Mesh middle) =>
                cache.GetOrCreateValue(source).GetValue(middle,candidate=>
                    source.isReadable && candidate.isReadable && source.bounds.Equals(candidate.bounds)
                        ? new CrownProfile(source.bounds,source.vertices,candidate.vertices)
                        : new CrownProfile(default,default,default));

            internal CrownProfile(Bounds box,ReadOnlySpan<Vector3> original,ReadOnlySpan<Vector3> candidate)
            {
                Sections=Array.Empty<Bounds>();
                if(original.IsEmpty || candidate.IsEmpty || !(box.size.y>0)) return;
                Span<Vector3> lo=stackalloc Vector3[Bands],hi=stackalloc Vector3[Bands];
                for(int i=0;i<Bands;i++)
                {
                    lo[i]=Vector3.positiveInfinity;
                    hi[i]=Vector3.negativeInfinity;
                }
                float bottom=box.min.y,scale=Bands/box.size.y;
                for(int set=0;set<2;set++)
                foreach(var v in set==0 ? original : candidate)
                {
                    if(!float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)) return;
                    int bin=Mathf.Clamp(Mathf.FloorToInt((v.y-bottom)*scale),0,Bands-1);
                    lo[bin]=Vector3.Min(lo[bin],v);
                    hi[bin]=Vector3.Max(hi[bin],v);
                }
                int count=0;
                for(int i=0;i<Bands;i++) if(lo[i].x<=hi[i].x) count++;
                Sections=new Bounds[count];
                int n=0;
                for(int i=0;i<Bands;i++) if(lo[i].x<=hi[i].x)
                    Sections[n++]=new Bounds((lo[i]+hi[i])*.5f,hi[i]-lo[i]);
            }
        }

        // A tall fir seen from overhead is much smaller than its bounding
        // sphere. Test the existing final mesh box after scale, grade, yaw
        // and shear, without transforming each vertex or allocating per site.
        private readonly struct CrownProjection
        {
            private readonly Vector4 right,up,depth;
            private readonly float near;
            private readonly double direct,mirror;

            internal CrownProjection(Matrix4x4 view,float clip,float x,float y,float mx,float my)
            {
                right=view.GetRow(0);
                up=view.GetRow(1);
                depth=-view.GetRow(2);
                near=clip;
                // ViewerFootprint supplies max(focalPixels * cornerFactor)
                // across the actual targets. Dividing it by each lens's own
                // factor bounds that lens even if the mirror is the larger.
                direct=1.0/(1+(double)x*x+(double)y*y);
                mirror=1.0/(1+(double)mx*mx+(double)my*my);
            }

            internal static CrownProjection Read(Camera lens)
            {
                if (lens.orthographic || lens.stereoEnabled || lens.usePhysicalProperties ||
                    !(lens.nearClipPlane>0 && lens.aspect>0)) return default;
                var p=lens.projectionMatrix;
                if (!(p.m00>0 && p.m11>0) || p.m30!=0 || p.m31!=0 || p.m32!=-1 || p.m33!=0 ||
                    p.m01!=0 || p.m10!=0 || p.m02!=0 || p.m12!=0) return default;
                float my=Mathf.Tan(.5f*Mathf.Deg2Rad*RiverMirror.WideFieldOfView(lens.fieldOfView));
                return new CrownProjection(lens.worldToCameraMatrix,lens.nearClipPlane,
                    1/p.m00,1/p.m11,my*lens.aspect,my);
            }

            internal bool Matches(in CrownProjection b) =>
                right.Equals(b.right) && up.Equals(b.up) && depth.Equals(b.depth) &&
                near==b.near && direct==b.direct && mirror==b.mirror;

            // Support of a transformed local box in a world-space direction.
            // Pose columns need not be orthogonal. Wind occurs in world space
            // after the transform, so it is independent of the kit's scale.
            private static double Radius(in Matrix4x4 m,Vector3 half,double x,double y,double z) =>
                Math.Abs(x*m.m00+y*m.m10+z*m.m20)*half.x+
                Math.Abs(x*m.m01+y*m.m11+z*m.m21)*half.y+
                Math.Abs(x*m.m02+y*m.m12+z*m.m22)*half.z+
                WindMargin*(Math.Abs(x)+Math.Abs(y)+Math.Abs(z));

            private static double Centre(Vector4 row,Vector3 c) =>
                (double)row.x*c.x+(double)row.y*c.y+(double)row.z*c.z+row.w;

            private bool Axis(Vector4 row,Vector3 c,Vector3 half,in Matrix4x4 m,
                double q,double sign,double permitted)
            {
                // For a corner offset h about c and centre coordinate r=X/Z:
                // (X+dX)/(Z+dZ)-r = ((row-r*depth).h)/(Z+dZ).
                // A single lower depth bound encloses both extremal corners.
                double r=Centre(row,c)/q;
                return Radius(m,half,row.x-r*depth.x,(row.y-r*depth.y)*sign,
                    row.z-r*depth.z)<=permitted;
            }

            private bool One(Vector3 c,Vector3 half,in Matrix4x4 m,double sign,double focal)
            {
                double q=Centre(depth,c);
                double closest=q-Radius(m,half,depth.x,depth.y*sign,depth.z);
                if (!(closest>near && focal>0 && double.IsFinite(closest))) return false;
                // Leave a small inward rounding margin at the exact handoff.
                double permitted=MaxSpanPixels*.5*closest/(focal*1.0001);
                return Axis(right,c,half,m,q,sign,permitted) && Axis(up,c,half,m,q,sign,permitted);
            }

            // Keep the width of the UNION. Testing each band separately
            // could turn a tall plant into several tiny, unrelated pieces.
            private bool Within(CrownProfile profile,in Matrix4x4 m,double sign,double focal,float span)
            {
                if(!(focal>0 && double.IsFinite(focal))) return false;
                double width=span/(focal*1.0001);
                double left=double.PositiveInfinity,bottom=left,rightmost=-left,top=-left;
                foreach(var b in profile.Sections)
                {
                    var c=m.MultiplyPoint3x4(b.center);
                    if(sign<0) c.y=2*ValleyFall.Water-c.y;
                    double q=Centre(depth,c);
                    double closest=q-Radius(m,b.extents,depth.x,depth.y*sign,depth.z);
                    if(!(closest>near && double.IsFinite(closest))) return false;
                    double x=Centre(right,c)/q,y=Centre(up,c)/q;
                    double dx=Radius(m,b.extents,right.x-x*depth.x,
                        (right.y-x*depth.y)*sign,right.z-x*depth.z)/closest;
                    double dy=Radius(m,b.extents,up.x-y*depth.x,
                        (up.y-y*depth.y)*sign,up.z-y*depth.z)/closest;
                    left=Math.Min(left,x-dx);
                    rightmost=Math.Max(rightmost,x+dx);
                    bottom=Math.Min(bottom,y-dy);
                    top=Math.Max(top,y+dy);
                    if(!(rightmost-left<=width && top-bottom<=width)) return false;
                }
                return true;
            }

            internal bool FitsMiddle(CrownProfile profile,in Matrix4x4 m,
                float mainPixels,float waterPixels,int cameras,float span=SprayPixels)
            {
                if(!(span>0 && span<=SprayPixels) || !(near>0) || (uint)(cameras-1)>2 || profile.Sections.Length==0 ||
                   m.m30!=0 || m.m31!=0 || m.m32!=0 || m.m33!=1) return false;
                return ((cameras&1)==0 || Within(profile,m,1,mainPixels*direct,span)) &&
                       ((cameras&2)==0 || Within(profile,m,-1,waterPixels*mirror,span));
            }

            // The member and native pair boxes already include world wind.
            // Remove that padding once before One adds it in camera space.
            internal bool FitsStand(Bounds wind,float mainPixels,float waterPixels,int cameras,float span)
            {
                if(!(span>0 && span<=SprayPixels)) return false;
                float scale=MaxSpanPixels/span;
                return Fits(wind.center,wind.extents-Vector3.one*WindMargin,Matrix4x4.identity,
                    mainPixels*scale,waterPixels*scale,cameras);
            }

            internal bool Fits(Vector3 centre,Vector3 half,in Matrix4x4 m,float pixels) =>
                Fits(centre,half,m,pixels,pixels,3);

            // A projected footprint belongs to its actual camera. Restrict
            // the test only when its layer or direct frustum excludes a view.
            internal bool Fits(Vector3 centre,Vector3 half,in Matrix4x4 m,
                float mainPixels,float waterPixels,int cameras)
            {
                if (!(near>0) || (uint)(cameras-1)>2 || !(half.x>0 && half.y>0 && half.z>0) ||
                    m.m30!=0 || m.m31!=0 || m.m32!=0 || m.m33!=1) return false;
                if ((cameras&1)!=0 && (!(mainPixels>0 && float.IsFinite(mainPixels)) ||
                    !One(centre,half,m,1,mainPixels*direct))) return false;
                if ((cameras&2)==0) return true;
                if (!(waterPixels>0 && float.IsFinite(waterPixels))) return false;
                // RiverMirror reflects the pose about the water. Its image
                // reversal and oblique depth clip do not enlarge x/y span.
                centre.y=2*ValleyFall.Water-centre.y;
                return One(centre,half,m,-1,waterPixels*mirror);
            }
        }
    }
}
