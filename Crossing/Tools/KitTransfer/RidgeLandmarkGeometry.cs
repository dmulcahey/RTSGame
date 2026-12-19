#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.RidgeLandmarkKit;

namespace Crossing
{
    // Source for the one-time native kit transfer. All dimensions in metres.
    public static class RidgeLandmarkGeometry
    {
        public static readonly string[] Keys =
        {
            Lead, LeadGlass, Coach, CoachGlass, Axle, Sleeve, Door, DoorGlass, Stairs, Lights,
            Deck, Truck, Drive, Upper, Return, Chock, Brake
        };

        private static Vector3 V(float x, float y, float z) => new Vector3(x,y,z);
        private static int Steps(int lod, int near, int mid, int far) => lod == 0 ? near : lod == 1 ? mid : far;
        private const float HalfPi = Mathf.PI * .5f;

        public static (string name, Vector3 point)[] Sockets(string key)
        {
            var list = new List<(string, Vector3)>();
            if (key == Lead || key == Coach)
            {
                var group = key == Lead ? MotorAxles : CoachAxles;
                for (int i = 0; i < group.Length; i++) list.Add(("Axle" + i, V(0,Tire,group[i])));
                list.Add(("Lightwell", V(0,0,key == Lead ? 5.7f : CoachLength * .5f)));
                if (key == Lead) list.Add(("Exit", V(0,Threshold,Vestibule)));
                else
                {
                    list.Add(("FrontHinge", V(0,0,CoachLength + JointGap*.5f)));
                    list.Add(("RearHinge", V(0,0,-JointGap*.5f)));
                }
            }
            else if (key == Deck)
            {
                list.Add(("Skid", V(0,DeckHeight,0)));
                for (int i = 0; i < 4; i++)
                {
                    int side = i % 2 == 0 ? -1 : 1, end = i < 2 ? 1 : -1;
                    list.Add(("Lock" + i, V(side*LockX,DeckHeight,end*LockZ)));
                    list.Add(("Truck" + i, V(side*TruckX,0,end*TruckZ)));
                }
            }
            else if (key == Truck)
            {
                list.Add(("Bow", V(0,AxleY,Run*.5f)));
                list.Add(("Stern", V(0,AxleY,-Run*.5f)));
                list.Add(("Crown", V(0,AxleY+Radius,0)));
                list.Add(("Sole", V(0,AxleY-Radius,0)));
            }
            else if (Array.IndexOf(Keys,key) < 0) throw new ArgumentOutOfRangeException(nameof(key),key,null);
            return list.ToArray();
        }

