#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // B03 tower geometry. Keep the original nested rigid groups and
    // the bearing, duty outlet and command-roof placement. Unity metres, +Z fire.
    public static class RidgeTowersAuthor
    {
        const uint Seal=0x1d252b, Iron=0x454950, Steel=0x939b9f, Hinge=0xa67543;
        const uint Carbon=0x01383639, Ceramic=0x0156504d, Brass=0xc79a45, Foil=0xe7ac48;
        const uint Porcelain=0xe4e5df, Backing=0xabb8bc, Blue=0x285b88, Cobalt=0x1142ae;
        const uint Warm=0x82ffc786, Cool=0x593783fa;
        const float Race=2.36f, Axis=.48f, Mouth=1.03f;

        static Vector3 P(float x,float y,float z) => new Vector3(x,y,z);
        static Vector3 Up(float h) => Vector3.up*h;
        static int Detail(int level,int near,int mid,int far) => level==0 ? near : level==1 ? mid : far;
        static readonly int[] Sides={-1,1};

        public static Mesh Take(string key,int lod)
        {
            if ((uint)lod>2) throw new ArgumentOutOfRangeException(nameof(lod));
            ValleyMesh source=key switch
            {
                "WatchTowerCU_Base" => CityBase(lod),
                "WatchTowerCU_Turret" => CityHead(lod),
                "WatchTowerFS_Base" => ShoreBase(lod),
                "WatchTowerFS_Turret" => ShoreHead(lod),
                _ => throw new ArgumentException(key)
            };
            Mesh model=source.Bake(key+"_LOD"+lod,true);
            // Only the fixed architecture faces the near service approach. The parent,
            // local pivot, optical axes, gun bearing and authorized yaw all remain intact.
            if (key.EndsWith("_Base",StringComparison.Ordinal))
            {
                var q=Quaternion.Euler(0,key=="WatchTowerCU_Base"?-30f:-49f,0);
                var v=model.vertices; var n=model.normals;
                for(int i=0;i<v.Length;i++){v[i]=q*v[i]; n[i]=q*n[i];}
                model.vertices=v;
                model.normals=n;
                model.RecalculateBounds();
            }
            return model;
        }

        // Closed revolved profiles. Use the identical first sample again at each closing
        // seam. Flat cut faces and sloped walls share boundaries, not interpolated normals.
        static void Drum(ValleyMesh m,int n,float y0,float y1,float r0,float r1,uint paint,
                         float axisZ=0,float aspect=1,float cut=0)
        {
            Vector3 a=P(0,y0,axisZ), b=P(0,y1,axisZ);
            Vector3 radial(int i)
            {
                float t=2*Mathf.PI*(i==n && cut==0 ? 0 : i)/(float)n;
                float angle=cut+(1-cut/Mathf.PI)*t;
                return P(Mathf.Sin(angle),0,-Mathf.Cos(angle)*aspect);
            }
            for(int i=0;i<n;i++)
            {
                var d=radial(i);var e=radial(i+1);
                var p=a+d*r0;var q=b+d*r1;var r=b+e*r1;var s=a+e*r0;
                m.Quad(p,q,r,s,paint);
                m.Triangle(a,p,s,paint);
                m.Triangle(b,r,q,paint);
                if(cut>0 && i==0)m.Quad(a,b,q,p,paint);
                if(cut>0 && i==n-1)m.Quad(a,s,r,b,paint);
            }
        }

        // A real bore. The duty point is the centre of the annulus at local +Z.
        // The end wall is recessed, never an opaque cap in front of a socket.
        static void Tube(ValleyMesh m,int n,float h,float aft,float end,float outer,float inner,uint metal)
        {
            var a=P(0,h,aft);var b=P(0,h,end);
            Vector3 radial(int i)
            {
                float t=2*Mathf.PI*(i%n)/n;
                return P(Mathf.Cos(t),Mathf.Sin(t),0);
            }
            for(int i=0;i<n;i++)
            {
                var d=radial(i);var e=radial(i+1);
                m.Quad(a+d*outer,a+e*outer,b+e*outer,b+d*outer,metal);
                m.Quad(a+e*inner,a+d*inner,b+d*inner,b+e*inner,Seal);
                m.Quad(b+d*outer,b+e*outer,b+e*inner,b+d*inner,Steel);
                m.Quad(a+d*inner,a+e*inner,a+e*outer,a+d*outer,metal);
            }
        }

        // A curved, swept arch or fin. Each station joins an outer line to the return,
        // then continues through the visible thickness to the rear face. Track winding
        // from the first section in the local XY plane before mirroring. G1 stations.
        readonly struct Rail
        {
            internal readonly Vector3 A,B;
            internal readonly float Depth;
            internal Rail(float x,float y,float u,float v,float z=0)
            { A=P(x,y,0); B=P(u,v,0); Depth=z; }
        }
        // A single shallow rolled skin covers the two unequal station spacings
        // at each arch. Depth and slope depend on the position, never on the
        // order in which the jamb, spring and crown samples were taken.
        static float Depth(Vector3 p)
        {
            float u=Mathf.Abs(p.x)-.35f,v=p.y-.98f;
            return .464f-.310f*u-.083f*v+.012f*u*u+.011f*v*v;
        }

        static Vector3 SkinNormal(Vector3 p)
        {
            float u=Mathf.Abs(p.x)-.35f,v=p.y-.98f;
            return P(Mathf.Sign(p.x)*(.310f-.024f*u),.083f-.022f*v,Mathf.Sign(p.z)).normalized;
        }

        static void Ribbon(ValleyMesh m,Rail[] stations,uint color,int side=1,bool cross=false,int link=-1,bool joined=false)
        {
            Vector3 q(Rail r,bool outer,int z)
            {
                var p=outer?r.A:r.B;
                return cross ? P(-z*r.Depth,p.y,p.x) : P(p.x*side,p.y,z*Depth(p));
            }
            var first=stations[0];var last=stations[stations.Length-1];
            var facing=Vector3.Cross(first.B-first.A,stations[1].A-first.A).z*side;
            void face(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                if(facing<0) m.Quad(a,d,c,b,color);
                else m.Quad(a,b,c,d,color);
            }
            Color source=new Color32((byte)(color>>16),(byte)(color>>8),(byte)color,(byte)(color>>24));
            Color32 tint=source.linear;
            int vertex(Vector3 p)=>m.Add(p,SkinNormal(p),tint);
            void skin(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                if(cross) face(a,b,c,d);
                else if(facing<0) m.Face(vertex(a),vertex(d),vertex(c),vertex(b));
                else m.Face(vertex(a),vertex(b),vertex(c),vertex(d));
            }
            for(int i=1;i<stations.Length;i++)
            {
                var a=stations[i-1]; var b=stations[i];
                skin(q(a,true,1),q(a,false,1),q(b,false,1),q(b,true,1));
                skin(q(a,false,-1),q(a,true,-1),q(b,true,-1),q(b,false,-1));
                if(i!=link) face(q(a,true,-1),q(a,true,1),q(b,true,1),q(b,true,-1));
                face(q(a,false,1),q(a,false,-1),q(b,false,-1),q(b,false,1));
            }
            if(!joined) face(q(first,true,-1),q(first,false,-1),q(first,false,1),q(first,true,1));
            face(q(last,true,1),q(last,false,1),q(last,false,-1),q(last,true,-1));
        }

        static ValleyMesh CityBase(int level)
        {
            var m=new ValleyMesh();
            int n=Detail(level,32,20,12);
            Drum(m,n,0,.050f,1.044f,1.036f,Iron);
            // The outside edge, curved return, neck and lift jamb are intentionally
            // separate traces. Both porches end on a service wall well behind the ribs.
            // At the arch crown the return changes direction. Continue the outside
            // edge directly into the upper swept neck. The two sections share their
            // four boundary vertices without a buried cap or an overlapping collar.
            var legs=new[]
            {
                new Rail(1.034f,0.046f,0.831f,0.046f),
                new Rail(1.009f,0.202f,0.804f,0.231f),
                new Rail(0.960f,0.427f,0.759f,0.466f),
                new Rail(0.895f,0.663f,0.704f,0.679f),
                new Rail(0.801f,0.915f,0.640f,0.847f),
                new Rail(0.691f,1.147f,0.583f,0.939f),
                new Rail(0.590f,1.352f,0.536f,0.991f),
                new Rail(0.540f,1.454f,0.492f,1.026f),
                new Rail(0.490f,1.567f,0.423f,1.064f),
                new Rail(0.128f,1.567f,0.374f,1.072f),
                new Rail(0.126f,1.472f,0.338f,1.067f),
                new Rail(0.124f,1.390f,0.311f,1.055f),
                new Rail(0.124f,1.292f,0.290f,1.034f),
                new Rail(0.122f,1.206f,0.279f,1.000f),
                new Rail(0.121f,1.002f,0.270f,0.942f),
                new Rail(0.127f,0.768f,0.266f,0.829f),
                new Rail(0.129f,0.395f,0.272f,0.428f),
                new Rail(0.132f,0.046f,0.296f,0.046f)
            };
            const int neckEdge=9;
            var throat=new[]
            {
                new Rail(legs[neckEdge-1].A.x,legs[neckEdge-1].A.y,
                         legs[neckEdge].A.x,legs[neckEdge].A.y),
                new Rail(.434f,1.697f,.124f,1.697f),
                new Rail(.404f,1.817f,.123f,1.817f),
                new Rail(.400f,1.910f,.122f,1.910f),
                new Rail(.411f,1.992f,.121f,1.992f),
                new Rail(.434f,2.066f,.120f,2.066f),
                new Rail(.476f,2.133f,.119f,2.133f),
                new Rail(.552f,2.207f,.118f,2.207f)
            };
            foreach(int s in Sides)
            {
                Ribbon(m,legs,Porcelain,s,link:neckEdge);
                Ribbon(m,throat,Porcelain,s,joined:true);
                m.Housing(P(s*.492f,.418f,0),P(.649f,.745f,.290f),.074f,.054f,Iron);
                m.Housing(P(s*.411f,.912f,0),P(.493f,.368f,.318f),.06f,.052f,Steel);
            }
            // Shaft and cabin volumes. The opaque working preview cannot stand in for
            // transmissive glass. Keep the gallery and lift checks open until assembled.
            m.Box(0,1.119f,0,.257f,2.15f,.726f,Seal);
            m.Pipe(P(0,.049f,-.461f),P(0,2.208f,-.461f),.134f,Cobalt,n);
            m.Pipe(P(0,.050f,-.549f),P(0,.51f,-.549f),.153f,Blue,n);
            m.Pipe(P(0,1.085f,-.488f),P(0,1.533f,-.488f),.143f,Backing,n);
            Drum(m,n,2.186f,2.286f,.667f,.701f,Steel);
            Drum(m,n,2.278f,Race,.623f,.611f,Seal);
            return m;
        }

        static ValleyMesh CityHead(int level)
        {
            var m=new ValleyMesh();
            int n=Detail(level,36,24,12);
            Drum(m,n,0,.113f,.501f,.585f,Iron);
            // Transverse gallery, drawn back at the working cheek. Keep the broad roof
            // diameter, leave room for both barrels, and close the glazing in a recess.
            float aspect=.815f;
            float z=-.245f;
            Drum(m,n,.099f,.202f,.644f,.827f,Backing,z,aspect);
            Drum(m,n,.2f,.314f,.827f,.904f,Porcelain,z,aspect);
            Drum(m,n,.303f,.531f,.812f,.829f,Cobalt,z,aspect);
            Drum(m,n,.521f,.586f,.902f,.881f,Porcelain,z,aspect);
            Drum(m,n,.585f,.704f,.881f,.714f,Porcelain,z,aspect);
            Drum(m,n,.703f,.748f,.714f,.403f,Backing,z,aspect);
            // Structural return and opposed cheeks straddle a low gun cradle.
            foreach(int s in Sides)
            {
                m.Housing(P(s*.217f,.424f,.293f),P(.199f,.312f,.227f),.056f,.049f,Porcelain);
                m.Pipe(P(.184f*s,.419f,.414f),P(.244f*s,.419f,.414f),.139f,Iron,n);
            }
            m.Housing(P(0,.422f,.421f),P(.387f,.238f,.277f),.046f,.024f,Steel);
            m.Housing(P(0,.423f,.531f),P(.183f,.195f,.143f),.032f,.023f,Porcelain);
            foreach(float y in new[]{Axis,Axis-.104f})
            {
                m.Pipe(P(0,y,.589f),P(0,y,.759f),.048f,Iron,Detail(level,16,10,7),.88f);
                Tube(m,Detail(level,16,10,7),y,.755f,Mouth,.035f,.025f,Iron);
            }
            m.Pipe(P(0,.74f,-.23f),P(0,.828f,-.23f),.164f,Seal,n);
            m.Pipe(P(.105f,.80f,-.285f),P(.105f,1.034f,-.285f),.013f,Steel,8);
            return m;
        }

        // For an inclined member calculate each physical corner exactly once.
        // Re-summing rotated offsets independently per face split the old beams
        // along several sub-micron seams in strict native topology checks.
        static void Strut(ValleyMesh m,Vector3 a,Vector3 b,float width,float depth,uint color)
        {
            var f=(b-a).normalized;
            var u=Vector3.Cross(Vector3.up,f).normalized;
            var v=Vector3.Cross(f,u).normalized;
            u*=.5f*width; v*=.5f*depth;
            var p=a-u-v;var q=a+u-v;var r=a+u+v;var s=a-u+v;
            var j=b-u-v;var k=b+u-v;var l=b+u+v;var t=b-u+v;
            m.Quad(p,s,r,q,color); m.Quad(j,k,l,t,color);
            m.Quad(p,q,k,j,color); m.Quad(q,r,l,k,color);
            m.Quad(r,s,t,l,color); m.Quad(s,p,j,t,color);
        }

        static ValleyMesh ShoreBase(int level)
        {
            var m=new ValleyMesh();
            int n=Detail(level,32,20,12);
            float gate=.458f;
            Drum(m,n,0,.149f,1.053f,1.035f,Ceramic);
            // Low broad lip, sloping lower course, exposed pale shoulder directly
            // under the bearing. The former extra parallel neck has been removed.
            Drum(m,n,.145f,1.365f,.989f,.771f,Carbon,cut:gate);
            Drum(m,n,1.363f,1.704f,.772f,.714f,Carbon);
            Drum(m,n,1.697f,1.756f,.729f,.715f,Iron);
            Drum(m,n,1.754f,2.205f,.670f,.553f,0x01ddd2bb);
            Drum(m,n,2.201f,2.245f,.559f,.564f,Hinge);
            Drum(m,n,2.241f,Race,.555f,.576f,Iron);
            m.Box(0,.75f,-.519f,.555f,1.224f,.212f,Iron);
            m.Pipe(P(0,.771f,-.606f),P(0,.771f,-.761f),.313f,Hinge,n);
            m.Pipe(P(0,.771f,-.748f),P(0,.771f,-.792f),.267f,Brass,n);
            foreach(int s in Sides)
            {
                // Raked jambs carry the cap over the actual recessed service door.
                Strut(m,P(s*.398f,.142f,-.859f),P(s*.355f,1.283f,-.702f),.086f,.185f,Ceramic);
            }
            m.Housing(P(0,1.302f,-.706f),P(.787f,.141f,.239f),.031f,.018f,Ceramic);
            m.Box(0,.123f,-.963f,.412f,.061f,.164f,Steel);
            return m;
        }

        static ValleyMesh ShoreHead(int level)
        {
            var m=new ValleyMesh();
            int n=Detail(level,28,16,10);
            Drum(m,n,0,.072f,.488f,.505f,Iron);
            Drum(m,n,.068f,.128f,.562f,.575f,Brass);
            m.Housing(P(0,.201f,-.037f),P(.498f,.174f,.653f),.067f,.039f,Iron);
            m.Housing(P(0,.469f,-.062f),P(.369f,.286f,.533f),.071f,.044f,Carbon);
            foreach(int s in Sides)
            {
                Strut(m,P(.171f*s,.208f,.25f),P(.205f*s,Axis,.031f),.069f,.085f,Iron);
                m.Pipe(P(.157f*s,Axis,.028f),P(.247f*s,Axis,.028f),.107f,Hinge,n);
            }
            // Single hollow rectangular rail with daylight between the exposed strakes.
            foreach(int s in Sides)
            {
                Strut(m,P(0,Axis+s*.089f,.188f),P(0,Axis+s*.042f,.992f),.108f,.034f,Steel);
                m.Box(s*.04f,Axis,1.003f,.012f,.067f,.054f,Hinge);
                m.Box(0,Axis+s*.036f,1.001f,.093f,.012f,.058f,Hinge);
            }
            m.Box(0,Axis,.666f,.061f,.033f,.605f,Seal);
            Strut(m,P(0,Axis+.067f,.372f),P(0,Axis-.066f,.529f),.087f,.035f,Ceramic);
            Strut(m,P(0,Axis-.047f,.693f),P(0,Axis+.042f,.795f),.081f,.026f,Hinge);
            m.Box(0,Axis,.951f,.06f,.06f,.055f,Seal);
            m.Box(0,Axis,.305f,.056f,.111f,.216f,Iron);
            // Dark radial crest above the hand. The individual vanes have separate
            // shoulders and open channels. Their feet share a rigid rear rack.
            m.Housing(P(0,.191f,-.424f),P(.557f,.149f,.358f),.059f,.038f,Iron);
            int count=Detail(level,9,8,7);
            for(int i=0;i<count;i++)
            {
                float lo=(i+.04f)/count,hi=(i+.96f)/count;
                float a=-.562f+.287f*lo,b=-.562f+.287f*hi;
                float high(float t)=>.317f+.747f*Mathf.Sin(1.82f*t);
                float stern(float t)=>-.919f+.656f*t-.057f*Mathf.Sin(t*Mathf.PI);
                // At the crown the near and far sides converge to a narrow rolled
                // edge. A full-width plate right to its tip obscures its neighbours.
                float left=(i+.185f)/count,right=(i+.825f)/count;
                float u=stern(left),v=stern(right);
                float low=high(left)-.056f,top=high(right);
                Rail edge(float t,float thickness)=>new Rail(
                    Mathf.Lerp(a,u,t),Mathf.Lerp(.216f,low,t),
                    Mathf.Lerp(b,v,t),Mathf.Lerp(.216f,top,t),thickness);
                Ribbon(m,new[]{
                    edge(0,.176f),
                    edge(.59f,.027f),
                    edge(.82f,.016f),
                    edge(1,.007f)
                },Carbon,cross:true);
            }
            // Each outer gold half rises from the moving cradle, beneath the dark crest.
            foreach(int s in Sides)
            {
                Vector3 a=P(.274f*s,.133f,.094f), b=P(.274f*s,.139f,-.632f),
                        c=P(.267f*s,.446f,-.586f), d=P(.267f*s,.659f,-.372f);
                Vector3 thickness=Vector3.right*(.021f*s);
                void panel(Vector3 p,Vector3 q,Vector3 r,Vector3 t)
                {
                    if(s>0)m.Quad(p,q,r,t,Foil);
                    else m.Quad(t,r,q,p,Foil);
                }
                panel(a+thickness,b+thickness,c+thickness,d+thickness);
                panel(d,c,b,a);
                var points=new[]{a,b,c,d};
                for(int j=0;j<4;j++)
                {
                    var u=points[j];var v=points[(j+1)%4];
                    panel(u,v,v+thickness,u+thickness);
                }
            }
            return m;
        }
    }
}
#endif
