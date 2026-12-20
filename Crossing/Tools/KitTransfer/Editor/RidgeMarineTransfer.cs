#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Kit = Crossing.Editor.RidgeKitTransfer;

namespace Crossing.Editor
{
    /// <summary>
    /// One-shot authoring, then a separate read-only process on the saved assets.
    /// Run only in the disposable authoring copy. The legacy families are not exported.
    /// </summary>
    public static class RidgeMarineTransfer
    {
        private const string GlassGuid="07421fbcde4e649e3ab5d8783de1aad5";
        private const string WorksGuid="5a5dac17576254daf85fbd72a581d210";
        private const float Tolerance=.001f;
        private static Vector3 P(float x,float y,float z)=>new Vector3(x,y,z);
        private static void Require(bool ok,string detail)
        {
            if(!ok)throw new InvalidOperationException("Marine transfer: "+detail);
        }

        // Published outside dimensions in metres, independent of vertex generation.
        // All members of a vehicle have the same switching size. A rigid glass
        // follower gets exactly its parent's centre. Actuators track their pivot.
        private static float Size(string key)=>key switch
        {
            "DockCU" or "DockGlassCU" or "DockFS"=>30,
            "Rill" or "RillGlass" or "RillArm" or "MarineOre" or "Beachcomb" or "BeachcombRake" or "BeachcombOre" or "BeachcombCatch"=>10,
            "Cutwater" or "CutwaterGlass" or "CutwaterGun" or "Sundog" or "SundogGun"=>11.5f,
            "Blueway" or "BluewayGlass" or "BluewayRamp"=>17,
            "Pilgrim" or "PilgrimRamp"=>16,
            _=>throw new ArgumentOutOfRangeException(nameof(key),key,"Unknown marine kit")
        };
        private static Vector3 Centre(string key)=>Size(key)==30?P(0,0,6):Vector3.zero;
        private static void Align(string key,LODGroup group)
        {
            group.size=Size(key);
            group.localReferencePoint=Centre(key);
        }

        public static void Export()=>Transfer(true);
        public static void Verify()=>Transfer(false);

        private static void Transfer(bool write)
        {
            var yards=RidgeDockGeometry.Keys;
            var fleet=RidgeVesselGeometry.Keys;
            Require(yards.Length==3 && fleet.Length==18,"incomplete kit list");
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var families=new List<Kit.Family>();
            foreach(var family in new[]{yards,fleet})
            foreach(string key in family)
            {
                bool dock=family==yards;
                var policy=RidgeLod.For(key);
                Require(keys.Add(key) && (Size(key)==30)==dock && !policy.Pixels,"invalid marine key "+key);
                families.Add(new Kit.Family(new[]{key},dock?RidgeDockGeometry.Take:RidgeVesselGeometry.Take,
                    dock?RidgeDockGeometry.Sockets:RidgeVesselGeometry.Sockets,policy.thresholds){Align=Align});
            }

            // This performs the existing all-destination preflight (including
            // .meta), reads every socket back and inspects each native LOD link.
            // The false branch never calls Take, ImportAsset or SaveAssets.
            Kit.Process(write,families.ToArray());
            var audit=new Audit();
            foreach(string key in yards.Concat(fleet)) audit.Read(key);
            int meshes=keys.Sum(RidgeLod.Count);
            audit.Assemblies(keys.Count+meshes);
            Debug.Log($"MARINE PASS mode={(write?"export":"verify")} prefabs={keys.Count} meshes={meshes} uniqueGuids={keys.Count+meshes}");
        }

        // Never synthesize a replacement during verification. These points,
        // triangles and attachment positions come only from serialized links.
        private sealed class Shape
        {
            internal readonly Vector3[] Points;
            internal readonly int[] Faces;
            internal readonly Bounds Bounds;
            internal readonly string Label;
            internal Shape(Mesh mesh)
            {
                Label=mesh.name;
                Points=mesh.vertices;
                Faces=mesh.triangles;
                var measured=new Bounds(Points[0],Vector3.zero);
                foreach(var p in Points)measured.Encapsulate(p);
                Bounds=measured;
                Require((Bounds.min-mesh.bounds.min).magnitude<=Tolerance &&
                    (Bounds.max-mesh.bounds.max).magnitude<=Tolerance,Label+" stale bounds");
            }

