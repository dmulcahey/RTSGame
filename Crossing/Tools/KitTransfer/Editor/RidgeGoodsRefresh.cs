#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Crossing.Editor
{
    // CU-W01. Only the close stock changes. Preserve the original native cabinets,
    // trays and scale, including the two swept handles used by the handoff.
    // Export from e971976 in an isolated copy. Verify reopens the packed bases.
    public static class RidgeGoodsRefresh
    {
        const string Kits="Assets/Valley/Resources/Valley/Kits/";
        const string Scale="EastWeighBay", Table="EastProduceStand", Shop="EastMarketBay", Dry="EastDryStand";
        static readonly (string key,string guid,string original,string basis,int[] spans)[] Sources={
            (Scale,"93d8a67d25b7b4568b0247c11097856f","77b0e10426a0f53ec72bd6f95c9fd0cad7809dcc3a49d50b0fa3fa98a3ceedfe",
                "db9fc036322f2c5336df3f42e1374258f5d663f3360ace566552781f4e4c504c",
                new[]{0,432,864,984,1416,1536,1968,2140,2310,2334,2504,2528}),
            (Table,"e27930e3052014e8e9634d546719b3f5","6b6133fd19222d8ad3ab50e1ce9390a7d1ae183acf4cbad59a4595884f695671",
                "25cbccfd5d7f789d24ccfbf1f4f979b27677de143a1c1c1615f16b88a4c4d3c1",
                new[]{0,192,624,744,1176,1296}),
            (Shop,"0c1f7e0fd24814c66b4fffee0e9abb8c","2fdec5a5f0bda2415dacba1c78e156f5e77512e6386ab31c0e3802b360a26937",
                "d1fafdfdd502c6b7c18c817a7a3616f3ab7d9bb6f6d78f2f00afa25d4812212f",
                new[]{0,216,372,396,546,570}),
            (Dry,"307bebeb11f514754b76d1aa7fc37c8a","36c22cc9c7ed283827a9d981edfb301880f814901e74b851fe481799149b3b33",
                "df5bc31c5f509f72bc994b6e4b28403644cba8a7bd7b17377014375846c45c39",
                new[]{0,72})
        };

        static void Check(bool ok,string label)
        {
            if(!ok) throw new InvalidOperationException("CU-W01 goods: "+label);
        }

        static string Digest(byte[] data)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }

        sealed class Stock
        {
            readonly List<Vector3> p=new(), n=new();
            readonly List<Color32> c=new();
            readonly List<Vector4> uv=new();
            readonly List<int> t=new();

            public void Base(Mesh mesh,int[] spans,string digest,bool original)
            {
                var positions=mesh.vertices; var normals=mesh.normals; var colors=mesh.colors32;
                var edges=new List<Vector4>(); mesh.GetUVs(0,edges);
                var map=new Dictionary<int,int>();
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                for(int k=0;k<spans.Length;k+=2)
                for(int i=spans[k];i<spans[k+1];i++)
                {
                    int j=original?i:p.Count;
                    map.Add(j,p.Count);
                    p.Add(positions[j]); n.Add(normals[j]); c.Add(colors[j]); uv.Add(edges[j]);
                    for(int a=0;a<3;a++)writer.Write(positions[j][a]);
                    for(int a=0;a<3;a++)writer.Write(normals[j][a]);
                    var color=colors[j];
                    writer.Write(color.r);writer.Write(color.g);writer.Write(color.b);writer.Write(color.a);
                    for(int a=0;a<4;a++)writer.Write(edges[j][a]);
                }
                foreach(int v in mesh.triangles)
                    if(map.TryGetValue(v,out int retained)){t.Add(retained);writer.Write(retained);}
                Check(Digest(bytes.ToArray())==digest,mesh.name+" retained base changed");
            }

            int Point(Vector3 pos,Color32 color)
            {
                int id=p.Count;
                p.Add(pos); c.Add(color); uv.Add(default);
                return id;
            }

            void Face(int a,int b,int d){t.Add(a); t.Add(b); t.Add(d);}
            void Join(int first,int count)
            {
                for(int i=0;i<count;i++)
                {
                    int a=first+i,b=first+(i+1)%count;
                    Face(a,a+count,b); Face(b,a+count,b+count);
                }
            }

            void Cap(int first,int count,Vector3 center,Color32 color,bool top)
            {
                int id=Point(center,color);
                for(int i=0;i<count;i++)
                {
                    int a=first+i,b=first+(i+1)%count;
                    Face(id,top?b:a,top?a:b);
                }
            }

            static Color32 Tint(Color32 color,float f)
            {
                byte Channel(byte b)=>(byte)Mathf.Clamp(Mathf.RoundToInt(b*f),0,255);
                return new Color32(Channel(color.r),Channel(color.g),Channel(color.b),color.a);
            }

            // Radius and height in fruit radii. Turn under the blossom end and
            // back into a stem well. The pear narrows into a longer, tilted neck.
            static readonly Vector2[] Apple={new(.25f,-.92f),new(.59f,-.84f),new(.86f,-.53f),
                new(1,0),new(.98f,.34f),new(.79f,.72f),new(.46f,.9f),new(.21f,.83f),new(.09f,.69f)};
            static readonly Vector2[] Pear={new(.27f,-.97f),new(.65f,-.85f),new(.94f,-.52f),
                new(.99f,-.15f),new(.88f,.27f),new(.64f,.69f),new(.47f,1.11f),new(.33f,1.32f),new(.12f,1.37f)};
            static readonly Color32[] Skin={new(155,13,5,8),new(188,92,8,9),new(72,107,9,6)};
            static readonly Color32[] Blush={new(226,53,7,8),new(233,137,14,9),new(153,144,16,6)};
            static readonly Color32 Bark=new(40,17,4,1);

            void Fruit(Vector3 center,int kind,int seed,bool high,bool visible)
            {
                float phase=seed*2.399963f;
                float r=.052f+.0024f*Mathf.Cos(phase*1.65f);
                bool pear=kind==2;
                var rings=pear?Pear:Apple;
                var pose=Quaternion.Euler(10*Mathf.Sin(phase),phase*Mathf.Rad2Deg,13*Mathf.Cos(phase));
                Vector3 At(float x,float y,float z)=>center+pose*(new Vector3(x,y,z)*r);
                int sides=visible?13:8, start=p.Count;
                float light=.85f+.14f*Mathf.Sin(phase*3);
                float bottom=center.y;
                for(int row=0;row<rings.Length;row++)
                {
                    var ring=rings[row];
                    for(int j=0;j<sides;j++)
                    {
                        float a=j*2*Mathf.PI/sides;
                        float lobe=Mathf.Cos(5*a+phase);
                        float width=ring.x*(1+.027f*lobe+.024f*Mathf.Sin(2*a));
                        var pos=At(width*Mathf.Cos(a)+(pear?.09f:0)*Mathf.Max(0,ring.y),
                            ring.y+.029f*lobe,width*Mathf.Sin(a));
                        bottom=Mathf.Min(bottom,pos.y);
                        float sun=.33f+.33f*Mathf.Cos(a+ring.y*.42f)+.12f*lobe;
                        Point(pos,Tint(Color32.Lerp(Skin[kind],Blush[kind],sun),
                            light*Mathf.Lerp(.42f,1,ring.y+.86f)*(row==8?.50f:1)));
                    }
                    if(row>0)Join(p.Count-2*sides,sides);
                }
                int last=p.Count-sides;
                Cap(start,sides,At(0,-.84f,0),Tint(Skin[kind],.35f),false);
                float y=pear?1.32f:.63f, x=pear?.12f:0;
                Cap(last,sides,At(x,y,0),Tint(Skin[kind],.37f),true);
                if(visible&&seed%4!=0)
                {
                    int stem=p.Count;
                    for(int k=0;k<=2;k++)
                    for(int j=0;j<5;j++)
                    {
                        float a=j*2*Mathf.PI/5;
                        Point(At(x+.035f*k*k+.042f*Mathf.Cos(a),y-.055f+.26f*k,.042f*Mathf.Sin(a)),Bark);
                    }
                    Join(stem,5);Join(stem+5,5);
                    Cap(stem+10,5,At(x+.14f,y+.465f,0),new Color32(87,56,18,1),true);
                    if(seed%3==1)
                    {
                        // Raised midrib with tapered, rolled margins, both faces.
                        for(int side=-1;side<=1;side+=2)
                        {
                            int leaf=p.Count;
                            for(int k=0;k<=4;k++)
                            for(int j=-1;j<=1;j++)
                            {
                                float s=k*.25f, bow=Mathf.Sin(s*Mathf.PI);
                                Point(At(x+.06f+s*1.07f,y+.36f+.21f*bow-.10f*s-.10f*Mathf.Abs(j)*bow,
                                    .13f*bow+j*(.013f+.26f*bow)),Tint(new Color32(24,53,6,1),j==0?1.5f:.88f));
                            }
                            for(int k=0;k<4;k++)
                            for(int j=0;j<2;j++)
                            {
                                int a=leaf+3*k+j;
                                if(side>0){Face(a,a+1,a+3);Face(a+3,a+1,a+4);}
                                else {Face(a,a+3,a+1);Face(a+3,a+4,a+1);}
                            }
                        }
                    }
                }
                if(!high)
                    for(int j=start;j<p.Count;j++)p[j]+=Vector3.up*(center.y-bottom);
            }

            void Tray(Vector3 floor,int kind,int seed,bool weighing)
            {
                for(int row=0;row<3;row++)
                for(int col=0;col<4;col++)
                    Fruit(floor+new Vector3((col-1.5f)*.110f,0,(row-1)*.109f),
                        kind,seed++,false,weighing||row==0||row==2);
                // A single layer between the two grips keeps the seller visible.
                if(weighing)return;
                for(int row=0;row<2;row++)
                for(int col=0;col<3;col++)
                {
                    if((seed+kind)%7!=0)
                        Fruit(floor+new Vector3((col-1)*.110f,(kind==2?.132f:.116f)+.004f*Mathf.Sin(seed),
                            (row-.5f)*.109f),kind,seed,true,true);
                    seed++;
                }
            }

            static readonly Color32[] Glaze={new(17,42,26,1),new(22,33,58,1),new(139,47,9,1),
                new(85,31,10,1),new(138,100,40,1),new(10,39,42,1)};
            static readonly Color32 Paper=new(196,164,105,1), Tin=new(92,92,76,1);

            // Canning jars, lidded stoneware crocks and narrow neck bottles.
            // Separate rings at each rolled edge leave the paper label crisp.
            void Vessel(Vector3 foot,float radius,float height,int seed)
            {
                int form=seed%3;
                int sides=10;
                var clay=Glaze[seed%Glaze.Length];
                var lid=(seed%4==0)?new Color32(94,24,7,1):Tin;
                int first=p.Count;
                void Ring(float y,float width,Color32 color)
                {
                    for(int k=0;k<sides;k++)
                    {
                        float angle=k*2*Mathf.PI/sides+.11f*seed;
                        Point(foot+new Vector3(Mathf.Cos(angle)*radius*width,y*height,
                            Mathf.Sin(angle)*radius*width),color);
                    }
                    if(p.Count-first>sides)Join(p.Count-2*sides,sides);
                }
                float shoulder=form==0?.57f:form==1?.81f:.74f;
                float neck=form==0?.32f:form==1?.87f:.71f;
                var wrap=seed%2==0?Paper:Tint(Paper,.65f);
                Ring(0,.84f,Tint(clay,.4f));Ring(.04f,.97f,clay);
                Ring(.15f,1,clay);Ring(.16f,1.01f,wrap);
                Ring(shoulder-.13f,1.01f,wrap);Ring(shoulder-.12f,1.01f,clay);
                Ring(shoulder-.09f,1.01f,clay);Ring(shoulder-.08f,1.01f,wrap);
                Ring(shoulder-.055f,1.01f,wrap);Ring(shoulder-.045f,1,clay);
                Ring(shoulder,.96f,clay);Ring(form==0?.71f:.84f,neck,clay);
                Ring(.90f,neck,Tint(clay,.56f));Ring(.915f,neck+.06f,lid);
                Ring(.98f,neck+.06f,lid);Ring(1,neck,lid);
                int last=p.Count-sides;
                Cap(first,sides,foot,clay,false);
                Cap(last,sides,foot+height*Vector3.up,lid,true);
            }

            void Shelf(Vector3 center,bool broad,int row)
            {
                int slots=broad?5:6;
                for(int k=0;k<slots;k++)
                {
                    int seed=row*7+k;
                    Vector3 at=center+Vector3.right*((k-(slots-1)*.5f)*(broad?.373f:.346f));
                    if(seed%4==0)
                    {
                        Vessel(at-Vector3.right*.071f,.062f,.32f,seed);
                        Vessel(at+Vector3.right*.071f,.061f,.30f,seed+6);
                    }
                    else Vessel(at,broad?.127f:.111f,seed%3==0?.433f:seed%3==1?.24f:.323f,seed);
                }
            }

            public void Dress(string key)
            {
                if(key==Scale)
                {
                    Tray(new Vector3(-.76f,1.0905f,2.56f),0,37,false);
                    Tray(new Vector3(.23f,1.0905f,2.56f),1,59,true);
                    Tray(new Vector3(.86f,1.0905f,2.56f),2,81,false);
                    for(int i=0;i<3;i++)Shelf(new Vector3(0,.714f+.623f*i,-.65f),true,i+3);
                }
                else if(key==Table)
                {
                    for(int i=0;i<3;i++)Tray(new Vector3((i-1)*.639f,1.1055f,0),(i+1)%3,13+i*21,false);
                }
                else if(key==Shop)
                {
                    for(int i=0;i<3;i++)Shelf(new Vector3(0,.599f+.705f*i,-.42f),false,i);
                }
                else if(key==Dry)Shelf(new Vector3(0,1.047f,0),false,7);
                else throw new ArgumentException(key);

                Check(p.Count<65535&&t.Count%3==0,key+" topology");
                // Average only shared vertices of new lathed surfaces.
                int start=n.Count;
                while(n.Count<p.Count)n.Add(Vector3.zero);
                for(int i=0;i<t.Count;i+=3)
                {
                    int a=t[i],b=t[i+1],d=t[i+2];
                    if(a<start)continue;
                    Vector3 normal=Vector3.Cross(p[b]-p[a],p[d]-p[a]);
                    float length=normal.magnitude;
                    Check(length>1e-10f,key+" degenerate face");
                    normal/=length;
                    n[a]+=normal;n[b]+=normal;n[d]+=normal;
                }
                for(int i=start;i<n.Count;i++)
                {
                    n[i]=n[i].normalized;
                    Check(n[i].sqrMagnitude>.99f,key+" invalid normal");
                }
            }

            public void Write(Mesh mesh)
            {
                mesh.Clear();
                mesh.SetVertices(p); mesh.SetNormals(n); mesh.SetColors(c);
                mesh.SetUVs(0,uv); mesh.SetTriangles(t,0);
                EditorUtility.SetDirty(mesh);
                AssetDatabase.SaveAssetIfDirty(mesh);
            }

            public void Verify(Mesh mesh)
            {
                var edges=new List<Vector4>();mesh.GetUVs(0,edges);
                Check(mesh.vertices.SequenceEqual(p)&&mesh.normals.SequenceEqual(n)&&mesh.colors32.SequenceEqual(c)
                    &&edges.SequenceEqual(uv)&&mesh.triangles.SequenceEqual(t),mesh.name+" stock mismatch");
                Debug.Log($"[Goods] {mesh.name} vertices={p.Count} triangles={t.Count/3}");
            }
        }

        public static void Export()=>Process(true);
        public static void Verify()=>Process(false);

        static void Process(bool export)
        {
            Check(Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode,"batch editor only");
            var pending=new List<(Mesh mesh,Stock stock)>();
            foreach(var s in Sources)
            {
                var name=s.key+"_LOD0";
                string path=Kits+name+".asset";
                var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Check(mesh&&mesh.name==name&&mesh.subMeshCount==1&&mesh.isReadable
                    &&AssetDatabase.AssetPathToGUID(path)==s.guid,name+" identity");
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(Kits+s.key+".prefab");
                var levels=prefab.GetComponent<LODGroup>().GetLODs();
                Check(levels.Length==2&&levels[0].renderers.Single().GetComponent<MeshFilter>().sharedMesh==mesh
                    &&levels[1].renderers.Single().GetComponent<MeshFilter>().sharedMesh==
                    AssetDatabase.LoadAssetAtPath<Mesh>(Kits+s.key+"_LOD1.asset"),name+" prefab links");
                bool original=Digest(File.ReadAllBytes(path))==s.original;
                Check(export||!original,name+" still original");
                var stock=new Stock();
                stock.Base(mesh,s.spans,s.basis,original);
                stock.Dress(s.key);
                if(original)pending.Add((mesh,stock));
                else stock.Verify(mesh);
            }
            Check(pending.Count==0||pending.Count==Sources.Length,"partial transfer");
            foreach(var item in pending)
            {
                item.stock.Write(item.mesh);
                item.stock.Verify(item.mesh);
            }
        }
    }
}
#endif
