#nullable enable
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // Watch camera geometry. Public surveys retain the exact upload identity.
        // Ordinary views count the live bank and every eligible renderer. Direct
        // Graphics submissions and surface lifetimes have separate owners.
        internal static class LandscapeEnvelope
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // A landscape study owns a dedicated batch process. Ordinary
            // recorded matches never enter the empty-survey capture path.
            internal static bool Active { get; private set; }
            internal static void Arm()
            {
                if(Active || !Application.isBatchMode || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Metal)
                    throw new InvalidOperationException("Invalid or repeated landscape admission.");
                Submissions.RequireDevice();
                Active=true;
            }
#endif
            // Capacity allows art edits without padding meshes. Baseline 14.54M bank,
            // 5.82M dry, 4.16M inland, plus one inland allocation tier for fracture.
            // Count every active LOD and each repeated material, with no occlusion
            // or backface discount. Screen-space effects aren't mesh submissions.
            internal const int InlandPages=128;
            // The dry picker is uploaded separately AND appended to the bank.
            // A 24-bit split is not a device limit. Keep both original totals,
            // the inland pages and the independent parcel bake ceiling.
            private const long BakeIndices=(1L<<24)-1,InlandIndices=InlandPages*ushort.MaxValue;
            private const long UploadIndices=DryIndices+BakeIndices,DrawIndices=BakeIndices+InlandIndices;
            private const int VertexBytes=44; // ValleyMesh.SurfaceVertex, verified again on the actual mesh.
            private const string Bank="Tidal approaches and waterline strata";
            private const string Stone="Inland stone ";
            // ValleyScene.Lamp: transfer, two sets of inspection/tower/pier,
            // and one shadowed pendant per market. The fracture point uses six
            // faces even at zero intensity. Do not infer this from the per-object
            // additional-light limit. URP allocates one slice per spot.
            private const int Spots=1+2*3+RidgeMap.Banks,Points=1,Cascades=4;
            private const int CubeFaces=6;
            private const int LocalSlices=Spots+CubeFaces*Points;

            // One bounded preview bake. Bind both uploaded textures to the
            // measured survey family before admitting a draw. Changing an
            // atlas size requires checking the two chains and temporary pair
            // together. A valid smaller atlas must never be a wide fallback.
            private const int Wide=7168,Narrow=6144,GroundHeight=2262,DryIndices=(1<<23)-2;
            private static int producedColumns;
            private static int Columns((int Width,int Height) survey) =>
                survey==RidgeMap.SurveyDimensions(false) ? Wide :
                survey==RidgeMap.SurveyDimensions(true) ? Narrow :
                throw new InvalidOperationException("Unmeasured landscape survey extent.");
            private static bool Shape(int width,int height,int required) =>
                (required==Wide || required==Narrow) && width==required && height==GroundHeight;
            private static bool Admitted(long count,long maximum) =>
                count>0 && count%3==0 && count<=maximum;
            // Remember upload identities without retaining native survey owners.
            private static EntityId picker,shore,groundMaterial;
            private static EntityId tintId,reliefId;
            private static bool boundPair;

            internal static void Pair(Material stone,RenderTexture? tint,RenderTexture? relief)
            {
                if(!stone || !stone.GetEntityId().Equals(groundMaterial)) return;
                boundPair=tint!=null && relief!=null;
                if(!boundPair) return;
                tintId=tint!.GetEntityId();
                reliefId=relief!.GetEntityId();
            }

            private static void CheckPair(int expected,int actual,bool bound,bool attached,bool same)
            {
                if(expected!=actual || bound!=attached || bound && !same)
                    throw new InvalidOperationException("Wrong survey or mismatched public ground textures.");
            }
            private static readonly EntityId[] uploaded=new EntityId[InlandPages];
            private static long producedInland;
            private static TerrainBuffer producedDry,producedBank,viewerBank;
            private static EntityId viewerShore;
            private static int producedPages;
            private static void BoundIdentity(long expected,long measured,int parts)
            {
                if(expected<=0 || measured!=expected || parts!=1)
                    throw new InvalidOperationException($"Incomplete survey upload {measured}/{expected} in {parts} parts.");
            }
            internal readonly struct TerrainBuffer
            {
                internal readonly int Vertices,Elements;
                internal int Width => Vertices>ushort.MaxValue ? sizeof(int) : sizeof(ushort);
                internal long Bytes => (long)Vertices*VertexBytes+(long)Elements*Width;

                internal TerrainBuffer(ValleyMesh source)
                    : this(source.VertexCount,source.IndexCount,ValleyMesh.SurveyBufferLimit) { }
                internal TerrainBuffer(int vertices,int elements,long limit)
                {
                    if(!ValleyMesh.FitsTerrainBuffers(vertices,elements,limit))
                        throw new InvalidOperationException($"Terrain buffer refused {vertices} vertices, {elements} indices, limit={limit}.");
                    Vertices=vertices; Elements=elements;
                }
                internal void Check(Mesh mesh)
                {
                    if(!mesh || mesh.vertexCount!=Vertices || mesh.vertexBufferCount!=1 ||
                       mesh.GetVertexBufferStride(0)!=VertexBytes ||
                       mesh.indexFormat!=(Width==sizeof(int) ? IndexFormat.UInt32 : IndexFormat.UInt16) ||
                       mesh.subMeshCount!=1 || mesh.GetTopology(0)!=MeshTopology.Triangles ||
                       mesh.GetIndexStart(0)!=0 || mesh.GetBaseVertex(0)!=0)
                        throw new InvalidOperationException("Unexpected uploaded terrain layout.");
                    BoundIdentity(Elements,mesh.GetIndexCount(0),mesh.subMeshCount);
                }
            }

            internal static TerrainBuffer BeforePage(int ordinal,ValleyMesh page)
            {
                if(ordinal==1) { producedInland=0; producedPages=0; }
                int count=page.IndexCount;
                if(ordinal!=producedPages+1 || ordinal>InlandPages || count!=page.VertexCount || count>ushort.MaxValue ||
                   count%3!=0 || producedInland!=(long)(ordinal-1)*ushort.MaxValue)
                    throw new InvalidOperationException($"Unexpected stone page {ordinal} of {count} indices.");
                return new TerrainBuffer(page);
            }
            internal static void Page(TerrainBuffer page,Mesh mesh)
            {
                page.Check(mesh);
                uploaded[producedPages++]=mesh.GetEntityId();
                producedInland=checked(producedInland+page.Elements);
            }
            private static void CheckAllocation(TerrainBuffer dry,TerrainBuffer bank,long inland,int pages)
            {
                CheckSource(bank.Elements,inland,pages);
                // Upper bound before pooling was one unique vertex per index.
                // Inland pages always have an equal number of 16-bit elements.
                const int large=VertexBytes+sizeof(int),small=VertexBytes+sizeof(ushort);
                if(!Admitted(dry.Elements,DryIndices) || bank.Elements<=dry.Elements ||
                   (long)dry.Elements+bank.Elements>UploadIndices ||
                   dry.Bytes+bank.Bytes>UploadIndices*large ||
                   bank.Bytes+inland*small>BakeIndices*large+InlandIndices*small)
                    throw new InvalidOperationException($"Unexpected terrain allocation dry={dry.Elements} bank={bank.Elements} inland={inland}.");
            }
            internal static (TerrainBuffer Dry,TerrainBuffer Bank) BeforeBake(ValleyMesh.TidalBank source,int pages)
            {
                var dry=new TerrainBuffer(source.Ground);
                var bank=new TerrainBuffer(source.Surface);
                if(pages!=producedPages) throw new InvalidOperationException("Missing current inland pages.");
                CheckAllocation(dry,bank,producedInland,pages);
                return (dry,bank);
            }
            internal static void Built(RidgeMap map,(TerrainBuffer Dry,TerrainBuffer Bank) source,
                Mesh ground,Mesh visual,Material stone)
            {
                source.Dry.Check(ground);
                source.Bank.Check(visual);
                producedColumns=Columns((map.Width,map.Height));
                picker=ground.GetEntityId();shore=visual.GetEntityId();
                groundMaterial=stone.GetEntityId();
                boundPair=false;
                producedDry=source.Dry;producedBank=source.Bank;
                viewerBank=producedBank;viewerShore=shore;
                Receipt("SOURCE",producedBank);
            }
            private static void Receipt(string stage,TerrainBuffer bank) =>
                Debug.Log($"LANDSCAPE {stage} dry={producedDry.Elements} bank={bank.Elements} inland={producedInland} pages={producedPages} "+
                    $"dryVertices={producedDry.Vertices} bankVertices={bank.Vertices} stride={VertexBytes} dryWidth={producedDry.Width} bankWidth={bank.Width} "+
                    $"uploadBytes={producedDry.Bytes+bank.Bytes} limit={ValleyMesh.SurveyBufferLimit}");

            internal static TerrainBuffer BeforeApron(Mesh ground,Mesh original,Mesh current,ValleyMesh? clipped)
            {
                if(!ground.GetEntityId().Equals(picker) || !original.GetEntityId().Equals(shore) ||
                   !current.GetEntityId().Equals(viewerShore))
                    throw new InvalidOperationException("Stale survey before apron change.");
                producedDry.Check(ground);
                producedBank.Check(original);
                viewerBank.Check(current);
                var next=clipped==null ? producedBank : new TerrainBuffer(clipped);
                CheckAllocation(producedDry,next,producedInland,producedPages);
                return next;
            }
            internal static void BindApron(MeshFilter owner,Mesh mesh,TerrainBuffer next)
            {
                next.Check(mesh);
                owner.sharedMesh=mesh;
                viewerBank=next; viewerShore=mesh.GetEntityId();
                Receipt("APRON",next);
            }
            private static void GroundBounds(ValleyComposite.Plan plan,long dry,long total,int columns)
            {
                if(plan.FirstMip!=0 || !Shape(plan.Width,plan.Height,columns) ||
                   !Admitted(dry,DryIndices) || total<=dry || total>BakeIndices || total%3!=0)
                    throw new InvalidOperationException($"Unexpected landscape ground {plan.Width}x{plan.Height} mip={plan.FirstMip} dry={dry} total={total}.");
            }

            internal static void Ground(ValleyComposite.Plan plan,List<(MeshCollider surface,Rect area)> ridges)
            {
                long dry=0,total=0;
                int draws=0;
                foreach(var tile in ridges)
                {
                    if(!tile.area.Overlaps(plan.Area)) continue;
                    var mesh=tile.surface.sharedMesh;
                    if(!mesh || mesh.subMeshCount<1 || mesh.GetTopology(0)!=MeshTopology.Triangles)
                        throw new InvalidOperationException("Uncounted landscape ground mesh.");
                    uint indices=mesh.GetIndexCount(0);
                    if(indices%3!=0) throw new InvalidOperationException("Incomplete landscape ground triangles.");
                    total=checked(total+indices);
                    if(mesh.name=="Tidal approaches")
                    {
                        if(!mesh.GetEntityId().Equals(picker) || dry!=0) throw new InvalidOperationException("Duplicate or stale terrain picker.");
                        producedDry.Check(mesh);
                        dry=indices;
                    }
                    draws++;
                }
                GroundBounds(plan,dry,total,producedColumns);
                long pair=plan.PairBytes(0);
                // Logical Metal bytes only, excluding alignment and padding.
                long temporary=plan.DepthBytes(UnityEngine.Experimental.Rendering.GraphicsFormat.D32_SFloat_S8_UInt);
                Debug.Log($"LANDSCAPE GROUND draws={draws} triangles={total/3} pairBytes={pair} expectedTempBytes={temporary} size={plan.Width}x{plan.Height}");
            }

            private static int GroundColumns(Vector4 extent,float parcelDepth)
            {
                const float pitch=ValleyTerrain.ParcelPitch;
                int columns=extent.x==Wide*pitch ? Wide : extent.x==Narrow*pitch ? Narrow : 0;
                if(columns==0 || parcelDepth!=GroundHeight*pitch ||
                   extent.y!=ValleyTerrain.SurveyRows(GroundHeight)*pitch)
                    throw new InvalidOperationException($"Unmeasured ground footprint {extent.x} × {extent.y} m, land depth {parcelDepth} m.");
                return columns;
            }

            private static (int Columns,Texture? Tint,Texture? Relief) AttachedGround(Material stone)
            {
                if(!stone || !stone.GetEntityId().Equals(groundMaterial))
                    throw new InvalidOperationException("Wrong terrain material.");
                int columns=GroundColumns(stone.GetVector("_RouteExtent"),stone.GetFloat("_ParcelDepth"));
                var tint=stone.GetTexture("_ParcelTint");
                var relief=stone.GetTexture("_ParcelRelief");
                CheckPair(producedColumns,columns,boundPair,tint!=null || relief!=null,
                    tint!=null && relief!=null && tint.GetEntityId().Equals(tintId) && relief.GetEntityId().Equals(reliefId));
                return (columns,tint,relief);
            }

            private static void BoundGround(Material stone)
            {
                static bool Complete(RenderTexture map) =>
                    map && map.IsCreated() && Shape(map.width,map.height,producedColumns) &&
                    map.antiAliasing==1 && map.useMipMap && !map.autoGenerateMips && map.mipmapCount==13;
                var (_,a,b)=AttachedGround(stone);
                if(!(stone.GetFloat("_ParcelLod")>0) ||
                   a is not RenderTexture tint || !Complete(tint) ||
                   b is not RenderTexture relief || !Complete(relief) ||
                   tint==relief || tint.graphicsFormat!=relief.graphicsFormat)
                    throw new InvalidOperationException("Missing full public ground pair.");
            }

            internal static void Probe(Camera camera)
            {
                if(!camera || camera.cullingMask!=RidgeField.SurveyMask || camera.enabled)
                    throw new InvalidOperationException("Invalid public landscape camera.");
                Measure(camera,null,true,false);
            }

            internal static void View(Camera lens,Camera mirror)
            {
                if(!lens || !mirror || !lens.isActiveAndEnabled || mirror==lens ||
                   lens.cullingMask!=ViewRig.ViewerMask(true) ||
                   mirror.isActiveAndEnabled && mirror.cullingMask!=Submissions.MirrorLayers(lens.cullingMask))
                    throw new InvalidOperationException("Invalid landscape camera pair.");
                bool live=false;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                live=!Active;
#endif
                Measure(lens,mirror.isActiveAndEnabled ? mirror : null,false,live);
            }

            private static int Lights()
            {
                if(GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline ||
                   pipeline.shadowCascadeCount!=Cascades || !pipeline.supportsMainLightShadows ||
                   !pipeline.supportsAdditionalLightShadows || pipeline.mainLightShadowmapResolution!=4096 ||
                   pipeline.additionalLightsShadowmapResolution!=4096)
                    throw new InvalidOperationException("Unrecognized landscape shadow pipeline.");
                int main=0,point=0,spot=0;
                foreach(var light in Resources.FindObjectsOfTypeAll<Light>())
                {
                    if(!light || !light.isActiveAndEnabled || !light.gameObject.scene.IsValid() ||
                       !light.gameObject.scene.isLoaded || light.shadows==LightShadows.None) continue;
                    if(light==RenderSettings.sun && light.type==LightType.Directional) main++;
                    else if(light.type==LightType.Spot) spot++;
                    else if(light.type==LightType.Point) point++;
                    else throw new InvalidOperationException("Unexpected landscape shadow source "+light.name);
                }
                return Slices(main,spot,point);
            }

            internal static int Slices(int main,int spot,int point)
            {
                if(main!=1 || (uint)spot>Spots || (uint)point>Points)
                    throw new InvalidOperationException($"Unknown shadow volume: keys={main} spots={spot} points={point}.");
                return spot+CubeFaces*point;
            }

            // MeshRenderer repeats its last submesh for surplus materials.
            // Count the remaining submeshes even if a material is absent.
            internal static long Indices(Mesh mesh,int materials)
            {
                int n=mesh.subMeshCount;
                if(n<1 || materials<1) throw new InvalidOperationException("Missing landscape submeshes or materials.");
                long count=0;
                for(int i=0;i<n;i++)
                {
                    uint indices=mesh.GetIndexCount(i);
                    if(mesh.GetTopology(i)!=MeshTopology.Triangles || indices%3!=0)
                        throw new InvalidOperationException("Unexpected landscape topology on "+mesh.name);
                    int copies=i==n-1 ? Math.Max(1,materials-i) : 1;
                    count=checked(count+(long)indices*copies);
                }
                return count;
            }

            private static Mesh? Geometry(Renderer renderer)
            {
                if(renderer is MeshRenderer)
                    return renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if(renderer is SkinnedMeshRenderer skin) return skin.sharedMesh;
                if(renderer is LineRenderer line && line.positionCount<2 ||
                   renderer is TrailRenderer trail && trail.positionCount<2 ||
                   renderer is ParticleSystemRenderer && renderer.TryGetComponent<ParticleSystem>(out var system) &&
                   !system.emission.enabled && !system.trails.enabled && system.particleCount==0) return null;
                throw new InvalidOperationException("Unaccounted active landscape renderer "+
                    renderer.GetType().Name+" "+renderer.name);
            }

            // Public probes restore the uncut survey. The viewer can only use the
            // exact mesh bound by the last successful authorized apron change.
            private static void LiveGround(Material stone)
            {
                var (columns,tint,relief)=AttachedGround(stone);
                float pitch=stone.GetFloat("_ParcelLod");
                // ValleyComposite.Detach publishes the detail-only route with
                // no active pair. A partial or mismatched pair is always invalid.
                if(pitch==0 && tint is null && relief is null) return;
                int first=pitch==ValleyTerrain.ParcelPitch ? 0 :
                    pitch==2*ValleyTerrain.ParcelPitch ? 1 : -1;
                bool Complete(RenderTexture map) =>
                    map && map.IsCreated() && map.width==(columns>>first) && map.height==(GroundHeight>>first) &&
                    map.antiAliasing==1 && map.useMipMap && !map.autoGenerateMips && map.mipmapCount==13-first;
                if(first<0 || tint is not RenderTexture a || relief is not RenderTexture b ||
                   !Complete(a) || !Complete(b) || a==b || a.graphicsFormat!=b.graphicsFormat)
                    throw new InvalidOperationException("Unpaired live survey ground.");
            }

            // RidgeEffects and RidgeWake use explicit, unshadowed billboard
            // pools. Charge the configured maximum before either camera draws,
            // even when the sampled live count is zero. No particle meshes,
            // automatic emission, sub-emitters or extra trail strips.
            private static long Billboard(int layer,ParticleSystemRenderMode mode,int capacity,int count,
                bool automatic,bool trails,int materials)
            {
                if(layer is not (4 or 8) || mode is not (ParticleSystemRenderMode.Billboard or
                   ParticleSystemRenderMode.Stretch or ParticleSystemRenderMode.HorizontalBillboard or
                   ParticleSystemRenderMode.VerticalBillboard) ||
                   capacity<=0 || capacity>RidgeEffects.TracePool.BatchLimit || (uint)count>(uint)capacity ||
                   automatic || trails || materials<1)
                    throw new InvalidOperationException("Unbounded live particle renderer.");
                return checked(6L*capacity*materials);
            }

            // The observed instant-fire renderer writes one straight segment.
            // A fixed, unexpanded trail can use the same two-point bound.
            private static long Ribbon(int layer,int positions,int corners,int caps,bool grows,int materials)
            {
                if(layer!=8 || (uint)positions>2 || corners!=0 || caps!=0 || grows || materials<1)
                    throw new InvalidOperationException("Unbounded live ribbon.");
                return positions<2 ? 0 : 6L*materials;
            }

            private static long Generated(Renderer renderer,int materials)
            {
                int layer=renderer.gameObject.layer;
                if(renderer.shadowCastingMode!=ShadowCastingMode.Off)
                    throw new InvalidOperationException("Unmeasured dynamic shadow caster.");
                if(renderer is ParticleSystemRenderer particles && renderer.TryGetComponent<ParticleSystem>(out var system))
                    return Billboard(layer,particles.renderMode,system.main.maxParticles,system.particleCount,
                        system.emission.enabled || system.subEmitters.enabled,system.trails.enabled,materials);
                if(renderer is LineRenderer line)
                    return Ribbon(layer,line.positionCount,line.numCornerVertices,line.numCapVertices,line.loop,materials);
                if(renderer is TrailRenderer trail)
                    return Ribbon(layer,trail.positionCount,trail.numCornerVertices,trail.numCapVertices,trail.emitting,materials);
                throw new InvalidOperationException("Unknown generated geometry.");
            }

            // Structural tripwires only. Keep each static pass below even the
            // smaller prior-footprint raw source in CurrentCensus current29
            // (probe 1 and plan-form-prior-footprint). Those are NOT static
            // measurements or evidence that this much work can run safely.
            private const long ProbeIndices=29085204L*3,ViewerIndices=39233172L*3;

            private struct Face
            {
                internal long Color,Casters,Draws,CasterDraws;

                internal void Add(long indices,int draws,bool color,bool casts)
                {
                    checked
                    {
                        if(color) { Color+=indices; Draws+=draws; }
                        if(casts) { Casters+=indices; CasterDraws+=draws; }
                    }
                }

                internal void Guard(bool cube,int face)
                {
                    long maximum=cube ? ProbeIndices : ViewerIndices;
                    if(Color>maximum || Casters>maximum)
                        throw new InvalidOperationException($"Landscape face {face} refused: color={Color} caster={Casters} indices, max={maximum}.");
                }
            }

            private static void Measure(Camera lens,Camera? mirror,bool cube,bool live)
            {
                if(cube && live) throw new InvalidOperationException("Ordinary Watch has no cube budget.");
                if(Terrain.activeTerrains.Length!=0)
                    throw new InvalidOperationException("Terrain bypasses mesh inventory.");
                int local=Lights();
                int count=cube ? CubeFaces : mirror==null ? 1 : 2;
                var faces=new Face[count];
                var direct=cube ? null : GeometryUtility.CalculateFrustumPlanes(lens);
                var river=mirror==null ? null : GeometryUtility.CalculateFrustumPlanes(mirror);
                int included=lens.cullingMask | (mirror==null ? 0 : mirror.cullingMask);
                var origin=lens.transform.position;
                var materials=new List<Material>();
                long bank=0,inland=0,all=0;
                int pages=0,meshes=0;
                Span<int> boundPages=stackalloc int[InlandPages];
                boundPages.Clear();
                foreach(var r in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if(!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy ||
                       !r.gameObject.scene.IsValid() || !r.gameObject.scene.isLoaded) continue;
                    int mask=1<<r.gameObject.layer;
                    if((mask&included)==0) continue;
                    bool generated=live && r is (ParticleSystemRenderer or LineRenderer or TrailRenderer);
                    var mesh=generated ? null : Geometry(r);
                    if(!generated && (mesh is null || !mesh || mesh.vertexCount==0)) continue;
                    materials.Clear();
                    r.GetSharedMaterials(materials);
                    long indices=generated ? Generated(r,materials.Count) : Indices(mesh!,materials.Count);
                    if(indices==0) continue;
                    var bounds=r.bounds;
                    PlantPass.Valid(bounds);
                    if(r.name==Bank)
                    {
                        if(mesh is null || mesh.name!=Bank || bank!=0 || !mesh.GetEntityId().Equals(live ? viewerShore : shore) ||
                           !materials[0] || !materials[0].GetEntityId().Equals(groundMaterial) ||
                           !r.TryGetComponent<MeshCollider>(out var pickerOwner) || !pickerOwner.sharedMesh ||
                           !pickerOwner.sharedMesh.GetEntityId().Equals(picker))
                            throw new InvalidOperationException("Stale or duplicate terrain, picker or material.");
                        var expected=live ? viewerBank : producedBank;
                        expected.Check(mesh);
                        BoundIdentity(expected.Elements,indices,mesh.subMeshCount);
                        producedDry.Check(pickerOwner.sharedMesh);
                        if(cube || live) LiveGround(materials[0]);
                        else BoundGround(materials[0]);
                        bank=checked(bank+indices);
                    }
                    else if(r.name.StartsWith(Stone,StringComparison.Ordinal))
                    {
                        if(mesh is null || mesh.subMeshCount!=1 || indices>ushort.MaxValue ||
                           !int.TryParse(r.name.AsSpan(Stone.Length),out int page) ||
                           page<1 || page>InlandPages || boundPages[page-1]!=0)
                            throw new InvalidOperationException("Duplicate or invalid inland page.");
                        if(page>producedPages || !mesh.GetEntityId().Equals(uploaded[page-1]) ||
                           !materials[0] || !materials[0].GetEntityId().Equals(groundMaterial))
                            throw new InvalidOperationException("Stale inland stone.");
                        boundPages[page-1]=(int)indices;
                        pages++;
                        inland=checked(inland+indices);
                    }
                    // Moving geometry and generated strips get no frustum
                    // discount. Keep the exact masks for each eligible camera.
                    int visible=live ? (1<<count)-1 : cube ? PlantPass.CubeMask(bounds,origin) :
                        (GeometryUtility.TestPlanesAABB(direct!,bounds) ? 1 : 0) |
                        (river!=null && GeometryUtility.TestPlanesAABB(river,bounds) ? 2 : 0);
                    int draws=generated ? materials.Count : Math.Max(mesh!.subMeshCount,materials.Count);
                    bool casts=r.shadowCastingMode!=ShadowCastingMode.Off;
                    bool color=r.shadowCastingMode!=ShadowCastingMode.ShadowsOnly;
                    // No camera-frustum discount for shadows. Charge every
                    // eligible spatial mesh to each cascade and punctual slice
                    // even if URP later rejects it at the light or tile.
                    for(int f=0;f<count;f++)
                    {
                        if(!cube && ((f==0 ? lens.cullingMask : mirror!.cullingMask)&mask)==0) continue;
                        faces[f].Add(indices,draws,color && (visible&(1<<f))!=0,casts);
                    }
                    meshes++;
                    all=checked(all+indices);
                }
                long colors=0,casters=0,drawsTotal=0,shadowDraws=0,peak=0;
                for(int i=0;i<faces.Length;i++)
                {
                    var pass=faces[i];
                    pass.Guard(cube,i);
                    checked
                    {
                        colors+=pass.Color;
                        casters+=pass.Casters;
                        drawsTotal+=pass.Draws;
                        shadowDraws+=pass.CasterDraws;
                        peak=Math.Max(peak,pass.Color);
                    }
                }
                CheckSource(bank,inland,pages);
                for(int i=0;i<pages;i++)
                    if(boundPages[i]!=(i+1==pages ? inland-(long)i*ushort.MaxValue : ushort.MaxValue))
                        throw new InvalidOperationException("Missing or truncated inland page.");
                if(bank!=(live ? viewerBank : producedBank).Elements || inland!=producedInland || pages!=producedPages)
                    throw new InvalidOperationException("Bound landscape did not match its own generated geometry.");
                // Color, depth, normals and motion are separate possible mesh
                // passes. No implication that all run. No post-process or
                // compute accounting. Occasional parcel bake is outside this.
                const int geometryPasses=4;
                int slices=Cascades+local;
                long references=checked(colors*geometryPasses+casters*slices);
                long commands=checked(drawsTotal*geometryPasses+shadowDraws*slices);
                Debug.Log($"LANDSCAPE STATIC cube={cube} views={count} meshes={meshes} source={all/3} "+
                    $"bank={bank/3} inland={inland/3} color={colors/3} peak={peak/3} caster={casters/3} "+
                    $"main={count*Cascades} punctual={count*local} maxMeshPassTriangles={references/3} maxMeshDraws={commands}");
            }

            internal static void CheckSource(long bank,long inland,int pages)
            {
                if(!Admitted(inland,InlandIndices) || !Admitted(bank,DrawIndices-inland) ||
                   pages!=(inland-1)/ushort.MaxValue+1)
                    throw new InvalidOperationException($"Unbounded or incomplete landscape geometry: bank={bank} inland={inland} pages={pages}.");
            }