            internal void Pin(Vector3 point)
            {
                // Match the centres of capped stub axles, never a point on
                // an arbitrary housing that happens to have the same bounds.
                foreach(var p in Points)if((p-point).sqrMagnitude<1e-6f)return;
                throw new InvalidOperationException(Label+" missing pin "+point);
            }

            // An empty axis-aligned passage must also exclude long triangles
            // with no vertex inside it. A conservative per-triangle box is
            // sufficient for these deliberately rectangular clearances.
            internal void Clear(Vector3 lo,Vector3 hi,string name)
            {
                for(int i=0;i<Faces.Length;i+=3)
                {
                    Vector3 a=Points[Faces[i]], b=Points[Faces[i+1]], c=Points[Faces[i+2]];
                    var min=Vector3.Min(a,Vector3.Min(b,c));
                    var max=Vector3.Max(a,Vector3.Max(b,c));
                    if(min.x>=hi.x || max.x<=lo.x || min.y>=hi.y || max.y<=lo.y ||
                        min.z>=hi.z || max.z<=lo.z)continue;
                    throw new InvalidOperationException(Label+" obstructs "+name+" at "+a+" / "+b+" / "+c);
                }
            }

            // Bound the complete rotating underside, including intersections
            // of long facets with the bearing plane. For a positive local z,
            // raising the ramp can only lift a point above the bank or leave
            // it within this radius about the pin. Include the small axle at
            // negative z, which rotates below the walking surface.
            internal float HeelRadius()
            {
                float radius=0;
                void Check(Vector3 p) => radius=Mathf.Max(radius,p.y*p.y+p.z*p.z);
                for(int i=0;i<Faces.Length;i+=3)
                for(int j=0;j<3;j++)
                {
                    var a=Points[Faces[i+j]];
                    var b=Points[Faces[i+(j+1)%3]];
                    if(a.y<0 || a.z<0)Check(a);
                    if((a.y<0)!=(b.y<0))Check(Vector3.Lerp(a,b,-a.y/(b.y-a.y)));
                    if((a.z<0)!=(b.z<0))Check(Vector3.Lerp(a,b,-a.z/(b.z-a.z)));
                }
                return Mathf.Sqrt(radius);
            }

            // Exact vertical line through the stored triangles. Return the
            // nearest hit in the requested direction, ignoring parallel faces.
            internal float Hit(float x,float z,float from,bool up)
            {
                float nearest=up?float.PositiveInfinity:float.NegativeInfinity;
                for(int i=0;i<Faces.Length;i+=3)
                {
                    Vector3 a=Points[Faces[i]], b=Points[Faces[i+1]]-a, c=Points[Faces[i+2]]-a;
                    float det=b.x*c.z-b.z*c.x;
                    if(Mathf.Abs(det)<1e-9f)continue;
                    float u=((x-a.x)*c.z-(z-a.z)*c.x)/det;
                    float v=(b.x*(z-a.z)-b.z*(x-a.x))/det;
                    if(u<-.00001f || v<-.00001f || u+v>1.00001f)continue;
                    float y=a.y+u*b.y+v*c.y;
                    if(up?y>=from && y<nearest:y<=from && y>nearest)nearest=y;
                }
                return nearest;
            }
        }

        private sealed class Audit
        {
            private readonly Dictionary<string,Transform> roots=new();
            private readonly Dictionary<string,Shape[]> geometry=new();
            private readonly HashSet<string> ids=new(StringComparer.OrdinalIgnoreCase);
            private float projected;
            private Shape ShapeOf(string key)
            {
                var shapes=geometry[key];
                // Continue contact checks with the final mesh after a component culls.
                return shapes[Math.Min(RidgeLod.For(key).Select(projected),shapes.Length-1)];
            }

            private void Identity(string path)
            {
                string id=AssetDatabase.AssetPathToGUID(path);
                Require(id.Length==32 && ids.Add(id) && AssetDatabase.GUIDToAssetPath(id)==path,
                    "duplicate or unresolved identity "+path);
            }

