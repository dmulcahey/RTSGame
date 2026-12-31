#nullable enable
using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
using System.IO;
#endif
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class DuelDesk : MonoBehaviour
    {
        private readonly FieldHud ui = new FieldHud();
        private readonly List<string> addresses = new List<string> { "127.0.0.1" };
        private readonly HashSet<int> selected = new HashSet<int>();
        private CommandPost field = null!;
        private RidgeDisplay? display;
        private void OnApplicationPause(bool paused)
        {
            if (paused) ridge?.RevokeInput();
            else display?.Invalidate();
        }
        private Action toggle = null!;
        private string executable = "", message = "";
        private DuelSession? session;
        // A retired host can outlive its desk when switching to the rescue
        // exercise. Only the Unity thread touches this shutdown handle.
        private static Task? retiring;
        // Workers publish only a fixed, private-data-free outcome. Drain it
        // after the last join, including if another desk has taken over.
        private static string? retiringWarning, pendingWarning;
        private string? shownWarning;
        private const string SeveralWrites = "One or more private writes need checking.";
        private DuelView? view;
        private float resultTime;
        private Side side;
        private int address;
        private bool solo, confirming, dragging;
        private Vector2 start;
        private float until;
        private AudioSource audioBus = null!;
        private AudioClip orderSound = null!;
        private static string NameOf(Side value) => value == Side.Custodians ? "Custodians" : "Far Shore";
        private Vector2 Pointer =>
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            ui.PaintTarget!=null ? -Vector2.one :
#endif
            ui.HudPixel(FieldPixel);
        private float Scale => ui.PixelScale;
        private static string ElapsedPlay(int ticks)
        {
            int seconds=ticks/Duel.Rate;
            return seconds<3600 ? $"{seconds/60:00}:{seconds%60:00}" :
                $"{seconds/3600}:{seconds/60%60:00}:{seconds%60:00}";
        }

        internal void Open(CommandPost owner, string path, Action window)
        {
            Application.runInBackground = true;
            field = owner;
            toggle = window;
            string[] args = Environment.GetCommandLineArgs();
            string? isolated = null;
            PrepareStage(args, ref isolated);
            ConfigureMatch(path, args, isolated ?? MatchProfile);
            ApplyHudPreferences();
            display = RidgeDisplay.Open(localSettings, args);
            ridge = new RidgeField(transform,localSettings);
            RenderPipelineManager.endCameraRendering+=CameraSubmitted;
            StartSound();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (!enabled && Application.isBatchMode && Environment.GetEnvironmentVariable("CROSSING_WATCH_LIVE_DESK")=="1")
                gameObject.AddComponent<WatchDeskRepaint>();
#endif
        }

        partial void PrepareStage(string[] args, ref string? isolated);

        private void StartSound()
        {
            // Unity assigns a custom audio filter to only one endpoint per
            // object. Keep the listener at the desk pose, separate from the
            // command source, for the entire lifetime of either desk.
            var listener = new GameObject("Match listener");
            listener.transform.SetParent(transform, false);
            listener.AddComponent<AudioListener>();
            audioBus = gameObject.AddComponent<AudioSource>();
            orderSound = FieldSounds.Signal("Command", .15f, .05f, .04f, 430, 645);
            StartAttackAudio();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                    if (nic.OperationalStatus == OperationalStatus.Up)
                        foreach (var endpoint in nic.GetIPProperties().UnicastAddresses)
                        {
                            string ip = endpoint.Address.ToString();
                            if (DuelSession.Allowed(ip) && !addresses.Contains(ip)) addresses.Add(ip);
                        }
            }
            catch (Exception e) { Debug.LogWarning(e.Message); }
        }

        internal const float NoticeSeconds=4;
        private void Notice(string text)
        {
            message = text;
            until = Time.unscaledTime + NoticeSeconds;
        }

        internal DuelSession CreateSession(bool ai, string? invite = null)
        {
            var reports = localSettings.Reports;
            if (invite != null) return DuelSession.Join(side, invite, reports);
            var rules=HostOptions();
            var survey=BoardOptions();
            var created=new DuelSession(executable, side, Arena.Ridge, ai, addresses[address],
                rules, survey, library, reports:reports, pilot:ai ? soloPilot : null);
            if (ai) soloPilot=null;
            return created;
        }

        private void Begin(bool ai, bool join = false)
        {
            solo = ai;
            message = "";
            try
            {
                session = CreateSession(ai, join ? GUIUtility.systemCopyBuffer ?? "" : null);
            }
            catch (Exception e) { Notice(e.Message); }
        }

        private void Leave()
        {
            flight.Reset();
            EndWatch();
            CloseLibrary();
            ClearMonitor();
            var previous = session;
            session = null;
            view = null;
            confirming = dragging = false;
            selected.Clear();
            if (ridge != null) ResetRidge();
            message = "";
            if (previous == null) return;

            // The worker owns this exact old session, never its replacement.
            Retire(Task.Run(() =>
            {
                try { previous.Dispose(); }
                finally { ReportWriteFailure(previous.RetirementWarning); }
            }));
        }

        private static void ReportWriteFailure(string warning)
        {
            if (warning.Length!=0 && Interlocked.CompareExchange(ref retiringWarning,warning,null)!=null)
                Interlocked.Exchange(ref retiringWarning,SeveralWrites);
        }

        // A panel can close between completion and its first repaint.
        // Keep the original writer in the drain. Only an unseen result
        // needs a handoff, and its private note must stay with the panel.
        private static void RetireUnseen(Task<(bool Saved,string Note)>? write)
        {
            if (write!=null) Retire(CheckClosedWrite(write));
        }

        private static async Task CheckClosedWrite(Task<(bool Saved,string Note)> write)
        {
            if (!(await write.ConfigureAwait(false)).Saved)
                ReportWriteFailure("A replay or private capture could not be saved.");
        }

        private static void Retire(Task stop)
        {
            if (retiring == null)
            {
                retiring = stop;
                Application.quitting += FinishRetiring;
            }
            else retiring = Task.WhenAll(retiring, stop);
        }

        private static void FinishRetiring()
        {
            if (retiring == null) return;
            Application.quitting -= FinishRetiring;
            var stop = retiring;
            retiring = null;
            try { stop.GetAwaiter().GetResult(); }
            catch (Exception e) { Debug.LogException(e); }
            var warning=Interlocked.Exchange(ref retiringWarning,null);
            if (warning==null) return;
            Debug.LogWarning(warning);
            pendingWarning=pendingWarning==null ? warning : SeveralWrites;
        }

        private void ShowWriteWarning()
        {
            // Never attribute an old write to a replacement match or hide a
            // library error. The lobby and library share this one notice.
            if (pendingWarning==null || retiring!=null || watch!=null || session!=null ||
                CurrentSheet() is not (Sheet.Lobby or Sheet.Library) || LibraryBusy || libraryNote.Length!=0 ||
                (Time.unscaledTime<until && message.Length!=0)) return;
            shownWarning=pendingWarning;
            pendingWarning=null;
            Notice(shownWarning);
        }

        partial void DisposeWatch();

        private void OnDestroy()
        {
            DisposeWatch();
            RenderPipelineManager.endCameraRendering-=CameraSubmitted;
            display?.Dispose();
            Leave();
            if(monitor!=null) Destroy(monitor.gameObject);
            ridge?.Dispose();
            ReleaseAttackAudio();
            if (orderSound) Destroy(orderSound);
            if (signs) Destroy(signs);
        }

        private void OnApplicationQuit()
        {
            Leave();
            FinishRetiring();
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private int presentationFrame = -1;
#endif
        private void LateUpdate()
        {
            if (ridge == null) return;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // A seek can discard the old view, but it cannot cancel work already
            // queued for both cameras. Keep offscreen drivers on the play cadence.
            if (presentationFrame == Time.frameCount)
                throw new InvalidOperationException("Two desk presentations shared a render frame.");
            presentationFrame = Time.frameCount;
#endif
            if(FieldPointer && SheetReady && view!=null && ridge.RetireInput(view) is { } prior)
            {
                ui.SaveHits(prior.Hud);
                if(!clean && labelSubmission==prior.Stamp.Sequence)
                    prior.SaveLabels(Scale,ui.H,ridgeContacts,ridgeNodes,ridgePads);
            }
            else ridge.RevokeInput();
            ridge.Present(view,side,watch!=null && watchPov==RidgeWatch.All,watch?.SpeedTenths??RidgeWatch.Minimum,
                watch?.PlaybackPaused == true);
            ObserveIncidents();
            ridge.CameraPath.Cutaway(view,CanCommand ? selected : null,watch!=null);
            RefreshMonitor();
            ObserveIssue();
            if(dragging && !dragSurface.Matches(ridge.Lens)) dragging=false;
            if(view!=null)
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // A diagnostic setup cut can postpone plant submission until
                // its offscreen owner has validated the final camera.
                if(watchViewer!=null) { ridge.PrepareInput(Time.frameCount); return; }
#endif
                if(!ridge.PrepareView(view,Time.frameCount))
                {
                    dragging=false;
                    Notice("View incomplete. Move the camera or wait before giving an order.");
                }
            }
        }

        // URP's camera callback seals a CPU submission. GPU completion
        // and display timing have separate witnesses.
        private void CameraSubmitted(ScriptableRenderContext _,Camera camera)
        {
            if (ridge!=null && ridge.SubmitInput(camera,Time.frameCount,Time.realtimeSinceStartupAsDouble))
                input.Events.Submitted=ridge.Submitted;
        }

        private RidgeInputSystem input=null!;

        private void OnEnable()=>input=new RidgeInputSystem(keys,Application.isFocused);
        private void OnDisable()
        {
            ridge?.RevokeInput();
            input.Dispose();
            CancelPointer();
        }

        private void CancelPointer()
        {
            CloseMatch();
            ClearContactAim();
            dragging=sliding=seeking=keyboardAim=false;
            fieldGesture=FieldGesture.Context;
            captureKey=null;
        }

        private void Update()
        {
            display?.Update();
            var events=input.Events;
            try
            {
                if (events.Interrupted) CancelPointer();
                if (events.Overflow) Notice("Pointer input overflow. Repeat the action.");
                UpdateDesk();
            }
            finally
            {
                if (!events.LeftHeld) dragging=false;
                events.EndFrame();
            }
        }

        private void UpdateDesk()
        {
            if (retiring?.IsCompleted == true) FinishRetiring();
            PollLibrary();
            if (watch!=null) { WatchUpdate(); return; }
            if (session != null && !PollSession(session)) return;
            if (ui.W == 0 || Scale <= 0 || (view != null && view.Winner >= 0 && Time.unscaledTime-resultTime < 1)) return;
            if (input.Focused) RidgeInput(Pointer);
        }

        private bool PollSession(DuelSession current)
        {
            try { current.Poll(); }
            catch (Exception e) { Leave(); Notice(e.Message); return false; }
            var link = current.Link;
            // The reader publishes its terminal view before it closes.
            // Reading in reverse order cannot mistake a win for a drop.
            bool closed = link?.Closed == true;
            // Single drain for this desk. Present and HUD share this authorized snapshot.
            var latest = link?.Consume(reportReceipts);
            if (latest != null && latest != view)
            {
                if (view == null) side = latest.Own;
                if (latest.Winner >= 0 && (view == null || view.Winner < 0))
                {
                    matchNaming=false;
                    resultTime = Time.unscaledTime;
                    dragging = confirming = false;
                    selected.Clear();
                }
                bool first = view == null;
                int before=selected.Count;
                if (!first && !RidgeSelection.Reconcile(view!,latest,selected,groups))
                {
                    ridge?.RevokeInput();
                    CancelPointer();
                    painted=Sheet.None;
                }
                if (before!=selected.Count) painted=Sheet.None;
                view = latest;
                RidgeSnapshot(latest, first);
                if (first && continuedFrom!=null) AnnouncePosition(latest);
            }
            ReadOrders(link);
            if (closed && (view == null || view.Winner < 0))
            {
                string reason = link!.Status;
                Leave(); Notice(reason); return false;
            }
            return true;
        }

        private static Rect Box(Vector2 a, Vector2 b) => Rect.MinMaxRect(
            Mathf.Min(a.x,b.x), Mathf.Min(a.y,b.y), Mathf.Max(a.x,b.x), Mathf.Max(a.y,b.y));

        // Single-order handlers may consume an aim, quote or selection as
        // soon as Send returns true. A group instead stages each member and
        // commits the gesture once, after its final member.
        private bool Send(Directive order) => SendMember(order) && (!planning || PlannedNotice());

        private bool SendMember(Directive order) =>
            !planning || order.Action==Maneuver.Concede ? Transmit(order) :
            order.Action==Maneuver.Pause ? order.Unit==0 && SubmitPendingPlan() : PlanOrder(order);

        private bool SendPlan(Directive[] orders,int tick)
        {
            var link=session?.Link;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(link==null || !link.SubmitPlan(orders,tick,out long first)) return false;
            for(int i=0;i<orders.Length;i++) Submitted(link,first+i,orders[i],now);
            Submitted(link,first+orders.Length,new Directive(Maneuver.Pause,0),now);
            return true;
        }

        private bool Transmit(Directive order)
        {
            var link=session?.Link;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if (link!=null && link.Send(order,out long sequence))
            {
                Submitted(link,sequence,order,now);
                return true;
            }
            Notice("Order could not be sent.");
            return false;
        }

        private void ApplyHudPreferences()
        {
            ui.TextSize=keys.TextSize;
            ui.Display=hudSettings;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || Scale <= 0) return;
            ApplyHudPreferences();
            ui.Begin(Pointer);
            ShowWriteWarning();
            DrawRidge();
            if (!clean) DrawKeyboardAim();
            ui.DrawFocus();
        }
    }