        public static Mesh Take(string key, int lod)
        {
            if (lod < 0 || lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var m = new ValleyMesh();
            switch (key)
            {
                case Lead: case Coach: case LeadGlass: case CoachGlass:
                    Cabin(m,lod,key == Lead || key == LeadGlass,key == LeadGlass || key == CoachGlass);
                    break;
                case Sleeve: Bellows(m,lod); break;
                case Axle: Tires(m,lod); break;
                case Door: case DoorGlass: Hatch(m,lod,key == DoorGlass); break;
                case Stairs: Landing(m,lod); break;
                case Lights: Service(m,lod); break;
                case Deck: Bed(m,lod); break;
                case Truck: Crawler(m,lod); break;
                case Upper: case Return: Track(m,lod,key == Return); break;
                case Drive: Sprocket(m,lod); break;
                case Chock: Clamp(m,lod); break;
                case Brake: Shoe(m,lod); break;
                default: throw new ArgumentOutOfRangeException(nameof(key),key,null);
            }
            return m.Bake(key + "_LOD" + lod,true);
        }

        // RidgeWorks sRGB paints. The porous material tag is used on cast
        // basalt. Only lamps and the thin optical strips contribute light.
        private const uint Porcelain = 0xebe9e2, Opal = 0xd6d7d5, Grey = 0xadaeae, Sill = 0x817d78,
            Gasket = 0x21242a, Rubber = 0x312f31, Deep = 0x0f1e38, Ink = 0x172e65,
            Cobalt = 0x1b4aaf, Laminate = 0x5992c3, Sapphire = 0x224eaa, Glow = 0x96ffd28e,
            Amber = 0xbaff9b39, Cold = 0x784684ff, Hide = 0x896448, Leather = 0x443a3b,
            Brass = 0xb38144, Gold = 0xe4b459, Burnished = 0xffda84, Nickel = 0xb1aba3,
            Scuff = 0x887660, Cast = 0x015b5550, Basalt = 0x013f3d3e, Soot = 0x012d2b2a;

        // A continuous rolled skin. The first parameter travels from the
        // sill towards the crown, the second from the rear towards the nose.
        private static void Skin(ValleyMesh m, int across, int along, Func<float,float,Vector3> at,
            uint paint, bool flip = false, bool pane = false, bool crown = false)
        {
            Color pigment = new Color32((byte)(paint>>16),(byte)(paint>>8),(byte)paint,(byte)(paint>>24));
            Color32 color = pigment.linear;
            const float h = .001f;
            for (int i = 0; i <= along; i++)
            {
                float v = (float)i / along;
                for (int j = 0; j <= across; j++)
                {
                    float u = (float)j / across;
                    var p = at(u,v);
                    var du = at(Mathf.Min(1,u+h),v) - at(Mathf.Max(0,u-h),v);
                    var dv = at(u,Mathf.Min(1,v+h)) - at(u,Mathf.Max(0,v-h));
                    Vector3 normal = Vector3.Cross(du.normalized,dv.normalized).normalized;
                    Vector4 seal = default;
                    if (pane)
                    {
                        // RidgeGlass uses opposing edge distances in metres.
                        // Mirror the sheet across the centre of the crown
                        // so there is no false seal along the symmetry plane.
                        float hPanel = Vector3.Distance(at(0,v),at(1,v));
                        float length = Vector3.Distance(at(u,0),at(u,1));
                        seal = new Vector4(u*hPanel,v*length,((crown ? 2 : 1)-u)*hPanel,(1-v)*length);
                    }
                    int d = m.Add(p,flip ? -normal : normal,color,seal);
                    if (i == 0 || j == 0) continue;
                    int a = d - across - 2;
                    if (flip) m.Face(a,d-1,d,a+1);
                    else m.Face(a,a+1,d,d-1);
                }
            }
        }

        // CU-U03. Both salon bays use one linked coach. Their rounded ends
        // tuck under matching pleats. The leading shell continues down into
        // the headlight belt without a separate cab or a flat roof course.
        private const float SillAngle = .042f, RoofAngle = 1.31f, Cut = .106f;
        private const float DoorA = Vestibule - DoorWidth*.5f, DoorB = Vestibule + DoorWidth*.5f;

        private readonly struct Section
        {
            public readonly float Width, Floor, Belt, Top;
            private readonly float z;

            public Section(bool lead, float z)
            {
                this.z = z;
                float aft = Mathf.Clamp01((2.25f-z)/2.25f);
                float end = lead ? 0 : Mathf.Clamp01((z-CoachLength+2.25f)/2.25f);
                float taper = aft*aft + end*end;
                float bow = lead ? Mathf.Clamp01((z-5.80f)/(LeadLength-5.80f)) : 0;
                float tip = lead ? Mathf.Clamp01((z-10.8f)/(LeadLength-10.8f)) : 0;
                Width = 5.469f - .469f*taper - 2.449f*tip*tip;
                Floor = 1.44f - .78f*tip*tip;
                Belt = 2.24f - .91f*tip*tip;
                Top = (lead ? 7.4f - 1.32f*taper : 6.98f - .90f*taper) - 5.64f*bow*bow;
            }

            public Vector3 Arch(int side, float angle, float inset = 0)
            {
                float sin = Mathf.Sin(angle);
                float x = Mathf.Cos(angle)*(1+.34f*sin*sin)*(Width-inset);
                return V(side*x,Belt+(Top-Belt-inset)*sin,z);
            }

            public Vector3 Skirt(int side, float t)
            {
                // A radiused chamfer above the wheel arches.
                float a = Mathf.Min(1,2*t)*HalfPi;
                return V(side*(Width - .32f*(1-Mathf.Sin(a))),
                    Floor + .23f*(1-Mathf.Cos(a)) + (Belt-Floor-.23f)*Mathf.Max(0,2*t-1),z);
            }
        }

        private static float WindowHead(bool lead, float z)
        {
            float start = Mathf.Clamp01((z-.72f)/1.68f);
            float finish = lead ? (11.86f-z)/3.60f : (CoachLength-.72f-z)/1.68f;
            float span = Mathf.Min(start,Mathf.Clamp01(finish));
            // The leading window sweeps back more sharply than the coach windows.
            return .137f + .607f * span * (2-span);
        }

        private static void Cabin(ValleyMesh m, int lod, bool lead, bool glass)
        {
            // End trim remains inside the nominal 36 m unbent envelope.
            const float start = .11f;
            float length = lead ? LeadLength-.04f : CoachLength-.11f;
            float last = lead ? 11.86f : CoachLength-.72f;
            int radials = Steps(lod,8,5,3);
            // Use identical cut lines for the pane, jamb, inset return and
            // surrounding shoulder. The doorway omits the panel entirely.
            float[] cuts = lead ? new[] { start,.72f,DoorA,DoorB,9.34f,9.87f,last,12.88f,length }
                                : new[] { start,.72f,last,length };
            for (int side = -1; side <= 1; side += 2)
            {
                bool flip = side < 0;
                for (int i = 0; i+1 < cuts.Length; i++)
                {
                    float lo = cuts[i], hi = cuts[i+1];
                    int n = Mathf.Max(2,Mathf.CeilToInt((hi-lo)*Steps(lod,3,2,1)));
                    bool door = lead && lo == DoorA;
                    bool window = lo >= .72f && hi <= last;
                    bool skylight = lo >= .72f && hi <= (lead ? 9.34f : last);
                    bool visor = lead && lo >= 9.87f && hi <= 12.88f;
                    float Z(float t) => Mathf.Lerp(lo,hi,t);
                    Vector3 P(float t, float angle, float inset = 0) =>
                        new Section(lead,Z(t)).Arch(side,angle,inset);
                    float Head(float t) => WindowHead(lead,Z(t));
                    void Roll(int rows, Func<float,float,Vector3> fn, uint paint, bool inside = false) =>
                        Skin(m,rows,n,fn,paint,flip != inside,glass,glass && paint != Laminate);

                    if (glass)
                    {
                        if (window && !door)
                            Roll(radials,(u,t)=>P(t,Mathf.Lerp(SillAngle,Head(t),u),Cut),Laminate);
                        if (skylight || visor)
                            Roll(Steps(lod,5,3,2),(u,t)=>P(t,Mathf.Lerp(RoofAngle,HalfPi,u),Cut),
                                visor ? Sapphire : 0xff215bce);
                        continue;
                    }

                    Roll(Steps(lod,6,4,2),(u,t)=>new Section(lead,Z(t)).Skirt(side,u),Opal);
                    if (!door) Roll(1,(u,t)=>P(t,SillAngle*u),Porcelain);
                    if (!window)
                        Roll(radials,(u,t)=>P(t,Mathf.Lerp(SillAngle,Head(t),u)),Porcelain);
                    else
                    {
                        // The blue ceramic lip rolls into a real jamb. Its
                        // interior return meets the back of the pressure rib.
                        Roll(1,(u,t)=>P(t,Head(t),Cut*(1-u)),Ink);
                        if (!door) Roll(1,(u,t)=>P(t,SillAngle,Cut*u),Grey);
                        Roll(1,(u,t)=>P(t,Head(t)+u*.016f),Cobalt);
                    }

                    float Edge(float t) => Head(t)+(window ? .016f : 0);
                    Roll(radials,(u,t)=>P(t,Mathf.Lerp(Edge(t),RoofAngle,u)),Porcelain);
                    if (visor || skylight)
                    {
                        Roll(1,(u,t)=>P(t,RoofAngle,Cut*u),Ink);
                        Roll(1,(u,t)=>P(t,RoofAngle-.014f+u*.014f,-.008f),Grey);
                    }
                    else Roll(Steps(lod,5,3,2),(u,t)=>P(t,Mathf.Lerp(RoofAngle,HalfPi,u)),Opal);
                    // The underside of the opaque shoulder is visible from
                    // the opposite windows, especially under the skylight.
                    Roll(3,(u,t)=>P(t,Mathf.Lerp(Head(t),RoofAngle,u),Cut+.067f),Ink,true);

                    Roll(1,(u,t)=>
                    {
                        var s = new Section(lead,Z(t));
                        return V(side*u*(s.Width-.32f),s.Floor,Z(t));
                    },Sill);
                    if (lod < 2)
                    {
                        Roll(1,(u,t)=>
                        {
                            var s = new Section(lead,Z(t));
                            return V(side*(s.Width+.007f),s.Belt-.162f+.018f*u,Z(t));
                        },Sill);
                    }
                }
                if (!glass) Frame(m,lead,side,last,lod);
            }
            if (glass) return;
            EndCap(m,lead,start,-1,lod);
            EndCap(m,lead,length,1,lod);
            Underframe(m,lead,lod);
            Furnish(m,lead,lod);
        }

        private static void Frame(ValleyMesh m, bool lead, int side, float last, int lod)
        {
            // Return the edge of each inset to the outside of the shell.
            void Jamb(float z, float bottom, float top, bool front)
            {
                var section = new Section(lead,z);
                Skin(m,Steps(lod,8,5,3),1,(u,v)=>
                    section.Arch(side,Mathf.Lerp(bottom,top,u),v*Cut),Ink,(side < 0) != front);
            }
            Jamb(.72f,SillAngle,WindowHead(lead,.72f),false);
            Jamb(last,SillAngle,WindowHead(lead,last),true);
            Jamb(.72f,RoofAngle,HalfPi,false);
            Jamb(lead ? 9.34f : last,RoofAngle,HalfPi,true);
            if (lead)
            {
                Jamb(9.87f,RoofAngle,HalfPi,false);
                Jamb(12.88f,RoofAngle,HalfPi,true);
                Jamb(DoorA,0,SillAngle,false);
                Jamb(DoorB,0,SillAngle,true);
            }
            void Bow(float z, float end, float radius, uint tint)
            {
                var section = new Section(lead,z);
                int parts = Steps(lod,8,5,3);
                Vector3 a = section.Arch(side,0,Cut);
                for (int i = 1; i <= parts; i++)
                {
                    var b = section.Arch(side,end*i/parts,Cut);
                    m.Beam(a,b,radius*2,radius*2,tint);
                    a = b;
                }
            }
            if (lead)
            {
                Bow(DoorA,WindowHead(true,DoorA),.067f,Nickel);
                Bow(DoorB,WindowHead(true,DoorB),.067f,Nickel);
                m.Box(side*5.216f,2.235f,Vestibule,.56f,.071f,DoorWidth,Nickel);
            }
            if (lod == 2) return;

            int count = lead ? 9 : 7;
            for (int i = 1; i <= count; i++)
            {
                float z = Mathf.Lerp(.72f,last,(float)i/(count+1));
                if (lod == 1 && i%2 == 0) continue;
                if (!lead || z <= DoorA-.24f || z >= DoorB+.24f)
                    Bow(z,WindowHead(lead,z),i%3 == 0 ? .058f : .031f,i%3 == 0 ? Cobalt : Sill);
                if (lod == 0)
                {
                    // Pressure frames stand above the individual blue panes.
                    var s = new Section(lead,z);
                    var a = s.Arch(side,RoofAngle,.080f);
                    if (z < (lead ? 9.34f : last))
                    {
                        for (int j = 1; j <= 4; j++)
                        {
                            var b = s.Arch(side,Mathf.Lerp(RoofAngle,HalfPi,j*.25f),.08f);
                            m.Beam(a,b,.043f,.066f,Nickel);
                            a = b;
                        }
                    }
                }
            }
            int joints = lead ? 5 : 4;
            for (int i = 1; i <= joints; i++)
            {
                float z = (lead ? LeadLength : CoachLength)*i/(joints+1);
                if (lead && Mathf.Abs(z-Vestibule) < .83f) continue;
                var s = new Section(lead,z);
                // Narrow shell joints follow the actual curved profile.
                Skin(m,Steps(lod,10,6,4),1,(u,t)=>new Section(lead,z+t*.017f)
                    .Arch(side,Mathf.Lerp(WindowHead(lead,z)+.033f,RoofAngle-.02f,u),-.010f),Grey,side < 0);
                if (lod == 0)
                {
                    var a = s.Arch(side,0,-.009f);
                    m.Beam(a,s.Skirt(side,.55f)+Vector3.right*(side*.009f),.019f,.019f,Sill);
                    m.Pipe(a+V(0,-.27f,.065f),a+V(side*.022f,-.27f,.065f),.037f,Nickel,6);
                }
            }
        }

        private static void EndCap(ValleyMesh m, bool lead, float z, int dir, int lod)
        {
            var s = new Section(lead,z);
            var center = V(0,(s.Top+s.Floor)*.5f,z);
            for (int side = -1; side <= 1; side += 2)
            {
                var a = V(0,s.Floor,z);
                void Wedge(Vector3 b)
                {
                    if (dir == side) m.Triangle(center,a,b,Opal);
                    else m.Triangle(center,b,a,Opal);
                    a = b;
                }
                int n = Steps(lod,6,4,2);
                for (int j = 0; j <= n; j++) Wedge(s.Skirt(side,(float)j/n));
                // Match every cut of the surrounding loft at this LOD.
                Wedge(s.Arch(side,SillAngle));
                float head = WindowHead(lead,z);
                int steps = Steps(lod,8,5,3);
                for (int j = 1; j <= steps; j++)
                    Wedge(s.Arch(side,Mathf.Lerp(SillAngle,head,(float)j/steps)));
                for (int j = 1; j <= steps; j++)
                    Wedge(s.Arch(side,Mathf.Lerp(head,RoofAngle,(float)j/steps)));
                int top = Steps(lod,5,3,2);
                for (int j = 1; j <= top; j++)
                    Wedge(s.Arch(side,Mathf.Lerp(RoofAngle,HalfPi,(float)j/top)));
            }
            if (lead && dir > 0)
            {
                // A recessed bumper under the dark headlamp blade.
                m.Housing(V(0,.555f,z-.59f),V(5.86f,.35f,1.17f),.45f,.08f,Grey);
                m.Housing(V(0,.811f,z-.265f),V(5.89f,.118f,.548f),.153f,.034f,Gasket);
                m.Box(0,1.113f,z-.04f,5.91f,.238f,.13f,Gasket);
                for (int side = -1; side <= 1; side += 2)
                {
                    m.Box(side*1.82f,1.113f,z+.021f,1.91f,.092f,.036f,Glow);
                    m.Box(side*.416f,1.113f,z+.021f,.585f,.092f,.036f,Glow);
                    // The folded cheek follows the narrowing shell under
                    // the nose, ahead of the first axle's steering sweep.
                    for (int j = 0; j < 3; j++)
                    {
                        Skin(m,1,Steps(lod,9,5,3),(u,t)=>
                        {
                            float pos = z-1.404f+1.404f*t;
                            var r = new Section(true,pos);
                            float row = j+u;
                            float x = r.Width-.81f+.465f*Mathf.Sin(row*HalfPi/3);
                            return V(side*x,Mathf.Lerp(.423f,r.Floor+.017f,row/3),pos);
                        },j == 0 ? Sill : j == 1 ? Grey : Gasket,side<0);
                    }
                    if (lod < 2)
                    {
                        // Continue the turn signal around the narrowing bow.
                        Skin(m,1,Steps(lod,10,6,4),(u,t)=>
                        {
                            float pos = z-1.44f+1.44f*t;
                            var r = new Section(true,pos);
                            return V(side*(r.Width+.008f),r.Belt-.27f+.108f*u,pos);
                        },Glow,side < 0);
                    }
                }
            }
            else
            {
                // Both coach ends accept an inter-car pressure collar. The
                // exposed tail shows its service hatch and a pair of lamps.
                m.Box(0,3.62f,z,3.12f,3.71f,.11f,Grey);
                m.Box(0,3.66f,z+dir*.055f,2.83f,3.40f,.083f,Opal);
                m.Box(0,3.66f,z+dir*.094f,.058f,3.36f,.03f,Sill);
                for (int side = -1; side <= 1; side += 2)
                {
                    m.Box(side*3.51f,1.92f,z+dir*.003f,1.75f,.22f,.085f,Ink);
                    m.Box(side*3.51f,1.92f,z+dir*.057f,1.53f,.08f,.05f,Amber);
                }
            }
        }

        private static void Underframe(ValleyMesh m, bool lead, int lod)
        {
            float length = lead ? LeadLength : CoachLength;
            float rail = length - (lead ? 1.93f : .44f);
            m.Housing(V(0,1.015f,rail*.5f+.22f),V(8.39f,1.06f,rail),.61f,.08f,Gasket);
            if (lead)
                m.Housing(V(0,.81f,12.82f),V(6.33f,.63f,2.67f),.72f,.11f,Sill);
            float gap = lead ? Vestibule : 8.62f;
            for (int side = -1; side <= 1; side += 2)
            {
                // Fairings close the gaps between axle groups. Keep open
                // wheel wells over the bogies, even in the coarsest mesh.
                m.Housing(V(side*4.51f,1.079f,gap),V(1.22f,.82f,lead ? .97f : 1.73f),.18f,.11f,Grey);
                m.Box(side*5.103f,1.13f,gap,.08f,.27f,lead ? .86f : 1.55f,Sill);
                m.Box(side*5.15f,.91f,gap,.068f,.08f,.32f,Amber);
                if (lod < 2)
                {
                    float last = lead ? 12.10f : 7.52f;
                    m.Box(side*4.58f,1.42f,(last+.36f)*.5f,1.03f,.101f,last-.36f,Rubber);
                    foreach (float pos in lead ? MotorAxles : CoachAxles)
                    {
                        m.Beam(V(side*4.245f,.78f,pos-.28f),V(side*4.245f,1.506f,pos+.33f),.234f,.33f,Sill);
                        if (lod == 0)
                            m.Box(side*5.48f,1.595f,pos,.038f,.064f,.135f,Nickel);
                    }
                }
            }
        }

        private static void Furnish(ValleyMesh m, bool lead, int lod)
        {
            float length = lead ? 12.21f : CoachLength-.24f;
            // The sill and the door cassette sit over one continuous floor.
            m.Housing(V(0,Threshold-.13f,length*.5f+.12f),V(10,.26f,length),.67f,.051f,Leather);
            for (int side = -1; side <= 1; side += 2)
            {
                m.Box(side*2.56f,Threshold,.12f+length*.5f,.089f,.02f,length-.12f,Brass);
                float shaft = lead ? 5.7f : CoachLength*.5f;
                m.Box(side*1.09f,6.202f,shaft,.267f,.126f,5.94f,Ink);
                foreach (float z in new[] { shaft-2.9f, shaft+2.9f })
                    m.Beam(V(side*1.09f,5.88f,z),V(side*1.09f,6.221f,z),.167f,.172f,Ink);
                if (lod == 2)
                {
                    // Retain the centre aisle and seat silhouettes at range.
                    m.Box(side*3.79f,Threshold+.43f,2.42f,1.21f,.86f,2.2f,Hide);
                    m.Box(side*3.79f,Threshold+.43f,7.29f,1.21f,.86f,2.2f,Hide);
                    continue;
                }
                for (int bay = 0; bay < 3; bay++)
                {
                    float z = lead ? (bay == 0 ? 2.41f : bay == 1 ? 7.32f : 9.94f)
                                   : 2.24f + 2.64f*bay;
                    float x = side*3.93f;
                    m.Box(x,Threshold+.4f,z,.37f,.8f,.28f,Sill);
                    m.Housing(V(x,Threshold+.82f,z),V(1.33f,.10f,.82f),.16f,.027f,Nickel);
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        float a = z+dir*.88f;
                        uint leather = (bay+dir+side) % 2 == 0 ? Hide : Leather;
                        m.Box(x,Threshold+.23f,a,.82f,.46f,.53f,Deep);
                        m.Box(x,Threshold+.48f,a,1.13f,.17f,.60f,leather);
                        m.Prism(V(x,Threshold+.83f,a+dir*.27f),V(1.17f,.92f,.158f),
                            leather,Quaternion.Euler(dir*8,0,0));
                        if (lod == 0)
                            m.Housing(V(x,Threshold+1.31f,a+dir*.345f),V(1.13f,.118f,.19f),.07f,.032f,Opal);
                    }
                    if (lod == 0)
                    {
                        m.Pipe(V(x+.34f*side,Threshold+.85f,z),V(x+.34f*side,Threshold+1.32f,z),
                            .026f,Brass,6);
                        m.Drum(V(x+.34f*side,Threshold+1.37f,z),.126f,.082f,.138f,Glow,8);
                    }
                }
            }
            // The visible arch, separate from the service lighting, remains
            // on board when a station drops out and the concourse parks.
            float centre = lead ? 5.7f : CoachLength*.5f;
            foreach (float z in new[] { centre-2.9f, centre+2.9f })
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    m.Box(side*2.71f,3.26f,z,.236f,2.1f,.23f,Ink);
                    int n = Steps(lod,10,6,4);
                    Skin(m,n,1,(a,t)=>V(side*2.81f*Mathf.Cos(HalfPi*a),4.31f+1.89f*Mathf.Sin(HalfPi*a),
                        z+.12f-.24f*t),Cobalt,side>0);
                    Skin(m,n,1,(a,t)=>V(side*2.6f*Mathf.Cos(HalfPi*a),4.31f+1.68f*Mathf.Sin(HalfPi*a),
                        z+.12f-.24f*t),Nickel,side<0);
                    for (int dir = -1; dir <= 1; dir += 2)
                        Skin(m,n,1,(a,t)=>V(side*(2.60f+.21f*t)*Mathf.Cos(HalfPi*a),
                            4.31f+(1.68f+.21f*t)*Mathf.Sin(HalfPi*a),z+dir*.12f),Ink,side==dir);
                }
            }
            if (lead)
            {
                m.Housing(V(0,2.81f,11.77f),V(4.55f,1.20f,.89f),.27f,.079f,Deep);
                m.Housing(V(0,3.45f,11.63f),V(4.26f,.12f,.73f),.29f,.057f,Cobalt);
                if (lod == 0)
                    for (int i = -2; i <= 2; i++)
                        m.Prism(V(i*.72f,3.58f,11.58f),V(.62f,.24f,.097f),Cold,Quaternion.Euler(31,0,0));
            }
        }

        private static void Service(ValleyMesh m, int lod)
        {
            // Luminous liners sit inside the two structural hoops, supported
            // by longitudinal service trunks. State owns the liners only.
            for (int side = -1; side <= 1; side += 2)
            {
                m.Box(side*2.62f,4.34f,0,.148f,.147f,5.88f,Glow);
                m.Box(side*1.09f,6.269f,0,.204f,.069f,5.69f,Glow);
                foreach (float z in new[] { -2.9f, 2.9f })
                {
                    int n = Steps(lod,10,6,4);
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 P(int j) => V(side*2.593f*Mathf.Cos(HalfPi*j/n),
                            4.31f+1.67f*Mathf.Sin(HalfPi*j/n),z);
                        m.Beam(P(i),P(i+1),.211f,.108f,Glow);
                    }
                }
            }
            if (lod < 2) m.Box(0,6.172f,0,.16f,.126f,5.94f,Cold);
        }

        private static void Bellows(ValleyMesh m, int lod)
        {
            int folds = Steps(lod,9,6,4);
            int n = Steps(lod,14,9,6);
            const float reach = JointGap*.5f + .473f;
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < 2*folds; i++)
                {
                    uint dye = (i&1) == 0 ? 0x2b292eu : 0x555253u;
                    void Pleat(int steps, Func<float,float,float,Vector3> at)
                    {
                        Skin(m,steps,1,(u,t)=>
                        {
                            float depth = (i&1) == 0 ? t : 1-t;
                            float z = reach*((i+t)/folds-1);
                            float lip = Mathf.Min(1,(reach-Mathf.Abs(z))/.27f);
                            return at(u,lip*(.44f+.17f*depth),z);
                        },dye,side<0);
                    }
                    Pleat(1,(u,b,z)=>V(side*(4.72f+b),Mathf.Lerp(1.352f,2.24f,u),z));
                    Pleat(n,(u,b,z)=>
                    {
                        float s = Mathf.Sin(HalfPi*u);
                        return V(side*(4.72f+b)*Mathf.Cos(HalfPi*u)*(1+.34f*s*s),
                            2.24f+(3.53f+b)*s,z);
                    });
                }
                // The narrow rubbed crest catches grazing light even along
                // the outer side of the bend. Keep the rolled lips dark.
                for (int i = 1; i < folds-1; i++)
                {
                    float z = reach*((i*2+1f)/folds-1);
                    float lip = Mathf.Min(1,(reach-Mathf.Abs(z))/.27f);
                    float b = lip*.617f;
                    Skin(m,1,1,(u,t)=>V(side*(4.72f+b),Mathf.Lerp(1.352f,2.24f,u),
                        z+(t-.5f)*.039f),0x737073,side < 0);
                    Skin(m,n,1,(u,t)=>
                    {
                        float s = Mathf.Sin(HalfPi*u);
                        return V(side*(4.72f+b)*Mathf.Cos(HalfPi*u)*(1+.34f*s*s),
                            2.24f+(3.53f+b)*s,z+(t-.5f)*.039f);
                    },0x737073,side<0);
                }
            }
            m.Housing(V(0,1.201f,0),V(9.02f,.65f,2*reach),.32f,.075f,Gasket);
        }

        private static void Tires(ValleyMesh m, int lod)
        {
            int n = Steps(lod,24,16,12);
            m.Pipe(V(-4.57f,0,0),V(4.57f,0,0),.194f,Sill,Steps(lod,10,7,5));
            for (int side = -1; side <= 1; side += 2)
            {
                void Ring(float a, float b, float r, float q, uint tint)
                {
                    Skin(m,n,1,(u,t)=>
                    {
                        float radius = Mathf.Lerp(r,q,t);
                        return V(side*Mathf.Lerp(a,b,t),radius*Mathf.Cos(4*HalfPi*u),
                            radius*Mathf.Sin(4*HalfPi*u));
                    },tint,side < 0);
                }
                void Disk(float a, float b, float r, uint tint, float taper = 1) =>
                    m.Pipe(V(side*a,0,0),V(side*b,0,0),r,tint,n,taper);
                if (lod == 2)
                {
                    Disk(4.28f,5.16f,Tire,Rubber);
                    Disk(5.15f,5.225f,.385f,Nickel);
                    continue;
                }
                Ring(4.29f,4.29f,.182f,.587f,Gasket);
                Ring(4.29f,4.38f,.587f,Tire,Rubber);
                if (lod == 0)
                {
                    Ring(4.38f,4.68f,Tire,Tire,Rubber);
                    Ring(4.68f,4.72f,Tire,.622f,Rubber);
                    Ring(4.72f,4.76f,.622f,Tire,Gasket);
                    Ring(4.76f,5.04f,Tire,Tire,Rubber);
                }
                else Ring(4.38f,5.04f,Tire,Tire,Rubber);
                Ring(5.04f,5.151f,Tire,.595f,Rubber);
                Ring(5.151f,5.181f,.595f,.448f,Gasket);
                Ring(5.181f,5.139f,.448f,.401f,Rubber);
                Ring(5.139f,5.187f,.401f,.338f,Nickel);
                Ring(5.187f,5.068f,.338f,.288f,Sill);
                Disk(5.045f,5.093f,.29f,Scuff);
                Disk(5.085f,5.24f,.181f,Nickel,.83f);
                if (lod > 0) continue;
                Disk(5.234f,5.259f,.108f,Brass,.92f);
                for (int i = 0; i < 7; i++)
                {
                    var stud = V(side*5.094f,.227f*Mathf.Cos(i*4*HalfPi/7),.227f*Mathf.Sin(i*4*HalfPi/7));
                    m.Pipe(stud,stud+V(side*.035f,0,0),.035f,Nickel,6);
                }
            }
        }

        private static void Hatch(ValleyMesh m, int lod, bool glass)
        {
            // Two glazed sliding leaves share one carriage. Both are just
            // outboard of the fixed panes so the leaves can pass the mullions.
            const float outer = .013f, inner = .047f, cut = .031f, half = DoorWidth*.5f;
            const float opening = half-.075f, sill = .108f;
            float head = WindowHead(true,Vestibule);
            float transom = head-.049f;
            int n = Steps(lod,9,6,4);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 P(float a, float z, float depth) =>
                    new Section(true,Vestibule).Arch(side,a,depth) - V(0,Threshold,Vestibule-z);
                void Panel(float a,float b,float z0,float z1,float depth,uint tint,int segments) =>
                    Skin(m,segments,1,(u,t)=>P(Mathf.Lerp(a,b,u),Mathf.Lerp(z0,z1,t),depth),tint,side < 0,glass);
                if (glass)
                {
                    Panel(sill,transom,-opening,opening,cut,Laminate,n);
                    continue;
                }
                Panel(0,.085f,-half,half,outer,Opal,2);
                Panel(.085f,sill,-half,half,outer,Cobalt,1);
                Panel(transom,head,-half,half,outer,Cobalt,1);
                Panel(sill,0,-half,half,inner,Grey,2);
                Panel(head,transom,-half,half,inner,Ink,1);
                Skin(m,1,1,(u,t)=>P(sill,Mathf.Lerp(-opening,opening,t),Mathf.Lerp(outer,inner,u)),Ink,side < 0);
                Skin(m,1,1,(u,t)=>P(transom,Mathf.Lerp(-opening,opening,t),Mathf.Lerp(inner,outer,u)),Ink,side < 0);
                for (int end = -1; end <= 1; end += 2)
                {
                    Skin(m,n,1,(u,t)=>P(head*u,half*end,Mathf.Lerp(outer,inner,t)),Sill,side!=end);
                    Skin(m,n,1,(u,t)=>P(Mathf.Lerp(sill,transom,u),opening*end,
                        Mathf.Lerp(outer,inner,t)),Gasket,side==end);
                    float a = end < 0 ? -half : opening, b = end < 0 ? -opening : half;
                    Panel(sill,transom,a,b,outer,Nickel,n);
                    Panel(transom,sill,a,b,inner,Ink,n);
                }
                var latch = P(.178f,opening,outer);
                m.Box(latch.x,latch.y,latch.z,.067f,.34f,.124f,Gasket);
                m.Box(latch.x+side*.034f,latch.y+.043f,latch.z,.022f,.142f,.069f,Amber);
            }
        }

        private static void Landing(ValleyMesh m, int lod)
        {
            const int count = 12;
            const float rise = Threshold/count, tread = .255f;
            float back = -DoorWidth*.5f;
            for (int side = -1; side <= 1; side += 2)
            {
                m.Housing(V(side*5.944f,-.088f,0),V(1.24f,.176f,DoorWidth),.098f,.036f,Nickel);
                int stride = lod == 2 ? 2 : 1;
                for (int i = stride; i < count; i += stride)
                {
                    float y = -i*rise, z = back-(i-stride*.5f)*tread;
                    m.Box(side*6.036f,y-.058f,z,1.037f,.116f,tread*stride,Opal);
                    if (lod == 0)
                        m.Box(side*6.036f,y+.005f,z-.084f,.98f,.013f,.041f,Brass);
                }
                for (int rail = -1; rail <= 1; rail += 2)
                {
                    float x = side*(6.036f+.482f*rail);
                    float bottom = back-(count-1)*tread;
                    m.Beam(V(x,-.085f,back+.17f),V(x,-Threshold+.073f,bottom),.103f,.175f,Cobalt);
                    m.Box(x,-Threshold+.063f,bottom,.142f,.126f,.22f,Gasket);
                    if (lod == 2 && rail < 0) continue;
                    Vector3 high = V(x,.92f,back), low = V(x,.99f-Threshold,bottom);
                    m.Pipe(high,low,.046f,Nickel,Steps(lod,8,6,4));
                    m.Beam(high,V(x,-.07f,back),.061f,.061f,Nickel);
                    m.Beam(low,V(x,-Threshold+.073f,bottom),.061f,.061f,Nickel);
                    if (rail < 0) continue;
                    m.Beam(high,V(x,.92f,-back),.085f,.085f,Nickel);
                    m.Beam(V(x,-.07f,-back),V(x,.92f,-back),.065f,.065f,Nickel);
                    m.Box(x,.936f,-back,.121f,.16f,.147f,Amber);
                }
            }
        }

        // FS-U05. The same two services that rise on crane pads ride the
        // deck on a common skid. Only the moving restraints belong here.
        private const float BedX = RidgeKilnModel.PackedWidth*.5f, BedZ = RidgeKilnModel.PackedLength*.5f;
        private const float TruckX = 4.235f, TruckZ = 5.49f, LockX = BedX+.23f, LockZ = RidgeKilnModel.PackedTie;

        private static void Bed(ValleyMesh m, int lod)
        {
            // Ribbed undertray above the link return, gold contact strips
            // flush with the payload seat, no opaque skirt under the rail.
            m.Housing(V(0,1.39f,0),V(2*BedX+.15f,.28f,2*BedZ+1.12f),.47f,.072f,Basalt);
            m.Housing(V(0,1.539f,0),V(2*BedX,.064f,2*BedZ+1.02f),.51f,.024f,Scuff);
            m.Box(0,1.312f,0,1.86f,.209f,2*BedZ+.98f,Soot);
            for (int side = -1; side <= 1; side += 2)
            {
                Longeron(m,lod,side);
                foreach (float x in new[] { RidgeKilnModel.PackedRail, BedX*.43f })
                {
                    m.Box(side*x,DeckHeight-.07f,0,.246f,.14f,BedZ*2+.46f,Brass);
                    if (lod < 2) m.Box(side*(x-.075f),DeckHeight-.012f,0,.061f,.022f,BedZ*2+.46f,Burnished);
                }
                for (int end = -1; end <= 1; end += 2)
                {
                    float z = end*TruckZ;
                    float mount = side*TruckX;
                    // Cast wishbones spring out around the four vertical pins.
                    m.Beam(V(side*3.31f,1.399f,z-end*.93f),V(mount,1.455f,z),.32f,.31f,Cast);
                    m.Beam(V(side*3.31f,1.399f,z+end*.93f),V(mount,1.455f,z),.32f,.31f,Basalt);
                    m.Pipe(V(mount,1.258f,z),V(mount,1.592f,z),.376f,Cast,Steps(lod,16,12,7));
                    m.Pipe(V(mount,1.582f,z),V(mount,1.649f,z),.279f,Brass,Steps(lod,16,12,7),.91f);
                    m.Housing(V(side*LockX,1.517f,end*LockZ),V(.542f,.228f,.71f),.13f,.061f,Cast);
                    // The end stops capture the toe of the skid. Keep the
                    // central service hatch free above the boarding end.
                    m.Housing(V(side*2.95f,1.59f,end*(BedZ+.196f)),V(.95f,.406f,.296f),.084f,.053f,Soot);
                    m.Box(side*2.95f,1.79f,end*(BedZ+.196f),.84f,.058f,.207f,Gold);
                    if (lod == 2) continue;
                    m.Box(side*2.978f,1.612f,end*LockZ,1.166f,.064f,.109f,Gasket);
                    m.Box(side*1.974f,1.601f,end*LockZ,.192f,.073f,.58f,Nickel);
                    int n = Steps(lod,7,4,2);
                    for (int i = 0; i < n; i++)
                    {
                        float x = side*(.33f+i*2.84f/n);
                        m.Pipe(V(x,1.409f,end*(BedZ+.55f)),V(x,1.409f,end*(BedZ+.592f)),
                            .057f,i%3 == 0 ? Brass : Nickel,6,.84f);
                    }
                }
                m.Box(0,1.293f,side*(BedZ+.51f),6.85f,.31f,.094f,Cast);
                // Travel channels guide the two skid runners onto the
                // unbroken bearing rails. Recessed spacers keep them clear.
                m.Box(side*3.73f,1.592f,0,.18f,.053f,2*BedZ,Brass);
                if (lod < 2)
                {
                    for (int i = -2; i <= 2; i++)
                    {
                        float z = i*2.235f;
                        m.Housing(V(side*3.30f,1.584f,z),V(.538f,.047f,2.137f),.079f,.022f,Cast);
                        if (lod == 0)
                            foreach (float hole in new[] { z-.698f,z+.698f })
                                m.Housing(V(side*3.30f,1.605f,hole),V(.219f,.015f,.507f),.071f,.009f,Gasket);
                    }
                }
                m.Box(0,1.232f,side*(BedZ+.57f),2.16f,.073f,.047f,Brass);
                if (lod < 2)
                {
                    m.Box(0,1.447f,side*(BedZ+.566f),1.16f,.112f,.075f,Gasket);
                    m.Box(0,1.446f,side*(BedZ+.612f),.94f,.053f,.03f,Amber);
                    // Indexed loading marks remain visible on the empty bed.
                    for (int i = -2; i <= 2; i++)
                    {
                        float z = i*2.21f;
                        m.Beam(V(0,1.579f,z+.3f),V(side*1.15f,1.579f,z-.36f),.143f,.014f,
                            i == 0 ? Burnished : Gold);
                        if (lod == 0)
                        {
                            m.Box(side*2.72f,1.587f,z,1.24f,.034f,.082f,Gasket);
                            m.Box(side*2.72f,1.585f,z-.093f,1.27f,.031f,.067f,Brass);
                        }
                    }
                }
            }
        }

        // Through-slots are formed by two straight flanges, radiused jambs
        // and the web in between. Nothing backs the opening in the side view.
        private static void Longeron(ValleyMesh m, int lod, int side)
        {
            const float height = 1.224f, aperture = .151f, span = 3.24f;
            float x = side*(BedX+.061f);
            const float thickness = .18f, bottom = .893f, top = 1.556f;
            float sill = height-aperture, head = height+aperture;
            void Web(float lo, float hi, float a, float b) =>
                m.Box(x,(lo+hi)*.5f,(a+b)*.5f,2*thickness,hi-lo,b-a,Cast);
            Web(bottom,sill,-span,span);
            Web(head,top,-span,span);
            Web(sill,head,-.48f,.48f);
            m.Box(x,1.593f,0,.39f,.078f,span*2,Gold);
            m.Box(x,.891f,0,.38f,.045f,span*2,Scuff);
            for (int dir = -1; dir <= 1; dir += 2)
            {
                if (dir > 0) Web(sill,head,2.81f,span);
                else Web(sill,head,-span,-2.81f);
                Knuckle(m,lod,side,dir);
                for (int end = -1; end <= 1; end += 2)
                {
                    int sign = dir*end;
                    float edge = dir*(end < 0 ? .48f : 2.81f);
                    float centre = edge-sign*aperture;
                    int n = Steps(lod,10,6,4);
                    Vector3 At(int i, int face)
                    {
                        float a = Mathf.PI*i/n;
                        return V(x+face*thickness,height-aperture*Mathf.Cos(a),
                            centre+sign*aperture*Mathf.Sin(a));
                    }
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 a = At(i,-1), b = At(i,1), c = At(i+1,1), d = At(i+1,-1);
                        if (sign > 0) m.Quad(a,d,c,b,Soot);
                        else m.Quad(a,b,c,d,Soot);
                        // Join each quarter of the round end to its corner.
                        for (int face = -1; face <= 1; face += 2)
                        {
                            var corner = V(x+face*thickness,i < n/2 ? sill : head,edge);
                            var p = At(i,face);
                            var q = At(i+1,face);
                            if (face == sign) m.Triangle(corner,p,q,Cast);
                            else m.Triangle(corner,q,p,Cast);
                        }
                    }
                }
            }
            float outboard = x+side*thickness;
            m.Box(outboard,height,0,.104f,.417f,.425f,Brass);
            m.Pipe(V(outboard,height,0),V(outboard+side*.097f,height,0),.149f,Soot,Steps(lod,12,8,5));
            if (lod == 2) return;
            foreach (float z in new[] { -3.04f, -.34f, .34f, 3.04f })
                m.Pipe(V(outboard,height,z),V(outboard+side*.06f,height,z),.077f,Brass,7,.8f);
            if (lod == 0)
                for (int i = -6; i <= 6; i++)
                    m.Pipe(V(outboard,1.469f,i*.46f),V(outboard+side*.027f,1.469f,i*.46f),.032f,Nickel,6);
        }

        private static void Knuckle(ValleyMesh m, int lod, int side, int end)
        {
            // A cast shoulder rises over each returning belt. Four planes
            // follow the same profile so the clamped lip has real thickness.
            float[] z = { 3.041f,3.337f,3.799f,4.46f,5.13f,5.587f };
            float[] upper = { 1.549f,1.618f,1.606f,1.737f,1.759f,1.727f };
            float[] lower = { .946f,1.034f,1.257f,1.321f,1.309f,1.274f };
            float[] x = { 4.079f,4.112f,4.167f,4.29f,4.323f,4.315f };
            const float half = .133f;
            for (int i = 0; i+1 < z.Length; i++)
            {
                Vector3 P(int j,int face,bool cap) =>
                    V(side*(x[j]+face*half),cap ? upper[j] : lower[j],end*z[j]);
                void Paint(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint tint)
                {
                    if (side == end) m.Quad(a,b,c,d,tint);
                    else m.Quad(a,d,c,b,tint);
                }
                int k = i+1;
                Paint(P(i,1,false),P(i,1,true),P(k,1,true),P(k,1,false),Cast);
                Paint(P(i,-1,false),P(k,-1,false),P(k,-1,true),P(i,-1,true),Basalt);
                Paint(P(i,-1,true),P(k,-1,true),P(k,1,true),P(i,1,true),Scuff);
                Paint(P(i,-1,false),P(i,1,false),P(k,1,false),P(k,-1,false),Basalt);
                if (i == 0) Paint(P(i,-1,false),P(i,-1,true),P(i,1,true),P(i,1,false),Basalt);
                if (k == z.Length-1) Paint(P(k,-1,false),P(k,1,false),P(k,1,true),P(k,-1,true),Cast);
                if (lod < 2)
                    m.Beam(P(i,1,true),P(k,1,true),.056f,.047f,Nickel);
            }
            float pin = end*TruckZ;
            int n = Steps(lod,14,10,6);
            m.Pipe(V(side*4.291f,1.497f,pin),V(side*4.625f,1.497f,pin),.22f,Brass,n,.94f);
            m.Pipe(V(side*4.618f,1.497f,pin),V(side*4.693f,1.497f,pin),.145f,Cast,n);
            if (lod == 2) return;
            m.Pipe(V(side*4.67f,1.497f,pin),V(side*4.751f,1.497f,pin),.082f,Gold,7);
            foreach (int i in new[] { 1,3,4 })
            {
                var a = V(side*(x[i]+half),.5f*(upper[i]+lower[i]),end*z[i]);
                m.Pipe(a,a+V(side*.042f,0,0),.056f,Brass,6);
            }
        }

        private static void Clamp(ValleyMesh m, int lod)
        {
            // +X is outboard. When shut, the far roller is tangent to the
            // actual packed case's brass pin below its tensioned belt.
            const float radius = .080f;
            const float tip = RidgeKilnModel.PackedClipZ + RidgeKilnModel.PackedClipRadius + radius - LockX;
            const float y = RidgeKilnModel.PackedClipY;
            int n = Steps(lod,14,8,6);
            m.Pipe(V(0,0,-.337f),V(0,0,.337f),.115f,Brass,n);
            m.Beam(V(0,0,0),V(-.063f,.36f,0),.394f,.134f,Basalt);
            m.Beam(V(-.058f,.32f,0),V(tip,y,0),.389f,.13f,Gold);
            m.Pipe(V(tip,y,-.225f),V(tip,y,.225f),radius,Brass,n);
            m.Pipe(V(-.063f,.34f,-.237f),V(-.063f,.34f,.237f),.117f,Cast,n);
            if (lod == 2) return;
            m.Box(.044f,.174f,0,.049f,.104f,.237f,Amber);
            if (lod == 0)
                for (int sign = -1; sign <= 1; sign += 2)
                    m.Pipe(V(-.063f,.34f,sign*.226f),V(-.063f,.34f,sign*.276f),.062f,Nickel,6);
        }

        private static void Shoe(ValleyMesh m, int lod)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side*3.71f;
                m.Housing(V(x,.112f,0),V(1.422f,.224f,1.69f),.251f,.063f,Basalt);
                m.Housing(V(x,.245f,0),V(1.222f,.087f,1.49f),.204f,.045f,Gold);
                m.Pipe(V(x,.263f,0),V(x,.943f,0),.283f,Nickel,Steps(lod,16,10,6));
                m.Pipe(V(x,.772f,0),V(x,1.445f,0),.377f,Cast,Steps(lod,16,10,6));
                m.Box(x+side*.401f,.572f,0,.227f,.488f,1.18f,Soot);
                m.Box(x+side*.529f,.573f,0,.055f,.152f,1.061f,Amber);
                if (lod < 2)
                    foreach (float z in new[] { -.4f,.4f })
                        m.Beam(V(x+side*.376f,.825f,z),V(x+side*.34f,1.316f,z),.142f,.136f,Brass);
            }
        }

        // Local crawler origin on the ground below its kingpin. The four
        // identical corner modules can steer independently of the load.
        private static void Crawler(ValleyMesh m, int lod)
        {
            const float width = .406f, outside = Radius-.031f, inside = Radius-.098f;
            int n = Steps(lod,18,11,7);
            for (int dir = -1; dir <= 1; dir += 2)
            {
                m.Box(0,AxleY+dir*(outside+inside)*.5f,0,2*width,outside-inside,Run,Rubber);
                Vector3 P(float x, float r, float t) =>
                    V(x,AxleY+dir*r*Mathf.Cos(Mathf.PI*t),dir*(Run*.5f+r*Mathf.Sin(Mathf.PI*t)));
                Skin(m,n,1,(u,t)=>P(width*(2*t-1),outside,u),Rubber);
                Skin(m,n,1,(u,t)=>P(width*(2*t-1),inside,u),Gasket,true);
                for (int face = -1; face <= 1; face += 2)
                    Skin(m,n,1,(u,t)=>P(face*width,Mathf.Lerp(inside,outside,t),u),Rubber,face>0);
            }
            m.Housing(V(0,.633f,0),V(.699f,.40f,2.032f),.145f,.066f,Soot);
            for (int side = -1; side <= 1; side += 2)
            {
                // Recessed guide wheels under the tension bar. The two larger
                // drives at either end have their own spinning shafts.
                for (int i = -2; i <= 2; i++)
                {
                    float z = .411f*i;
                    m.Pipe(V(side*.262f,.368f,z),V(side*.457f,.368f,z),.19f,Basalt,n);
                    m.Pipe(V(side*.455f,.368f,z),V(side*.487f,.368f,z),.127f,Brass,n,.86f);
                    if (lod == 0)
                        m.Pipe(V(side*.472f,.368f,z),V(side*.512f,.368f,z),.063f,Soot,7);
                }
                float x = side*.493f;
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    m.Beam(V(x,.613f,0),V(side*.501f,AxleY,dir*Run*.5f),.117f,.149f,Cast);
                    m.Beam(V(x,.603f,0),V(x,.804f,dir*.99f),.104f,.113f,Scuff);
                }
                m.Housing(V(side*.548f,.927f,0),V(.156f,.785f,.409f),.044f,.019f,Brass);
                m.Pipe(V(side*.466f,.622f,0),V(side*.661f,.622f,0),.169f,Cast,n,.91f);
                m.Pipe(V(side*.654f,.622f,0),V(side*.687f,.622f,0),.089f,Gold,Steps(lod,9,7,5));
                if (lod == 0)
                {
                    m.Box(side*.634f,1.11f,0,.026f,.112f,.248f,Gold);
                    foreach (float z in new[] { -.676f,.676f })
                        m.Pipe(V(side*.531f,.59f,z),V(side*.565f,.59f,z),.051f,Brass,6);
                }
            }
            m.Housing(V(0,1.219f,0),V(1.247f,.143f,.463f),.095f,.029f,Basalt);
            m.Pipe(V(0,1.241f,0),V(0,1.512f,0),.232f,Nickel,n);
        }

        // One pitch on the flat corresponds exactly to one angular pitch
        // at the end wheel. Split the belt at tangencies, keeping the four
        // moving strips rigid without an object or a bone for every shoe.
        private static void Track(ValleyMesh m, int lod, bool curve)
        {
            int links = curve ? Bends : Flats;
            int n = curve ? Steps(lod,4,2,1) : 1;
            for (int i = 0; i < links; i++)
            {
                Vector3 P(float x, float h, float u)
                {
                    float along = (i+.5f+u)*Pitch;
                    if (!curve) return V(x,h,along-Run*.5f);
                    float angle = along/Radius;
                    return V(x,(Radius+h)*Mathf.Cos(angle),(Radius+h)*Mathf.Sin(angle));
                }
                void Pad(float left, float right, float bottom, float top, float half, uint face)
                {
                    float X(float t) => Mathf.Lerp(left,right,t);
                    float Z(float t) => (2*t-1)*half;
                    Skin(m,n,1,(a,t)=>P(X(t),top,Z(a)),face);
                    Skin(m,n,1,(a,t)=>P(X(t),bottom,Z(a)),Basalt,true);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Skin(m,n,1,(a,t)=>P(side < 0 ? left : right,Mathf.Lerp(bottom,top,t),Z(a)),
                            Cast,side>0);
                        Skin(m,1,1,(u,t)=>P(X(u),Mathf.Lerp(bottom,top,t),half*side),Basalt,side<0);
                    }
                }
                float top = AxleY-Radius;
                Pad(-.452f,.452f,-.044f,lod == 2 ? top : .038f,.451f,Cast);
                if (lod == 2) continue;
                if (lod == 1) Pad(-.48f,.48f,.029f,top,.237f,Scuff);
                else
                {
                    Pad(-.48f,-.047f,.029f,top,.232f,Scuff);
                    Pad(.047f,.48f,.029f,top,.232f,Scuff);
                    for (int side = -1; side <= 1; side += 2)
                        m.Pipe(P(side*.438f,-.002f,.318f),P(side*.474f,-.002f,.318f),.027f,Brass,6);
                }
            }
        }

        private static void Sprocket(ValleyMesh m, int lod)
        {
            int n = Steps(lod,20,12,8);
            m.Pipe(V(-.403f,0,0),V(.403f,0,0),.392f,Basalt,n);
            for (int side = -1; side <= 1; side += 2)
            {
                void Turn(float from, float to, float radius, uint tint, float taper = 1) =>
                    m.Pipe(V(side*from,0,0),V(side*to,0,0),radius,tint,n,taper);
                Turn(.396f,.444f,.358f,Scuff,.90f);
                Turn(.439f,.469f,.266f,Brass);
                Turn(.458f,.593f,.148f,Cast,.89f);
                if (lod == 2) continue;
                Turn(.589f,.622f,.109f,Nickel,.77f);
                int studs = lod == 0 ? 7 : 4;
                for (int i = 0; i < studs; i++)
                {
                    float angle = 4*HalfPi*i/studs;
                    var pivot = V(side*.458f,.212f*Mathf.Cos(angle),.212f*Mathf.Sin(angle));
                    m.Pipe(pivot,pivot+V(side*.037f,0,0),.031f,i == 0 ? Burnished : Soot,6);
                }
            }
        }
    }
}
#endif
