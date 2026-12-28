#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        internal static bool StageRequested(string[] args) =>
#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
            Application.isBatchMode && Array.IndexOf(args,"-crossing-stage-smoke")>=0;
#else
            false;
#endif

#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
        private static void RequireStage(bool valid,string step)
        {
            if (!valid) throw new InvalidOperationException("Stage smoke failed at "+step);
        }

        // No supplied profile, match file, commands or opponent information.
        // The launcher owns a one-use empty home in the private temporary tree.
        partial void PrepareStage(string[] args,ref string? isolated)
        {
            if (!StageRequested(args)) return;
            try
            {
                string home=Environment.GetEnvironmentVariable("HOME") ?? "";
                string root=Path.GetDirectoryName(home) ?? "";
                RequireStage(Path.GetDirectoryName(root)=="/private/tmp" &&
                    Path.GetFileName(root).StartsWith("crossing-stage-",StringComparison.Ordinal) &&
                    Path.GetFileName(home)=="home" && Path.GetFullPath(home)==home &&
                    home==Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") &&
                    home==Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") &&
                    (File.GetAttributes(root)&FileAttributes.ReparsePoint)==0 &&
                    (File.GetAttributes(home)&FileAttributes.ReparsePoint)==0,"isolated home");
                isolated=Path.Combine(home,"Stage");
                RequireStage(!Directory.EnumerateFileSystemEntries(home).Contains(isolated,StringComparer.OrdinalIgnoreCase),"fresh profile");
                Directory.CreateDirectory(isolated);
                RequireStage(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal,"Metal");
                StartCoroutine(CheckStage(Array.IndexOf(args,"-crossing-stage-menu")>=0 ? isolated : null));
            }
            catch (Exception error) { Debug.LogException(error); Application.Quit(2); throw; }
        }

        private int stageDamage, retiredHosts;

        private IEnumerator CheckStage(string? menu)
        {
            yield return null; // Let Open initialize the ordinary desk first.
            var run=menu==null ? StageMatch() : StageMenu(menu);
            using var cleanup=run as IDisposable;
            double deadline=Time.realtimeSinceStartupAsDouble+120;
            while (true)
            {
                bool more;
                try
                {
                    if (Time.realtimeSinceStartupAsDouble>deadline)
                        throw new TimeoutException($"Stage tick={view?.Tick} orders={decided}/{submitted} "+
                            $"damage={stageDamage} status={session?.Link?.Status} save={session?.SaveStatus} retired={retiredHosts} "+
                            $"sheet={CurrentSheet()} busy={LibraryBusy} pending={pendingWarning!=null} draining={retiring!=null}");
                    if (session!=null && view!=null)
                        foreach (var hit in view.Events) stageDamage=Math.Max(stageDamage,hit.Damage);
                    more=run.MoveNext();
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                    Application.Quit(2);
                    yield break;
                }
                if (!more) break;
                yield return null;
            }
            Application.Quit(0);
        }

        private IEnumerable StageOrder(Directive order,RidgeOrderStage expected=RidgeOrderStage.Accepted)
        {
            RequireStage(Send(order),"submit "+order.Action);
            long sequence=submitted;
            while (decided<sequence)
            {
                RequireStage(session!=null,"await "+order.Action+" "+message);
                yield return null;
            }
            var receipt=receipts.Single(r=>r.Sequence==sequence);
            RequireStage(receipt.Order.Action==order.Action && receipt.Result.Stage==expected,
                order.Action+" "+receipt.Result.Stage+" "+receipt.Result.Reason);
        }

        private IEnumerable StageReturn(string? id=null)
        {
            Leave();
            var stop=retiring ?? throw new InvalidOperationException("No retiring stage session");
            // Hold the writer fence even if this host has already finished.
            // Never yield with the gate held. Quit joins retiring on this thread.
            var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Retire(gate.Task);
                OpenLibrary(id);
                PollLibrary();
                RequireStage(readRetired.IsCompleted && retiring is {IsCompleted:false} &&
                    libraryOpen && listRequested && listing==null && opening==null && matches.Length==0,
                    "library started before host retirement");
            }
            finally { gate.TrySetResult(true); }
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            retiredHosts++;
            while (LibraryBusy) yield return null;
            RequireStage(retiring==null && matches.Length==1 && Highlighted?.CanResume==true &&
                (id==null || Highlighted.Id==id),"save list "+libraryNote);
        }

        // Stage only the handoff after a real private read. A late completion
        // must never publish a replay, an error or a selection into a new menu.
        private static async Task<T> HoldRead<T>(Task<T> source,Task release)
        {
            var value=await source.ConfigureAwait(false);
            await release.ConfigureAwait(false);
            return value;
        }

        private IEnumerable StageLibraryPressure(string id)
        {
            foreach(var outcome in new[]{TaskStatus.RanToCompletion,TaskStatus.Faulted,TaskStatus.Canceled})
            {
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task source,held;
                if(outcome==TaskStatus.Canceled)
                {
                    OpenLibrary(id);
                    PollLibrary();
                    var list=listing ?? throw new InvalidOperationException("Missing refresh");
                    source=list;
                    held=listing=HoldRead(list,release.Task);
                }
                else
                {
                    ReviewMatch(Highlighted!);
                    var read=opening ?? throw new InvalidOperationException("Missing replay read");
                    source=read;
                    held=opening=HoldRead(read,release.Task);
                }
                CloseLibrary();
                var drain=readRetired;
                RequireStage(!libraryOpen && !LibraryBusy && !drain.IsCompleted,"immediate read revocation");
                while(!source.IsCompleted) yield return null;
                source.GetAwaiter().GetResult();
                // Closing while waiting must not queue another read or a
                // chain of waiters. Keep only the final requested selection.
                for(int i=0;i<3;i++)
                {
                    OpenLibrary();
                    PollLibrary();
                    RequireStage(LibraryBusy && listing==null && opening==null && readRetired==drain &&
                        !drain.IsCompleted && watch==null,"single held reader");
                    CloseLibrary();
                }
                OpenLibrary();
                OpenLibrary(id);
                if(outcome==TaskStatus.Canceled) release.SetCanceled();
                else if(outcome==TaskStatus.Faulted) release.SetException(new InvalidDataException("Staged late read"));
                else release.SetResult(true);
                while(LibraryBusy) yield return null;
                RequireStage(held.Status==outcome && drain.Status==TaskStatus.RanToCompletion &&
                    libraryOpen && watch==null && actorOwner.Storage==null && libraryNote.Length==0 &&
                    preferredMatch==id && Highlighted?.Id==id,"read recovery "+outcome);
            }
        }

        private int[]? menuDraws;
        private int menuDraw;
        private bool repeatDraws;

        partial void StageDraw(ref int value)
        {
            if (menuDraws==null) return;
            RequireStage(menuDraw<menuDraws.Length,"unexpected random roll");
            if (repeatDraws) value=menuDraws[menuDraw];
            else menuDraws[menuDraw]=value;
            menuDraw++;
        }

        private static (int Left,int Right) StageGeometry(RidgeMap map,int seed,int cover)
        {
            // Roll independently of the menu. Neither the reference nor its
            // geometry enters the match, its settings or its camera choices.
            var fresh=RidgeMap.Generate(seed,false,cover);
            var standard=RidgeMap.SurveyDimensions(false);
            bool same=map.SameSurvey(fresh) && map.Tributaries.Length==fresh.Tributaries.Length &&
                map.CliffWalls.Length==fresh.CliffWalls.Length;
            // Public plans can agree while a changed forest moves a
            // founding pad or seam. Compare the unoccupied survey only.
            bool sameLots=map.SiteTotal==fresh.SiteTotal &&
                Enumerable.Range(0,RidgeLayout.PadCount).All(i=>map.Pad(i)==fresh.Pad(i)) &&
                Enumerable.Range(0,map.SiteTotal).All(i=>map.Site(i)==fresh.Site(i));
            bool sameRoots=map.HighlandForest().SequenceEqual(fresh.HighlandForest());
            int main=0,left=0,right=0;
            foreach(var reach in map.Tributaries)
                if(reach.Group==RidgeMap.MainReach && reach.High>reach.Low) main++;
            for(int y=map.MainY-RidgeMap.DrainageStart;y>=map.ShelfTop;y-=RidgeMap.ReliefPitch)
            {
                int x=map.MainCourse(y);
                same&=x==fresh.MainCourse(y) && map.Grade(x,y)==fresh.Grade(x,y);
                if (!map.TributaryWet(x,y)) continue;
                left=Math.Min(left,x-RidgeLayout.OriginX);
                right=Math.Max(right,x-RidgeLayout.OriginX);
            }
            int drift=Math.Max(-left,right);
            Debug.Log($"Stage geometry marginMm={map.Margin} topMm={map.Top} bottomMm={map.Bottom} "+
                $"expectedWidth={standard.Width} expectedHeight={standard.Height} expectedBoard={fresh.Code} "+
                $"sameSurvey={same} sameLots={sameLots} sameRoots={sameRoots} expanded={map.Expanded} rich={map.Rich} freePlacement={map.FreePlacement} "+
                $"mainReaches={main} channelDriftMm={drift} cliffWalls={map.CliffWalls.Length}");
            RequireStage(same && sameLots && sameRoots && map.Blueprint().StartsWith(
                RidgeMap.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)+",",StringComparison.Ordinal) &&
                map.Width==standard.Width && map.Height==standard.Height &&
                map.Coast.Right-map.Coast.Left==2*map.Margin && map.Coast.Bottom-map.Coast.Top==map.Bottom-map.Top &&
                main>0 && drift>0 && map.CliffWalls.Length>0,"fresh standard catchment geometry");
            return (left,right);
        }

        private static (int X,int Y) StageShore(RidgeMap map)
        {
            // Follow the public shore of this roll, without selecting a map
            // or assuming a particular dock, unit or occupied start.
            ShoreEdge edge=default;
            foreach (var candidate in map.Coast.Shores)
                if (candidate.Region<RidgeMap.Banks && candidate.DY<0 && candidate.Length>edge.Length)
                    edge=candidate;
            RequireStage(edge.Length>0,"mainland shore");
            var centre=edge.At(edge.Length/2);
            return (centre.X,centre.Y);
        }

        // Sample the actual interior on both banks. The pre-relief shelf
        // changed across the river but stayed flat along every column.
        private static (int X,int Y) StageApproach(RidgeMap map,out bool relief)
        {
            var coast=map.Coast;
            int along=int.MaxValue,across=int.MaxValue;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int dx=0,dy=0;
                const int step=4*RidgeMap.ReliefPitch;
                for (int r=map.NearEdge;r<=map.FarEdge-step;r+=step)
                for (int n=RidgeMap.ShelfEntry;n<=map.NorthEnd-step;n+=step)
                {
                    var a=map.SurveyPoint(bank,r,n);
                    var b=map.SurveyPoint(bank,r+step,n+step);
                    int h=map.Grade(a.X,a.Y);
                    dx=Math.Max(dx,Math.Abs(h-map.Grade(b.X,a.Y)));
                    dy=Math.Max(dy,Math.Abs(h-map.Grade(a.X,b.Y)));
                }
                along=Math.Min(along,dy);
                across=Math.Min(across,dx);
            }
            // Look inland from the outer west working shore. Find the
            // flanking rock on this roll rather than aiming at a saved pose.
            ShoreEdge edge=default;
            foreach (var e in coast.Shores)
                if (e.Region==0 && e.DY<0 && (edge.Length==0 || e.X<edge.X)) edge=e;
            RequireStage(edge.Length>0,"west shore");
            var site=edge.At(edge.Length/2);
            int rise=0,station=0;
            foreach (var peak in coast.OutcropPeaks)
            {
                if (Math.Abs(peak.X-site.X)>2*RidgeCoast.DockHalf || peak.Y<=site.Y) continue;
                int h=coast.RockRise(peak.X,peak.Y);
                if (h>rise) { rise=h; station=peak.Y; }
            }
            bool dry=coast.Dry(site.X,station,0,0);
            Debug.Log($"Stage landform acrossMm={across} alongMm={along} shoreRiseMm={rise} dry={dry} approach={site.X},{station}");
            relief=across>0 && along>0 && rise>0 && dry;
            RequireStage(relief,"surveyed hills and shore");
            return (site.X,station);
        }

        private static Contact StageGuard(DuelView report)
        {
            // Follow a real deployed patrol with the strongest local slope.
            // Never move a unit, draw from hidden state or assume an actor ID.
            Contact? guard=null;
            int best=-1;
            var map=report.Layout;
            foreach (var actor in report.Contacts)
            {
                if (actor.Kind!=Hull.Patrol || actor.Health<=0) continue;
                int x=actor.X,y=actor.Y;
                const int step=RidgeMap.ReliefPitch;
                int slope=Math.Abs(map.Grade(x+step,y)-map.Grade(x-step,y))+
                    Math.Abs(map.Grade(x,y+step)-map.Grade(x,y-step));
                if (slope>best) { best=slope; guard=actor; }
            }
            return guard ?? throw new InvalidOperationException("No live patrol to inspect");
        }

        private static bool StageFramed(Camera lens,Vector3 point)
        {
            var at=lens.WorldToViewportPoint(point);
            return at.z>lens.nearClipPlane && at.z<lens.farClipPlane &&
                at.x>0 && at.x<1 && at.y>0 && at.y<1;
        }

        private static void StageOverview(Camera lens,RidgeMap map)
        {
            foreach (int x in new[]{RidgeLayout.OriginX-map.Margin,RidgeLayout.OriginX+map.Margin})
            foreach (int y in new[]{map.Top,map.Bottom})
            {
                var corner=RidgeField.World(x,y,map.Station);
                corner.y=map.Grade(x,y)*.001f;
                RequireStage(StageFramed(lens,corner),"full survey in overview");
            }
        }

        // Read the live renderer and its survey-bound materials after the
        // ordinary camera submission. A correct map label alone is insufficient.
        private void StageTerrain(RidgeMap map,Camera lens,(int Left,int Right) reach)
        {
            bool Active(MeshRenderer renderer)=>renderer.enabled && !renderer.forceRenderingOff &&
                renderer.shadowCastingMode!=ShadowCastingMode.ShadowsOnly &&
                renderer.sharedMaterial && renderer.sharedMaterial.shader.isSupported &&
                renderer.gameObject.activeInHierarchy && (lens.cullingMask & (1<<renderer.gameObject.layer))!=0;
            // Inspect the bound visual mesh, including any live apron cut.
            // Both surfaces upload a single triangle submesh without CPU readback.
            static uint SurfaceIndices(Mesh surface,string name)
            {
                if (!surface || surface.name!=name || surface.subMeshCount!=1 ||
                    surface.GetTopology(0)!=MeshTopology.Triangles)
                    throw new InvalidOperationException("Missing triangle surface "+name);
                uint indices=surface.GetIndexCount(0);
                RequireStage(surface.vertexCount>=3 && indices>=3 && indices%3==0,
                    $"{name} vertices={surface.vertexCount} indices={indices}");
                return indices;
            }
            var renderers=GetComponentsInChildren<MeshRenderer>();
            var shore=renderers.Single(r=>r.name=="Tidal approaches and waterline strata" && Active(r));
            var mesh=shore.GetComponent<MeshFilter>().sharedMesh;
            uint bankIndices=SurfaceIndices(mesh,shore.name);
            var ground=shore.sharedMaterial ?? throw new InvalidOperationException("Missing bank material");
            RequireStage(ground.name=="Basalt" && ground.HasProperty("_BankFloor") &&
                ground.GetFloat("_Surface")==1 && ground.GetFloat("_FlushDeck")>.5f,
                "active bank surface");
            var area=ground.GetVector("_BankArea");
            int bankWidth=Mathf.RoundToInt(area.z*1000);
            bool floor=ground.GetTexture("_BankFloor") is Texture2D atlas && atlas.width>1 && atlas.height>1 &&
                bankWidth==map.Coast.Right-map.Coast.Left && area.w>0 &&
                Mathf.RoundToInt(area.x*1000)==map.Coast.Left-RidgeLayout.OriginX &&
                Mathf.RoundToInt(area.y*1000)==map.MainY-map.Coast.Bottom;
            static bool Bound(Material material,string slot,string asset)=>
                material.GetTexture(slot) is Texture value && value==Resources.Load<Texture2D>("Valley/"+asset);
            bool litter=ground.GetFloat("_LitterMetres")>0 && Bound(ground,"_Litter","BankLitter") &&
                Bound(ground,"_LitterResponse","BankLitterResponse");
            bool ballast=ground.GetFloat("_BallastMetres")>0 && Bound(ground,"_Ballast","BankBallast") &&
                Bound(ground,"_BallastResponse","BankBallastResponse");
            bool loam=ground.GetFloat("_LoamMetres")>0 && Bound(ground,"_Loam","BankLoam") &&
                Bound(ground,"_LoamResponse","BankLoamResponse");
            bool track=ground.GetFloat("_TrackBedMetres")>0 && Bound(ground,"_TrackBed","BankTrackBed") &&
                Bound(ground,"_TrackBedResponse","BankTrackBedResponse");
            Debug.Log($"Stage ground floor={floor} litter={litter} ballast={ballast} loam={loam} track={track} shader={ground.shader.name}");
            bool habitat=ground.GetFloat("_Cultivated")>.5f && ground.GetFloat("_ParcelDepth")>0 &&
                ground.GetTexture("_Parcels") is Texture2D parcels && parcels.width>1 && parcels.height>1 &&
                ground.GetTexture("_Habitat") is Texture2D roots && roots.width>1 && roots.height>1 &&
                roots!=parcels && ground.GetFloat("_CanopyMix")>0 && Bound(ground,"_Canopy","Canopy");
            bool heights=Bound(ground,"_StoneHeight","rock_face_03_Displacement") &&
                Bound(ground,"_SoilHeight","rocky_terrain_02_Displacement") &&
                Bound(ground,"_AsphaltHeight","worn_asphalt_Displacement");
            var valley=ridge!.Valley;
            var trees=valley.CampusFoliage;
            bool foliage=trees.GetFloat("_FlushDeck")>.5f && trees.GetFloat("_LitterMetres")>0 &&
                Bound(trees,"_BranchMap","Grove") && Bound(trees,"_BranchBump","Grove_nor_gl") &&
                Bound(trees,"_FrondMap","Understory") && Bound(trees,"_FrondBump","Understory_nor_gl") &&
                Bound(trees,"_Bark","pine_tree_01_bark_diff_1k") && Bound(trees,"_BarkBump","pine_tree_01_bark_nor_gl_1k");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                bool planted=false;
                for(int i=0;i<map.GroveCount && !planted;i++)
                {
                    var grove=map.Grove(bank,i);
                    var near=RidgeField.World(grove.X,grove.Y,map.Station);
                    planted=valley.TryGroveTrunk(RidgeFeature.Grove(bank,i),near,out _,out float height) && height>0;
                }
                foliage&=planted;
            }
            // The fixed wake strips stop before the surveyed channel. Only
            // its actual mesh can span the meanders and reach the tidal mouth.
            var channel=renderers.Where(r=>r.name=="Current" && r.transform.parent==shore.transform.parent && Active(r))
                .Select(r=>r.GetComponent<MeshFilter>().sharedMesh)
                .Single(m=>m.bounds.max.z*1000>RidgeMap.DrainageStart);
            uint channelIndices=SurfaceIndices(channel,"Current");
            int channelEnd=Mathf.RoundToInt(channel.bounds.max.z*1000);
            int channelSpan=Mathf.RoundToInt(channel.bounds.size.x*1000);
            Debug.Log($"Stage terrain bankVertices={mesh.vertexCount} bankIndices={bankIndices} bankTriangles={bankIndices/3} "+
                $"bankWidthMm={bankWidth} channelVertices={channel.vertexCount} channelIndices={channelIndices} "+
                $"channelTriangles={channelIndices/3} channelEndMm={channelEnd} channelSpanMm={channelSpan} "+
                $"habitat={habitat} heights={heights} foliage={foliage}");
            RequireStage(floor && litter && ballast && loam && track && habitat && heights && foliage &&
                channelEnd==map.MainY-map.ShelfTop &&
                Mathf.RoundToInt(channel.bounds.min.x*1000)<=reach.Left &&
                Mathf.RoundToInt(channel.bounds.max.x*1000)>=reach.Right,"rendered catchment and terrain treatments");
        }

        // Ordinary signed player. No save, replay, scenario, custom rule,
        // preset or private camera is supplied. Match only the random draws
        // of an earlier run when explicitly repeating a comparison.
        private IEnumerator StageMenu(string folder)
        {
            RequireStage(localSettings.OrdinarySession && library!=null && library.List().Length==0 &&
                board==null && view==null && watch==null && session==null &&
                adminNext.Digest==RidgeConfig.Standard.Digest &&
                RidgeLocalSettings.Fields.All(f=>localSettings[f]==f.Default && !localSettings.IsLocked(f.Key)),
                "ordinary fresh lobby");
            var prior=Environment.GetEnvironmentVariable("CROSSING_STAGE_DRAWS");
            repeatDraws=prior!=null;
            menuDraws=prior==null ? new int[2] : prior.Split(',').Select(int.Parse).ToArray();
            RequireStage(menuDraws.Length==2,"random draws");
            enabled=false; // Advance the production desk once per requested frame.
            const int width=1920, height=1080;
            var lens=ridge!.Lens;
            var surface=new RenderTexture(width,height,24,ViewRig.SceneFormat);
            RequireStage(lens.allowHDR && QualitySettings.activeColorSpace==ColorSpace.Linear &&
                GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline &&
                pipeline.supportsHDR && pipeline.hdrColorBufferPrecision==HDRColorBufferPrecision._64Bits &&
                surface.Create() && surface.graphicsFormat==ViewRig.SceneFormat && !surface.sRGB,"scene format");
            lens.targetTexture=surface;
            lens.aspect=(float)width/height;
            var cameras=GetComponentsInChildren<Camera>(true).OrderBy(c=>c.depth).ToArray();
            var request=new RenderPipeline.StandardRequest();
            int rendered=0,highlandViews=0,highlandHits=0,highlandOverviews=0;
            void Rendered(ScriptableRenderContext context,Camera camera)
            {
                if (camera==lens && camera.targetTexture==surface) rendered++;
            }
            RenderPipelineManager.endCameraRendering+=Rendered;
            try
            {
                ui.LayoutOnly=true;
                ui.Begin(-Vector2.one);
                ui.BeginLayout(width,height,-Vector2.one);
                // Test visible control centres independently of the menu
                // builder, including any controls covering them.
                void Press(float x,float y,string name)
                {
                    ui.BeginLayout(width,height,-Vector2.one);
                    DrawRidge();
                    var point=ui.Actual(new Rect(x,ui.H*.5f+y,1,1)).center;
                    RequireStage(SheetReady && !FieldPointer && ui.Hit(point,false) && ui.Hit(point,true),name);
                }
                Press(ui.W-248,225,"Watch AI vs AI hit");
                ui.LayoutOnly=false;
                RequireStage(watch!=null && watchPov==RidgeWatch.All && !watch.Playback &&
                    view!=null && view.PublicAudience && session==null &&
                    board==null && view.Layout.Span==0 && view.Layout.Capacity==RidgeMap.MaxStarts &&
                    view.Layout.FreePlacement && view.Layout.Expanded && view.Layout.Rich &&
                    view.Layout.GroveCount>0 && view.Layout.CoverCount==RidgeConfig.Standard.CoverCount &&
                    view.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                    view.Config.Digest==RidgeConfig.Standard.Digest &&
                    audienceCapture!=null && menuDraw==2,"Watch AI vs AI result "+message);
                var match=watch!;
                var map=view!.Layout;
                int rolledSeed=menuDraws[0]&int.MaxValue;
                string draws=string.Join(",",menuDraws);
                var reach=StageGeometry(map,rolledSeed,view.Config.CoverCount);
                bool atDefaults=RidgeLocalSettings.Fields.All(f=>localSettings[f]==f.Default && !localSettings.IsLocked(f.Key));
                string catalogue=string.Join(",",RidgeLocalSettings.Fields.Select(f=>f.Key+":"+
                    f.Default.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Debug.Log($"Stage defaults ordinary={localSettings.OrdinarySession} defaults={atDefaults} "+
                    $"standardRules={RidgeConfig.Standard.Digest} guardSpeedMmPerSecond={view.GuardSpeedMmPerSecond} local={catalogue}");
                RequireStage(localSettings.OrdinarySession && atDefaults,"unchanged menu settings");
                menuDraws=null;
                File.WriteAllText(Path.Combine(folder,"settings.txt"),localSettings.EffectiveRows());
                var approach=StageApproach(map,out bool relief);
                Debug.Log($"Stage menu draws={draws} repeated={repeatDraws} board={map.Code} v={RidgeMap.Version} "+
                    $"width={map.Width} height={map.Height} relief={relief} pov={watchPov} rules={view.Config.Digest} "+
                    $"sky={RidgeTactics.Sky(RidgeTactics.Phase(view.Config,view.Tick))} quality={QualitySettings.names[QualitySettings.GetQualityLevel()]}");
                var camera=ridge.CameraPath;
                var grove=map.Grove(0,map.GroveCount-1);
                var quay=StageShore(map);
                int guardId=0;
                Time.captureDeltaTime=1f/Duel.Rate;
                using var log=new StreamWriter(Path.Combine(folder,"frames.csv"));
                log.WriteLine("frame,tick,applied,x,y,z,qx,qy,qz,qw,fov,range,scale,width,height");
                for (int i=0;i<=18*Duel.Rate;i++)
                {
                    if (i!=0)
                    {
                        // Publish one live tick. A small positive second poll
                        // collects the completed grant without issuing another.
                        int tick=match.Tick;
                        RequireStage(AdvanceWatch(1000000/Duel.Rate+1),"live grant");
                        match.DrainLive();
                        RequireStage(AdvanceWatch(1) && match.Tick==tick+1 && view.Tick==match.Tick,"live publication");
                    }
                    if (i==Duel.Rate) WatchBase(0);
                    if (i==3*Duel.Rate) camera.SurveyFocus(grove.X,grove.Y);
                    if (i==5*Duel.Rate) camera.SurveyFocus(quay.X,quay.Y);
                    if (i==7*Duel.Rate) WatchBase(1);
                    if (i==9*Duel.Rate) ridge.SetMode(0);
                    // Keep the first eleven seconds comparable. Use the game
                    // lens and real pan, orbit and wheel gestures for the
                    // ~35 m approach and ~5.9 m inspection at the same FOV.
                    if (i==331) camera.SurveyFocus(approach.X,approach.Y+RidgeMap.ReliefCollar);
                    if (i>=331 && i<376) camera.Orbit(-2);
                    if (i==370)
                    {
                        camera.Tilt(-4);
                        camera.Zoom(5.4f,lens.pixelRect.center);
                    }
                    if (i>=380 && i<401) camera.Pan(Vector2.right*.20f,1f/Duel.Rate,false);
                    if (i==401)
                    {
                        var target=StageGuard(view);
                        guardId=target.Id;
                        camera.SurveyFocus(target.X,target.Y);
                    }
                    if (i>=401 && i<446) camera.Orbit(1);
                    if (i==440)
                    {
                        camera.Tilt(-9);
                        camera.Zoom(15.46f,lens.pixelRect.center);
                    }
                    if (i>=440 && i<480)
                    {
                        var actor=view.ReportedContact(guardId) ?? throw new InvalidOperationException("Lost patrol");
                        var aim=RidgeField.World(actor.X,actor.Y,map.Station);
                        var pose=new RidgeCamera.ReturnView(camera);
                        var delta=Quaternion.Euler(0,-pose.Yaw,0)*(aim-pose.Centre);
                        camera.Pan(new Vector2(delta.x,delta.z)*(8f/camera.Distance),1f/Duel.Rate,true);
                    }
                    if (i==480)
                    {
                        camera.Tilt(13);
                        ridge.SetMode(0);
                    }
                    // Opening, grove, coast, approach, patrol and both
                    // full maps. Empty local views confer no evidence.
                    var highland=i is 0 or 144 or 204 or 330 or 390 or 462 or 540 ?
                        ridge.Valley.InspectHighland(lens,view!) : null;
                    LateUpdate();
                    foreach (var c in cameras)
                    {
                        if (!c.enabled || !c.targetTexture) continue;
                        request.destination=c.targetTexture;
                        RenderPipeline.SubmitRenderRequest(c,request);
                    }
                    RequireStage(rendered==i+1 && lens.targetTexture==surface && ridge.AppliedQuality &&
                        RidgeOutput.Observed && RidgeOutput.Width>0 && RidgeOutput.Height>0,"main camera submission");
                    if (i==330 || i==540) StageOverview(lens,map);
                    if(highland!=null)
                    {
                        highlandViews++;
                        if(highland.Read())
                        {
                            highlandHits++;
                            if(i==330 || i==540) highlandOverviews++;
                        }
                    }
                    if (i==462)
                    {
                        var actor=view.ReportedContact(guardId)!;
                        RequireStage(ridge.TryPose(view,actor,out var aim),"submitted patrol pose");
                        aim.y+=map.Scale.For(view.FactionOf(actor.Seat),actor.Kind).HeightM*.5f;
                        RequireStage(actor.Kind==Hull.Patrol && actor.Health>0 && StageFramed(lens,aim),
                            "live patrol in view");
                        Debug.Log($"Stage inspection patrol={actor.Id} seat={actor.Seat} at={actor.X},{actor.Y}");
                    }
                    if (i==0) StageTerrain(map,lens,reach);
                    var p=lens.transform.position;
                    var q=lens.transform.rotation;
                    log.WriteLine(FormattableString.Invariant($"{i},{match.Tick},{match.Applied},{p.x:R},{p.y:R},{p.z:R},{q.x:R},{q.y:R},{q.z:R},{q.w:R},{lens.fieldOfView:R},{camera.Distance:R},{RidgeOutput.Scale:R},{RidgeOutput.Width},{RidgeOutput.Height}"));
                    if (i%2==0)
                    {
                        var display=ViewRig.DisplayCopy(surface);
                        try
                        {
                            var image=ViewRig.ReadDisplay(display);
                            try { File.WriteAllBytes(Path.Combine(folder,$"menu-{i:D3}.png"),image.EncodeToPNG()); }
                            finally { Destroy(image); }
                        }
                        finally { RenderTexture.ReleaseTemporary(display); }
                    }
                    yield return null;
                }
                Debug.Log($"Stage highland sampled={highlandViews} mainCrownViews={highlandHits} overviewCrownViews={highlandOverviews} pixels=unknown");
                RequireStage(highlandOverviews>0,"missing surveyed crown submission on the full map");
                var recording=match.CaptureAfterBatch(audienceCapture!);
                recording.Verify();
                RequireStage(!recording.Staged && recording.Seed==rolledSeed &&
                    recording.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                    recording.EndTick==match.Tick && recording.InputCount==match.Applied,
                    "live menu recording");
                File.WriteAllBytes(Path.Combine(folder,"menu.rcm"),recording.Encode());
                Debug.Log($"Stage menu complete frames={rendered} tick={match.Tick} applied={match.Applied} replay={recording.FinalFingerprint}");
            }
            finally
            {
                RenderPipelineManager.endCameraRendering-=Rendered;
                Time.captureDeltaTime=0;
                lens.targetTexture=null;
                surface.Release();
                Destroy(surface);
                Leave();
            }
        }

        private IEnumerator StageMatch()
        {
            RequireStage(localSettings.OrdinarySession && library!=null && library.List().Length==0,"clean defaults");
            const int seed=68231;
            RequireStage(RidgeMap.TryRollBoard(seed,false,adminNext.CoverCount,null,out var survey) && board==null,"board");
            menuDraws=new[]{seed};
            repeatDraws=true;
            Begin(true);
            RequireStage(menuDraw==1 && board==null,"ordinary Solo roll");
            menuDraws=null;
            while (view==null)
            {
                RequireStage(session!=null,"handshake "+message);
                yield return null;
            }
            var start=view;
            RequireStage(session?.Link!=null && start is {Solo:true,Seat:0,Tick:0,Plan:0} &&
                start.Config.Digest==RidgeConfig.Standard.Digest && start.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                start.Layout.FreePlacement && start.Layout.Blueprint()==survey.Blueprint(),"ordinary AI match");
            var hq=RidgeHomestead.FoundingHQ(start,0) ?? throw new InvalidDataException("Missing HQ");
            var lead=start.Units.Single(c=>c.Kind==Hull.Lead);
            RequireStage(RidgeHomestead.Survey(start,hq.X,hq.Y,hq.Heading).Allowed &&
                start.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>RidgeHomestead.CanPlaceCrew(start,c.Id,c.X,c.Y)),
                "initial deployment");
            // The helper must reject overlap before it advances the clock.
            var invalid=new Directive(Maneuver.FoundHome,lead.Id,hq.X,hq.Y,flags:OrderFlags.Exact);
            foreach (var step in StageOrder(invalid,RidgeOrderStage.Refused)) yield return step;
            RequireStage(view is {Tick:0,Plan:0} && view.Units.Any(c=>c.Id==lead.Id && c.X==lead.X && c.Y==lead.Y),
                "invalid deployment advanced");
            // Post one ordinary guard at each public starting seam. The AI's actual draw stays private.
            var guards=start.Units.Where(c=>c.Kind==Hull.Patrol).ToArray();
            for (int i=0;i<RidgeMap.StartsPerBank;i++)
            {
                int node=RidgeLayout.HomeNode(RidgeLayout.Candidate(1,i));
                var p=start.Layout.PickupAt(node,RidgeLayout.SlotCount/2);
                int x=p.X+start.Config.Reach(Hull.Patrol)/2;
                RequireStage(RidgeHomestead.CanPlaceCrew(view!,guards[i].Id,x,p.Y),"guard site");
                var order=new Directive(Maneuver.FoundHome,guards[i].Id,x,p.Y,flags:OrderFlags.Exact);
                foreach (var step in StageOrder(order)) yield return step;
            }
            foreach (var step in StageOrder(new Directive(Maneuver.Commit,1))) yield return step;
            while (view is {Tick:0,DeploymentConflict:false}) yield return null;
            RequireStage(view is {Tick:>0,Plan:1},"deployment conflict");
            const int reserve=RidgeStanding.ReserveStep;
            foreach (var step in StageOrder(new Directive(Maneuver.Reserve,0,reserve))) yield return step;
            while (stageDamage==0 || view!.Tick<=start.Config.ThinkTicks)
            {
                if (view==null || view.Winner>=0) throw new InvalidDataException("Match ended before combat");
                yield return null;
            }
            foreach (var step in StageOrder(new Directive(Maneuver.Pause,1))) yield return step;
            while (view is {Paused:false}) yield return null;
            RequireStage(CanSaveMatch && view?.KeepAlloy==reserve,"accepted command");
            int tick=view!.Tick;
            // No yield or poll between Save and Leave. The retiring
            // session, not a frame wait, owns the pending request.
            SaveMatch();
            foreach (var step in StageReturn()) yield return step;
            RequireStage(!ShowingWriteWarning && pendingWarning==null && LibraryAlert.Length==0,
                "confirmed save reported a warning");
            var entry=Highlighted!;
            var archive=library!.Read(entry.Id);
            archive.Verify();
            RequireStage(!archive.Staged && archive.StartTick==0 && archive.EndTick==tick &&
                Enumerable.Range(0,archive.InputCount).Select(archive.Input).Any(input=>
                    input.Seat==1 && input.Tick>0 && input.Origin==InputOrigin.Decision && input.Accepted),"AI progression");
            EnterPosition(entry);
            while (view==null)
            {
                RequireStage(session!=null,"reload "+message);
                yield return null;
            }
            RequireStage(view.Paused && view.Tick==tick && view.KeepAlloy==reserve && view.Layout.Code==survey.Code,
                "saved position");
            // Deliberately invalid. The helper must reject the title.
            // Its response can arrive after the last poll of this session.
            RequireStage(CanSaveMatch,"restored save access");
            matchName="<bad title>";
            SaveMatch();
            foreach (var step in StageReturn(entry.Id)) yield return step;
            // Batch mode has no guaranteed IMGUI repaint. Exercise the
            // ordinary pre-paint handoff after input, without claiming display.
            if (pendingWarning!=null)
            {
                libraryNote="Staged library error";
                ShowWriteWarning();
                RequireStage(pendingWarning!=null && LibraryAlert==libraryNote,"write hid library error");
                libraryNote="";
                ShowWriteWarning();
            }
            RequireStage(ShowingWriteWarning && pendingWarning==null && libraryNote.Length==0 &&
                LibraryAlert=="A save or recording could not be written.","missed write refusal");
            foreach (var step in StageLibraryPressure(entry.Id)) yield return step;
            ReviewMatch(Highlighted!);
            while (LibraryBusy) yield return null;
            RequireStage(watch is {Playback:true,Tick:0},"replay opening "+libraryNote);
            SwitchReport(0);
            ReplaySeek(tick);
            RequireStage(watch?.Finished==true && watch.Applied==archive.InputCount &&
                view?.Tick==tick && view.KeepAlloy==reserve,"replay endpoint");
            // Staged outcomes on real close paths. A failure finishing after
            // its panel closes must not expose details to another reader.
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=Task.FromResult((true,"private detail")) };
            CloseIssue();
            while (retiring!=null) yield return null;
            RequireStage(pendingWarning==null,"successful capture reported a warning");
            var late=new TaskCompletionSource<(bool Saved,string Note)>(TaskCreationOptions.RunContinuationsAsynchronously);
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=late.Task };
            Retire(late.Task);
            CloseIssue();
            late.SetResult((false,"private detail"));
            while (retiring!=null) yield return null;
            ShowWriteWarning();
            RequireStage(pendingWarning=="A replay or private capture could not be saved." && watch!=null,
                "late issue outcome in replacement view");
            writingReplay=Task.FromResult((false,"private replay detail"));
            Leave();
            while (retiring!=null) yield return null;
            ShowWriteWarning();
            RequireStage(session==null && watch==null && !LibraryBusy && ShowingWriteWarning &&
                pendingWarning==null && message==SeveralWrites,"closed replay and capture coalescing");
            Debug.Log($"Stage smoke IL2CPP {SystemInfo.graphicsDeviceType} {SystemInfo.renderingThreadingMode} "+
                $"seed={seed} board={survey.Code} invalid=refused tick={tick} damage={stageDamage} "+
                $"inputs={archive.InputCount} replay={archive.FinalFingerprint} retired={retiredHosts} "+
                "save=confirmed refusal=reported reads=revoked closed=combined");
        }
#endif
    }
}
