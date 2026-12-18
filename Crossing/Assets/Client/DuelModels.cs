#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace Crossing
{
    // Command-scale studies from faction guide 1.0. One shared mesh per silhouette.
    internal sealed class DuelModels : IDisposable
    {
        const int Tire=0, Alloy=1, Ivory=2, Cobalt=3, Light=4, Brass=5, Foil=6, Stone=7;
        readonly Material[] palette;
        readonly Dictionary<(Side,Hull),(Mesh mesh,Material[] paint)> cache = new();

        public DuelModels(Material template)
        {
            Material Finish(string name,int rgb,float metal,float gloss,float glow=0)
            {
                var color = (Color)new Color32((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb,255);
                var m = new Material(template) {name=name, enableInstancing=true};
                m.SetColor("_BaseColor",color);
                m.SetFloat("_Metallic",metal);
                m.SetFloat("_Smoothness",gloss);
                if (glow>0)
                {
                    m.EnableKeyword("_EMISSION");
                    m.SetColor("_EmissionColor",color.linear*glow);
                }
                return m;
            }
            palette=new[]{
                Finish("Tread",0x11151d,.06f,.22f), Finish("Machined edge",0x748494,.62f,.56f),
                Finish("Porcelain",0xe4e5df,.06f,.71f), Finish("Cobalt laminate",0x195bb7,.3f,.85f,.38f),
                Finish("Task light",0xb0edff,.1f,.58f,1.7f), Finish("Bronze hinge",0xad7346,.62f,.55f),
                Finish("Folded gold",0xffb641,.59f,.62f,.12f), Finish("Regolith ceramic",0x65594f,.07f,.25f)};
        }

        public Transform Create(Transform parent,Side faction,Hull kind)
        {
            var key=(faction,kind);
            if(!cache.TryGetValue(key,out var shape))
            {
                if(faction==Side.Custodians)
                {
                    if(kind==Hull.Heavy) Curfew();
                    else Arch(kind==Hull.Base);
                }
                else if(kind==Hull.Base) Foundry();
                else if(kind==Hull.Heavy) Eccentric();
                else Surveyor();

                var mesh=new Mesh{name=faction+" "+kind};
                mesh.SetVertices(vertices);
                var paint=new List<Material>();
                for(int i=0;i<palette.Length;i++)
                {
                    if(faces[i].Count==0) continue;
                    mesh.subMeshCount=paint.Count+1;
                    mesh.SetTriangles(faces[i],paint.Count,false);
                    paint.Add(palette[i]);
                    faces[i].Clear();
                }
                vertices.Clear();
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                shape=(mesh,paint.ToArray());
                cache.Add(key,shape);
            }
            var model=new GameObject(shape.mesh.name,typeof(MeshFilter),typeof(MeshRenderer));
            model.layer=parent.gameObject.layer;
            model.transform.SetParent(parent,false);
            model.GetComponent<MeshFilter>().sharedMesh=shape.mesh;
            model.GetComponent<MeshRenderer>().sharedMaterials=shape.paint;
            return model.transform;
        }

        public void Dispose()
        {
            foreach(var shape in cache.Values) UnityEngine.Object.Destroy(shape.mesh);
            foreach(var m in palette) UnityEngine.Object.Destroy(m);
            cache.Clear();
        }

        readonly List<Vector3> vertices=new();
        readonly List<int>[] faces=Array.ConvertAll(new int[8],_=>new List<int>());
        static readonly Vector3 X=Vector3.right,Y=Vector3.up,Z=Vector3.forward;
        const float Turn=PI*2;
        static Vector3 Radial(float a) => X*Sin(a)+Z*Cos(a);

        void Tri(int m,int a,int b,int c)
        {
            faces[m].Add(a); faces[m].Add(b); faces[m].Add(c);
        }
        void Panel(int m,Vector3 a,Vector3 b,Vector3 c,Vector3 d,bool both=false)
        {
            int v=vertices.Count;
            vertices.Add(a);vertices.Add(b);vertices.Add(c);vertices.Add(d);
            Tri(m,v,v+1,v+2);Tri(m,v,v+2,v+3);
            if(both) Panel(m,d,c,b,a);
        }

        // Closed sections use shared vertices for smooth porcelain. Duplicate the
        // end faces so a flat machined cap never bends the side normals.
        void Join(int a,int b,int n,Func<int,int> paint)
        {
            for(int i=0;i<n;i++)
            {
                int j=(i+1)%n, m=paint(i);
                Tri(m,a+i,a+j,b+j); Tri(m,a+i,b+j,b+i);
            }
        }
        void Cap(int m,int at,int n,bool back)
        {
            int v=vertices.Count;
            for(int i=0;i<n;i++) vertices.Add(vertices[at+i]);
            for(int i=1;i<n-1;i++) Tri(m,v,v+(back?i+1:i),v+(back?i:i+1));
        }
        void Rod(int m,Vector3 a,Vector3 b,float r,float end=0,int n=10)
        {
            var t=(b-a).normalized;
            var u=Vector3.Cross(t,Abs(t.y)>.92f?X:Y).normalized;
            var w=Vector3.Cross(t,u);
            int v=vertices.Count;
            for(int k=0;k<2;k++)
            for(int i=0;i<n;i++)
            {
                float angle=i*Turn/n;
                vertices.Add((k==0?a:b)+(k==0||end==0?r:end)*(u*Cos(angle)+w*Sin(angle)));
            }
            Join(v,v+n,n,_=>m);
            Cap(m,v,n,true);Cap(m,v+n,n,false);
        }
        void Drum(int m,Vector3 p,float lo,float hi,float radius,float top=0,int n=20)
            => Rod(m,p+Y*lo,p+Y*hi,radius,top,n);

        // CU-L01 and CU-U01 service vault / CU-U13 open-jaw frame.
        void Arch(bool depot)
        {
            float height=depot?.45f:.34f, depth=depot?.455f:.19f;
            const int steps=24, sides=20;
            int shell=vertices.Count;
            for(int k=0;k<=steps;k++)
            {
                float t=k*PI/steps;
                var p=Y*(.175f+height*Sin(t))-X*(.383f*Cos(t));
                var normal=(Y*(.383f*Sin(t))-X*(height*Cos(t))).normalized;
                int v=vertices.Count;
                for(int i=0;i<sides;i++)
                {
                    float a=Turn*i/sides;
                    float recess=i==0&&k>=5&&k<=19?.014f:0;
                    vertices.Add(p+normal*(Cos(a)*.091f-recess)+Z*(depth*Sin(a)));
                }
                if(k>0) Join(v-sides,v,sides,i=>
                    (i>=6&&i<=13) || ((i==0||i==19)&&k>5&&k<=19) ? Cobalt : Ivory);
                if(k==0||k==steps) Cap(Alloy,v,sides,k==0);
            }
            Vector3 Skin(int k,int i)=>vertices[shell+k*sides+(i+sides)%sides];
            for(int k=2;k<=22;k+=5)
            for(int j=-9;j<=9;j++)
                Rod(Abs(j)<=1?Alloy:Tire,Skin(k,j),Skin(k,j+1),.0035f,0,5);
            for(int s=-1;s<=1;s+=2)
            {
                var x=X*(s*.383f);
                for(int k=5;k<19;k++)
                {
                    Rod(Tire,Skin(k,s),Skin(k+1,s),.006f,0,6);
                    Rod(Cobalt,Skin(k,s*5),Skin(k+1,s*5),.008f,0,6);
                    if(k%5==1) Rod(Light,Skin(k,s*6),Skin(k+1,s*6),.006f,0,6);
                }
                int count=depot?5:3;
                float span=depot?.33f:.18f;
                Rod(Alloy,x+Y*.149f-Z*span,x+Y*.149f+Z*span,.082f);
                var rail=x+s*X*.071f+Y*.189f;
                Rod(Tire,rail-Z*(span+.04f),rail+Z*(span+.04f),.034f);
                Rod(Ivory,rail+Y*.023f-Z*(span+.048f),rail+Y*.023f+Z*(span+.048f),.036f);
                Rod(Cobalt,rail+Y*.03f+s*X*.034f-Z*span,rail+Y*.03f+s*X*.034f+Z*span,.009f);
                for(int i=0;i<count;i++)
                {
                    var p=x+Z*(span*(2f*i/(count-1)-1))+Y*.083f;
                    Rod(Tire,p-X*.09f,p+X*.09f,.083f,0,16);
                    Rod(Alloy,p+s*X*.089f,p+s*X*.097f,.053f);
                    Rod(Cobalt,p+s*X*.097f,p+s*X*.102f,.033f);
                    Rod(Alloy,p+s*X*.102f,p+s*X*.106f,.016f,0,6);
                }
                Rod(Light,x+Y*.195f+Z*(depth-.045f),x+Y*.195f+Z*(depth+.006f),.031f);
                if(!depot)
                {
                    var joint=s*X*.205f+Y*.413f;
                    var elbow=s*X*.235f+Y*.276f+Z*.126f;
                    var tip=s*X*.124f+Y*.185f+Z*.38f;
                    Rod(Ivory,joint,elbow,.062f,.055f);
                    Rod(Tire,elbow-X*.07f,elbow+X*.07f,.074f);
                    Rod(Alloy,elbow-X*.075f,elbow+X*.075f,.056f);
                    Rod(Cobalt,elbow-X*.079f,elbow+X*.079f,.038f);
                    Rod(Light,elbow-X*.081f,elbow+X*.081f,.018f);
                    Rod(Ivory,elbow,tip,.065f,.033f);
                    Rod(Cobalt,Vector3.Lerp(elbow,tip,.62f),Vector3.Lerp(elbow,tip,.72f),.048f,.045f);
                    Rod(Tire,Vector3.Lerp(elbow,tip,.89f),tip,.039f);
                    Rod(Cobalt,tip,tip+Z*.079f,.04f,.024f);
                    Rod(Light,tip+Z*.078f,tip+Z*.085f,.019f);
                }
                else
                {
                    var post=x-X*s*.09f-Z*.262f;
                    Drum(Ivory,post,.28f,.74f,.059f,.04f);
                    Drum(Cobalt,post,.735f,.792f,.042f,.02f);
                    Rod(Cobalt,x+Y*.21f-Z*.37f,x+Y*.21f+Z*.37f,.035f);
                }
            }
            if(depot)
            {
                Drum(Alloy,Vector3.zero,0,.044f,.282f,0,32);
                Drum(Cobalt,Vector3.zero,.043f,.063f,.25f,0,32);
                Drum(Ivory,Vector3.zero,.063f,.071f,.184f);
                Drum(Light,Vector3.zero,.071f,.076f,.112f);
            }
        }

        // CU-U14. Three lobes wrap a continuous open center.
        void Curfew()
        {
            const int n=16;
            int start=vertices.Count;
            for(int i=0;i<72;i++)
            {
                float t=i*Turn/72;
                var r=Radial(t);
                for(int j=0;j<n;j++)
                {
                    float a=Turn*j/n;
                    vertices.Add(r*(.318f+.052f*Cos(3*t)+.112f*Cos(a))+Y*(.34f+.093f*Sin(a)));
                }
            }
            for(int i=0;i<72;i++)
            {
                int k=i%24;
                Join(start+(i+1)%72*n,start+i*n,n,j=>
                    j>=7&&j<=10 || j>=13 || (k<2||k>=22)&&j<=1 ? Cobalt : Ivory);
            }
            for(int i=0;i<3;i++)
            {
                var p=Radial(i*Turn/3)*.36f;
                Drum(Ivory,p,.181f,.3f,.034f,.084f);
                Drum(Light,p,.17f,.185f,.034f);
            }
        }

        void Leg(float angle,float reach,float h,bool track,float anchor=.119f)
        {
            var d=Radial(angle);
            var root=d*anchor+Y*h;
            var knee=d*(reach*.72f)+Y*(h+.045f);
            var ankle=d*reach+Y*.061f;
            Rod(Stone,root,knee,.041f,.032f,8);
            Rod(Brass,knee,knee+(ankle-knee)*.25f,.044f);
            Rod(Stone,knee+(ankle-knee)*.2f,ankle,.047f,.021f,8);
            var axis=Vector3.Cross(Y,d);
            Rod(Tire,knee-axis*.049f,knee+axis*.049f,.053f);
            Rod(Brass,knee-axis*.056f,knee+axis*.056f,.038f);
            Rod(Alloy,knee-axis*.059f,knee+axis*.059f,.021f,0,6);
            Rod(Tire,Vector3.Lerp(knee,ankle,.59f),Vector3.Lerp(knee,ankle,.73f),.037f,.032f);
            Rod(Brass,Vector3.Lerp(knee,ankle,.73f),Vector3.Lerp(knee,ankle,.77f),.032f,.031f);
            Rod(Alloy,knee-d*.035f-Y*.01f,ankle-d*.02f,.011f,0,6);
            Drum(Brass,d*reach,.04f,.078f,.032f);
            if(track)
            {
                for(int j=-1;j<=1;j++)
                {
                    var p=d*reach+Z*(.069f*j)+Y*.047f;
                    Rod(Tire,p-X*.047f,p+X*.047f,.047f);
                    Rod(Brass,p-X*.049f,p+X*.049f,.025f);
                }
            }
            else
            {
                Drum(Tire,d*reach,0,.016f,.067f,0,12);
                Drum(Brass,d*reach,.016f,.025f,.064f,0,12);
                Drum(Stone,d*reach,.025f,.046f,.058f,.039f,12);
            }
        }

        // FS-U01 mobile foundry. Faceted shell with paired folded hinge leaves.
        void Foundry()
        {
            var p=Vector3.zero;
            for(int i=0;i<6;i++) Leg((i+.5f)*Turn/6,.42f,.196f,true);
            Drum(Stone,p,.13f,.234f,.246f,.311f);
            Drum(Brass,p,.23f,.266f,.324f);
            Drum(Ivory,p,.264f,.616f,.304f,.291f,10);
            for(int i=0;i<10;i++)
            {
                var d=Radial(i*Turn/10);
                var edge=Vector3.Cross(Y,d);
                var a=d*.293f+Y*.252f;
                var b=d*.282f+Y*.633f;
                Rod(Brass,a,b,.018f);
                for(int s=-1;s<=1;s+=2)
                    Panel(Foil,a,b,b+s*edge*.048f+d*.028f,a+s*edge*.016f+d*.025f,true);
            }
            Drum(Brass,p,.614f,.635f,.307f);
            Drum(Stone,p,.635f,.737f,.308f,.074f,10);
            for(int i=0;i<10;i++)
            {
                var d=Radial(i*Turn/10);
                Rod(Brass,d*.296f+Y*.635f,d*.076f+Y*.737f,.008f,0,6);
            }
            Drum(Foil,p,.73f,.762f,.094f,.059f);
            Drum(Tire,p,.762f,.77f,.042f);
        }

        void Pleats(Vector3 p,Vector3 u,Vector3 v,float inner,float outer,float rise)
        {
            const int folds=36;
            for(int i=0;i<folds;i++)
            {
                Vector3 Fold(int k,float r)
                {
                    float angle=PI*k/folds;
                    return p+r*(u*Sin(angle)+v*Cos(angle))+
                        Vector3.Cross(u,v)*((k%2)*rise*r/outer);
                }
                Panel(Foil,Fold(i,inner),Fold(i,outer),Fold(i+1,outer),Fold(i+1,inner),true);
                if(i%6==0) Rod(Brass,Fold(i,inner),Fold(i,outer),.007f,0,6);
            }
        }

        // FS-U02. Tilt the unilateral D fan so its folds remain visible from above.
        void Surveyor()
        {
            for(int i=0;i<3;i++) Leg(i*Turn/3,.432f,.245f,false);
            var p=Vector3.zero;
            Drum(Brass,p,.172f,.237f,.089f,.144f);
            Drum(Stone,p,.23f,.436f,.148f,.194f);
            for(int j=0;j<4;j++)
            for(int i=0;i<20;i++)
            {
                var d=Radial((i+.5f*(j%2))*Turn/20);
                var point=Y*(.267f+.043f*j)+d*(.155f+.0096f*j);
                Rod(Tire,point-d*.012f,point+d*.004f-Y*.001f,.015f,.012f,7);
            }
            Drum(Tire,p,.414f,.432f,.198f);
            Drum(Foil,p,.43f,.464f,.203f);
            Drum(Tire,p,.464f,.481f,.179f);
            Drum(Brass,p,.481f,.49f,.104f);
            Drum(Tire,p,.49f,.498f,.081f);
            Drum(Brass,p,.498f,.51f,.043f,.026f);
            var pivot=X*.258f+Y*.419f;
            var v=(Y*.96f-X*.265f).normalized;
            Rod(Brass,pivot-v*.30f,pivot+v*.30f,.014f);
            Rod(Tire,pivot-X*.115f,pivot,.034f);
            Rod(Brass,pivot-X*.031f,pivot+X*.046f,.053f);
            Rod(Tire,pivot+X*.046f,pivot+X*.054f,.039f);
            Rod(Foil,pivot+X*.054f,pivot+X*.06f,.025f,0,6);
            Pleats(pivot,Z,v,.012f,.304f,.025f);
        }

        // FS-U13. Offset hub, radial spokes and scalloped gold outer arc.
        void Eccentric()
        {
            var p=Y*.244f;
            var hub=p+X*.104f;
            for(int i=0;i<6;i++)
            {
                float t=(i+.5f)*Turn/6;
                var q=p+Radial(t)*.305f;
                Leg(t,.427f,.207f,false,.26f);
                Drum(Brass,q,-.046f,.043f,.037f);
                if(i%2==0) Rod(Brass,hub,q,.017f);
            }
            for(int i=0;i<36;i++)
                Rod(i%6==2?Brass:Stone,p+Radial(i*Turn/36)*.304f,
                    p+Radial((i+1)*Turn/36)*.304f,.036f,0,8);
            Drum(Stone,hub,-.063f,.032f,.119f,.113f);
            Drum(Brass,hub,.032f,.045f,.114f);
            Drum(Tire,hub,.045f,.09f,.117f,.073f);
            Drum(Foil,hub,.09f,.106f,.062f);
            Pleats(p+Y*.031f,-X,Z,.289f,.443f,.03f);
        }
    }
}