            internal void Read(string key)
            {
                string path=Kit.Prefab(key);
                Identity(path);
                var root=AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Kit.RequireObject(root,key);
                Require(root.name==key && root.activeSelf,key+" root");
                roots.Add(key,root.transform);
                var group=root.GetComponent<LODGroup>();
                Require(group.enabled && Mathf.Abs(group.size-Size(key))<Tolerance &&
                    (group.localReferencePoint-Centre(key)).magnitude<Tolerance,key+" LOD reference");
                var levels=group.GetLODs();
                Require(levels.Length==RidgeLod.Count(key),key+" LOD count");
                var shapes=new Shape[levels.Length];
                bool glass=key.Contains("Glass",StringComparison.Ordinal);
                int mounts=0;
                foreach(Transform socket in root.transform)
                {
                    if(socket.GetComponent<MeshRenderer>())continue;
                    Require(socket.gameObject.layer==8 && socket.gameObject.activeSelf && socket.childCount==0 &&
                            socket.GetComponents<Component>().Length==1,key+" nonempty socket "+socket.name);
                    mounts++;
                }
                for(int i=0;i<levels.Length;i++)
                {
                    var renderer=levels[i].renderers[0];
                    var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                    string file=Kit.Asset(key,i);
                    Identity(file);
                    Require(renderer.enabled && renderer.gameObject.activeSelf && renderer.name==key+"_LOD"+i &&
                        renderer.name==mesh.name && mesh==AssetDatabase.LoadAssetAtPath<Mesh>(file),
                        key+" mesh or renderer alias");
                    Require(renderer.sharedMaterials.Length==1 &&
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(renderer.sharedMaterial))==
                        (glass?GlassGuid:WorksGuid),key+" material identity");
                    shapes[i]=new Shape(mesh);
                    CheckStreams(mesh,key,i,glass);
                }
                geometry.Add(key,shapes);
                string vertices=string.Join("/",shapes.Select(shape=>shape.Points.Length));
                Debug.Log($"MARINE MASTER {key} sockets={mounts} verts={vertices} size={group.size:F2}");
            }

            private static void CheckStreams(Mesh mesh,string key,int index,bool glass)
            {
                var edges=new List<Vector4>();
                mesh.GetUVs(0,edges);
                var colour=mesh.colors32;
                var normals=mesh.normals;
                Require(edges.Count==mesh.vertexCount && normals.Length==edges.Count,mesh.name+" missing UV4 or normals");
                int bands=0;
                for(int i=0;i<edges.Count;i++)
                {
                    var d=edges[i];
                    if(!float.IsFinite(d.sqrMagnitude) || !float.IsFinite(normals[i].sqrMagnitude))
                        throw new InvalidOperationException(mesh.name+" nonfinite streams at "+i);
                    if(d.x+d.z>.0001f && d.y+d.w>.0001f)bands++;
                    if(glass && (colour[i].a!=0 || normals[i].sqrMagnitude<.90f ||
                        d.x<0 || d.y<0 || d.z<0 || d.w<0))
                        throw new InvalidOperationException(mesh.name+" pane normal, edge or colour at "+i);
                }
                if(!glass)
                {
                    if(index<2 && (key is "DockCU" or "DockFS" or "Rill" or "Beachcomb" or
                        "Cutwater" or "Sundog" or "Blueway" or "Pilgrim"))
                        Require(bands>0,mesh.name+" missing opaque plate edges");
                    return;
                }
                // Curved heel/visor/saloon strips intentionally have no
                // per-facet gasket. Only actual planar dock lights carry it.
                bool dock=key=="DockGlassCU";
                Require(bands==(dock?edges.Count:0),mesh.name+" unintended pane seam");
                if(dock)
                {
                    Vector3[] points=mesh.vertices;
                    for(int i=0;i<points.Length;i++)
                    {
                        float facing=points[i].z>-5?1:-1;
                        if(normals[i].z*facing<.999f || colour[i].r!=255 || colour[i].g!=255 || colour[i].b!=255)
                            throw new InvalidOperationException(mesh.name+" dock pane face "+i);
                    }
                }
            }

            private Vector3 At(string key,string name)
            {
                var node=roots[key].Find(name);
                Kit.RequireObject(node,key+"/"+name);
                return node.localPosition;
            }

            private Vector3 Expect(string key,string socket,Vector3 expected)
            {
                Vector3 p=At(key,socket);
                Require((p-expected).magnitude<Tolerance,key+"/"+socket+" at "+p+" expected "+expected);
                return p;
            }