#if (CROSSING_DIAGNOSTICS || (ENABLE_IL2CPP && UNITY_STANDALONE_OSX)) && !UNITY_EDITOR
    // The desk stays disabled in batch mode. Relay only Unity's actual
    // low-level repaint on its submitted camera. No second input loop.
    internal sealed class WatchDeskRepaint : MonoBehaviour
    {
        internal Action? Paint;
        private void OnGUI()
        {
            if (Event.current.type==EventType.Repaint) Paint?.Invoke();
        }
    }

#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
    internal sealed partial class DuelDesk
    {
        [Serializable] private sealed class LiveDeskReceipt
        {
            public string build="",board="",surveyStamp="",rules="",packet="",profile="",sheet="";
            public string frameSha256="",pixelsSha256="",sceneSha256="",scenePixelsSha256="";
            public int cycle,poll,frame,pov,tick,sight,control,contacts,events,width,height,calls,repaints;
            public long applied,submission,sent,decisions;
            public bool audience,fog;
            public Vector3 eye;
            public Quaternion rotation;
            public float distance,fov;
            public int[] inset=Array.Empty<int>(),blocks=Array.Empty<int>();
        }

        // The endpoint retains both surfaces. Intervening measured views paint
        // the same HUD without a texture copy, file writes or synchronous readback.
        private ulong RenderLiveDesk(int cycle,int poll,int pov,RenderTexture target,string folder,Action submit,bool endpoint=true)
        {
            var relay=GetComponent<WatchDeskRepaint>();
            var live=watch ?? throw new InvalidDataException("No live Watch.");
            var shown=view ?? throw new InvalidDataException("No live report.");
            var fieldView=ridge ?? throw new InvalidDataException("No live field.");
            var lens=fieldView.Lens;
            int frame=Time.frameCount,tick=live.Tick,calls=0,repaints=0;
            long applied=live.Applied;
            ulong stamp=0;
            bool paintedDesk=false;
            bool audience=freshMenu && pov==RidgeWatch.All;
            int shot=freshMenu ? pov+1 : cycle;
            bool Authorized() => !enabled && Application.isBatchMode && Time.frameCount==frame &&
                watch==live && !live.Playback && !live.Reviewing && live.Tick==tick &&
                (endpoint ? tick==live.LiveStop : !freshMenu && cycle==1 && pov==0 && tick>0 && tick<live.LiveStop) &&
                live.Applied==applied && !live.Finished && session==null && !CanCommand &&
                view==shown && watchPov==pov && shown.IsAllSeatsObserver==audience && shown.Tick==tick &&
                (audience ? activeLedger.Seat==0 && secondLedger?.Seat==1 :
                    (pov==0 || freshMenu && pov==1) && shown.Seat==pov && shown.SightMask==(1<<pov) &&
                    shown.ControlMask==(1<<pov) && activeLedger.Seat==pov && secondLedger==null) &&
                selected.Count==0 && submitted==0 && decided==0 &&
                CurrentSheet()==Sheet.Watch && hudSettings.Profile==HudProfile.Balanced &&
                !ui.LayoutOnly && ui.PaintTarget==null && ridge==fieldView && lens==fieldView.Lens &&
                target.IsCreated() && lens.targetTexture==target && lens.pixelRect==new Rect(0,0,target.width,target.height);
            if (!relay || relay.Paint!=null || !Authorized() || PlantPass.Surfaces is not { Failed:false } ||
                target.width!=1920 || target.height!=1080 || target.graphicsFormat!=ViewRig.SceneFormat ||
                target.antiAliasing!=1 || target.dimension!=TextureDimension.Tex2D || target.volumeDepth!=1)
                throw new InvalidDataException("Unbound private live Watch HUD.");
            string Identity()=>audience ? live.DisplayFingerprint : PacketHash(shown);
            var packet=endpoint ? Identity() : "";
            var desc=target.descriptor;
            desc.depthStencilFormat=UnityEngine.Experimental.Rendering.GraphicsFormat.None;
            var scene=endpoint ? new RenderTexture(desc) : null;
            void Repaint()
            {
                var span=GUIUtility.GUIToScreenPoint(new Vector2(target.width,target.height))-
                    GUIUtility.GUIToScreenPoint(Vector2.zero);
                if (++repaints!=1 || !Authorized() || RenderTexture.active!=target ||
                    !GUI.matrix.Equals(Matrix4x4.identity) || !span.Equals(new Vector2(target.width,target.height)) ||
                    fieldView.InputReport(shown)!=shown || stamp!=fieldView.SubmittedSequence) return;
                ui.PaintTarget=target;
                try
                {
                    OnGUI();
                    paintedDesk=painted==Sheet.Watch && ui.FontsReady &&
                        Mathf.RoundToInt(ui.W*Scale)==target.width && Mathf.RoundToInt(ui.H*Scale)==target.height;
                }
                finally { ui.PaintTarget=null; }
            }
            void Native(ScriptableRenderContext context,Camera camera)
            {
                if (camera!=lens) return;
                if (++calls!=1 || !Authorized() || PlantPass.Requested!=lens ||
                    fieldView.InputReport(shown)!=shown || fieldView.SubmittedSequence==0) return;
                stamp=fieldView.SubmittedSequence;
                var cmd=CommandBufferPool.Get("Live Watch desk");
                relay.Paint=Repaint;
                try
                {
                    // Same exposed FP16 pixels, copied before repaint. Both
                    // operations precede the existing viewer completion marker.
                    if(scene!=null) cmd.CopyTexture(target,scene);
                    cmd.SetRenderTarget(target);
                    cmd.DrawRendererList(context.CreateUIOverlayRendererList(lens,UISubset.LowLevel));
                    context.ExecuteCommandBuffer(cmd);
                    context.Submit();
                }
                finally { relay.Paint=null; CommandBufferPool.Release(cmd); }
            }
            try
            {
                if (scene!=null && (!scene.Create() || scene.width!=target.width || scene.height!=target.height ||
                    scene.graphicsFormat!=target.graphicsFormat || scene.sRGB))
                    throw new InvalidDataException("Unexpected live desk control texture.");
                RenderPipelineManager.endCameraRendering+=Native;
                try { submit(); }
                finally { RenderPipelineManager.endCameraRendering-=Native; }
                if (!paintedDesk || calls!=1 || repaints!=1 || !Authorized() || fieldView.InputReport(shown)!=shown ||
                    fieldView.SubmittedSequence!=stamp || stamp==0 || endpoint && Identity()!=packet)
                    throw new InvalidDataException($"Live desk mismatch cycle={cycle} frame={frame} tick={tick} calls={calls} repaints={repaints} painted={paintedDesk} stamp={stamp}.");
                if(!endpoint) return stamp;
                if(scene==null) throw new InvalidDataException("Lost live desk control texture.");
                var controls=new List<FieldHud.HitKey>();
                ui.SaveHits(controls);
                var boxes=new List<int>(controls.Count*4);
                foreach(var key in controls)
                {
                    var rect=key.Pixels;
                    if(rect.width<=0 || rect.height<=0) continue;
                    if (!ui.Hit(rect.center,false)) throw new InvalidDataException("Watch control center is unblocked.");
                    boxes.AddRange(Pixels(rect));
                }
                var row=new LiveDeskReceipt {
                    build=Application.buildGUID,cycle=cycle,poll=poll,frame=frame,pov=pov,tick=tick,applied=applied,
                    packet=packet,board=shown.Layout.Code,surveyStamp=shown.Layout.SurveyStamp.ToString("X16",System.Globalization.CultureInfo.InvariantCulture),
                    rules=shown.Config.Digest,sight=shown.SightMask,
                    control=shown.ControlMask,audience=shown.IsAllSeatsObserver,fog=shown.Config.Fog,
                    contacts=shown.Contacts.Length,events=shown.Events.Length,profile=hudSettings.Profile.ToString(),
                    sheet=painted.ToString(),submission=checked((long)stamp),sent=submitted,decisions=decided,
                    calls=calls,repaints=repaints,width=target.width,height=target.height,blocks=boxes.ToArray(),
                    inset=Pixels(ui.Actual(InsetFrame(shown.Layout))),eye=lens.transform.position,
                    rotation=lens.transform.rotation,distance=fieldView.CameraPath.Distance,fov=lens.fieldOfView
                };
                var unpainted=WatchImage(scene,out row.scenePixelsSha256);
                var desk=WatchImage(target,out row.pixelsSha256);
                if(row.scenePixelsSha256==row.pixelsSha256 || !Authorized())
                    throw new InvalidDataException("Missing or stale live Watch repaint.");
                row.sceneSha256=WatchDigest(unpainted);
                row.frameSha256=WatchDigest(desk);
                Save($"scene-{shot}.png",unpainted);
                Save($"desk-{shot}.png",desk);
                Save($"desk-{shot}.json",System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(row)));
                Debug.Log($"LIVE DESK cycle={cycle} frame={frame} tick={tick} pov={pov} stamp={stamp} packet={packet} scene={row.sceneSha256} desk={row.frameSha256}");
                return stamp;
            }
            finally { if(scene!=null) PlantPass.RetireSurface(scene); }

            static int[] Pixels(Rect r) => new[] {(int)r.x,(int)r.y,(int)r.width,(int)r.height};
            void Save(string name,byte[] bytes)
            {
                using var file=File.Open(Path.Combine(folder,name),FileMode.CreateNew,FileAccess.Write);
                file.Write(bytes,0,bytes.Length);
            }
        }
    }
#endif
}
