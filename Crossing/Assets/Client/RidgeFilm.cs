#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Original Blender cast. Rigid weights preserve the mechanical linkages.
    // Only the filmed concertina fabric deforms, via sampled blend shapes.
    internal sealed class RidgeFilm : IDisposable
    {
        // FS-U06 remains 180 mm in the export and lobby. During play the
        // 486 mm radius fits beside the carrier at minimum lead spacing.
        internal const float LintelGameScale = 4.5f;
        internal const float LintelGameHeight = .055f * LintelGameScale;
        internal const float LintelGameRadius = .108f * LintelGameScale;

        public Transform Root { get; }
        private readonly List<Material> materials = new();
        private readonly List<SkinnedMeshRenderer> skins = new();
        private readonly List<(SkinnedMeshRenderer Detail,SkinnedMeshRenderer Command)> levels = new();
        private static readonly int Metallic = Shader.PropertyToID("_Metallic");
        private static readonly int Smoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int BumpScale = Shader.PropertyToID("_BumpScale");
        private readonly List<(Material Paint,float Metal,float Gloss,float Relief)> fanFinishes = new(2);
        private float fanBlend;
        private bool command;
        private readonly List<(Transform Bone, UnityEngine.Pose[] Keys, string Part, int Swing)> motion = new();
        private readonly int poses;
        private readonly float stride;
        internal float Stride => stride;
        private readonly Foot[] feet;
        private float presentationScale = 1f, strideScale = 1f;
        private bool gameplay;
        private Vector3 frame = Vector3.one;
        private Transform? unscaledSeat, shoes;

        private static Vector3 V(BinaryReader r) => new(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
        private static string Label(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));

        public RidgeFilm(Transform parent, bool lintel)
        {
            string name = lintel ? "Lintel" : "April";
            var data = Resources.Load<TextAsset>("RidgeFilm/"+name);
            if (!data) throw new InvalidDataException("Missing Ridge film export "+name);
            using var r = new BinaryReader(new MemoryStream(data.bytes));
            if (r.ReadUInt32()!=0x314D4652) throw new InvalidDataException(name);
            Root = new GameObject(name).transform;
            Root.SetParent(parent,false);
            int paints=r.ReadInt32(), parts=r.ReadInt32();
            poses=r.ReadInt32();
            stride=r.ReadSingle();
            // RiverLit keeps the stock shader in Resources. Use its shader only,
            // since the water material explicitly disables MOTIONVECTORS.
            bool control=Array.IndexOf(Environment.GetCommandLineArgs(),"-ridge-lit")>=0;
            Shader shader;
            if (control)
            {
                var template=Resources.Load<Material>("RiverLit");
                if (!template || !template.shader || template.shader.name!="Universal Render Pipeline/Lit")
                    throw new InvalidDataException("Missing stock URP Lit control");
                shader=template.shader;
            }
            else
            {
                shader=Resources.Load<Shader>("RidgePatina");
                if (!shader) throw new InvalidDataException("Missing RidgePatina");
            }
            var wear=control ? null : Resources.Load<Texture2D>("Valley/metal_plate_02_Rough");
            var normal=control ? null : Resources.Load<Texture2D>("Valley/metal_plate_02_nor_gl");
            var grain=lintel && !control ? Resources.Load<Texture2D>("Valley/worn_asphalt_nor_gl") : null;
            // Continuous fractures instead of the plate scan's regular seams.
            var folds=control ? null : Resources.Load<Texture2D>("Valley/rock_face_03_nor_gl");
            var mottling=control ? null : Resources.Load<Texture2D>("Valley/rock_face_03_Rough");
            if (!control && (!wear || !normal || !folds || !mottling || (lintel && !grain)))
                throw new InvalidDataException("Missing Ridge surface maps");
            for (int i=0;i<paints;i++)
            {
                var m=new Material(shader){name=Label(r)};
                Vector3 color=V(r);
                float metal=r.ReadSingle(), rough=r.ReadSingle(), glow=r.ReadSingle();
                // Both Lit and Patina expose the same ShaderLab Color fields.
                // RFM1 is linear. Set the regular tint in its sRGB input space,
                // and supply linear radiance to the HDR emission property.
                switch (m.name)
                {
                    case "CU01 / Cobalt fret":
                        // Blue enamel stays distinct from the darker acoustic
                        // membrane when the brow shadows the entire opening.
                        color=new Vector3(.021f,.114f,.59f);
                        metal=.31f;
                        rough=.29f;
                        glow=.91f;
                        break;
                    case "CU01 / Acoustic diaphragm":
                        color=new Vector3(.012f,.055f,.29f);
                        glow=.72f;
                        break;
                    case "CU01 / Pearl under glaze April":
                        color=new Vector3(.699f,.627f,.522f);
                        metal=0f;
                        rough=.38f;
                        break;
                    case "CU01 / Oxidised brass":
                        color=new Vector3(.56f,.298f,.082f);
                        rough=.31f;
                        break;
                    case "FS Gallery / Vesicular ceramic":
                        color=new Vector3(.16f,.148f,.137f);
                        metal=.085f;
                        rough=.63f;
                        break;
                    case "FS Gallery / Rubbed brass":
                        color=new Vector3(.697f,.401f,.154f);
                        metal=.84f;
                        break;
                }
                var linear=new Color(color.x,color.y,color.z);
                m.SetColor("_BaseColor",linear.gamma);
                metal=Mathf.Clamp01(metal);
                float gloss=1f-Mathf.Clamp01(rough);
                m.SetFloat(Metallic,metal);
                m.SetFloat(Smoothness,gloss);
                m.SetFloat("_Cull",(float)CullMode.Off);
                m.SetShaderPassEnabled("MotionVectors",true);
                m.SetColor("_EmissionColor",new Color(color.x*glow,color.y*glow,color.z*glow));
                if (control && glow>0) m.EnableKeyword("_EMISSION");
                if (!control)
                {
                    // FS-U06 foil and repairs scatter light more than the
                    // polished seams. CU-P01 keeps the glaze almost smooth.
                    float relief=m.name switch
                    {
                        "FS Gallery / Vesicular ceramic" => .74f,
                        "FS Gallery / Pinched foil" => .93f,
                        "FS Gallery / Folded repair" => .62f,
                        "FS Gallery / Polished seam" => .08f,
                        "CU01 / Pearl under glaze April" => .115f,
                        "CU01 / Cobalt fret" => .12f,
                        "CU01 / Oxidised brass" => .31f,
                        "CU01 / Burnished edge" => .18f,
                        "CU01 / Acoustic diaphragm" => .04f,
                        _ => lintel ? .21f : .16f
                    };
                    bool glaze=m.name=="CU01 / Pearl under glaze April";
                    bool brass=m.name=="CU01 / Oxidised brass" || m.name=="CU01 / Burnished edge"
                        || m.name=="FS Gallery / Rubbed brass";
                    if (glaze)
                    {
                        m.SetFloat("_ClearCoatMask",.91f);
                        m.SetFloat("_ClearCoatSmoothness",.91f);
                    }
                    m.SetFloat(BumpScale,relief);
                    bool ceramic=m.name=="FS Gallery / Vesicular ceramic";
                    bool foil=m.name=="FS Gallery / Pinched foil" || m.name=="FS Gallery / Folded repair";
                    if (lintel && foil) fanFinishes.Add((m,metal,gloss,relief));
                    // Negative values select the continuous scan in RidgePatina.
                    m.SetFloat("_DetailAlbedoMapScale",ceramic ? 1f : foil ? .24f : glaze ? -.31f : brass ? -.67f : 0f);
                    m.SetTexture("_BumpMap",ceramic ? grain : foil || glaze || brass ? folds : normal);
                    m.SetTexture("_Wear",foil || glaze || brass ? mottling : wear);
                }
                materials.Add(m);
            }
            for(int i=0;i<parts;i+=96) Batch(r,Math.Min(parts-i,96));
            if (r.BaseStream.Position!=r.BaseStream.Length) throw new InvalidDataException(name+" trailing bytes");
            feet=lintel ? new[] { new Foot(this,"footFL"),new Foot(this,"footFR"),
                new Foot(this,"footBL"),new Foot(this,"footBR") } : Array.Empty<Foot>();
            Pose(0,0);
        }

        private void Batch(BinaryReader r,int count)
        {
            var vertices=new List<Vector3>();
            var rest=new List<Vector4>();
            var normals=new List<Vector3>();
            var weights=new List<BoneWeight>();
            var indices=new Dictionary<int,List<int>>();
            var folds=new List<(int Start, Vector3[][] Points, Vector3[][] Normals)>();
            int fretBone=-1;
            var bones=new Transform[count];
            var bind=new Matrix4x4[count];
            for(int i=0;i<count;i++)
            {
                string label=Label(r);
                if (label=="gaze/April / Pierced blue enamel") fretBone=i;
                Transform bone=bones[i]=new GameObject(label).transform;
                bone.SetParent(Root,false);
                bind[i]=Matrix4x4.identity;
                int size=r.ReadInt32(), sub=r.ReadInt32(), shapes=r.ReadInt32();
                // UV0.w is constant per rigid part, also on the reduced mesh.
                // The fret and its membrane share a subpixel finish. The
                // surrounding lip keeps its own fully resolved enamel.
                float phase=i==fretBone ? -2f : label=="voice/April / Loaded membrane" ? -3f :
                    label=="shuttle/April / Polished recess" ? -1f : Mathf.Repeat(i*.381966f,1f);
                int start=vertices.Count;
                var points=new Vector3[shapes-1][];
                var axes=new Vector3[shapes-1][];
                for (int j=0;j<size;j++)
                {
                    vertices.Add(V(r));
                    Vector3 local=vertices[start+j];
                    rest.Add(new Vector4(local.x,local.y,local.z,phase));
                    normals.Add(V(r));
                    weights.Add(new BoneWeight{weight0=1,boneIndex0=i});
                }
                for(int s=0;s<shapes-1;s++)
                {
                    points[s]=new Vector3[size];
                    axes[s]=new Vector3[size];
                    for(int j=0;j<size;j++)
                    {
                        points[s][j]=V(r)-vertices[start+j];
                        axes[s][j]=V(r)-normals[start+j];
                    }
                }
                if(shapes>1) folds.Add((start,points,axes));
                for(int m=0;m<sub;m++)
                {
                    int slot=r.ReadInt32(), length=r.ReadInt32();
                    if (!indices.TryGetValue(slot,out var list)) indices.Add(slot,list=new List<int>());
                    for(int t=0;t<length;t++) list.Add(start+r.ReadInt32());
                }
                var keys=new UnityEngine.Pose[poses];
                for(int j=0;j<poses;j++)
                    keys[j]=new UnityEngine.Pose(V(r),new Quaternion(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle()));
                motion.Add((bone,keys,label,SwingDiagonal(keys)));
            }
            var mesh=new Mesh{name=Root.name,indexFormat=IndexFormat.UInt32};
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0,rest);
            mesh.bindposes=bind;
            mesh.boneWeights=weights.ToArray();
            mesh.subMeshCount=indices.Count;
            var paints=new List<Material>();
            foreach(var entry in indices)
            {
                mesh.SetTriangles(entry.Value,paints.Count,false);
                paints.Add(materials[entry.Key]);
            }
            if(folds.Count>0)
            {
                var dv=new Vector3[vertices.Count];
                var dn=new Vector3[vertices.Count];
                int n=folds[0].Points.Length;
                for(int f=0;f<n;f++)
                {
                    foreach(var item in folds)
                    {
                        item.Points[f].CopyTo(dv,item.Start);
                        item.Normals[f].CopyTo(dn,item.Start);
                    }
                    mesh.AddBlendShapeFrame("Gather",100f*(f+1)/n,dv,dn,null);
                }
            }
            // Merge only within a single rigid link, at less than half a pixel
            // at the return threshold. Keep the same controls and all fan keys.
            float cell=poses>1 ? .0018f : .0036f;
            var cells=new Dictionary<(int,Vector3Int),int>();
            var remap=new int[vertices.Count];
            var sources=new List<int>();
            for(int i=0;i<vertices.Count;i++)
            {
                // Below 49 px the 6 mm perforation pitch projects to <0.82 px.
                // Show the real blue diaphragm through its metal return ring.
                if (weights[i].boneIndex0==fretBone)
                {
                    remap[i]=-1;
                    continue;
                }
                var key=(weights[i].boneIndex0,Vector3Int.RoundToInt(vertices[i]/cell));
                if(!cells.TryGetValue(key,out int target))
                {
                    target=sources.Count;
                    sources.Add(i);
                    cells.Add(key,target);
                }
                remap[i]=target;
            }
            var reduced=new Mesh{name=Root.name+" command",indexFormat=IndexFormat.UInt32};
            var positions=sources.ConvertAll(i=>vertices[i]);
            reduced.SetVertices(positions);
            reduced.SetUVs(0,sources.ConvertAll(i=>rest[i]));
            reduced.SetNormals(sources.ConvertAll(i=>normals[i]));
            reduced.bindposes=bind;
            reduced.boneWeights=sources.ConvertAll(i=>weights[i]).ToArray();
            reduced.subMeshCount=indices.Count;
            int group=0;
            foreach(var triangles in indices.Values)
            {
                var compact=new List<int>();
                for(int i=0;i<triangles.Count;i+=3)
                {
                    int a=remap[triangles[i]], b=remap[triangles[i+1]], c=remap[triangles[i+2]];
                    if(a<0||b<0||c<0||a==b||b==c||a==c) continue;
                    compact.Add(a); compact.Add(b); compact.Add(c);
                }
                reduced.SetTriangles(compact,group++,false);
            }
            if(folds.Count>0)
            {
                var dp=new Vector3[sources.Count];
                var dn=new Vector3[sources.Count];
                int n=folds[0].Points.Length;
                for(int f=0;f<n;f++)
                {
                    foreach(var item in folds)
                        for(int j=0;j<item.Points[f].Length;j++)
                        {
                            int i=item.Start+j, dst=remap[i];
                            if(sources[dst]!=i) continue;
                            dp[dst]=item.Points[f][j];
                            dn[dst]=item.Normals[f][j];
                        }
                    reduced.AddBlendShapeFrame("Gather",100f*(f+1)/n,dp,dn,null);
                }
            }
            var palette=paints.ToArray();
            levels.Add((Attach(mesh,bones,palette,true),Attach(reduced,bones,palette,false)));
        }

        private SkinnedMeshRenderer Attach(Mesh mesh,Transform[] bones,Material[] paints,bool active)
        {
            var child=new GameObject(mesh.name+" assembly");
            child.layer=Root.gameObject.layer;
            child.transform.SetParent(Root,false);
            var skin=child.AddComponent<SkinnedMeshRenderer>();
            skin.bones=bones;
            skin.rootBone=Root;
            skin.sharedMesh=mesh;
            skin.sharedMaterials=paints;
            // Include the entire planted gait and all gathered foil keys,
            // or the swept tray, swivel and rear shell. Unity culls each skin.
            skin.localBounds=poses>1
                ? new Bounds(Vector3.up*.05f,new Vector3(.20f,.13f,.25f))
                : new Bounds(new Vector3(0,.18f,.05f),new Vector3(.34f,.38f,.34f));
            skin.shadowCastingMode=ShadowCastingMode.TwoSided;
            skins.Add(skin);
            skin.enabled=active;
            return skin;
        }

        private static Vector3 InverseScale(Vector3 v) => new(1/v.x,1/v.y,1/v.z);

        // The carrier and its small terminal share an animated socket. With
        // unequal dimensions remove the parent's stretch before pitching
        // the round terminal, or the neck will shear as the carrier walks.
        internal void SeatCarrier(Transform walker,in RidgeWalkerFit fit,float travel,float weight,float time)
        {
            if (frame!=fit.Body)
            {
                frame = fit.Body;
                walker.localScale = frame;
                presentationScale = Mathf.Max(fit.Head.x,fit.Head.y);
                if (unscaledSeat==null && (frame.x!=frame.y || frame.y!=frame.z))
                {
                    unscaledSeat = RidgeRigParts.Link(walker,"Terminal bearing");
                    Root.SetParent(unscaledSeat,false);
                }
                if (unscaledSeat!=null)
                {
                    unscaledSeat.localScale = InverseScale(frame);
                    Root.localScale = fit.Head;
                }
            }
            var point = WalkerFactory.AprilMount(travel,weight,time);
            var tilt = WalkerFactory.AprilRotation(travel,weight,time);
            if (unscaledSeat!=null)
            {
                // Pin the brass sole, whose centre is aft of the terminal
                // origin. It must follow the moving seal on the carrier.
                var sole = Vector3.Scale(point + tilt*WalkerFactory.AprilSole,frame);
                tilt = fit.DeckTilt(2*Mathf.Atan2(tilt.x,tilt.w));
                point = sole - tilt*Vector3.Scale(WalkerFactory.AprilSole,fit.Head);
            }
            Root.SetLocalPositionAndRotation(point,tilt);
        }

        internal void SetLintelGameplay(bool playing,bool worldScale=false,RidgeScaleSnapshot? scale=null)
        {
            var fit = RidgeWalkerFit.For(Side.FarShore,Hull.Lead,worldScale,scale);
            gameplay = playing;
            strideScale = playing ? fit.Stride : 1;
            Vector3 size = playing ? fit.Body : Vector3.one;
            if (frame==size) return;
            frame = size;
            presentationScale = Mathf.Max(size.y,Mathf.Max(size.x,size.z));
            Root.localScale = size;
            if (size.x!=size.z && shoes==null)
            {
                shoes = RidgeRigParts.Link(Root,"Planted pads");
                foreach (var foot in feet) foot.Anchor(shoes);
            }
            // Keep the soles round at every yaw. Only their origins use the
            // altered stance. Returning to the lobby restores source metres.
            if (shoes!=null) shoes.localScale = new Vector3(strideScale/size.x,1,strideScale/size.z);
        }

        // At the two double-support keys in ridge_film.py, the hub, probes
        // and fixed bearings coincide. Only the four leg chains differ.
        // Classify those by their quadrant once, including the upper links
        // exported under gaze/ and fittings split across skin batches.
        private static int SwingDiagonal(UnityEngine.Pose[] keys)
        {
            if (keys.Length==1) return 0;
            var start=keys[0];
            var opposite=keys[keys.Length/2];
            if (start.position==opposite.position && start.rotation==opposite.rotation) return 0;
            return start.position.x*start.position.z>0 ? 1 : -1;
        }

        // The four Lintel chains are rigid groups split across skin batches.
        // Recover the neutral ankle midpoint, bend radius and lift directly
        // from the two grounded keys and the highest returning shoe.
        private sealed class Foot
        {
            private readonly UnityEngine.Pose[] hip;
            private readonly Vector3 centre, axis;
            private readonly Quaternion inverseBend;
            private readonly float radiusSquared, lift;
            private readonly int sign;
            private readonly Link thigh, shin, knee, pad;

            private sealed class Link
            {
                private readonly Vector3 origin;
                private readonly List<(Transform Bone,Vector3 Offset,Quaternion Rotation)> parts = new();
                private UnityEngine.Pose[]? track;
                public Link(Vector3 origin) => this.origin=origin;
                public void Add(Transform bone,UnityEngine.Pose[] keys)
                {
                    track ??= keys;
                    parts.Add((bone,keys[0].position-origin,keys[0].rotation));
                }
                public void Anchor(Transform parent)
                {
                    foreach (var part in parts) part.Bone.SetParent(parent,false);
                }
                public void Place(Vector3 p,Quaternion q)
                {
                    foreach(var (bone,offset,rotation) in parts)
                        bone.SetLocalPositionAndRotation(p+q*offset,q*rotation);
                }
                // Keep the authored twist. Correct only the link's aim so
                // the rigid ceramic sleeve closes exactly at the bearing.
                public void Aim(Vector3 p,Vector3 end,int a,int b,float t)
                {
                    var keys=track!;
                    var q=Quaternion.Slerp(keys[a].rotation,keys[b].rotation,t);
                    Place(p,Quaternion.FromToRotation(q*Vector3.up,end-p)*q*Quaternion.Inverse(keys[0].rotation));
                }
            }

            public Foot(RidgeFilm model,string name)
            {
                string journal="gaze/Lintel / "+name+" journal";
                hip=model.motion.Find(m=>m.Part==journal).Keys;
                var elbow=model.motion.Find(m=>m.Part==journal+".001").Keys[0].position;
                var ankle=model.motion.Find(m=>m.Part==name+"/Lintel / "+name+" journal.002").Keys;
                var top=hip[0].position;
                var bottom=ankle[0].position;
                centre=(bottom+ankle[ankle.Length/2].position)*.5f;
                axis=Vector3.ProjectOnPlane(centre-top,Vector3.up);
                inverseBend=Quaternion.Inverse(Quaternion.FromToRotation(axis,bottom-top));
                radiusSquared=(elbow-top).sqrMagnitude;
                foreach(var key in ankle) lift=Mathf.Max(lift,key.position.y-centre.y);
                sign=centre.x*centre.z>0 ? 1 : -1;

                thigh=new Link(top);
                knee=new Link(elbow);
                shin=new Link(elbow);
                pad=new Link(bottom);
                var upper=(elbow-top).normalized;
                var lower=(bottom-elbow).normalized;
                foreach(var (bone,keys,part,diagonal) in model.motion)
                {
                    if(diagonal!=sign || keys[0].position.x*centre.x<0) continue;
                    Vector3 along=keys[0].rotation*Vector3.up;
                    var link=part.StartsWith(name+"/",StringComparison.Ordinal) ? pad :
                        Vector3.Dot(upper,along)>.9999f ? thigh :
                        Vector3.Dot(lower,along)>.9999f ? shin : knee;
                    link.Add(bone,keys);
                }
            }

            public void Anchor(Transform parent) => pad.Anchor(parent);

            public void Plant(Vector4 support,Vector4 swing,int a,int b,float t,Vector3 size,float scale)
            {
                bool airborne=sign*support.w<0;
                var plane=airborne ? swing : support;
                var yaw=Quaternion.AngleAxis(-Mathf.Asin(plane.z)*Mathf.Rad2Deg,Vector3.up);
                float rise=airborne ? lift*(Mathf.Abs(support.w)-1) : 0;
                var planted = size.x==size.z ? yaw*centre :
                    Vector3.Scale(yaw*Vector3.Scale(centre,size),InverseScale(size));
                var bottom=planted+new Vector3(plane.x,rise,plane.y);
                var top=Vector3.Lerp(hip[a].position,hip[b].position,t);
                Vector3 span=bottom-top;
                // Same outward bisector and equal-radius links as the master.
                var bend=Quaternion.FromToRotation(axis,span);
                float height=Mathf.Sqrt(Mathf.Max(0,radiusSquared-span.sqrMagnitude*.25f));
                var elbow=top+span*.5f+(bend*Vector3.up)*height;
                thigh.Aim(top,elbow,a,b,t);
                knee.Place(elbow,bend*inverseBend);
                shin.Aim(elbow,bottom,a,b,t);
                if (size.x!=size.z)
                    bottom = new Vector3(bottom.x*size.x/scale,bottom.y,bottom.z*size.z/scale);
                pad.Place(bottom,yaw);
            }
        }

        // FS-U06. As a 50 mm leaf shrinks from eight pixels to two, its
        // individual pleats stop resolving. Broaden the existing highlight
        // and return more gold through diffuse light. Keep the hub, gaps,
        // shadows and authored close finish. Both skins share these paints.
        private void ResolveFans(float pixelsPerMetre)
        {
            const float leafMetres=.05f;
            float blend=Mathf.SmoothStep(0,1,Mathf.InverseLerp(8,2,leafMetres*pixelsPerMetre));
            if (blend==fanBlend) return;
            fanBlend=blend;
            foreach (var (paint,metal,gloss,relief) in fanFinishes)
            {
                paint.SetFloat(Metallic,metal*Mathf.Lerp(1f,.55f,blend));
                paint.SetFloat(Smoothness,Mathf.Lerp(gloss,Mathf.Min(gloss,.60f),blend));
                paint.SetFloat(BumpScale,relief*Mathf.Lerp(1f,.2f,blend));
            }
        }

        // Call after positioning the live lens. A camera cut back to macro
        // must restore the full source mesh in that same frame.
        public void SetLens(Camera lens)
        {
            float authoredSpan=poses>1 ? .18f : .36f;
            float span=authoredSpan*presentationScale;
            float depth=Vector3.Dot(Root.position-lens.transform.position,lens.transform.forward);
            float size=lens.orthographic ? lens.orthographicSize :
                Mathf.Max(.001f,depth-span)*Mathf.Tan(lens.fieldOfView*Mathf.Deg2Rad*.5f);
            float pixels=span*lens.pixelHeight/(2*size);
            if (fanFinishes.Count>0) ResolveFans(pixels/authoredSpan);
            bool distant=pixels<(command ? 49 : 40);
            if(distant==command) return;
            command=distant;
            foreach(var (detail,small) in levels)
            {
                detail.enabled=!command;
                small.enabled=command;
            }
        }

        // Damage is the visible lead's current missing HP fraction. Rebuild
        // from the authored keys on every pose, including repair and reveal.
        public void Pose(float distanceMetres,float activity,float damage=0f,
            Vector4 contact=default,Vector4 flight=default)
        {
            float cycle=poses>1 ? Mathf.Repeat(distanceMetres/(stride*strideScale),1)*poses : 0;
            int a=(int)cycle%poses,b=(a+1)%poses;
            float t=cycle-Mathf.Floor(cycle);
            bool planted=feet.Length>0 && gameplay;
            activity=Mathf.Clamp01(activity);
            damage=Mathf.Clamp01(damage);
            // April draws in the tray and steadies the complete swivel
            // within its original 55 mm travel and five-degree yaw.
            float extension=activity*(1f-.65f*damage);
            float swivel=Mathf.Lerp(activity,.5f,damage);
            foreach(var (bone,keys,part,diagonal) in motion)
            {
                if (planted && diagonal!=0) continue;
                var p=Vector3.Lerp(keys[a].position,keys[b].position,t);
                var q=Quaternion.Slerp(keys[a].rotation,keys[b].rotation,t);
                if(poses==1)
                {
                    if(part.StartsWith("shuttle/",StringComparison.Ordinal)) p.z+=.055f*extension;
                    if(part.StartsWith("voice/",StringComparison.Ordinal)||part.StartsWith("gaze/",StringComparison.Ordinal))
                    {
                        var pivot=new Vector3(0,.214f,.04f);
                        var yaw=Quaternion.Euler(0,5*swivel,0);
                        p=pivot+yaw*(p-pivot);
                        q=yaw*q;
                    }
                }
                bone.SetLocalPositionAndRotation(p,q);
            }
            if (planted)
                foreach (var foot in feet) foot.Plant(contact,flight,a,b,t,frame,strideScale);
            // Lintel holds more of the existing travel fold at rest.
            // Keep the same export-checked gather limit on both levels.
            float gather=Mathf.Lerp(activity,.18f,damage);
            foreach(var skin in skins)
                if(skin.sharedMesh.blendShapeCount>0) skin.SetBlendShapeWeight(0,100*gather);
        }

        public void Dispose()
        {
            foreach(var skin in skins) if(skin) Object.Destroy(skin.sharedMesh);
            foreach(var m in materials) Object.Destroy(m);
            if(Root) Object.Destroy(Root.gameObject);
        }
    }
}