            internal void Assemblies(int expected)
            {
                Require(ids.Count==expected,"marine identity count");
                // Each member can switch independently. Sweep every distinct boundary
                // so e.g. a fourth shell level still meets the actual gun and glass.
                var cuts=geometry.Keys.SelectMany(key=>RidgeLod.For(key).thresholds);
                foreach(float cut in cuts.Distinct().OrderByDescending(value=>value))
                {
                    projected=cut;
                    Docks();
                    Collector(true); Collector(false);
                    Cutter(true); Cutter(false);
                    Ferry(true); Ferry(false);
                }
            }

            private void Docks()
            {
                foreach(string key in new[]{"DockCU","DockFS","DockGlassCU"})
                {
                    var dock=ShapeOf(key);
                    var bounds=dock.Bounds;
                    Require(bounds.min.x>=-12.001f && bounds.max.x<=12.001f &&
                        bounds.min.z>=-9.001f && bounds.max.z<=21.001f,dock.Label+" outside permit");
                    dock.Clear(P(-5.4999f,-10,.0001f),P(5.4999f,20,21.01f),"11 m wet slip");
                    dock.Clear(P(-2.4999f,.7621f,-9.001f),P(2.4999f,3.45f,0),"5 m landing");
                    if(key=="DockGlassCU")continue;
                    Expect(key,"Transfer",P(0,.75f,0));
                    Expect(key,"LandAccess",P(0,.75f,-9));
                    Expect(key,"Gangway",P(0,.762f,-1.75f));
                    Expect(key,"Mouth",P(0,0,21));
                    Expect(key,"Berth",P(0,0,10.5f));
                    Require(bounds.max.z>=20.90f && Mathf.Abs(dock.Hit(0,-3.22f,1,false)-.762f)<Tolerance,
                        dock.Label+" short or missing approach");
                    if(key=="DockCU") Expect(key,"Glass",Vector3.zero);
                    for(int s=-1;s<=1;s+=2)
                    {
                        string side=s<0?"Port":"Starboard";
                        Expect(key,side+"Fender",P(5.5f*s,.29f,10.5f));
                        Expect(key,side+"Bollard",P(6.96f*s,1.25f,19.96f));
                        if(key=="DockFS")
                        {
                            Expect(key,side+"Winch",P(9.15f*s,1.67f,1.11f));
                            dock.Clear(P(s*6.96f-.85f,.81f,.16f),P(s*6.96f+.85f,2.66f,19.37f),"winch walk");
                        }
                    }
                }
            }

            private Bounds Hull(string hull,float length,float beam,float wakes,bool glass)
            {
                Expect(hull,"Bow",P(0,0,length*.5f));
                Expect(hull,"WakeL",P(-wakes,0,-length*.5f));
                Expect(hull,"WakeR",P(wakes,0,-length*.5f));
                var bounds=ShapeOf(hull).Bounds;
                if(glass)bounds.Encapsulate(ShapeOf(hull+"Glass").Bounds);
                Require(bounds.min.z<=-.499f*length && bounds.min.y<-.10f &&
                    bounds.max.y>.6f && bounds.size.x>beam*.95f,hull+" incomplete hull "+bounds);
                Envelope(hull,bounds,length,beam);
                return bounds;
            }

            private static void Envelope(string label,Bounds b,float length,float beam)
            {
                Require(b.min.x>=-.5f*beam-Tolerance && b.max.x<=.5f*beam+Tolerance &&
                    b.min.z>=-.5f*length-Tolerance && b.max.z<=.5f*length+Tolerance &&
                    b.min.y>=-.90f-Tolerance,label+" exceeds transit envelope "+b.ToString("F5"));
            }

            // q(theta) = a cos(theta)+b sin(theta). For each vertex include
            // every stationary point, so a tip cannot escape between samples.
            private static (float lo,float hi) Extremes(float a,float b,double start,double finish)
            {
                double p=a*Math.Cos(start)+b*Math.Sin(start), q=a*Math.Cos(finish)+b*Math.Sin(finish);
                double lo=Math.Min(p,q),hi=Math.Max(p,q);
                double phase=Math.Atan2(b,a);
                for(int j=-1;j<=1;j++)
                {
                    double t=phase+j*Math.PI;
                    if(t<=start || t>=finish)continue;
                    double value=a*Math.Cos(t)+b*Math.Sin(t);
                    lo=Math.Min(lo,value);
                    hi=Math.Max(hi,value);
                }
                return ((float)lo,(float)hi);
            }

