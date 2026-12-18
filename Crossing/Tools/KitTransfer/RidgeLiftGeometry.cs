#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // CU-W01. One parked electric truck for the aggregate works and the small
    // market arch. Preserve the yard's wheelbase, track, mast and fork reach.
    // Both pivots sit on the floor between the axles, forks towards +Z.
    public static class RidgeLiftGeometry
    {
        public static readonly string[] Keys={RidgeForklift.Body,RidgeForklift.Glass};
        public static Vector3 Yard=>RidgeEast.LoaderOrigin;
        public static Vector3 Bay=>RidgeForklift.Bay;
        public static Quaternion Bearing=>Quaternion.Euler(0,RidgeForklift.BayYaw,0);
        private const float Track=.71f, Axle=.73f, Radius=.355f, Tips=1.87f;
        private const uint Honey=0xedaa32, Yellow=0xdb9128, Amber=0xaf681d, Edge=0xf2c46f,
            Ivory=0xe1dfd6, Gasket=0x24292a, Iron=0x344047, Sill=0x525c60,
            Steel=0x9da8aa, Chrome=0xc5c7bf, Rubber=0x222427, Tread=0x303133,
            Nub=0x71695e, Foam=0x333539, Handle=0x23303a, Tail=0xa23620,
            Ceramic=0x1d3651, Beam=0x4fffe0a1;
        private static Vector3 P(float x,float y,float z)=>new(x,y,z);
        private static readonly Vector3 Cushion=P(0,.923f,-.247f), Wheel=P(-.104f,1.221f,.209f);

        public static (string name,Vector3 point)[] Sockets(string key)
        {
            if(key==RidgeForklift.Glass)return Array.Empty<(string,Vector3)>();
            if(key!=RidgeForklift.Body)throw new ArgumentOutOfRangeException(nameof(key));
            return new[]{("Front axle",P(0,Radius,Axle)),("Rear axle",P(0,Radius,-Axle)),
                ("Seat",Cushion),("Steering",Wheel),("Forks",P(0,.159f,1.5f)),
                ("Charge",P(0,.916f,-1.17f))};
        }

        public static Mesh Take(string key,int lod)
        {
            if((uint)lod>2)throw new ArgumentOutOfRangeException(nameof(lod));
            var truck=new Truck(lod);
            if(key==RidgeForklift.Body)truck.Body();
            else if(key==RidgeForklift.Glass)truck.Panes();
            else throw new ArgumentOutOfRangeException(nameof(key));
            return truck.Mesh.Bake(key+"_LOD"+lod,true);
        }

        private sealed class Truck
        {
            internal readonly ValleyMesh Mesh=new();
            private readonly int lod;
            internal Truck(int level){lod=level;}
            private bool Near=>lod==0;
            private bool Mid=>lod<2;
            private int Count(int close,int medium,int far)=>Near?close:Mid?medium:far;

            internal void Body()
            {
                // The narrow battery tray leaves actual wheel wells on both
                // sides. The cast shoulders above are wider than the seat.
                var m=Mesh;
                m.Housing(P(0,.355f,0),P(1.09f,.354f,2.226f),.134f,.046f,Iron);
                m.Housing(P(0,.617f,-.753f),P(1.10f,.29f,.78f),.121f,.032f,Amber);
                m.Housing(P(0,.615f,.735f),P(1.10f,.299f,.751f),.083f,.038f,Iron);
                m.Housing(P(0,.834f,.763f),P(1.47f,.201f,.711f),.10f,.053f,Yellow);
                Ballast();
                for(int s=-1;s<=1;s+=2)
                {
                    float z=s*Axle;
                    m.Pipe(P(-Track,Radius,z),P(Track,Radius,z),.097f,Sill,Count(12,8,6));
                    Tyre(s,-Axle);
                    Tyre(s,Axle);
                    m.Box(s*.634f,.298f,0,.247f,.085f,.624f,Iron);
                    m.Box(s*.609f,.481f,0,.202f,.081f,.625f,Yellow);
                    if(!Mid)continue;
                    m.Box(s*.621f,.531f,0,.205f,.025f,.621f,Gasket);
                    m.Box(s*.701f,.345f,0,.092f,.014f,.619f,Steel);
                    m.Box(s*.751f,.818f,.73f,.033f,.072f,.383f,Ceramic);
                    m.Box(s*.742f,.801f,-.676f,.025f,.033f,.261f,Edge);
                    if(Near)for(int i=-3;i<=3;i++)
                        m.Box(s*.665f,.547f,i*.078f,.099f,.011f,.018f,Nub);
                }
                Cab();
                Guard();
                Lift();
            }

            // Wrap the counterweight in one rolled band. The lower setback
            // reads as a bumper and keeps the rear wheels out of the casting.
            private void Ballast()
            {
                var m=Mesh;
                int steps=Count(7,4,2);
                var contour=new List<Vector3>{P(.735f,0,-.508f),P(.644f,0,-.417f),
                    P(.557f,0,-.417f),P(.307f,0,-.549f),P(-.307f,0,-.549f),
                    P(-.557f,0,-.417f),P(-.644f,0,-.417f),P(-.735f,0,-.508f)};
                for(int side=-1;side<=1;side+=2)
                for(int i=0;i<=steps;i++)
                {
                    float a=(side<0?i:steps-i)*Mathf.PI*.5f/steps;
                    contour.Add(P(side*(.435f+.3f*Mathf.Cos(a)),0,-.855f-.3f*Mathf.Sin(a)));
                }
                var centre=P(0,0,-.775f);
                for(int i=0;i<contour.Count;i++)
                {
                    var a=contour[i]-centre;
                    var b=contour[(i+1)%contour.Count]-centre;
                    Vector3 At(Vector3 offset,float y,float scale)
                        => centre+offset*scale+Vector3.up*y;
                    void Ring(float y,float s,float next,float t,uint paint)
                        => m.Quad(At(a,y,s),At(a,next,t),At(b,next,t),At(b,y,s),paint);
                    Ring(.736f,.957f,.793f,1,Amber);
                    Ring(.793f,1,1.008f,1,Honey);
                    Ring(1.008f,1,1.066f,.918f,Yellow);
                    m.Triangle(centre+Vector3.up*.736f,At(a,.736f,.957f),At(b,.736f,.957f),Iron);
                    m.Triangle(centre+Vector3.up*1.066f,At(b,1.066f,.918f),At(a,1.066f,.918f),Yellow);
                }
                m.Box(0,.859f,-1.161f,.503f,.15f,.016f,Gasket);
                m.Box(0,.925f,-1.171f,.25f,.056f,.016f,Steel);
                m.Box(0,.334f,-1.126f,.927f,.114f,.102f,Gasket);
                if(!Mid)return;
                for(int s=-1;s<=1;s+=2)
                {
                    m.Box(s*.351f,.915f,-1.167f,.135f,.078f,.037f,Iron);
                    m.Box(s*.351f,.919f,-1.19f,.099f,.047f,.013f,Tail);
                }
                for(int i=0;i<3;i++)m.Box(0,.808f+.031f*i,-1.173f,.412f,.011f,.012f,Sill);
                m.Pipe(P(0,.23f,-1.145f),P(0,.423f,-1.145f),.036f,Steel,8);
                if(!Near)return;
                for(int i=-4;i<=4;i++)
                    m.Box(i*.072f,1.069f,-.961f,.041f,.009f,.183f,Iron);
                for(int s=-1;s<=1;s+=2)
                    m.Pipe(P(.087f*s,.922f,-1.177f),P(.087f*s,.922f,-1.187f),.009f,Nub,6);
            }

            private void Tyre(int side,float z)
            {
                var m=Mesh;
                Vector3 Axis(float x)=>P(side*(Track+x),Radius,z);
                // Multiples of four preserve the bottom point on both sides.
                int n=Count(24,16,8);
                if(Mid)
                {
                    m.Pipe(Axis(-.14f),Axis(.139f),.302f,Rubber,n);
                    m.Pipe(Axis(-.14f),Axis(-.087f),.302f,Tread,n,Radius/.302f,false);
                    m.Pipe(Axis(-.087f),Axis(.087f),Radius,Rubber,n,1,false);
                    m.Pipe(Axis(.087f),Axis(.139f),Radius,Tread,n,.302f/Radius,false);
                }
                else m.Pipe(Axis(-.14f),Axis(.139f),Radius,Rubber,n);
                m.Pipe(Axis(.137f),Axis(.145f),.198f,Steel,n,.884f);
                if(!Mid)return;
                m.Pipe(Axis(.143f),Axis(.148f),.132f,Iron,n);
                m.Pipe(Axis(.147f),Axis(.156f),.081f,Chrome,n,.79f);
                if(!Near)return;
                for(int i=0;i<6;i++)
                {
                    float angle=i*Mathf.PI/3;
                    Vector3 r=P(0,Mathf.Sin(angle),Mathf.Cos(angle));
                    m.Pipe(Axis(.147f)+r*.106f,Axis(.154f)+r*.106f,.014f,Steel,6);
                }
                for(int i=0;i<n;i+=2)
                {
                    float angle=(i+.5f)*2*Mathf.PI/n;
                    var p=Axis(.14f)+P(0,Mathf.Sin(angle),Mathf.Cos(angle))*.252f;
                    m.Prism(p,P(.005f,.012f,.056f),Tread,Quaternion.Euler(-angle*Mathf.Rad2Deg,0,0));
                }
            }

            private void Cab()
            {
                var m=Mesh;
                m.Box(0,.667f,-.25f,.648f,.278f,.427f,Iron);
                m.Housing(Cushion-Vector3.up*.059f,P(.566f,.118f,.535f),.056f,.035f,Foam);
                m.Prism(P(0,1.171f,-.492f),P(.523f,.616f,.117f),Foam,Quaternion.Euler(-11,0,0));
                m.Box(0,.951f,.566f,.844f,.078f,.247f,Iron);
                if(!Mid)return;
                // Leave the centre of the mast and the knee space open.
                m.Housing(P(.37f,1.022f,-.21f),P(.162f,.085f,.411f),.034f,.017f,Gasket);
                m.Box(.37f,.876f,-.274f,.071f,.26f,.246f,Sill);
                m.Pipe(P(-.104f,.647f,.402f),Wheel,.03f,Sill,8);
                m.Pipe(Wheel-Vector3.up*.032f,Wheel+Vector3.up*.016f,.05f,Gasket,8);
                int n=Near?16:8;
                Vector3 Rim(int i)
                {
                    float a=i*2*Mathf.PI/n;
                    return Wheel+P(Mathf.Cos(a),.56f*Mathf.Sin(a),.8285f*Mathf.Sin(a))*.166f;
                }
                for(int i=0;i<n;i++)
                {
                    m.Pipe(Rim(i),Rim(i+1),.016f,Gasket,6,1,false);
                    if(i%(n/4)==0)m.Beam(Wheel,Rim(i),.023f,.016f,Sill);
                }
                m.Box(-.087f,1.05f,.56f,.393f,.15f,.15f,Gasket);
                m.Prism(P(-.087f,1.068f,.476f),P(.288f,.098f,.033f),Ceramic,Quaternion.Euler(-12,0,0));
                if(!Near)return;
                for(int i=0;i<3;i++)
                {
                    var grip=P(.32f+i*.057f,1.115f,-.093f-.04f*i);
                    m.Pipe(grip-Vector3.up*.116f,grip,.011f,Steel,6);
                    m.Pipe(grip-Vector3.up*.022f,grip+Vector3.up*.026f,.022f,i==0?Yellow:Handle,8);
                }
                m.Prism(P(.144f,.579f,.228f),P(.083f,.038f,.168f),Rubber,Quaternion.Euler(-20,0,0));
                m.Prism(P(-.082f,.581f,.221f),P(.112f,.035f,.144f),Rubber,Quaternion.Euler(-20,0,0));
                m.Box(.281f,.967f,-.365f,.041f,.104f,.054f,Tail);
            }

            // Side openings are real. Only the windscreen and the skylight
            // receive the clear material on the separately bound kit.
            private const float ScreenW=.564f, ScreenLow=1.006f, ScreenHigh=1.974f;
            private static float Rake(float y)=>.720f-.20f*(y-.91f);
            private void Guard()
            {
                var m=Mesh;
                for(int s=-1;s<=1;s+=2)
                {
                    m.Beam(P(s*.59f,.90f,Rake(.90f)),P(s*.59f,2.026f,Rake(2.026f)),.083f,.079f,Ivory);
                    m.Beam(P(s*.59f,.989f,-.927f),P(s*.59f,2.016f,-.782f),.082f,.087f,Ivory);
                    m.Box(s*.627f,2.035f,-.27f,.20f,.155f,1.62f,Ivory);
                    m.Box(s*.596f,1.963f,-.215f,.122f,.042f,1.397f,Gasket);
                    if(!Mid)continue;
                    m.Beam(P(s*.552f,1.003f,Rake(1.003f)),P(s*.552f,1.981f,Rake(1.981f)),.033f,.048f,Iron);
                    m.Box(s*.686f,2.038f,.551f,.109f,.077f,.047f,Iron);
                    m.Box(s*.686f,2.043f,.577f,.085f,.046f,.014f,Beam);
                    if(!Near)continue;
                    var grip=P(s*.638f,1.109f,.572f);
                    m.Pipe(grip,grip+P(0,.311f,-.062f),.018f,Steel,8);
                    for(int i=0;i<2;i++)
                    {
                        var end=grip+P(0,.311f*i,-.062f*i);
                        m.Pipe(end,end+P(-s*.047f,0,.115f),.013f,Steel,6);
                    }
                }
                m.Box(0,.968f,Rake(.968f),1.174f,.086f,.083f,Sill);
                m.Box(0,2.035f,.451f,1.067f,.155f,.178f,Ivory);
                m.Box(0,2.035f,-.932f,1.067f,.155f,.296f,Ivory);
                for(int s=-1;s<=1;s+=2)
                    m.Box(0,2.02f,-.211f+.26f*s,1.085f,.068f,.058f,Iron);
                m.Box(0,1.359f,-.881f,1.19f,.057f,.061f,Sill);
                if(!Near)return;
                m.Pipe(P(.321f,1.007f,Rake(1.007f)+.027f),P(.406f,1.468f,Rake(1.468f)+.027f),.009f,Iron,5);
                m.Pipe(P(.353f,1.178f,Rake(1.178f)+.012f),P(.459f,1.758f,Rake(1.758f)+.012f),.012f,Gasket,6);
            }

            private void Lift()
            {
                var m=Mesh;
                m.Box(0,1.906f,1.21f,1.18f,.099f,.164f,Iron);
                m.Box(0,.255f,1.192f,1.21f,.215f,.189f,Gasket);
                m.Box(0,.816f,1.246f,1.194f,.089f,.073f,Steel);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=s*.53f;
                    m.Box(x,1.035f,1.21f,.128f,1.83f,.16f,Iron);
                    m.Box(x,1.01f,1.286f,.054f,1.673f,.038f,Steel);
                    m.Box(s*.367f,.47f,1.311f,.129f,.733f,.074f,Sill);
                    float inside=s*.367f-.0645f, outside=inside+.129f;
                    // The upper face falls to a thin toe. Both bottom edges
                    // remain clear of the apron as it falls away from the yard.
                    m.Box(s*.367f,.122f,1.518f,.129f,.074f,.455f,Steel);
                    var a=P(inside,.159f,1.7455f);
                    var b=P(outside,.159f,1.7455f);
                    var c=P(outside,.113f,Tips);
                    var d=P(inside,.113f,Tips);
                    var drop=Vector3.up*.085f;
                    var p=P(inside,0,1.7455f)+drop;
                    var q=P(outside,0,1.7455f)+drop;
                    var r=P(outside,0,Tips)+drop;
                    var t=P(inside,0,Tips)+drop;
                    m.Quad(a,d,c,b,Chrome);m.Quad(t,p,q,r,Sill);
                    m.Quad(p,t,d,a,Steel);m.Quad(r,q,b,c,Steel);m.Quad(t,r,c,d,Nub);
                    if(!Mid)continue;
                    float jack=s*.387f;
                    m.Pipe(P(jack,.254f,1.185f),P(jack,1.172f,1.185f),.043f,Gasket,Count(12,8,8));
                    m.Pipe(P(jack,1.152f,1.185f),P(jack,1.892f,1.185f),.022f,Chrome,8);
                    m.Box(s*.331f,1.11f,1.211f,.042f,1.522f,.042f,Sill);
                    m.Box(s*.148f,.56f,1.243f,.036f,.483f,.033f,Sill);
                    if(!Near)continue;
                    m.Pipe(P(jack-.053f,1.808f,1.19f),P(jack+.053f,1.808f,1.19f),.074f,Sill,10);
                    m.Cable(P(jack,.814f,1.217f),P(x,.36f,1.108f),.126f,.013f,Gasket,6);
                }
            }

            internal void Panes()
            {
                void Window(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
                {
                    var n=Vector3.Cross(b-a,d-a).normalized;
                    float w=Vector3.Distance(a,b),h=Vector3.Distance(a,d);
                    var clear=new Color32(255,255,255,0);
                    int first=Mesh.Add(a,n,clear,new Vector4(0,0,w,h));
                    Mesh.Add(b,n,clear,new Vector4(w,0,0,h));
                    Mesh.Add(c,n,clear,new Vector4(w,h,0,0));
                    Mesh.Add(d,n,clear,new Vector4(0,h,w,0));
                    Mesh.Face(first,first+1,first+2,first+3);
                }
                Window(P(-ScreenW,ScreenLow,Rake(ScreenLow)),P(ScreenW,ScreenLow,Rake(ScreenLow)),
                    P(ScreenW,ScreenHigh,Rake(ScreenHigh)),P(-ScreenW,ScreenHigh,Rake(ScreenHigh)));
                Window(P(-.537f,2.062f,-.791f),P(-.537f,2.062f,.369f),
                    P(.537f,2.062f,.369f),P(.537f,2.062f,-.791f));
            }
        }
    }
}
#endif
