#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Offline editable source for the two receiving shelters. Local metres, Y up.
    // The site turns 180 degrees. The commissioning light is at negative Z.
    // Only the support is in this mesh. Stock, glass and the roof
    // equipment remain native instances under RidgeIndustry's fittings node.
    public static class RidgeDepotsAuthor
    {
        const uint Chalk=0x01d9d7c8, Graphite=0x333b42, Strip=0xbfffc878;
        const uint Lining=0x1256b3, Porcelain=0x01dddbd0, Cast=0x4c5054;
        const float Roof=3.455f, Post=1.82f, Nose=-1.48f, Rear=.78f;
        public static Mesh Take(string key,int lod)
        {
            if (lod<0 || lod>1) throw new ArgumentOutOfRangeException(nameof(lod));
            bool far=lod!=0;
            var model=key switch
            {
                "DockCanopyCU" => Canopy(Chalk,far),
                "DockCanopyFS" => Canopy(Graphite,far),
                "DepotCanopyCU" => Custodians(far),
                "DepotCanopyFS" => FarShore(far),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            return model.Bake(key+"_LOD"+lod,true);
        }

        // Recovery control only. Exact RidgeWardKit.Canopy archive member.
        static ValleyMesh Canopy(uint finish,bool distant)
        {
            var canopy=new ValleyMesh();
            for(int j=-1;j<=1;j+=2)
            {
                Vector3 front=new Vector3(j*1.82f,0,-1.48f);
                canopy.Pipe(front,front+Vector3.up*3.36f,.107f,finish,distant ? 6 : 8);
                if(!distant)
                {
                    Vector3 rear=new Vector3(j*1.82f,0,.78f);
                    canopy.Pipe(rear,rear+Vector3.up*3.36f,.107f,finish);
                }
            }
            canopy.Housing(new Vector3(0,3.29f,0),new Vector3(4.74f,.33f,4.21f),
                .34f,distant ? 0 : .084f,finish);
            canopy.Box(0,3.12f,-1.81f,2.86f,.068f,.068f,Strip);
            return canopy;
        }

        // From left toe up the outside of the portico and down to the right.
        // Each station carries the outside point and its corresponding return.
        readonly struct Pair
        {
            internal readonly Vector2 outer,inner;
            internal Pair(float x,float y,float a,float b)
            {
                outer=new Vector2(x,y);inner=new Vector2(a,b);
            }
        }
        static Vector3 At(Vector2 p,float z) => new Vector3(p.x,p.y,z);

        // Loft all four exposed strips. The end profiles own their true cut
        // faces. The middle rings carry no caps or hidden duplicate surfaces.
        static void Hood(ValleyMesh m,uint paint,params (float z,Pair[] section)[] rings)
        {
            for (int k=0;k<rings.Length;k++)
            {
                var (z,p)=rings[k];
                for (int i=1;i<p.Length;i++)
                {
                    Vector3 a=At(p[i-1].outer,z), b=At(p[i].outer,z);
                    Vector3 c=At(p[i].inner,z), d=At(p[i-1].inner,z);
                    if (k==0) m.Quad(a,b,c,d,paint);
                    if (k==rings.Length-1) m.Quad(d,c,b,a,paint);
                    if (k==0) continue;
                    var (z0,q)=rings[k-1];
                    Vector3 e=At(q[i-1].outer,z0), f=At(q[i].outer,z0);
                    Vector3 g=At(q[i].inner,z0), h=At(q[i-1].inner,z0);
                    // Nonplanar planes at transitions have two real normals.
                    m.Triangle(e,a,b,paint);m.Triangle(e,b,f,paint);
                    m.Triangle(h,g,c,paint);m.Triangle(h,c,d,paint);
                    if (i==1) {m.Triangle(e,h,d,paint);m.Triangle(e,d,a,paint);}
                    if (i==p.Length-1) {m.Triangle(f,b,c,paint);m.Triangle(f,c,g,paint);}
                }
            }
        }
        static void TaskStrip(ValleyMesh m)
        {
            // Signed coordinates, shared with the live loading spot.
            m.Box(0,3.12f,-1.81f,2.86f,.068f,.068f,Strip);
        }

        // CU-Y21 and CU-B01. A wide falling spring over the weighing window,
        // a short tight turn over the stock aisle and a recessed cobalt jamb.
        // The open waist between the end rings clears BOTH seat orientations
        // of EastWeighBay. Its stock wall reaches 3.149 m, counter 1.29 m.
        static ValleyMesh Custodians(bool far)
        {
            var m=new ValleyMesh();
            // The low reveal falls just outside each receiver. The original
            // forward pilots are freestanding guards. The aft pair bears
            // on the low soffit beside the unchanged stock and glazing.
            Pair[] mouth={
                new(-2.294f,0,-2.019f,0),
                new(-2.294f,.78f,-2.019f,.78f),
                new(-2.250f,1.247f,-1.882f,1.134f),
                new(-2.132f,1.723f,-1.729f,1.535f),
                new(-1.946f,2.155f,-1.52f,1.911f),
                new(-1.698f,2.53f,-1.257f,2.227f),
                new(-1.412f,2.828f,-.96f,2.469f),
                new(-1.103f,3.051f,-.641f,2.646f),
                new(-.768f,3.22f,-.334f,2.774f),
                new(-.41f,3.334f,-.031f,2.869f),
                new(-.034f,3.411f,.260f,2.946f),
                new(.358f,3.447f,.54f,2.989f),
                new(.735f,Roof,.841f,3.002f),
                new(1.225f,Roof,1.162f,2.997f),
                new(1.552f,3.423f,1.345f,2.977f),
                new(1.849f,3.304f,1.504f,2.913f),
                new(2.073f,3.099f,1.628f,2.792f),
                new(2.218f,2.824f,1.696f,2.615f),
                new(2.274f,2.491f,1.751f,2.409f),
                new(2.294f,1.55f,1.877f,1.517f),
                new(2.294f,.79f,2.019f,.78f),
                new(2.294f,0,2.019f,0)
            };
            // The stock wall lives under x ±1.98. Start the shoulder roll
            // directly above it. The upper arc stays crowned at the rack.
            const float soffit=3.149f;
            Pair[] waist={
                new(-2.35f,1.435f,-2.123f,1.435f),
                new(-2.363f,1.826f,-2.131f,1.822f),
                new(-2.37f,2.192f,-2.137f,2.193f),
                new(-2.365f,2.544f,-2.13f,2.543f),
                new(-2.344f,2.84f,-2.115f,2.798f),
                new(-2.297f,3.065f,-2.092f,2.964f),
                new(-2.201f,3.243f,-2.057f,3.083f),
                new(-2.054f,3.362f,-2.022f,3.143f),
                new(-1.855f,3.432f,-1.997f,soffit),
                new(-1.606f,Roof,-1.673f,soffit),
                new(-.943f,Roof,-.943f,soffit),
                new(-.228f,Roof,-.228f,soffit),
                new(.59f,Roof,.59f,soffit),
                new(1.606f,Roof,1.673f,soffit),
                new(1.855f,3.432f,1.997f,soffit),
                new(2.054f,3.362f,2.022f,3.143f),
                new(2.201f,3.243f,2.057f,3.083f),
                new(2.297f,3.065f,2.092f,2.964f),
                new(2.344f,2.84f,2.115f,2.798f),
                new(2.365f,2.544f,2.130f,2.543f),
                new(2.37f,2.192f,2.137f,2.193f),
                new(2.35f,1.435f,2.123f,1.435f)
            };
            var rings=new List<(float z,Pair[] section)>();
            int steps=far?4:8;
            // Match curve parameters before moving the end stations. The
            // cantilevered middle bays have a higher, arched counter reveal.
            for(int end=-1;end<=1;end+=2)
            {
                for(int i=0;i<=steps;i++)
                {
                    float u=end<0 ? (float)i/steps : 1-(float)i/steps;
                    float z=end*Mathf.Lerp(end<0?1.745f:1.835f,1.313f,u);
                    float t=u*u*(3-2*u);
                    var section=new Pair[mouth.Length];
                    for(int j=0;j<section.Length;j++)
                    {
                        var a=Vector2.Lerp(mouth[j].outer,waist[j].outer,t);
                        var b=Vector2.Lerp(mouth[j].inner,waist[j].inner,t);
                        // The first half of each return bears directly on
                        // the pad. Lift the sole only in the inner half.
                        if (j==0 || j==section.Length-1)
                        {
                            float v=Mathf.Max(0,2*u-1);
                            float lift=v*v*(3-2*v);
                            a.y=waist[j].outer.y*lift;
                            b.y=waist[j].inner.y*lift;
                        }
                        section[j]=new Pair(a.x,a.y,b.x,b.y);
                    }
                    rings.Add((z,section));
                }
                if (end<0)
                {
                    for(int k=1;k<(far?4:8);k++)
                    {
                        float u=(float)k/(far?4:8);
                        var q=(Pair[])waist.Clone();
                        float lift=.65f*Mathf.Sin(Mathf.PI*u);
                        foreach(int j in new[]{0,1,2,3,19,20,21})
                        {
                            float w=j<4 ? 1-j/4f : 1-(21-j)/3f;
                            Vector2 a=q[j].outer,b=q[j].inner;
                            q[j]=new Pair(a.x,a.y+w*lift,b.x,b.y+w*lift);
                        }
                        rings.Add((Mathf.Lerp(-1.313f,1.313f,u),q));
                    }
                }
            }
            Hood(m,Chalk,rings.ToArray());
            // Short cradle under each garden. Roof proper stays rounded
            // beyond the two local planting footprints.
            for(int side=-1;side<=1;side+=2)
                m.Box(1.875f*side,Roof-.085f,side<0?-.53f:.49f,.538f,.17f,1.562f,Chalk);
            Pair[] lining={
                new(-.664f,0,-.506f,0),
                new(-.664f,2.30f,-.506f,2.3f),
                new(-.633f,2.494f,-.488f,2.417f),
                new(-.541f,2.652f,-.428f,2.521f),
                new(-.382f,2.78f,-.319f,2.619f),
                new(.127f,2.959f,.166f,2.778f),
                new(.625f,3.038f,.645f,2.847f),
                new(1.17f,3.038f,1.142f,2.847f),
                new(1.359f,3.005f,1.276f,2.828f),
                new(1.526f,2.910f,1.403f,2.757f),
                new(1.635f,2.773f,1.476f,2.645f),
                new(1.683f,2.594f,1.506f,2.509f),
                new(1.695f,2.404f,1.514f,2.401f),
                new(1.695f,0,1.514f,0)
            };
            Hood(m,Lining,(-1.684f,lining),(-1.391f,lining));
            Hood(m,Lining,(1.39f,lining),(1.759f,lining));
            // Original lower contacts remain exposed beside the cheeks.
            // Rear pilots meet the tall roof beside the unchanged glass.
            for(int s=-1;s<=1;s+=2)
            {
                Vector3 p=new Vector3(s*Post,0,Rear);
                m.Pipe(p,p+Vector3.up*soffit,.107f,Chalk,far?6:8);
                p=new Vector3(s*Post,0,Nose);
                m.Pipe(p,p+Vector3.up*.913f,.107f,Chalk,far?6:8);
            }
            // The task fixture projects just forward of the shell face.
            m.Box(0,3.18f,-1.802f,2.928f,.052f,.097f,Graphite);
            m.Box(.58f,3.18f,-1.748f,1.31f,.052f,.098f,Graphite);
            TaskStrip(m);
            return m;
        }

        // Reuse the stock beam basis. Compute the eight corners once for
        // all six faces. Reapplying rotated half-extents in each face order
        // left up to 0.06 micrometre disagreements at the old web corners.
        static void Brace(ValleyMesh m,Vector3 a,Vector3 b,float width,float height,uint tint)
        {
            Vector3 axis=(b-a).normalized;
            Vector3 u=Vector3.Cross(Vector3.up,axis).normalized*(width*.5f);
            Vector3 v=Vector3.Cross(axis,u).normalized*(height*.5f);
            Vector3 p=a-u-v, q=a+u-v, r=a+u+v, s=a-u+v;
            Vector3 t=b-u-v, w=b+u-v, x=b+u+v, y=b-u+v;
            Color color=new Color32((byte)(tint>>16),(byte)(tint>>8),(byte)tint,(byte)(tint>>24));
            Color32 paint=color.linear;
            void Face(Vector3 e,Vector3 f,Vector3 g,Vector3 h)
            {
                float wide=(f-e).magnitude, high=(h-e).magnitude;
                Vector3 n=Vector3.Cross(f-e,h-e).normalized;
                int start=m.Add(e,n,paint,new Vector4(0,0,wide,high));
                m.Add(f,n,paint,new Vector4(wide,0,0,high));
                m.Add(g,n,paint,new Vector4(wide,high,0,0));
                m.Add(h,n,paint,new Vector4(0,high,wide,0));
                m.Face(start,start+1,start+2,start+3);
            }
            Face(p,s,r,q); Face(t,w,x,y);
            Face(p,q,w,t); Face(q,r,x,w); Face(r,s,y,x); Face(s,p,t,y);
        }

        // FS-Y22 body, FS-B01 exposed loading end. Never add a door or a
        // second floor to the ground rack. All braces are outside the load.
        static ValleyMesh FarShore(bool far)
        {
            var m=new ValleyMesh();
            const float shoulder=2.26f, edge=1.574f, beam=2.747f;
            Pair[] port={
                new(-shoulder,.245f,-2.014f,.245f),
                new(-shoulder,.816f,-2.014f,.793f),
                new(-shoulder,1.178f,-1.717f,1.134f),
                new(-shoulder,beam,-1.717f,2.501f),
                new(-edge,Roof,-1.475f,2.906f),
                new(-1.277f,Roof,-1.277f,3.381f),
                new(1.277f,Roof,1.277f,3.381f),
                new(edge,Roof,1.475f,2.906f),
                new(shoulder,beam,1.717f,2.501f),
                new(shoulder,1.178f,1.717f,1.134f),
                new(shoulder,.816f,2.014f,.793f),
                new(shoulder,.245f,2.014f,.245f)
            };
            // Main deck bears the field rack. Outer fascia stops before the
            // two glass screens. The right and left chamfers clear the axles.
            Pair[] vault={
                new(-shoulder,2.50f,-2.02f,2.50f),
                new(-shoulder,3.091f,-2.02f,2.91f),
                new(-2.036f,Roof,-1.855f,3.17f),
                new(2.036f,Roof,1.855f,3.17f),
                new(shoulder,3.091f,2.02f,2.91f),
                new(shoulder,2.50f,2.02f,2.50f)
            };
            Hood(m,Porcelain,(-1.576f,vault),(1.576f,vault));
            Hood(m,Porcelain,(-1.761f,port),(-1.576f,port));
            Hood(m,Porcelain,(1.576f,port),(1.761f,port));
            for(int s=-1;s<=1;s+=2)
            {
                float header=s*1.667f;
                m.Box(0,2.959f,header,2.96f,.106f,.171f,Porcelain);
                if(s<0) m.Box(0,3.178f,header,2.733f,.074f,.156f,Porcelain);
                const int panels=6;
                for(int j=0;j<panels;j++)
                {
                    float x0=Mathf.Lerp(-1.277f,1.277f,(float)j/panels);
                    float x1=Mathf.Lerp(-1.277f,1.277f,(float)(j+1)/panels);
                    float low=s<0?3.21f:3.006f;
                    Brace(m,new Vector3(x0,(j&1)==0?low:3.389f,header),
                           new Vector3(x1,(j&1)==0?3.389f:low,header),.115f,.056f,Porcelain);
                }
                float x=s*2.11f;
                // Rocker and recessed foot, centred over the foundation.
                m.Housing(new Vector3(2.018f*s,.125f,0),new Vector3(.692f,.25f,3.705f),.092f,.044f,Cast);
                m.Box(x,.334f,0,.262f,.18f,3.358f,Graphite);
                m.Box(x,2.47f,0,.199f,.17f,3.316f,Porcelain);
                // Working connectors at both legacy service coordinates.
                foreach(float z in new[]{Nose,Rear})
                {
                    // The glass edges stop at |x| = 1.82 above the .93 m sill.
                    // Form a rebated seat there. Keep the lower coupling centred.
                    m.Box(Post*s,.577f,z,.207f,.676f,.192f,Porcelain);
                    m.Box((Post+.1035f)*s,1.709f,z,.207f,1.664f,.192f,Porcelain);
                    m.Box((Post+.181f)*s,2.49f,z,.362f,.17f,.181f,Porcelain);
                }
                const int count=3;
                const float reach=1.585f;
                for(int i=0;i<=count;i++)
                {
                    float z=Mathf.Lerp(-reach,reach,(float)i/count);
                    m.Box(x,1.433f,z,.211f,2.087f,.128f,Porcelain);
                    if (i==0) continue;
                    float start=Mathf.Lerp(-reach,reach,(float)(i-1)/count);
                    Brace(m,new Vector3(x+.066f*s,.421f,start),new Vector3(x+.066f*s,2.433f,z),.115f,.132f,Porcelain);
                    Brace(m,new Vector3(x-.066f*s,2.433f,start),new Vector3(x-.066f*s,.421f,z),.115f,.132f,Porcelain);
                }
            }
            // Frame the lamp on the working side without changing its position.
            m.Box(0,3.186f,-1.791f,2.964f,.064f,.121f,Graphite);
            TaskStrip(m);
            return m;
        }
    }
}
#endif