            private static Bounds Pitch(Shape shape,Vector3 pivot,float from,float to,float shore=float.PositiveInfinity)
            {
                double start=from*Math.PI/180,finish=to*Math.PI/180;
                Vector3 low=P(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);
                Vector3 high=-low;
                var sweep=new (float bottom,float forward)[shape.Points.Length];
                for(int i=0;i<sweep.Length;i++)
                {
                    var p=shape.Points[i];
                    var y=Extremes(p.y,-p.z,start,finish);
                    var z=Extremes(p.z,p.y,start,finish);
                    low=Vector3.Min(low,P(p.x,y.lo,z.lo));
                    high=Vector3.Max(high,P(p.x,y.hi,z.hi));
                    sweep[i]=(y.lo,z.hi);
                }
                // Under the bearing shoe, every swept triangle must remain
                // above bank level or wholly seaward throughout the arc.
                if(float.IsFinite(shore))
                {
                    var t=shape.Faces;
                    for(int i=0;i<t.Length;i+=3)
                    {
                        var a=sweep[t[i]];var b=sweep[t[i+1]];var c=sweep[t[i+2]];
                        if(Mathf.Min(a.bottom,Mathf.Min(b.bottom,c.bottom))<-.0001f &&
                            Mathf.Max(a.forward,Mathf.Max(b.forward,c.forward))+pivot.z>shore+.0001f)
                            throw new InvalidOperationException(shape.Label+" ramp enters shore at triangle "+i/3);
                    }
                }
                var bounds=new Bounds();
                bounds.SetMinMax(low+pivot,high+pivot);
                return bounds;
            }

            private static Bounds Pose(Shape shape,Vector3 pivot,float angle)
            {
                Quaternion q=Quaternion.AngleAxis(angle,Vector3.right);
                Bounds b=new Bounds(pivot+q*shape.Points[0],Vector3.zero);
                foreach(var v in shape.Points)b.Encapsulate(pivot+q*v);
                return b;
            }

            private void Collector(bool cu)
            {
                string key=cu?"Rill":"Beachcomb",head=cu?"RillArm":"BeachcombRake";
                Bounds b=Hull(key,10,4.6f,cu?1.47f:1.19f,cu);
                Vector3 pivot=Expect(key,"Intake",cu?P(0,1.32f,1.2f):P(0,.92f,1.27f));
                Vector3 mouth=Expect(head,"Mouth",cu?P(0,-.68f,2.88f):P(0,-.54f,3.04f));
                Vector3 cargo=Expect(key,"Cargo",cu?P(0,1.744f,-1.63f):P(0,1.09f,-2.71f));
                Expect(key,"Discharge",cu?P(1.48f,1.71f,-1.54f):P(1.39f,1.40f,-3.19f));
                var ore=ShapeOf(cu?"MarineOre":"BeachcombOre").Bounds;
                ore.center+=cargo;
                b.Encapsulate(ore);
                if(!cu)
                {
                    Expect("BeachcombOre","Foot",P(0,-.084f,-.013f));
                    var catchBounds=Pitch(ShapeOf("BeachcombCatch"),pivot,-10,24);
                    Require(catchBounds.max.z<=5.001f && catchBounds.min.x>=-2.301f &&
                        catchBounds.max.x<=2.301f,"BeachcombCatch outside beam or reach");
                    b.Encapsulate(Pose(ShapeOf("BeachcombCatch"),pivot,-2));
                }
                Shape tool=ShapeOf(head);
                Bounds carry=Pose(tool,pivot,0);
                b.Encapsulate(carry);
                Envelope(key+" loaded",b,10,4.6f);
                Bounds swept=Pitch(tool,pivot,-10,24);
                float working=(pivot+Quaternion.AngleAxis(24,Vector3.right)*mouth).y;
                float stowed=(pivot+mouth).y;
                Require(swept.min.x>=-2.301f && swept.max.x<=2.301f && swept.min.z>=-5.001f &&
                    swept.max.z<=5.001f && working<0 && stowed>.1f &&
                    Pose(tool,pivot,24).min.y<0 && carry.min.y>0,
                    tool.Label+" intake extent or contact "+swept.ToString("F5"));
                Debug.Log($"MARINE INTAKE {tool.Label} mouth={stowed:F4}/{working:F4} sweptTip={swept.max.z:F5} bottom={swept.min.y:F4} loadedBeam={b.size.x:F4}");
            }

