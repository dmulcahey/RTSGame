#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;
using Mode = Crossing.ValleyComposite.Mode;

namespace Crossing.Editor
{
    public sealed class ValleyCompositeTests
    {
        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        // GPU controls render a bounded central strip at the production
        // pitch. Check the full landscape rectangle separately in Plan.
        private const int Width=1024, South=128;
        private static RidgeMap Chart(bool compact)
        {
            var survey=RidgeMap.Generate(68231,compact);
            Check(survey.Coast!.Cuts.Length>0 &&
                (survey.Width,survey.Height)==RidgeMap.SurveyDimensions(compact),"Unexpected survey.");
            return survey.WithSites(Array.Empty<RidgeSite>());
        }

        private static int Height(RidgeMap map) => South+(map.NorthEnd+RidgeMap.MaxStation)/500+16;
        private static Vector4 Extent(RidgeMap map,int width=Width) =>
            new Vector4(width*.5f,(Height(map)+RidgeCoast.Reach/500)*.5f,width*.25f,South*.5f);
        private static int Levels(int width,int height)
        {
            int count=1;
            for(int side=Math.Max(width,height);side>1;side/=2) count++;
            return count;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ResidentSuffixKeepsTheInlandRectangle()
        {
            // A third RGBA target used to live through every cold bake.
            // The needed D32S8 plane must cover both full-resolution outputs
            // even when only their mip suffix remains after the upload.
            var plan=new ValleyComposite.Plan(7168,2262,Vector4.one,1,Mode.Mip1);
            const GraphicsFormat format=GraphicsFormat.D32_SFloat_S8_UInt;
            Check(plan.DepthBytes(format)==7168L*2262*8,"Depth scratch accounting changed.");
            plan.CheckDepth(format,format,GraphicsFormat.None,plan.Width,plan.Height,1,1);
            void Refuse(GraphicsFormat actual,GraphicsFormat color,int width,int samples=1,int mips=1)
            {
                try { plan.CheckDepth(format,actual,color,width,plan.Height,samples,mips); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Redundant or mismatched ground attachment accepted.");
            }
            Refuse(format,GraphicsFormat.R8G8B8A8_UNorm,plan.Width);
            Refuse(GraphicsFormat.None,GraphicsFormat.None,plan.Width);
            Refuse(GraphicsFormat.D24_UNorm_S8_UInt,GraphicsFormat.None,plan.Width);
            Refuse(format,GraphicsFormat.None,plan.Columns);
            Refuse(format,GraphicsFormat.None,plan.Width,samples:2);
            Refuse(format,GraphicsFormat.None,plan.Width,mips:2);
            var candidate=new[]{"-valley-parcel-mip1"};
            Check(ValleyComposite.Select(Array.Empty<string>(),CopyTextureSupport.Basic)==Mode.Reference &&
                ValleyComposite.Select(candidate,CopyTextureSupport.None)==Mode.Reference &&
                ValleyComposite.Select(candidate,CopyTextureSupport.Basic)==Mode.Mip1 &&
                ValleyComposite.Select(new[]{"-valley-parcel-detail"},CopyTextureSupport.None)==Mode.Detail,
                "Unexpected baseline or unsupported copy policy.");
            foreach (bool compact in new[]{false,true})
            {
                var map=Chart(compact);
                Check(ValleyScene.SameSurvey(map,Chart(compact)) && !ValleyScene.SameSurvey(map,Chart(!compact))
                    && !ValleyScene.SameSurvey(map,map.Survey),"Survey reset or placement mode was lost.");
                // Round the survey and its 17 m shoulder to 64 m blocks on
                // either bank. No full-landscape textures are allocated here.
                int width=256*((map.Margin+17000+63999)/64000),height=Height(map);
                var extent=Extent(map,width);
                var full=new ValleyComposite.Plan(width,height,extent,height*.5f,Mode.Reference);
                var half=new ValleyComposite.Plan(width,height,extent,height*.5f,Mode.Mip1);
                int north=(map.NorthEnd+RidgeMap.MaxStation)/1000+8;
                Check(full.Area.Equals(half.Area) && half.Area.xMin==-width/4 && half.Area.yMin==-64 &&
                    half.Area.xMax==width/4 && half.Area.yMax==north && full.Pitch==.5f && half.Pitch==1 &&
                    half.Rows==height/2 && half.Columns==width/2,"Tidal apron or mip changed field registration.");
                Check(half.Area.Overlaps(new Rect(-90,100,80,100)) &&
                    half.Area.Overlaps(new Rect(-90,200,80,100)) &&
                    !half.Area.Overlaps(new Rect(-90,north,80,45)) &&
                    !half.Area.Overlaps(new Rect(width/4,100,80,100)),"Dropped a neighbor or admitted an exterior tile.");
                long bytes=0;
                for(int j=1;j<Levels(width,height);j++) bytes+=8L*Math.Max(1,width>>j)*Math.Max(1,height>>j);
                Check(half.PairBytes(half.FirstMip)==bytes && full.PairBytes(0)==bytes+8L*width*height,
                    "Incorrect non-power-of-two mip chain.");
            }
        }

        // Inspect the produced steel, not the travel solver. A bridge can
        // be entirely passable while a shoulder cuts through a real trunk.
        // Use the existing upstream checks so both widths and repair run.
        private static void CheckSteel(RidgeMap map,int slot,ValleyFall.Deck deck)
        {
            var span=map.Spans[slot];
            float lane=span.HalfWidth*.001f;
            // Minimum flare-to-tread gap on the occupied witness crossing.
            // An oversized steel shelf and a rail in the road must both fail.
            float standingEdge=(4055-361-3600)*.001f*(lane/3.6f);
            bool Outside(float edge)=>edge>=lane-.00025f && edge<lane+standingEdge;
            Check(!Outside(5.09f*lane/3.6f) && !Outside(lane-.01f),
                "The service shoulder or a narrowed running lane passed.");
            void Inspect(ValleyMesh source,bool moving)
            {
                float near=float.PositiveInfinity,far=0;
                int left=0,right=0;
                for(int i=0;i<source.VertexCount;i++)
                {
                    var p=source.BridgePoint(i);
                    Vector3 local=moving ? p : Quaternion.Inverse(deck.Rotation)*(p-deck.Origin);
                    float across=moving ? local.z*deck.Width : local.z;
                    float elevation=local.y;
                    far=Mathf.Max(far,Mathf.Abs(across));
                    if(elevation<=.10f) continue;
                    near=Mathf.Min(near,Mathf.Abs(across));
                    if(across<0) left++; else right++;
                }
                if(!moving && deck.Extension==0 && left==0 && right==0)
                {
                    Check(source.VertexCount>0 && Outside(far),"Missing short-span bearing.");
                    return;
                }
                Check(left>0 && right>0 && Outside(near) && Outside(far),
                    $"Tidal steel enters the lane or the live flare: {near}..{far} for {lane}.");
            }
            Inspect(ValleyWorks.Span(ValleyCollapse.Sections/2,true,true),true);
            Inspect(ValleyWorks.Tributary(map,span),false);
            foreach(int end in new[]{-1,0,1})
            {
                float tip=ValleyWorks.RailContact(true,1,end,1).z*deck.Width;
                float other=ValleyWorks.RailContact(false,1,end,1).z*deck.Width;
                Check(Outside(tip) && !Outside(other),"A rail burst missed the tidal fitting.");
            }
            // Opposite banks must turn outward; a distant tree and an
            // already outward leader must retain their existing bearings.
            var lateral=deck.Rotation*Vector3.forward;
            foreach(int sign in new[]{-1,1})
            {
                var outside=lateral*sign;
                var away=Vector3.up+outside*.4f;
                var into=Vector3.up-outside*.4f;
                Vector3 Leader(Vector3 original,int distance)
                {
                    var p=deck.Origin+outside*((span.HalfWidth+distance)*.001f);
                    return RidgeGrove.TidalLeader(map,RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                        map.MainY-Mathf.RoundToInt(p.z*1000),3474,original);
                }
                var turned=Leader(into,455);
                Check(Vector3.Dot(turned,outside)>0 && turned.y==into.y &&
                    Leader(away,455)==away && Leader(into,4455)==into,
                    "Lost the bank, turned into traffic or changed unrelated woodland.");
            }
        }

        // A failed crossing has two usable arms but no road through the
        // gap. Exercise the same survey as the tile seam check before any
        // upload, including a raised replacement leaf from either bank.
        private static void CheckSurveyedSpan(RidgeMap map,int slot)
        {
            int x=map.SpanX(slot), y=map.SpanY(slot);
            var cut=map.WithPassages(map.OpenMask.Without(slot));
            var deck=ValleyFall.Deck.Survey(map,slot,default,map.LaneClearance(slot));
            CheckSteel(map,slot,deck);
            Check(map.TidalSupport(x,y,out int height) && !cut.TidalSupport(x,y,out _) &&
                  Mathf.Abs(deck.Origin.y-height*.001f)<.0011f,"Lost the public opening or retained phantom support.");
            int arms=0;
            foreach(var arm in cut.TidalSpans)
            {
                if(cut.DeckSection(arm)!=slot) continue;
                arms++;
                // Staging a second mesh for a surviving arm would draw
                // duplicate panels and fight the animated repair.
                try { ValleyWorks.Tributary(cut,arm); }
                catch(ArgumentException) { continue; }
                throw new InvalidOperationException("A partial deck was accepted as an independent bridge.");
            }
            Check(arms==2,"A breach should leave both approach decks.");
            foreach(int bank in new[]{-1,1})
            {
                float hinge=bank*deck.Gap;
                var turn=new Quaternion(0,0,-bank*.5f,Mathf.Sqrt(.75f));
                var raised=deck.Seat(Vector3.zero,turn,hinge);
                var pivot=raised.position+raised.rotation*(Vector3.right*(hinge*deck.Length));
                var fixedEdge=deck.Place(new Pose(Vector3.right*hinge,Quaternion.identity)).position;
                Check((pivot-fixedEdge).sqrMagnitude<.000001f,"Replacement is detached from the surviving span.");
                var end=map.BridgeAnchor(slot,bank<0 ? 0 : 1);
                int j=bank<0 ? 0 : ValleyCollapse.Sections-1;
                var centre=deck.Seat(ValleyCollapse.Center(j),Quaternion.identity,0).position;
                float edge=deck.ScaleAt(j).x*(ValleyCollapse.HalfSteel/ValleyCollapse.Sections+deck.Extension);
                var p=centre+deck.Rotation*Vector3.right*(bank*edge);
                var expected=RidgeField.SpanPoint(map,slot,end.X,end.Y);
                Check((p-expected).sqrMagnitude<.000002f && cut.TidalSupport(end.X,end.Y,out _),
                    "Approach missed its surveyed bearing or disappeared on failure.");
            }
        }

        private static IEnumerable<Mesh> Shelf(RidgeMap map,List<Object> owned)
        {
            foreach (var tile in ValleyTerrain.Hinterland(map).Skip(1).Take(2))
            {
                var mesh=tile.Stone.Bake(tile.Name,true);
                owned.Add(mesh);
                yield return mesh;
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void AdjacentTilesShareTheSurveySeam()
        {
            foreach (bool compact in new[]{false,true})
            {
                var map=Chart(compact);
                var owned=new List<Object>();
                try
                {
                    for(int slot=0;slot<map.PublicCount;slot++) CheckSurveyedSpan(map,slot);
                    Check(!map.PublicSpan(-1) && !map.PublicSpan(map.PublicCount),
                        "Public steel includes a private permit or a missing deck.");
                    var tiles=Shelf(map,owned).ToArray();
                    (Vector3,Vector3,Vector4)[] Edge(Mesh mesh)
                    {
                        var points=mesh.vertices;
                        var normals=mesh.normals;
                        var survey=new List<Vector4>();
                        mesh.GetUVs(0,survey);
                        return Enumerable.Range(0,points.Length).Where(i=>survey[i].w==-2 &&
                            points[i].z==200 && points[i].x>=-84 && points[i].x<=-50)
                            .Select(i=>(points[i],normals[i],survey[i])).ToArray();
                    }
                    var seam=Edge(tiles[0]);
                    Check(seam.Length>=10 && seam.SequenceEqual(Edge(tiles[1])),
                        $"Changed shelf geometry, normals or material coordinates for {map.Code}.");
                }
                finally { foreach (var asset in owned) Object.DestroyImmediate(asset); }
            }
        }

        private static byte[] Read(RenderTexture texture,int mip)
        {
            // Compare the native linear bytes. Both supported layouts put
            // coverage last. Avoid a conversion dispatch on each mip.
            Check(texture.graphicsFormat==GraphicsFormat.R8G8B8A8_UNorm ||
                texture.graphicsFormat==GraphicsFormat.B8G8R8A8_UNorm,$"Unexpected ground format {texture.graphicsFormat}.");
            var request=AsyncGPUReadback.Request(texture,mip);
            request.WaitForCompletion();
            int w=Math.Max(1,texture.width>>mip), h=Math.Max(1,texture.height>>mip);
            Check(!request.hasError && request.width==w && request.height==h && request.layerDataSize==w*h*4,
                $"Ground {texture.name} mip {mip} expected {w}x{h}, received {request.width}x{request.height} " +
                $"bytes={request.layerDataSize} error={request.hasError}.");
            return request.GetData<byte>().ToArray();
        }

        // An independent immediate draw uses its own depth attachment.
        // Compare the entire coverage mask before checking the mip suffix.
        private static byte[] ReferenceCoverage(RidgeMap map,Material stone,int pass,List<(MeshCollider,Rect)> ridges)
        {
            var prior=RenderTexture.active;
            var tint=RenderTexture.GetTemporary(Width,Height(map),24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var relief=RenderTexture.GetTemporary(Width,Height(map),0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            try
            {
                Graphics.SetRenderTarget(new[]{tint.colorBuffer,relief.colorBuffer},tint.depthBuffer);
                GL.Viewport(new Rect(0,0,tint.width,tint.height));
                GL.Clear(true,true,Color.clear);
                Check(stone.SetPass(pass),"Cannot apply the immediate ground pass.");
                foreach (var (tile,_) in ridges)
                    Graphics.DrawMeshNow(tile.sharedMesh,Matrix4x4.identity,0);
                RenderTexture.active=prior;
                var data=Read(tint,0);
                byte Alpha(int x,int y) => data[4*(y*Width+x)+3];
                Check(Alpha(400,527)==255 && Alpha(400,528)==255 && Alpha(512,528)==0 && Alpha(0,0)==0,
                    $"Empty, shifted or unmasked immediate survey for {map.Code}.");
                return data;
            }
            finally
            {
                RenderTexture.active=prior;
                RenderTexture.ReleaseTemporary(relief);
                RenderTexture.ReleaseTemporary(tint);
            }
        }

        // A batch executeMethod can run before the first camera. Let the
        // configured pipeline initialize its own render state, without a
        // scene draw or a display. The caller owns the offscreen target.
        internal static void RenderEmptyTarget(RenderTexture target)
        {
            Check(target!=null && (target.IsCreated() || target.Create()),"A live offscreen target is required.");
            // URP writes its sample count back to QualitySettings on the
            // first render. A stale preset dirties an otherwise sealed import.
            // Unity stores disabled MSAA as zero, URP as one sample.
            int samples=QualitySettings.antiAliasing;
            Check(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline &&
                Math.Max(1,samples)==pipeline.msaaSampleCount,
                "Quality preset and active URP asset disagree about MSAA before the first draw.");
            var previous=RenderTexture.active;
            bool srgb=GL.sRGBWrite;
            bool asynchronous=UnityEditor.ShaderUtil.allowAsyncCompilation;
            var host=new GameObject("Offscreen pipeline control");
            try
            {
                UnityEditor.ShaderUtil.allowAsyncCompilation=false;
                var lens=host.AddComponent<Camera>();
                lens.enabled=false;
                lens.cullingMask=0;
                lens.clearFlags=CameraClearFlags.SolidColor;
                lens.backgroundColor=Color.clear;
                lens.targetTexture=target;
                lens.Render();
                lens.targetTexture=null;
                Check(QualitySettings.antiAliasing==samples,"Offscreen render changed the quality preset.");
            }
            finally
            {
                Object.DestroyImmediate(host);
                RenderTexture.active=previous;
                GL.sRGBWrite=srgb;
                UnityEditor.ShaderUtil.allowAsyncCompilation=asynchronous;
            }
        }

        // Offscreen graphics test. Compare every channel of every retained
        // mip, including zero coverage and the seam between real shelf tiles.
        // Invoke separately with -batchmode -force-metal -executeMethod.
        // The normal EditMode launcher uses a null graphics device.
        public static void VerifyGraphics()
        {
            Check(SystemInfo.supportsAsyncGPUReadback && SystemInfo.supportedRenderTargetCount>=2 &&
                (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic)!=0,"Graphics test requires MRT, copy and readback.");
            bool bc7=SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_BC7_UNorm,GraphicsFormatUsage.Render);
            Debug.Log($"Ground BC7 render support={bc7}, mip streaming={QualitySettings.streamingMipmapsActive}");
            foreach (bool compact in new[]{false,true})
            {
                var map=Chart(compact);
                var owned=new List<Object>();
                var previous=RenderTexture.active;
                bool srgb=GL.sRGBWrite;
                bool asynchronous=UnityEditor.ShaderUtil.allowAsyncCompilation;
                try
                {
                    UnityEditor.ShaderUtil.allowAsyncCompilation=false;
                    var target=new RenderTexture(Width,Height(map),24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                    owned.Add(target);
                    Check(target.Create(),"Cannot create the offscreen survey target.");
                    RenderEmptyTarget(target);
                    RenderTexture.active=target;
                    GL.Viewport(new Rect(0,0,target.width,target.height));
                    GL.sRGBWrite=false;
                    var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
                    owned.Add(stone);
                    stone.SetFloat("_Surface",1);
                    stone.SetFloat("_FlushDeck",1);
                    stone.SetVector("_RouteExtent",Extent(map));
                    stone.SetVector("_LandscapeRim",new Vector4(ValleyTerrain.FlankLimit(map)*.001f,-ValleyTerrain.DivideReach,
                        map.LandMargin*.001f,(map.MainY-map.ShelfTop)*.001f));
                    foreach (var (slot,scan) in new[]{("Stone","rock_face_03"),("Soil","rocky_terrain_02"),("Asphalt","worn_asphalt")})
                        foreach (var (channel,suffix) in new[]{("","Diffuse"),("Bump","nor_gl"),("Rough","Rough")})
                        {
                            var texture=Resources.Load<Texture2D>("Valley/"+scan+"_"+suffix);
                            Check(texture!=null,"Missing ground scan "+scan+"_"+suffix);
                            stone.SetTexture("_"+slot+channel,texture);
                            if (!compact) Debug.Log($"Ground {slot}{channel} {texture!.graphicsFormat} " +
                                $"mips={texture.mipmapCount} streaming={texture.streamingMipmaps}");
                        }
                    stone.SetTexture("_Canopy",Resources.Load<Texture2D>("Valley/Canopy"));
                    stone.SetFloat("_CanopyMix",1);
                    // Supply a neutral border while retaining the current
                    // public drainage, parcels, groves and field channels.
                    var verge=new Texture2D(4,4,TextureFormat.RGBA32,true,true)
                        { wrapMode=TextureWrapMode.Clamp, filterMode=FilterMode.Trilinear };
                    owned.Add(verge);
                    verge.SetPixels32(new Color32[16]);
                    verge.Apply(true,false);
                    stone.SetTexture("_Verge",verge);
                    Texture2D? parcels=null, soil=null;
                    var habitat=ValleyTerrain.BindParcels(map,Width,Height(map),South,stone,ref parcels,ref soil,owned);
                    float roots=habitat.Growth(map.Dress(0),-56,200);
                    var ridges=new List<(MeshCollider,Rect)>();
                    foreach (var mesh in Shelf(map,owned))
                    {
                        var go=new GameObject(mesh.name);
                        owned.Add(go);
                        var collider=go.AddComponent<MeshCollider>();
                        collider.sharedMesh=mesh;
                        var b=mesh.bounds;
                        var tags=new List<Vector4>();
                        mesh.GetUVs(0,tags);
                        var points=mesh.vertices;
                        int valid=0;
                        for (int j=0;j<points.Length;j++)
                        {
                            var p=points[j];
                            if (p.z!=200 || p.x< -60 || p.x> -50) continue;
                            float margin=Mathf.Max(Mathf.Abs(p.x)-map.LandMargin*.001f,
                                Mathf.Min(Mathf.Abs(p.z-13)-69,(tags[j].w+1.5f)*20));
                            if (tags[j].w==-2 && margin<0) valid++;
                        }
                        Debug.Log($"Survey tile {mesh.name} {b} indices={mesh.GetIndexCount(0)} eligible={valid}");
                        Check(valid>=3 && mesh.GetIndexCount(0)>0,"No eligible seam geometry in "+mesh.name);
                        ridges.Add((collider,Rect.MinMaxRect(b.min.x,b.min.z,b.max.x,b.max.z)));
                    }
                    RenderTexture? tint=null, relief=null;
                    void Compose(Mode mode) => ValleyComposite.Compose(mode,stone,parcels,soil,ridges,owned,ref tint,ref relief);
                    void Detached(string stage) => Check(stone.GetFloat("_ParcelLod")==0 &&
                        stone.GetTexture("_ParcelTint")==null && stone.GetTexture("_ParcelRelief")==null &&
                        (tint==null || !tint.IsCreated()) && (relief==null || !relief.IsCreated()),
                        $"Ground survey still bound or allocated after {stage}.");
                    Compose(Mode.Detail);
                    Detached("inactive startup");
                    Check(tint==null && relief==null,"An inactive survey acquired resident targets.");
                    // In the Editor the survey pass may still be queued
                    // when the one-shot public survey is submitted.
                    int pass=stone.FindPass("ParcelSurvey");
                    Check(pass>=0,"Missing ParcelSurvey pass.");
                    bool ready=UnityEditor.ShaderUtil.IsPassCompiled(stone,pass);
                    UnityEditor.ShaderUtil.CompilePass(stone,pass,true);
                    Check(!UnityEditor.ShaderUtil.ShaderHasError(stone.shader) &&
                        (UnityEditor.ShaderUtil.IsPassCompiled(stone,pass) || !UnityEditor.ShaderUtil.allowAsyncCompilation),
                        "ParcelSurvey failed to compile.");
                    var extent=stone.GetVector("_RouteExtent");
                    var depth=stone.GetFloat("_ParcelDepth");
                    Check(extent==Extent(map) && depth==Height(map)*.5f && stone.GetFloat("_Cultivated")==1,"Wrong field projection.");
                    Debug.Log($"Survey {map.Code} pipeline={RenderPipelineManager.currentPipeline?.GetType().Name} " +
                        $"supported={stone.shader.isSupported} enabled={stone.GetShaderPassEnabled("CrossingParcelSurvey")} " +
                        $"extent={extent} depth={depth} rim={stone.GetVector("_LandscapeRim")}");
                    // The unscaled immediate path is the reference. A first
                    // survey can run before any camera or after a scaled one.
                    // Neither input may change a texel or lose the viewer bias.
                    int bias=Shader.PropertyToID("_GlobalMipBias");
                    var priorBias=Shader.GetGlobalVector(bias);
                    void FromViewer(Mode mode,Vector4 value)
                    {
                        try
                        {
                            Shader.SetGlobalVector(bias,value);
                            Compose(mode);
                            Check(Shader.GetGlobalVector(bias).Equals(value),"Survey overwrote the viewer mip bias.");
                        }
                        finally { Shader.SetGlobalVector(bias,priorBias); }
                    }
                    byte[] control;
                    try
                    {
                        Shader.SetGlobalVector(bias,new Vector4(0,1,0,0));
                        control=ReferenceCoverage(map,stone,pass,ridges);
                    }
                    finally { Shader.SetGlobalVector(bias,priorBias); }
                    FromViewer(Mode.Reference,Vector4.zero);
                    Check(stone.GetFloat("_ParcelLod")==.5f && tint!.mipmapCount==Levels(Width,Height(map)),"Missing native survey.");
                    Check(tint!.depth==0 && relief!.depth==0,"Resident survey retained a depth attachment.");
                    var drawn=Read(tint!,0);
                    int covered=0;
                    for (int i=3;i<control.Length;i+=4)
                    {
                        if (control[i]!=drawn[i])
                            throw new InvalidOperationException($"Coverage {map.Code} at ({i/4%Width},{i/4/Width}) " +
                                $"expected {control[i]} actual {drawn[i]}.");
                        if (drawn[i]==255) covered++;
                    }
                    Debug.Log($"Ground {map.Code} immediate and command masks match, covered={covered}");
                    Check(drawn.SequenceEqual(control),"First survey inherited an uninitialized camera mip bias.");
                    var source=Enumerable.Range(1,Levels(Width,Height(map))-1).Select(m=>(color:Read(tint!,m),slope:Read(relief!,m))).ToArray();
                    byte Coverage(int x,int z) => source[0].color[(z*512+x)*4+3];
                    Debug.Log($"Ground {map.Code} pass={pass} precompiled={ready} format={tint!.graphicsFormat} " +
                        $"uvTop={SystemInfo.graphicsUVStartsAtTop} seam={Coverage(200,263)}/{Coverage(200,264)} " +
                        $"river={Coverage(256,264)} exterior={Coverage(0,0)}");
                    if (Coverage(200,263)!=255 || Coverage(200,264)!=255 || Coverage(256,264)!=0 || Coverage(0,0)!=0)
                    {
                        // A reflected row is diagnostic only. Registration
                        // must match the physical field and the shader UVs.
                        string BoundsOf(byte[] pixels,int w,int h)
                        {
                            int x0=w,y0=h,x1=-1,y1=-1,nonzero=0;
                            for (int i=0;i<w*h;i++)
                            {
                                if (pixels[4*i+3]==0) continue;
                                nonzero++;
                                x0=Math.Min(x0,i%w); y0=Math.Min(y0,i/w);
                                x1=Math.Max(x1,i%w); y1=Math.Max(y1,i/w);
                            }
                            return $"{nonzero} [{x0},{y0}..{x1},{y1}]";
                        }
                        throw new InvalidOperationException($"Missing shelf seam or unmasked river. {map.Code} " +
                            $"mip0={BoundsOf(Read(tint!,0),Width,Height(map))} mip1={BoundsOf(source[0].color,Width/2,Height(map)/2)} " +
                            $"opposite rows={Coverage(200,Height(map)/2-264)}/{Coverage(200,Height(map)/2-265)} " +
                            $"tiles={ridges[0].Item2},{ridges[1].Item2}");
                    }

                    // An observed footing or viewer wear must not enter
                    // the cached public pair, even on a fresh bake.
                    stone.SetTexture("_WearCells",Texture2D.whiteTexture);
                    stone.SetTexture("_WearPatches",Texture2D.whiteTexture);
                    stone.SetVector("_WearGrid",new Vector4(-64,196,.125f,16));
                    var foundation=new Texture2D(1,3,TextureFormat.RGBAFloat,false,true);
                    owned.Add(foundation);
                    foundation.SetPixel(0,0,new Color(-56,200,1,0));
                    foundation.SetPixel(0,1,new Color(4,3,-10,1));
                    foundation.SetPixel(0,2,new Color(1,0,0,0));
                    foundation.Apply(false,false);
                    stone.SetTexture("_FootingCuts",foundation);
                    stone.SetVector("_FootingGrid",new Vector4(-64,196,.0625f,1));
                    stone.SetVector("_FootingShape",new Vector4(4,3,0,0));
                    int count=owned.Count;
                    for (int repeat=0;repeat<2;repeat++)
                    {
                        FromViewer(Mode.Mip1,repeat==0 ? new Vector4(-1,.5f,0,0) : new Vector4(1,2,0,0));
                        Check(owned.Count==count && stone.GetFloat("_ParcelLod")==1 &&
                            tint!.width==Width/2 && tint.height==Height(map)/2 && tint.mipmapCount==source.Length &&
                            relief!.mipmapCount==source.Length && tint.depth==0 && relief.depth==0,
                            "Unexpected resident resources, persistent depth or wrong pitch.");
                        for (int m=0;m<source.Length;m++)
                        {
                            void Match(RenderTexture target,byte[] reference)
                            {
                                var data=Read(target,m);
                                if (reference.SequenceEqual(data)) return;
                                int i=0;
                                while (i<data.Length && i<reference.Length && reference[i]==data[i]) i++;
                                throw new InvalidOperationException($"Ground {map.Code} {target.name} mip {m} " +
                                    $"first difference byte {i}, expected length {reference.Length}, observed {data.Length}.");
                            }
                            Match(tint!,source[m].color);
                            Match(relief!,source[m].slope);
                        }
                        Compose(Mode.Detail);
                        Detached("detail fallback");
                    }
                    Compose(Mode.Reference);
                    var nativeTint=tint;
                    var nativeRelief=relief;
                    ValleyComposite.Compose(Mode.Reference,stone,null,soil,ridges,owned,ref tint,ref relief);
                    Detached("missing survey source");
                    Compose(Mode.Reference);
                    Check(stone.GetFloat("_ParcelLod")==.5f && owned.Count==count &&
                        tint==nativeTint && relief==nativeRelief && stone.GetTexture("_ParcelTint")==tint &&
                        stone.GetTexture("_ParcelRelief")==relief &&
                        source[0].color.SequenceEqual(Read(tint!,1)) && source[0].slope.SequenceEqual(Read(relief!,1)),
                        "Failed to restore the native pair.");
                    Check(roots==habitat.Growth(map.Dress(0),-56,200) && stone.GetTexture("_Habitat")==soil &&
                        stone.GetTexture("_Parcels")==parcels,"Replaced or changed the source habitat.");
                    ValleyComposite.Release(stone,tint,relief);
                    Detached("scene unload");
                    Debug.Log($"PASS ground {map.Code} public strip at native pitch and all {source.Length} retained mip pairs");
                }
                finally
                {
                    RenderTexture.active=previous;
                    GL.sRGBWrite=srgb;
                    UnityEditor.ShaderUtil.allowAsyncCompilation=asynchronous;
                    for (int j=owned.Count-1;j>=0;j--) Object.DestroyImmediate(owned[j]);
                }
            }
        }
    }
}