#if UNITY_EDITOR
            // CPU-only arithmetic controls for the actual collision and display
            // uploads. Revisit with a layout change or a measured capacity change.
            internal static void BufferControls()
            {
                static void Reject(Action attempt)
                {
                    try { attempt(); }
                    catch(InvalidOperationException) { return; }
                    throw new InvalidOperationException("Invalid terrain allocation accepted.");
                }
                static TerrainBuffer Buffer(int elements) => new(elements,elements,int.MaxValue);
                var dry=Buffer(DryIndices);
                var full=Buffer((int)BakeIndices);
                CheckAllocation(dry,full,InlandIndices,InlandPages);
                // Fresh menu 8AA64E86. Only the element counts survived the
                // original refusal. Stage an inland limit and shared vertices.
                const int pickerCount=7320609,bankCount=17143380;
                var pickerBuffer=Buffer(pickerCount);
                var displayed=new TerrainBuffer((int)BakeIndices,bankCount,int.MaxValue);
                const long inland=DrawIndices-bankCount;
                const int pages=(int)((inland-1)/ushort.MaxValue+1);
                CheckAllocation(pickerBuffer,displayed,inland,pages);
                Reject(()=>CheckAllocation(pickerBuffer,Buffer(bankCount),inland,pages));
                Reject(()=>CheckAllocation(pickerBuffer,displayed,inland+3,pages));
                int last=(int)UploadIndices-pickerCount;
                CheckAllocation(pickerBuffer,Buffer(last),ushort.MaxValue,1);
                Reject(()=>CheckAllocation(pickerBuffer,Buffer(last+3),ushort.MaxValue,1));
                Reject(()=>CheckAllocation(Buffer(DryIndices+3),Buffer((int)BakeIndices-3),ushort.MaxValue,1));
                Reject(()=>CheckAllocation(dry,dry,ushort.MaxValue,1));
                Reject(()=>CheckAllocation(dry,new TerrainBuffer(full.Vertices+1,full.Elements,int.MaxValue),ushort.MaxValue,1));
                foreach(int count in new[]{ushort.MaxValue,ushort.MaxValue+1})
                {
                    int width=count==ushort.MaxValue ? 2 : 4;
                    var vertices=new TerrainBuffer(count,3,44L*count);
                    if(vertices.Width!=width || vertices.Bytes!=44L*count+3*width)
                        throw new InvalidOperationException("Terrain vertex or index width drift.");
                    Reject(()=>new TerrainBuffer(count,3,44L*count-1));
                    const int faces=1500000;
                    _=new TerrainBuffer(count,faces,(long)faces*width);
                    Reject(()=>new TerrainBuffer(count,faces,(long)faces*width-1));
                }
                Reject(()=>new TerrainBuffer(int.MaxValue,3,long.MaxValue));
                Reject(()=>new TerrainBuffer(3,2,long.MaxValue));
            }

            internal static void Controls()
            {
                static void Reject(Action attempt)
                {
                    try { attempt(); }
                    catch(InvalidOperationException) { return; }
                    throw new InvalidOperationException("Invalid landscape admission accepted.");
                }
                BufferControls();
                CheckSource(BakeIndices,InlandIndices,InlandPages);
                int wide=Columns(RidgeMap.SurveyDimensions(false));
                int narrow=Columns(RidgeMap.SurveyDimensions(true));
                // The material's physical reach includes the sea. Its parcel pair stops at land.
                const float depth=GroundHeight*ValleyTerrain.ParcelPitch;
                foreach(int width in new[]{wide,narrow})
                {
                    var route=new Vector4(width*ValleyTerrain.ParcelPitch,depth+RidgeCoast.Reach*.001f,0,0);
                    CheckPair(width,GroundColumns(route,depth),true,true,true);
                    Reject(()=>GroundColumns(route,depth-ValleyTerrain.ParcelPitch));
                    Reject(()=>GroundColumns(route,route.y));
                    route.y=depth;
                    Reject(()=>GroundColumns(route,depth));
                }
                CheckPair(wide,wide,true,true,true);
                CheckPair(narrow,narrow,false,false,false);
                Reject(()=>CheckPair(wide,narrow,true,true,true));
                Reject(()=>CheckPair(narrow,narrow,true,true,false));
                Reject(()=>CheckPair(wide,wide,true,false,false));
                Reject(()=>CheckPair(narrow,narrow,false,true,true));
                var ground=new ValleyComposite.Plan(Wide,GroundHeight,Vector4.one,1,ValleyComposite.Mode.Reference);
                var small=new ValleyComposite.Plan(Narrow,GroundHeight,Vector4.one,1,ValleyComposite.Mode.Reference);
                // Real second survey previously refused the smaller pair.
                GroundBounds(small,4902471,9589230,narrow);
                GroundBounds(ground,DryIndices,BakeIndices,wide);
                Reject(()=>Columns((0,0)));
                Reject(()=>GroundBounds(small,4902471,9589230,wide));
                Reject(()=>GroundBounds(ground,DryIndices,BakeIndices,narrow));
                Reject(()=>GroundBounds(ground,DryIndices,BakeIndices,0));
                Reject(()=>GroundBounds(new ValleyComposite.Plan(Narrow,GroundHeight-1,Vector4.one,1,
                    ValleyComposite.Mode.Reference),DryIndices,BakeIndices,narrow));
                Reject(()=>GroundBounds(new ValleyComposite.Plan(Wide,GroundHeight,Vector4.one,1,
                    ValleyComposite.Mode.Mip1),DryIndices,BakeIndices,wide));
                Reject(()=>GroundBounds(ground,DryIndices,BakeIndices+3,wide));
                GroundBounds(ground,DryIndices-18,11340054,wide);
                CheckSource(BakeIndices-18,InlandIndices,InlandPages);
                BoundIdentity(DryIndices-18,DryIndices-18,1);
                Reject(()=>BoundIdentity(DryIndices,DryIndices-18,1));
                Reject(()=>BoundIdentity(DryIndices,DryIndices,2));
                Reject(()=>GroundBounds(ground,0,BakeIndices,wide));
                Reject(()=>GroundBounds(ground,DryIndices+3,BakeIndices,wide));
                GroundBounds(ground,5818272,11340054,wide);
                CheckSource(14535981,4150992,64);
                CheckSource(BakeIndices,ushort.MaxValue+3,2);
                Reject(()=>CheckSource(BakeIndices,ushort.MaxValue+3,1));
                Reject(()=>CheckSource(BakeIndices,ushort.MaxValue+2,2));
                Reject(()=>GroundBounds(ground,DryIndices,DryIndices,wide));
                Reject(()=>GroundBounds(new ValleyComposite.Plan(Wide+1,GroundHeight,Vector4.one,1,
                    ValleyComposite.Mode.Reference),DryIndices,BakeIndices,wide));
                Reject(()=>CheckSource(BakeIndices+3,InlandIndices,InlandPages));
                Reject(()=>CheckSource(0,InlandIndices,InlandPages));
                Reject(()=>CheckSource(BakeIndices,InlandIndices+ushort.MaxValue,InlandPages));
                Reject(()=>CheckSource(BakeIndices,InlandIndices,InlandPages+1));
                if(Slices(1,Spots,Points)!=LocalSlices) throw new InvalidOperationException("Missing punctual faces.");
                Reject(()=>Slices(1,Spots+1,Points));
                Reject(()=>Slices(1,Spots,Points+1));
                Reject(()=>Slices(0,Spots,Points));
                // Ordinary live effects have explicit, finite geometry. Keep
                // the last allowed capacity and the first rejected value.
                int ceiling=RidgeEffects.TracePool.BatchLimit;
                var billboard=ParticleSystemRenderMode.Billboard;
                if(Billboard(8,billboard,ceiling,0,false,false,2)!=12L*ceiling ||
                   Billboard(4,ParticleSystemRenderMode.HorizontalBillboard,304,304,false,false,1)!=1824 ||
                   Billboard(4,ParticleSystemRenderMode.VerticalBillboard,88,0,false,false,1)!=528 ||
                   Billboard(8,ParticleSystemRenderMode.Stretch,128,1,false,false,1)!=768 ||
                   Ribbon(8,2,0,0,false,2)!=12 || Ribbon(8,1,0,0,false,1)!=0)
                    throw new InvalidOperationException("Live effect geometry was not fully counted.");
                Reject(()=>Billboard(8,billboard,ceiling+1,0,false,false,1));
                Reject(()=>Billboard(8,billboard,10,11,false,false,1));
                Reject(()=>Billboard(8,billboard,1,1,true,false,1));
                Reject(()=>Billboard(8,billboard,1,1,false,true,1));
                Reject(()=>Billboard(8,ParticleSystemRenderMode.Mesh,1,1,false,false,1));
                Reject(()=>Billboard(0,billboard,1,0,false,false,1));
                Reject(()=>Ribbon(8,3,0,0,false,1));
                Reject(()=>Ribbon(8,2,1,0,false,1));
                Reject(()=>Ribbon(8,2,0,1,false,1));
                Reject(()=>Ribbon(8,2,0,0,true,1));
                var face=new Face();
                face.Add(ProbeIndices,1,true,true);
                face.Guard(true,0);
                face.Add(3,1,false,true);
                Reject(()=>face.Guard(true,0));
                var direct=new Face();
                direct.Add(ViewerIndices,1,true,false);
                direct.Guard(false,0);
                direct.Add(3,1,true,false);
                Reject(()=>direct.Guard(false,0));
                var mesh=new Mesh();
                try
                {
                    mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up,Vector3.one};
                    mesh.subMeshCount=2;
                    mesh.SetTriangles(new[]{0,1,2},0);
                    mesh.SetTriangles(new[]{0,2,3,1,2,3},1);
                    if(Indices(mesh,2)!=9 || Indices(mesh,3)!=15)
                        throw new InvalidOperationException("Uncounted material or submesh.");
                    Reject(()=>Indices(mesh,0));
                    mesh.SetIndices(new[]{0,1},MeshTopology.Lines,0);
                    Reject(()=>Indices(mesh,2));
                }
                finally { Object.DestroyImmediate(mesh); }
                Debug.Log("PASS CPU static landscape submesh, material, topography, shadow and pass guards.");
            }
#endif
        }

#if UNITY_EDITOR
        public static void CheckLandscapeEnvelope()
        {
            if(!Application.isBatchMode || Application.isPlaying || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null)
                throw new InvalidOperationException("Landscape control requires batch Null Editor.");
            LandscapeEnvelope.Controls();
        }
#endif
    }
}
#endif