            private void Cutter(bool cu)
            {
                string key=cu?"Cutwater":"Sundog",gun=key+"Gun";
                Bounds b=Hull(key,11.5f,4,cu?1.22f:.84f,cu);
                Vector3 pivot=Expect(key,"Bearing",cu?P(0,1.15f,2.37f):P(0,1.08f,2.22f));
                Shape turret=ShapeOf(gun);
                float radius=0;
                // Local Z recoil precedes yaw. The radius is convex in
                // recoil, so both endpoints bound every intervening position.
                foreach(var v in turret.Points)
                {
                    float z=Mathf.Max(Mathf.Abs(v.z),Mathf.Abs(v.z-.11f));
                    radius=Mathf.Max(radius,Mathf.Sqrt(v.x*v.x+z*z));
                }
                b.Encapsulate(pivot+P(radius,turret.Bounds.max.y,radius));
                b.Encapsulate(pivot+P(-radius,turret.Bounds.min.y,-radius));
                Envelope(gun+" full traverse",b,11.5f,4);
                for(int i=0;i<(cu?2:1);i++)
                {
                    Vector3 muzzle=Expect(gun,i==0?"Muzzle":"MuzzleB",
                        cu?P(i==0?-.132f:.132f,.296f,1.92f):P(0,.341f,1.89f));
                    int rim=0;
                    foreach(var p in turret.Points)
                    {
                        float distance=(p-muzzle).magnitude;
                        if(Mathf.Abs(p.z-muzzle.z)<Tolerance && distance>.048f && distance<.09f)rim++;
                    }
                    Require(rim>=8,gun+" missing muzzle rim "+i);
                }
                Debug.Log($"MARINE TRAVERSE {turret.Label} yaw=360 recoil=.11 radius={radius:F4} beam={b.size.x:F4}");
            }

