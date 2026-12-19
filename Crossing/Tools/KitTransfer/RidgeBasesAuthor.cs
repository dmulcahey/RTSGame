#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Crossing
{
    // Editor-only recovery of CommandTransfer.Arch and .Drum for the fixed field posts.
    // Local metres, Y up, receiving face -Z. The moving head, plants, lift, panes,
    // cassettes, stock and loading light are separate RidgeIndustry fittings.
    public static class RidgeBasesAuthor
    {
        const uint Joint=0x202832, Anthracite=0x383e43, Brass=0xb58348, Gold=0xe6b565,
            Ochre=0x0199876c, Plate=0x01b8ad99, Iron=0x59595a, Steatite=0x01cfc9b9,
            White=0xd4d9d5, Enamel=0xb6c6cb, Cobalt=0x134a9a, Navy=0x1d344e,
            Lamp=0x76ffb65d, Cold=0x634983fa;
        static Vector3 P(float x,float y,float z)=>new Vector3(x,y,z);
        static Vector3 Up(float y)=>Vector3.up*y;
        static readonly float[] Both={-1f,1f};

        public static Mesh Take(string key,int lod)
        {
            if(lod<0 || lod>2) throw new ArgumentOutOfRangeException(nameof(lod));
            bool east=key=="CommandArchCU";
            if(!east && key!="CommandDrumFS") throw new ArgumentException(key);
            var shell=new ValleyMesh();
            if(east)Arch(shell,lod);else Drum(shell,lod);
            // Retained factory bearing. The rotating watch head sets down at y=3.455.
            var joint=east?Navy:Anthracite;
            int n=lod==0?32:lod==1?20:12;
            shell.Drum(Up(3.2925f),.87f,.762f,.225f,joint,n);
            shell.Drum(Up(3.413f),.77f,.735f,.084f,east?Cobalt:Brass,n);
            if(lod<2)
            {
                shell.Drum(Up(3.406f),.78f,.78f,.022f,east?Enamel:Gold,n);
                for(int i=0;i<12;i++)shell.Drum(Up(3.442f)+ValleyMesh.Radial(i*Mathf.PI/6)*.712f,.024f,.021f,.026f,Iron,6);
            }
            return shell.Bake(key+"_LOD"+lod,true);
        }

        static void Quad(ValleyMesh m,float sign,Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint swatch)
        {
            if(sign<0)m.Quad(d,c,b,a,swatch);else m.Quad(a,b,c,d,swatch);
        }

        // Each station binds one outer turn to the corresponding reveal. The shoulder
        // recedes around the planted landing. The unobstructed arch also serves CU-K01.
        static readonly (float x,float y,float throat,float rise)[] Fold={
            (2.389f,0,1.595f,0),(2.388f,.21f,1.602f,.21f),(2.36f,.43f,1.617f,.43f),
            (2.302f,.94f,1.652f,.897f),(2.23f,1.52f,1.662f,1.31f),(2.135f,1.947f,1.653f,1.57f),
            (2.048f,2.117f,1.637f,1.757f),(1.943f,2.296f,1.613f,1.917f),
            (1.886f,2.413f,1.573f,2.08f),(1.843f,2.56f,1.517f,2.231f),
            (1.782f,2.756f,1.447f,2.367f),(1.697f,2.917f,1.361f,2.493f),
            (1.58f,3.05f,1.252f,2.611f),(1.427f,3.149f,1.121f,2.712f),
            (1.211f,3.224f,.957f,2.801f),(.89f,3.273f,.721f,2.88f),
            (.455f,3.299f,.382f,2.946f),(0,3.306f,0,2.973f)
        };
        static void Arch(ValleyMesh m,int lod)
        {
            foreach(float sign in Both)
            {
                // Draw back the right jamb around the exposed service riser.
                Vector3 Rim(int index,float w,float facing)
                {
                    var s=Fold[index];
                    float x=Mathf.Lerp(s.throat,s.x,w),y=Mathf.Lerp(s.rise,s.y,w);
                    // One raked plane links the opening to the set-back service
                    // chase. Its repeated bands must stay coplanar at the shoulder.
                    float z=facing<0?-1.536f+.126f*sign*x:1.722f;
                    return P(sign*x,y,z);
                }
                // Continue the rounded reveal across both returns and into its sole.
                float[] bands=lod==2 ? new[]{0,.208f,.605f,1f} : new[]{0,.208f,.405f,.605f,.81f,1f};
                for(int i=0;i<Fold.Length-1;i++)
                {
                    int j=i+1;
                    Quad(m,sign,Rim(i,1,-1),Rim(j,1,-1),Rim(j,1,1),Rim(i,1,1),i<2?Enamel:White);
                    Quad(m,sign,Rim(i,0,-1),Rim(i,0,1),Rim(j,0,1),Rim(j,0,-1),Cobalt);
                    for(int t=1;t<bands.Length;t++)
                    {
                        float a=bands[t-1],b=bands[t];
                        foreach(float f in Both)
                            Quad(m,-sign*f,Rim(i,b,f),Rim(i,a,f),Rim(j,a,f),Rim(j,b,f),t==1?Cobalt:White);
                        if(i==0)Quad(m,sign,Rim(0,b,-1),Rim(0,b,1),Rim(0,a,1),Rim(0,a,-1),Joint);
                    }
                }
                float front=sign>0?-1.126f:-1.675f;
                void Terrace(float x,float y,float span,float h,float rear,uint paint)
                {
                    m.Housing(P(sign*x,y,(rear+front)*.5f),P(span,h,rear-front),.204f,.025f,paint);
                }
                Terrace(2.188f,.103f,.874f,.206f,1.788f,Joint);
                Terrace(2.204f,.295f,.728f,.204f,1.735f,Enamel);
                // Rounded terraces fold into a recessed service floor at the end walls.
                Terrace(2.224f,.746f,.436f,.736f,1.627f,Navy);
                Terrace(2.21f,1.15f,.741f,.194f,1.701f,White);
                Terrace(2.167f,1.333f,.628f,.224f,1.626f,Enamel);
                Terrace(2.091f,1.81f,.58f,.784f,1.545f,Navy);
                Terrace(2.137f,2.244f,.661f,.183f,1.587f,Enamel);
                Terrace(2.153f,2.39f,.868f,.18f,1.638f,White);
                foreach(float q in Both)
                {
                    m.Housing(P(sign*2.191f,1.783f,q>0?1.489f:front+.119f),P(.531f,.926f,.337f),.138f,.023f,White);
                    m.Housing(P(sign*2.254f,.738f,q>0?1.494f:front+.136f),P(.49f,.799f,.35f),.128f,.024f,White);
                }
            }
            // The riser shares its rear bed and landing with the right wall. Expose
            // the narrower cylindrical blue service core between two fluted cheeks.
            int n=lod==0?24:lod==1?16:10;
            Vector3 axis=P(2.126f,0,-1.505f);
            m.Housing(axis+P(0,1.358f,.202f),P(.777f,2.714f,.551f),.162f,.048f,Enamel);
            m.Housing(axis+P(-.155f,2.845f,.224f),P(.992f,.333f,.574f),.136f,.061f,White);
            m.Drum(axis+Up(1.596f),.305f,.305f,3.176f,Cobalt,n);
            m.Drum(axis+Up(.118f),.361f,.343f,.236f,Navy,n);
            m.Drum(axis+Up(3.157f),.34f,.308f,.145f,Enamel,n);
            foreach(float y in new[]{.322f,1.16f,2.391f,2.953f})
                m.Drum(axis+Up(y),.331f,.331f,.098f,Enamel,n);
            foreach(float sign in Both)
                m.Pipe(axis+P(sign*.299f,.194f,-.064f),axis+P(sign*.299f,3.122f,-.064f),.061f,Navy,lod==0?12:8);
            foreach(float f in Both)
            {
                m.Box(0,.032f,f*1.772f,2.85f,.064f,.18f,Enamel);
                m.Box(0,.049f,f*1.848f,2.813f,.027f,.044f,Navy);
            }
        }

        // Rounded kiln flanks. The radial layers stop at the real hatch rather
        // than spanning its approach. The rear rack occupies z up to 1.84.
        static void Drum(ValleyMesh m,int lod)
        {
            int n=lod==0?24:lod==1?16:10;
            foreach(float sign in Both)
            {
                void Course(float inner,float front,float back,float width,float topWidth,float toe,float heel,float low,float high,uint side,uint cap)
                {
                    Vector3 At(int i,bool outer,bool top)
                    {
                        float t=(float)i*2/n-1;
                        float q=Mathf.Max(0,Mathf.Cos(t*Mathf.PI*.5f));
                        float x=outer?Mathf.Lerp(top?heel:toe,top?topWidth:width,q):inner+.314f*q;
                        return P(x*sign,top?high:low,t*(t>0?back:front));
                    }
                    for(int i=0;i<n;i++)
                    {
                        int j=i+1;
                        Quad(m,sign,At(i,true,false),At(i,true,true),At(j,true,true),At(j,true,false),side);
                        Quad(m,sign,At(i,false,false),At(j,false,false),At(j,false,true),At(i,false,true),Joint);
                        Quad(m,sign,At(i,false,true),At(j,false,true),At(j,true,true),At(i,true,true),cap);
                        Quad(m,sign,At(i,false,false),At(i,true,false),At(j,true,false),At(j,false,false),Joint);
                    }
                    foreach(int i in new[]{0,n})
                        Quad(m,i==0?sign:-sign,At(i,true,false),At(i,false,false),At(i,false,true),At(i,true,true),side);
                }
                Course(1.622f,1.884f,1.89325f,2.551f,2.525f,1.898f,1.856f,0,.376f,Anthracite,Iron);
                Course(1.62f,1.779f,1.811f,2.416f,2.394f,1.829f,1.774f,.375f,.792f,Iron,Anthracite);
                Course(1.611f,1.702f,1.714f,2.258f,2.188f,1.759f,1.72f,.79f,2.592f,Anthracite,Iron);
                Wing(m,sign,lod);
            }
            // Cassettes sit on the original 18.9 degree roof planes. Transition from
            // the flats to the raked ivory face inside their leading and trailing edges.
            float[] stations={-1.735f,-1.27f,-.72f,0,.72f,1.27f,1.735f};
            float[] spans={-1,-.78f,-.59f,-.39f,0,.39f,.59f,.78f,1};
            Vector3 Roof(int i,int j,bool upper)
            {
                float z=stations[j],depth=Mathf.Abs(z);
                float edge=depth>1.3f?1.786f:depth>1?1.983f:depth>0?2.231f:2.312f;
                float v=spans[i];
                float x=Mathf.Abs(v)==1?v*edge:Mathf.Abs(v)==.78f?Mathf.Sign(v)*1.58f:v*2.04f;
                float rake=Mathf.Min(3.253f,3.01f+(1.7f-Mathf.Abs(x))*Mathf.Tan(18.9f*Mathf.Deg2Rad));
                float y=depth>1.3f?2.739f:depth>1?3.061f-.1f*Mathf.Abs(x):rake;
                return P(x,upper?y:2.565f,z);
            }
            for(int i=0;i<spans.Length-1;i++)for(int j=0;j<stations.Length-1;j++)
            {
                int x=i+1,z=j+1;
                m.Quad(Roof(i,j,true),Roof(i,z,true),Roof(x,z,true),Roof(x,j,true),Steatite);
                m.Quad(Roof(i,j,false),Roof(x,j,false),Roof(x,z,false),Roof(i,z,false),Joint);
                if(i==0 || x==spans.Length-1)
                {
                    int a=i==0?i:x;
                    Quad(m,i==0?-1:1,Roof(a,j,false),Roof(a,j,true),Roof(a,z,true),Roof(a,z,false),Iron);
                }
                if(j==0 || z==stations.Length-1)
                {
                    int a=j==0?j:z;
                    Quad(m,j==0?-1:1,Roof(i,a,false),Roof(x,a,false),Roof(x,a,true),Roof(i,a,true),Brass);
                }
            }
            foreach(float f in Both)
            {
                Vector3 Arch(int i,float z,bool crown)
                {
                    float t=2f*i/n-1;
                    return P(1.719f*t,crown?2.588f:2.467f-.402f*Mathf.Pow(Mathf.Abs(t),4f),z*f);
                }
                for(int i=0;i<n;i++)
                {
                    int j=i+1;
                    const float a=1.506f,b=1.797f;
                    Quad(m,f,Arch(i,b,false),Arch(j,b,false),Arch(j,b,true),Arch(i,b,true),Brass);
                    Quad(m,-f,Arch(i,a,false),Arch(j,a,false),Arch(j,a,true),Arch(i,a,true),Joint);
                    Quad(m,f,Arch(i,a,false),Arch(j,a,false),Arch(j,b,false),Arch(i,b,false),Gold);
                    Quad(m,-f,Arch(i,a,true),Arch(j,a,true),Arch(j,b,true),Arch(i,b,true),Joint);
                    if(i==0||j==n)
                    {
                        int x=i==0?i:j;
                        Quad(m,i==0?-f:f,Arch(x,a,false),Arch(x,a,true),Arch(x,b,true),Arch(x,b,false),Brass);
                    }
                }
                if(f<0)m.Box(0,.038f,-1.81f,2.414f,.076f,.148f,Iron);
                else m.Box(0,.035f,1.866f,2.414f,.07f,.045f,Iron);
            }
        }

        // Opposed fixed collector leaves on the front hips, folded on the right
        // and deployed low on the left. Clear both cassettes and the swept head.
        static void Wing(ValleyMesh m,float s,int lod)
        {
            bool tall=s>0;
            int n=lod==2?6:10;
            var center=P(2.043f*s,2.367f,-1.441f);
            var face=P(.529f*s,0,-.849f);
            var across=P(.849f*s,0,.529f);
            Vector3 At(int i,float span,float back)
            {
                float a=Mathf.Lerp(-1.39f,1.39f,(float)i/n);
                float t=Mathf.Cos(a);
                float rise=tall?.655f+.404f*t:.556f+.118f*t;
                float reach=(tall?.506f:.579f)*Mathf.Sin(a)-(tall?0:.101f);
                return center+across*(reach*span)+Up(rise*span)+face*((i%2)*.117f*span-back);
            }
            for(int i=0;i<n;i++)
            {
                int j=i+1;
                const float a=.168f,b=1f,sheet=.056f;
                Quad(m,s,At(i,a,0),At(i,b,0),At(j,b,0),At(j,a,0),Anthracite);
                Quad(m,-s,At(i,a,sheet),At(i,b,sheet),At(j,b,sheet),At(j,a,sheet),Iron);
                Quad(m,s,At(i,b,0),At(i,b,sheet),At(j,b,sheet),At(j,b,0),Joint);
                Quad(m,-s,At(i,a,0),At(i,a,sheet),At(j,a,sheet),At(j,a,0),Brass);
                if(i==0||j==n)
                {
                    int x=i==0?i:j;
                    Quad(m,i==0?-s:s,At(x,a,0),At(x,b,0),At(x,b,sheet),At(x,a,sheet),Gold);
                }
            }
            m.Pipe(center-face*.393f,center+face*.117f,.209f,Brass,n);
            m.Pipe(center+face*.113f,center+face*.18f,.151f,Gold,n);
        }
    }
}
#endif
