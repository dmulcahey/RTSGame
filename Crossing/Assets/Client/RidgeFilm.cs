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
        private readonly List<(Transform Bone, UnityEngine.Pose[] Keys, string Part)> motion = new();
        private readonly int poses;
        private readonly float stride;
        private float presentationScale = 1f;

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
                // Tag the pierced plate independently of its shared cobalt rim.
                float phase=i==fretBone ? -2f : label=="shuttle/April / Polished recess" ? -1f : Mathf.Repeat(i*.381966f,1f);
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
                motion.Add((bone,keys,label));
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

        // Scale the whole planted rig once per transition. The root carries
        // both skins, their bones and the shadows into the mirrored view too.
        internal void SetLintelGameplay(bool playing)
        {
            float scale=playing ? LintelGameScale : 1f;
            if (presentationScale==scale) return;
            presentationScale=scale;
            Root.localScale=Vector3.one*scale;
        }

        // Convert distance to the exported gait's metres so each planted
        // foot travels with the ground. Stop on the nearest half cycle.
        internal float LintelTravel(float previous,float travel,bool moving,float dt)
        {
            if (moving) return travel/presentationScale;
            float half=stride*.5f;
            return Mathf.MoveTowards(previous,Mathf.Round(previous/half)*half,half*4f*dt);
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
        public void Pose(float distanceMetres,float activity,float damage=0f)
        {
            float cycle=poses>1 ? Mathf.Repeat(distanceMetres/stride,1)*poses : 0;
            int a=(int)cycle%poses,b=(a+1)%poses;
            float t=cycle-Mathf.Floor(cycle);
            activity=Mathf.Clamp01(activity);
            damage=Mathf.Clamp01(damage);
            // April draws in the tray and steadies the complete swivel
            // within its original 55 mm travel and five-degree yaw.
            float extension=activity*(1f-.65f*damage);
            float swivel=Mathf.Lerp(activity,.5f,damage);
            foreach(var (bone,keys,part) in motion)
            {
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