            private void Ferry(bool cu)
            {
                string hull=cu?"Blueway":"Pilgrim",moving=hull+"Ramp";
                float length=cu?17:16,beam=cu?7.5f:7;
                Bounds boat=Hull(hull,length,beam,cu?2.78f:2.85f,cu);
                Shape deck=ShapeOf(hull),ramp=ShapeOf(moving);
                Vector3 hinge=Expect(hull,"Ramp",P(0,.75f,cu?7.5f:7));
                Vector3 lip=Expect(moving,"Lip",P(0,0,4));
                Vector3 door=Expect(hull,"Door",P(0,.75f,cu?-3.17f:-4.67f));
                for(int s=-1;s<=1;s+=2)
                {
                    deck.Pin(hinge+P(2.135f*s,0,0));
                    ramp.Pin(P(2.149f*s,0,0));
                }
                for(int i=0;i<4;i++)
                {
                    var p=Expect(hull,"Seat"+i,P(i%2==0?-1.10f:1.10f,.75f,i<2?-1.4f:1.6f));
                    float floor=deck.Hit(p.x,p.z,1,false);
                    Require(floor>=.725f && floor<=.771f,deck.Label+" unsupported passenger "+i+" floor "+floor);
                }
                // Check a shared walking aisle through the four passenger
                // marks and aboard the level loading plate, clear of hinge pins.
                deck.Clear(P(-1.9999f,.81f,cu?-2.92f:-4.23f),P(1.9999f,2.66f,hinge.z-.02f),"four-metre aisle");
                ramp.Clear(P(-1.9999f,.058f,0),P(1.9999f,2,4),"four-metre gangway");
                float sill,head;
                if(cu)
                {
                    // 1.20 m by 1.82 m test gauge through the open saloon,
                    // including the independently mounted glass.
                    var lo=P(-.60f,.80f,door.z-.4f);
                    var hi=P(.60f,2.62f,door.z+.19f);
                    deck.Clear(lo,hi,"saloon door");
                    ShapeOf("BluewayGlass").Clear(lo,hi,"saloon glass");
                    sill=deck.Hit(0,door.z,1,false);
                    head=deck.Hit(0,door.z,1,true);
                    Require(Mathf.Abs(sill-.782f)<Tolerance && Mathf.Abs(head-2.642f)<Tolerance,
                        deck.Label+" door "+sill+" to "+head);
                }
                else
                {
                    // Pilgrim has a closed pressure plate behind the seats.
                    // Measure its solid face, never certify walk-through here.
                    sill=deck.Hit(0,door.z,.752f,true);
                    head=deck.Hit(0,door.z,2.60f,false);
                    Require(Mathf.Abs(sill-.756f)<Tolerance && Mathf.Abs(head-2.52f)<Tolerance,
                        deck.Label+" pressure plate "+sill+" to "+head);
                }

                var shut=Pose(ramp,hinge,-84);
                var open=Pose(ramp,hinge,0);
                var travel=boat;
                travel.Encapsulate(shut);
                Envelope(hull+" stowed",travel,length,beam);
                Require(shut.max.y>4.70f && shut.max.y<4.81f && open.max.y<1.85f &&
                        Mathf.Abs(open.max.z-.5f*length-3)<Tolerance,ramp.Label+" rise or reach "+open);
                Bounds swept=Pitch(ramp,hinge,-84,0,10.5f);
                Require(swept.min.x>=-2.151f && swept.max.x<=2.151f && swept.min.y>.62f &&
                    swept.max.y<=4.82f,ramp.Label+" sweep "+swept.ToString("F5"));

                // A real board order uses the open bank. The service berth
                // below is 250 mm farther out and misses an early touchdown.
                float station=RidgeCoast.FerryDistance*.001f-hinge.z;
                float radius=ramp.HeelRadius();
                Require(radius<=station-.10f+Tolerance,ramp.Label+" bank sweep "+radius);
                foreach(float x in new[]{-1.93f,0,1.93f})
                foreach(float z in new[]{station,(station+lip.z)*.5f,lip.z-.013f})
                {
                    float lower=ramp.Hit(x,z,-.21f,true)+hinge.y;
                    float upper=ramp.Hit(x,z,.21f,false)+hinge.y;
                    float bankY=(RidgeCoast.BankHeight-RidgeCoast.Water)*.001f;
                    Require(Mathf.Abs(lower-bankY)<Tolerance && upper>bankY && upper<=bankY+.05f,
                        ramp.Label+" landing bearing "+x+"/"+z+" = "+lower+"/"+upper);
                }
                Debug.Log($"MARINE LANDING {ramp.Label} station={station:F4} sweptHeel={radius:F4} reserve={station-radius:F4}");

                // Bow faces the shore when boarding. Check both dock designs
                // independently at every level. The shell, ramp and actual
                // rubber faces below share one water height and shore datum.
                foreach(string dock in new[]{"DockCU","DockFS"})
                {
                    Vector3 berth=At(dock,"Berth"),bank=At(dock,"Transfer");
                    float port=berth.x-travel.max.x-At(dock,"PortFender").x;
                    float starboard=At(dock,"StarboardFender").x-berth.x+travel.min.x;
                    float bow=berth.z-travel.max.z-bank.z;
                    float stern=At(dock,"Mouth").z-berth.z+travel.min.z;
                    Vector3 foot=berth+Vector3.Scale(hinge+lip,P(-1,1,-1));
                    float overlap=bank.z-foot.z;
                    Require(Mathf.Min(port,starboard)>=1.749f && Mathf.Min(bow,stern)>=1.999f &&
                        Mathf.Abs(overlap-(cu?1:.5f))<Tolerance && Mathf.Abs(foot.y-bank.y)<Tolerance &&
                        Mathf.Abs(foot.x-bank.x)<Tolerance,deck.Label+" berth fit "+dock);
                    for(int side=-1;side<=1;side++)
                    for(int depth=0;depth<2;depth++)
                    {
                        float z=4-(depth==0?.013f:overlap-.015f);
                        float lower=ramp.Hit(side*1.93f,z,-.21f,true)+hinge.y;
                        float upper=ramp.Hit(side*1.93f,z,.21f,false)+hinge.y;
                        Require(Mathf.Abs(lower-bank.y)<Tolerance && upper>bank.y && upper<=bank.y+.05f,
                            ramp.Label+" unsupported lip "+lower+"/"+upper);
                    }
                    Debug.Log($"MARINE BERTH {deck.Label} dock={dock} beam={travel.size.x:F4} clearance={port:F4}/{starboard:F4}/{bow:F4}/{stern:F4} overlap={overlap:F4} hinge={hinge.y:F4} closed={shut.max.y:F4} deployed={open.max.y:F4} peak={swept.max.y:F4} sill={sill:F4} header={head:F4} passengers=4");
                }
            }
        }
    }
}
#endif
