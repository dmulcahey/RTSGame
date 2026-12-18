#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // CU-Y48, CU-N10/13, FS-N10/13. Convert the *existing* two walkers,
    // once, in the separate KitTransfer project. Their joints are encoded in
    // UV0 for WalkerPose.hlsl, not bones available to BakeMesh. No scene-time
    // vertex modification, live scan light, weapon or ammunition survives.
    public static class RidgeWreckGeometry
    {
        public static readonly string[] Keys = { "WreckCU", "WreckFS", "WreckBare", "WreckCable", "WreckRace" };
        private const uint Iron = 0x393d42, Seal = 0x181d22, Scrape = 0xbcc2bf, Pewter = 0x81898b;
        private const uint Bronze = 0xa56631, Brass = 0xe5ac59, Copper = 0xc27644, Tarnish = 0x864528;
        private const float Drop = .471f, Turn = 2 * Mathf.PI;
        private static Vector3 V(float x,float y,float z) => new(x,y,z);
        private static Vector3 Y(float y) => Vector3.up * y;

        public static (string name,Vector3 point)[] Sockets(string key) => key switch
        {
            // The same clip datum as the active chassis. The wire coil rests
            // in the opening between the two folded right legs.
            "WreckCU" or "WreckFS" or "WreckBare" =>
                new[] { ("Bearing", V(0,1.081f-Drop,-.152f)), ("Cable", V(.692f,0,0)) },
            "WreckCable" or "WreckRace" => Array.Empty<(string,Vector3)>(),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

        public static Mesh Take(string key,int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var mesh = new ValleyMesh();
            switch (key)
            {
                case "WreckCU":
                case "WreckFS":
                case "WreckBare":
                    Fold(mesh,key,lod);
                    break;
                case "WreckRace": Ring(mesh,lod); break;
                case "WreckCable": Recovery(mesh,lod); break;
                default: throw new ArgumentOutOfRangeException(nameof(key));
            }
            return mesh.Bake(key+"_LOD"+lod,true);
        }

        // Preserve each link's length. The upper arm falls toward the end of
        // the machine. Its bent knee yoke lets the shin fold back outboard.
        // All four original feet remain flat on the local ground plane.
        private readonly struct Leg
        {
            internal readonly Vector3 Hip, Knee, Sole;
            internal readonly Quaternion Yaw;
            private readonly Vector3 hip, knee, ankle, anchor, eye, hinge;
            private readonly Quaternion arm, shin, shock;
            private static Quaternion Fit(Vector3 rest,Vector3 fallen) =>
                Quaternion.LookRotation(fallen, Vector3.right) * Quaternion.Inverse(Quaternion.LookRotation(rest, Vector3.right));

            internal Leg(float side,float fore)
            {
                // Rest pivots in Assets/Walkers/WalkerLegs.cs. Barrel and
                // plunger stay captive at their own ends throughout the fold.
                hip = V(.395f*side,.737f,.329f*fore);
                knee = V(hip.x,.425f,.548f*fore);
                ankle = V(hip.x,.089f,.382f*fore);
                anchor = V(.357f*side,.722f,.145f*fore);
                hinge = knee - .038f*side*Vector3.right;
                Hip = hip - Y(Drop);
                var upper = knee-hip;
                var lower = ankle-knee;
                float outwards = side * (fore==side ? .062f : .045f);
                float fall = .145f - Hip.y;
                Knee = Hip + V(outwards,fall,fore*Mathf.Sqrt(upper.sqrMagnitude - outwards*outwards - fall*fall));
                outwards = side * (fore==side ? .271f : .25f);
                fall = ankle.y - Knee.y;
                Sole = Knee + V(outwards,fall,-fore*Mathf.Sqrt(lower.sqrMagnitude - outwards*outwards - fall*fall));
                Yaw = Quaternion.AngleAxis(41*side*fore,Vector3.up);
                arm = Fit(upper,Knee-Hip);
                shin = Fit(lower,Sole-Knee);
                eye = Knee + shin*(hinge-knee);
                shock = Fit(hinge-anchor,eye-(anchor-Y(Drop)));
            }

            internal void Pose(int link,ref Vector3 p,ref Vector3 normal)
            {
                var (axis,rest,moved) = link switch
                {
                    2 => (arm,hip,Hip),
                    3 => (shin,knee,Knee),
                    4 => (Yaw,ankle,Sole),
                    5 => (shock,anchor,anchor-Y(Drop)),
                    6 => (shock,hinge,eye),
                    _ => throw new InvalidOperationException("Unknown Ridge joint")
                };
                p = moved + axis*(p-rest);
                normal = axis*normal;
            }

            // WalkerMesh.RidgeSilhouette is already a low triangle,
            // non-articulated shell. Retain its existing facets and footprint.
            internal Vector3 Far(Vector3 p)
            {
                if (p.y < .1f) return Sole + V(p.x-.399f*Mathf.Sign(p.x),p.y-.089f,p.z-.397f*Mathf.Sign(p.z));
                if (p.y < .5f) return Knee + V(p.x-.448f*Mathf.Sign(p.x),p.y-.425f,p.z-.556f*Mathf.Sign(p.z));
                return p-Y(Drop);
            }
        }

        private static void Fold(ValleyMesh mesh,string key,int lod)
        {
            bool bare = key=="WreckBare", shore = key=="WreckFS";
            var source = WalkerFactory.Ridge(shore,lod);
            var positions = source.vertices;
            var normals = source.normals;
            var colours = source.colors;
            var rig = new List<Vector4>();
            var surface = new List<Vector4>();
            source.GetUVs(0,rig);
            source.GetUVs(1,surface);
            int count = positions.Length;
            if(rig.Count!=count || surface.Count!=count || colours.Length!=count || normals.Length!=count)
                throw new InvalidOperationException("Missing rig streams "+source.name);
            var legs = new[] { new Leg(-1,-1), new Leg(1,-1), new Leg(-1,1), new Leg(1,1) };
            var crown = Quaternion.Euler(8.5f,shore ? -7 : 5,shore ? 5 : -4);
            var pin = V(0,.952f,.307f);
            var index = new int[count];

            for (int i=0;i<count;i++)
            {
                var p = positions[i];
                var n = normals[i];
                var j = rig[i];
                int link = (int)j.x;
                // Only the common joint hardware survives on a stripped
                // machine. No side-specific visor, guard or rear winding.
                if (bare && (lod==2 ? p.y>.72f : link<2))
                {
                    index[i] = -1;
                    continue;
                }
                if (lod==2)
                {
                    int leg = (p.x>0 ? 1 : 0) | (p.z>0 ? 2 : 0);
                    p = legs[leg].Far(p);
                }
                else if (link==0) p -= Y(Drop);
                else if (link==1)
                {
                    p = pin-Y(Drop)+crown*(p-pin);
                    n = crown*n;
                }
                else
                {
                    int leg = (j.z>0 ? 1 : 0) | (j.y>0 ? 2 : 0);
                    legs[leg].Pose(link,ref p,ref n);
                }

                // A dead lens is black, including at the strategic LOD.
                // Keep scratches on the actual rim by using the source wear
                // and shadow colours. ValleyWorks reserves alpha for lights.
                var response = surface[i];
                var paint = colours[i];
                if (response.w>0) paint = new Color(.009f,.012f,.014f);
                else if (bare)
                {
                    float gray = Mathf.Min(.41f,.049f + paint.grayscale*.33f);
                    paint = new Color(gray,gray*.963f,gray*.891f);
                }
                else if (response.z>0)
                    paint = shore ? new Color(.34f,.15f,.042f) : new Color(.02f,.077f,.26f);
                else if (shore && response.y>.53f)
                    paint = Color.Lerp(paint,new Color(.68f,.315f,.073f),.45f);

                float gouge = Mathf.Clamp01(1-(p-V(.147f,.518f,.254f)).sqrMagnitude/.082f);
                float wash = .69f + .11f * Mathf.Sin(47*p.x + 14*p.y + 5*Mathf.Cos(33*p.z));
                float metal = Mathf.Clamp01(response.y + .3f);
                paint *= (wash + .12f*metal) * (.55f + .45f*colours[i].a) * (1-.84f*gouge);
                paint.a = 0;
                index[i] = mesh.Add(p,n,paint);
            }
            int[] triangles = source.triangles;
            for (int i=0;i<triangles.Length;i+=3)
            {
                int a=index[triangles[i]], b=index[triangles[i+1]], c=index[triangles[i+2]];
                if (a>=0 && b>=0 && c>=0) mesh.Face(a,b,c);
            }
            if (bare) Rails(mesh,lod);
            else if (lod<2) TornEdges(mesh,lod,shore);
        }

        // The bare design reuses the actual common legs. Leave the two rails
        // open to daylight, with a buckled crossmember and bent corner lugs.
        private static void Rails(ValleyMesh m,int lod)
        {
            for (int side=-1;side<=1;side+=2)
            {
                float x = .229f*side;
                m.Beam(V(x,.307f,-.55f),V(x,.268f,.54f),.076f,.149f,Iron);
                m.Beam(V(x,.372f,-.56f),V(x,.337f,.54f),.089f,.024f,Pewter);
                if (lod<2)
                {
                    m.Beam(V(x,.382f,.11f),V(x*.48f,.458f,.18f),.019f,.043f,Scrape);
                    m.Cable(V(x,.225f,-.359f),V(x,.213f,.286f),.158f,.014f,Bronze,6);
                }
                for(int fore=-1;fore<=1;fore+=2)
                {
                    float z = fore*.329f;
                    m.Beam(V(x,.278f,z),V(.403f*side,.266f,z),.11f,.105f,Pewter);
                }
                m.Beam(V(.154f*side,.584f,-.152f),V(x,.343f,-.24f),.073f,.084f,Iron);
                m.Beam(V(.154f*side,.61f,-.152f),V(.154f*side,.568f,-.152f),.075f,.081f,Pewter);
            }
            m.Beam(V(-.218f,.293f,.268f),V(.221f,.281f,.136f),.054f,.066f,Iron);
            m.Beam(V(-.228f,.316f,-.35f),V(.228f,.311f,-.35f),.052f,.068f,Pewter);
        }

        private static void TornEdges(ValleyMesh m,int lod,bool shore)
        {
            // Two broken ends stay fixed in the existing carrying cage on CU.
            // Far Shore's torn copper pigtail emerges beside the rear winding.
            if (!shore)
            {
                var left = V(-.287f,.547f,-.509f);
                var right = V(.287f,.547f,-.509f);
                var crest = V(-.301f,.684f,-.457f);
                var bend = V(-.314f,.641f,-.029f);
                m.Pipe(left,crest,.019f,Brass,7);
                m.Pipe(crest,bend,.015f,Bronze,7);
                m.Pipe(bend,V(-.335f,.683f,.092f),.012f,Brass,6);
                m.Pipe(right,V(.324f,.633f,-.367f),.017f,Brass,7);
                m.Pipe(V(.324f,.633f,-.367f),V(.369f,.577f,-.196f),.014f,Pewter,7);
                if (lod==0)
                {
                    for (int i=1;i<=5;i++)
                    {
                        var rod=Vector3.Lerp(crest,bend,i*.16f);
                        var lower=Vector3.Lerp(left,V(-.287f,.547f,.039f),i*.16f);
                        m.Pipe(rod,lower,.007f,Iron,5);
                    }
                }
            }
            else
            {
                var severed=V(.348f,.38f,-.665f);
                m.Cable(V(.19f,.329f,-.568f),severed,.149f,.018f,Copper,7);
                m.Pipe(severed,severed+V(.042f,.032f,.014f),.026f,Scrape,7);
                m.Pipe(V(-.187f,.346f,-.589f),V(-.246f,.481f,-.693f),.022f,Brass,7);
            }
        }

        // Empty split thrust race is the visible Heavy fitting. Leave the
        // rear field of the survivor deck open, with no muzzle or spare rounds.
        private static void Ring(ValleyMesh m,int lod)
        {
            int n = lod==0 ? 18 : lod==1 ? 10 : 5;
            m.Arc(Y(.031f),.146f,.209f,.062f,Iron,.28f,5.61f,n);
            m.Arc(Y(.065f),.157f,.199f,.014f,Brass,.31f,5.59f,n);
            m.Beam(V(-.162f,.019f,0),V(.16f,.019f,0),.081f,.038f,Iron);
            if (lod==2) return;
            m.Arc(Y(.084f),.182f,.201f,.033f,Pewter,.73f,3.47f,n);
            m.Beam(V(.165f,.051f,-.128f),V(.265f,.121f,-.157f),.054f,.018f,Scrape);
            if (lod!=0) return;
            for (int i=0;i<8;i++)
                m.Drum(.171f*ValleyMesh.Radial(.57f+i*.64f)+Y(.076f),.011f,.009f,.012f,Seal,6);
        }

        // CU-Y48. A hand coil with two captive ferrules, cut conductor, open
        // frame ears and loose collars. Separate from both ore and ammunition.
        private static void Recovery(ValleyMesh m,int lod)
        {
            int n = lod==0 ? 24 : lod==1 ? 13 : 7;
            if (lod==2)
            {
                m.Arc(Y(.063f),.064f,.151f,.126f,Copper,.04f,Turn-.04f,n);
                m.Drum(V(.191f,.029f,.015f),.068f,.049f,.058f,Scrape,5);
                return;
            }
            const float r = .019f;
            const int turns=4;
            Vector3 Loop(float t)
            {
                float a = t*Turn;
                float radius=.109f+.011f*Mathf.Sin(a+1.35f*t)+.008f*Mathf.Cos(2*a);
                return V(Mathf.Cos(a)*radius,r+2*r*t,Mathf.Sin(a)*radius*.914f);
            }
            var start=Loop(0);
            var end=Loop(turns);
            int sides=lod==0 ? 7 : 5;
            for (int i=0;i<n*turns;i++)
                m.Pipe(Loop((float)i/n),Loop((float)(i+1)/n),r,
                       i/n==1 ? Tarnish : Copper,sides,1,false);
            // The wider ferrule lifts the end of the cable. Keep even a
            // continuous round section tangent to or above the ground plane.
            const float collarRadius = .024f;
            var collar = V(.096f,collarRadius,-.125f);
            m.Pipe(start,collar,r,Tarnish,sides);
            m.Pipe(collar,V(.052f,.026f,-.165f),collarRadius,Pewter,sides);
            var high=V(.141f,.157f,.106f);
            var ferrule=V(.029f,.132f,.156f);
            m.Pipe(end,high,r,Copper,sides);
            m.Pipe(high,ferrule,r,Bronze,sides);
            m.Pipe(ferrule,ferrule+V(-.075f,0,.003f),.028f,Scrape,sides);
            m.Pipe(ferrule+V(-.067f,0,.003f),ferrule+V(-.093f,0,.005f),.011f,Brass,sides);
            for(int side=-1;side<=1;side+=2)
            {
                float z=.062f*side;
                var joint=V(.192f,.029f,z);
                m.Arc(joint,.021f,.052f,.058f,side>0 ? Pewter : Scrape,.02f,Turn-.02f,n/2);
                m.Beam(joint+V(.024f,0,.025f*side),joint+V(-.009f,.032f,.095f*side),.033f,.027f,Iron);
                var eye=V(-.132f,.017f,z*2);
                m.Arc(eye,.017f,.037f,.034f,Scrape,.04f,Turn-.04f,n/2);
                if(lod!=0) continue;
                m.Pipe(eye+V(.026f,.006f,0),eye+V(.077f,.006f,0),.014f,Pewter,8);
                m.Pipe(eye+V(.069f,.006f,0),eye+V(.079f,.006f,0),.018f,Brass,8);
            }
        }
    }
}
#endif
