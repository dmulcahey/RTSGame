#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Both lenses see the actual rescue valley. Millimetres on the wire are
    // relative to the northwest corner of the original bridge deck.
    internal sealed class RidgeField : IDisposable
    {
        private readonly ValleyScene valley;
        private readonly RidgeSceneClock scenery;
        internal ValleyScene Valley => valley;
        private RidgeMap layout = RidgeMap.Reference;
        private readonly ViewRig rig;
        private readonly RidgePlanting.Submissions plants;
        private readonly Mesh carrier;
        // The lobby rigs become the first visible instance of each design.
        // Additional participants need independent articulated poses and paint.
        private sealed class LeadActor : IDisposable
        {
            internal readonly Transform Root;
            internal readonly RidgeFilm Model;
            internal readonly bool Small;
            private readonly Material? paint;
            private float fold=.075f;
            private RidgeActorKey? actor;

            internal LeadActor(Transform parent,Mesh carrier,bool small)
            {
                Small=small;
                if(small)
                {
                    Model=new RidgeFilm(parent,true);
                    Root=Model.Root;
                }
                else
                {
                    paint=WalkerFactory.Paint(false);
                    paint.SetVector("_StripeTint",new Vector4(.045f,.19f,.62f,0));
                    paint.SetFloat("_UnitSerial",0);
                    Root=new GameObject("April | field carrier").transform;
                    Root.SetParent(parent,false);
                    Root.gameObject.AddComponent<MeshFilter>().sharedMesh=carrier;
                    Root.gameObject.AddComponent<MeshRenderer>().sharedMaterial=paint;
                    Model=new RidgeFilm(Root,false);
                }
                foreach(var part in Root.GetComponentsInChildren<Transform>(true)) part.gameObject.layer=8;
            }

            internal void Hide()
            {
                if(Root.gameObject.activeSelf) Model.Pose(0,Small ? .075f : 0,0);
                Show(Root,false);
                fold=.075f;
                actor=null;
            }

            internal void Place(in RidgeMotion.Pose pose,in RidgeActorKey key,float dt,float time,
                RidgeScaleSnapshot scale)
            {
                Show(Root,true);
                Root.SetPositionAndRotation(pose.Position,pose.Rotation);
                if(Small)
                {
                    if(!actor.HasValue || !key.Equals(actor.Value)) fold=.075f;
                    actor=key;
                    Model.SetLintelGameplay(true,scale);
                    fold=Mathf.MoveTowards(fold,pose.Weight>0 ? .18f : .075f,dt*.72f);
                    Model.Pose(pose.Travel,fold,pose.Damage,pose.ContactPlane,pose.Flight);
                }
                else Mount(pose,time,scale);
            }

            internal void Mount(in RidgeMotion.Pose pose,float time,RidgeScaleSnapshot scale)
            {
                var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Lead,scale);
                float walking=pose.Travel/fit.Stride;
                var swing=pose.Flight;
                swing.w=-fit.Body.x/fit.Body.z;
                paint!.SetFloat("_Motion",pose.Weight);
                paint.SetFloat("_Stride",walking);
                paint.SetVector("_HeavyPlant",pose.ContactPlane);
                paint.SetVector("_HeavySwing",swing);
                Model.SeatCarrier(Root,fit,walking,pose.Weight,time);
                Model.Pose(walking,pose.Weight,pose.Damage);
            }

            public void Dispose()
            {
                Model.Dispose();
                if(paint!=null)
                {
                    Object.Destroy(paint);
                    Object.Destroy(Root.gameObject);
                }
            }
        }

        private readonly List<LeadActor> leads=new();
        private readonly LeadActor april,lintel;
        private LeadActor?[] assigned=Array.Empty<LeadActor?>();
        private readonly AmbientMode oldAmbient = RenderSettings.ambientMode;
        private readonly Color oldSky = RenderSettings.ambientSkyColor;
        private readonly Color oldHorizon = RenderSettings.ambientEquatorColor;
        private readonly Color oldDeck = RenderSettings.ambientGroundColor;
        private readonly ReflectionProbe[] probes;
        internal const int FirstWorkyard = 3;
        private readonly SurveyReflections surveyReflections=new();
        // Public six-face work requires a registered, supervised viewer.
        // Isolated terrain images keep their original sky-only comparison.
        internal static bool ProbeAllowed =>
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            RidgePlanting.Submissions.ProbeBudgetKnown && !RidgePlanting.LandscapeEnvelope.Active &&
            PlantPass.Admission!=null && PlantPass.Surfaces is { Failed:false } &&
            Application.isBatchMode && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal &&
            SystemInfo.supportsAsyncGPUReadback && DeckPixels<=SystemInfo.maxCubemapSize &&
            SystemInfo.IsFormatSupported(ProbeFormat,GraphicsFormatUsage.ReadPixels);
#else
            false;
#endif
        internal bool SurveyPending=>ProbeInFlight ||
            (ProbeAllowed && surveyReflections.Pending(layout,presented==null,probes));
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // A private fixed camera path. Null counts exactly the samples the player submits.
        internal const string ConfluenceDigest="8601c29c9e65e2b2c2af41d193c913ebe6e920a68dd8bfc23ef92193732f7627";
        internal const string RevealDigest="58fa6119da6ced47a4d2c3c860dab4185d57c6a35199c776302ff017e2cb58b5";
        internal const string CliffDigest="fbae39bc3ade8b49cfd7855a0bbc8a2608d138ac58b39bc49933d618341a9ea5";
        internal const float CliffLift=1.092083f;
        internal const int ConfluenceCount=37;
        internal static bool VariableMirror(string? digest) => digest==RevealDigest || digest==CliffDigest;
        internal static bool MirrorRequired(string? digest,int index) =>
            digest==RevealDigest ? index==ConfluenceCount-1 : digest!=CliffDigest || index==ConfluenceCount/2;

        // The same command endpoints as the two fixed cliff witnesses. Repeat
        // the actual lens on return, without reusing its camera or readback.
        internal static (Vector3 focus,float range,float pitch,float yaw) Cliff(RidgeMap map,int index)
        {
            if((uint)index>=ConfluenceCount) throw new ArgumentOutOfRangeException(nameof(index));
            const int x=381,near=405,far=413;
            float Height(int z) => map.Grade(RidgeLayout.OriginX+x*1000,map.MainY-z*1000)*.001f+CliffLift;
            float u=Math.Min(index,ConfluenceCount-1-index)/((ConfluenceCount-1)*.5f);
            float t=u*u*(3-2*u);
            return (new Vector3(x,Mathf.Lerp(Height(near),Height(far),t),near+(far-near)*t),
                34.992081f,37.112202f,-10.144422f);
        }
        internal static (Vector3 focus,float range,float pitch,float yaw) MotionPose(
            string digest,RidgeMap map,int index) => digest switch
        {
            CliffDigest => Cliff(map,index),
            RevealDigest => Reveal(index),
            ConfluenceDigest => Confluence(index),
            _ => throw new ArgumentOutOfRangeException(nameof(digest))
        };
        internal static (Vector3 focus,float range,float pitch,float yaw) Reveal(int index)
        {
            if((uint)index>=ConfluenceCount) throw new ArgumentOutOfRangeException(nameof(index));
            float u=index/(ConfluenceCount-1f);
            float t=u*u*(3f-2f*u),s=t*t;
            // Rise first from the dry saddle, then cross the alluvial bed.
            // All poses are rechecked against the selected survey before use.
            var start=new Vector3(-12f,9.301083f,300f);
            var end=new Vector3(130f,1.3f,389f);
            return (start+(end-start)*s,35f+98f*t,48f-t,-22f+12f*t);
        }
        internal static (Vector3 focus,float range,float pitch,float yaw) Confluence(int index)
        {
            if((uint)index>=ConfluenceCount) throw new ArgumentOutOfRangeException(nameof(index));
            static float Ease(float t)=>t*t*(3f-2f*t);
            float t=index/(ConfluenceCount-1f);
            float turn=Ease(1f-Mathf.Abs(2f*t-1f)),push=Ease(t);
            return (new Vector3(42f+24f*turn,0f,450f+5f*turn),315f-42f*push,58f-3f*push,-9f+5f*turn);
        }
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private RidgeMap? pilotSurvey;
        private int skyLimit=2;
        private int skyFrames;
        private string arcDigest="";
        private DuelDesk.LandscapeCuts? regionCuts;
        private bool settledMirror,requirePlantSubject;
        internal void ArmSkyCommand(string approvedDigest, RidgeMap approvedSurvey, bool materialTriad,
            DuelDesk.LandscapeCuts? cuts, bool requirePlantSubject)
        {
            if(pilotSurvey!=null || skyFrames!=0 || ProbeInFlight || surveyReflections.Attempted!=0 ||
               string.IsNullOrEmpty(approvedDigest) || Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_SHA256")!=approvedDigest)
                throw new InvalidOperationException("The private command trial has not been admitted.");
            var permit=Environment.GetEnvironmentVariable("CROSSING_WATCH_MATERIAL_TRIAD");
            bool motion=VariableMirror(approvedDigest) || approvedDigest==ConfluenceDigest;
            if(materialTriad ? motion || permit!="1" : permit!=null)
                throw new InvalidOperationException("Unqualified material study.");
            if(cuts!=null && (materialTriad || motion || approvedDigest!=DuelDesk.LandscapeCuts.Origin ||
               !DuelView.AdmittedLandscape(approvedSurvey,905595137)))
                throw new InvalidOperationException("Unqualified regional camera study.");
            regionCuts=cuts;
            this.requirePlantSubject=requirePlantSubject;
            if(materialTriad || cuts!=null) skyLimit=5; // settle, original, two samples, restored original
            if(motion)
            {
                arcDigest=approvedDigest;
                bool cliff=arcDigest==CliffDigest;
                if(!DuelView.AdmittedLandscape(approvedSurvey,cliff ? 615 : 905595137))
                    throw new InvalidOperationException("Unexpected camera motion board.");
                skyLimit=ConfluenceCount+1;
            }
            RidgePlanting.LandscapeEnvelope.Arm();
            pilotSurvey=approvedSurvey;
        }
        internal bool SkyCommandActive
        {
            get
            {
                if(pilotSurvey==null || skyFrames<=0 || skyFrames>skyLimit || !rig.ReflectionReady ||
                   ProbeInFlight || ProbeRendered || surveyReflections.Attempted!=0 || probes.Length!=PublicProbeCount ||
                   !RenderSettings.customReflectionTexture) return false;
                for(int i=0;i<probes.Length;i++)
                    if(!probes[i] || !probes[i].isActiveAndEnabled || probes[i].mode!=ReflectionProbeMode.Custom ||
                       probes[i].customBakedTexture!=(i<FirstWorkyard ? RenderSettings.customReflectionTexture : null))
                        return false;
                return true;
            }
        }
        internal void SubmitSkyViewer()
        {
            if(!SkyCommandActive || plants.Deferred)
                throw new InvalidOperationException("Missing sky-only viewer or unretired plants.");
            plants.Submit(requirePlantSubject);
            if(!plants.ViewerComplete || plants.Deferred)
                throw new InvalidOperationException("Partial landscape viewer.");
            valley.DrawBlades(Lens);
        }
#endif
        internal bool ProbeInFlight => probeQueue.Failed
            ? throw new InvalidOperationException("Unproven survey completion.")
            : probeQueue.Outstanding;
        private readonly RidgeIndustry industry;
        private readonly RidgeSpecialistView specialists;
        private readonly RidgeFleetView fleet;
        private readonly RidgeCampusScene campuses;
        private readonly RidgeRoles roles;
        private readonly RidgeEffects effects;
        internal RidgeIncidents.Read Incidents(DuelView view) => effects.Incidents(view);
        internal bool TryImpact(DuelView view, out RidgeEffects.OwnImpact result) =>
            effects.TryImpact(view, out result);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        internal ReadOnlySpan<RidgeEffects.Trace> FieldTraces => effects.FieldTraces;
#endif
        private readonly RidgeSurfaceWear wear;
        private readonly RidgeShroud shroud;
        private readonly RidgeWeather weather;
        private readonly RidgeLocalSettings settings;
        internal int EffectsDetail => settings[RidgeLocalSettings.EffectsDetail];
        private readonly RidgeWorkload workload;
        private readonly RidgeOutput output;
        internal void ReleaseOutput() => output.Dispose();
        internal void RecordPressure(ref MatchIssue.FlightFrame sample) => workload.Record(ref sample);
        private readonly VolumeProfile skyProfile;
        private readonly ColorAdjustments skyGrade;
        private readonly Volume skyVolume;
        private readonly Light bankBounce;
        private int lastLight=-1;
        private void Atmosphere(in RidgeWeather.Lighting light)
        {
            if (light.SettledPhase>=0 && lastLight==light.SettledPhase) return;
            bankBounce.intensity=light.BankReturn;
            lastLight=light.SettledPhase;
            skyVolume.weight=light.GradeWeight;
            skyVolume.enabled=light.GradeWeight>0;
            skyGrade.postExposure.Override(light.Exposure);
            skyGrade.saturation.Override(light.Saturation);
            skyGrade.colorFilter.Override(light.Filter);
        }
        private readonly RidgeMotion motion = RidgeMotion.ForField();
        internal RidgeCompany Company { get; }
        public Camera Lens => rig.Tactical;
        internal bool AppliedQuality => rig.Quality;
        // During fixed-rate capture, readback time is not camera or particle
        // time. Keep ordinary play on its unscaled clock and workload
        // diagnostics on real frame timings.
        internal static float PresentationDelta
        {
            get
            {
                float capture=Time.captureDeltaTime;
                return capture>0 ? capture : Time.unscaledDeltaTime;
            }
        }
        internal Camera EffectMirror => rig.DeckMirror;
        internal float UnitTime { get; private set; }
        public int Mode => CameraPath.Mode;
        internal RidgeCamera CameraPath { get; }
        private int requestedMode=-1;
        private RidgeActorKey? requestedFocus;
        private ulong requestedSession;
        private (int X,int Y)? opening;

        public RidgeField(Transform root,RidgeLocalSettings settings)
        {
            // These services create native materials. A refused launch must
            // stop before the first one, even when retried on the same root.
            RidgePlanting.Submissions.RequireDevice();
            this.settings=settings;
            shroud=new RidgeShroud();
            weather=new RidgeWeather();
            RiverMirror.Configure();
            scenery = root.gameObject.AddComponent<RidgeSceneClock>();
            valley = new ValleyScene(root,flushDeck:true);
            wear = new RidgeSurfaceWear(valley.BindSurfaceWear);
            // A separate URP volume keeps board conditions on the active field
            // and never edits the shared rescue lighting or camera assets.
            skyVolume = new GameObject("Ridge conditions").AddComponent<Volume>();
            skyVolume.transform.SetParent(root,false);
            skyVolume.isGlobal=true;
            skyVolume.priority=40f;
            skyProfile=ScriptableObject.CreateInstance<VolumeProfile>();
            skyGrade=skyProfile.Add<ColorAdjustments>();
            skyVolume.sharedProfile=skyProfile;
            skyVolume.enabled=false;
            // Forward+ won both Ridge paths. Leave the rescue view and any
            // other quality assets on their existing renderer.
            int renderer = -1;
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                var entries = pipeline.rendererDataList;
                for (int i = 0; i < entries.Length; i++)
                    if (entries[i] && entries[i].name == "RidgeClustered") { renderer = i; break; }
            }
            rig = new ViewRig(root,valley,renderer);
            plants = new RidgePlanting.Submissions(valley.CampusMaterial,valley.CampusFoliage,
                renderer>=0 && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal &&
                SystemInfo.supportsInstancing && SystemInfo.graphicsShaderLevel>=45 &&
                SystemInfo.maxComputeBufferInputsVertex>=3);
            // Broad return from the pale river bank, fixed in world space.
            var sky = new GameObject("South bank bounce").AddComponent<Light>();
            sky.transform.SetParent(root,false);
            sky.type = LightType.Directional;
            sky.transform.rotation = Quaternion.LookRotation(new Vector3(-.51f,-.41f,.89f));
            sky.color = new Color(.77f,.86f,1);
            sky.intensity = RidgeWeather.Lighting.ClearReturn;
            bankBounce = sky;
            sky.shadows = LightShadows.None;
            rig.Close.enabled = false;
            carrier = WalkerFactory.MakeCarrier();
            leads.Add(april=new LeadActor(root,carrier,false));
            leads.Add(lintel=new LeadActor(root,carrier,true));
            CameraPath = new RidgeCamera(rig,lintel.Root,april.Root,motion);
            // Match the valley sky, river horizon and wet bridge. Runtime
            // geometry has no baked ambient probes in an empty startup scene.
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.60f,.68f,.80f);
            RenderSettings.ambientEquatorColor = new Color(.52f,.49f,.44f);
            RenderSettings.ambientGroundColor = new Color(.41f,.378f,.328f);
            Company = new RidgeCompany(valley);
            CameraPath.BindCompany(Company);
            industry = new RidgeIndustry(root,this,valley.CampusFoliage);
            CameraPath.BindIndustry(industry);
            specialists = new RidgeSpecialistView(root,industry,valley,shroud.ExposureQueue);
            fleet = new RidgeFleetView(root,settings);
            campuses=new RidgeCampusScene(root,valley.CampusMaterial);
            CameraPath.BindCampuses(campuses);
            roles = new RidgeRoles(root);
            effects = new RidgeEffects(root,this);
            // Each public survey owns the local volumes sampled by glass and paving.
            probes=Array.ConvertAll(probeLayout,p=>Shop(root,p.Name,p.Origin,p.Centre,p.Size,p.Edge));
            for (int i=FirstWorkyard;i<probes.Length;i++) probes[i].customBakedTexture = null;
            output=new RidgeOutput(rig,settings,this);
            workload=RidgeWorkload.Open(settings);
        }

        // Shared by the mounted cameras and the Null census. Positions are
        // local to the field root. Always use the mounted world pose to draw.
        private static readonly (string Name,Vector3 Origin,Vector3 Centre,Vector3 Size,int Edge)[] probeLayout =
        {
            ("Span",new(0,1.25f,0),new(0,1.25f,0),new(16,3.1f,10.2f),DeckPixels),
            ("East lift",new(13,4,-66),new(21,8,-71),new(32,21,48),ShopPixels),
            ("West booking",new(-19.89f,7.35f,70.61f),new(-23,7,72),new(26,14,26),ShopPixels),
            // Public workyard volumes belong to every survey, including the lobby.
            ("Ferry market",new(39,3.25f,37),new(40,7,45),new(54,18,25),ShopPixels),
            ("Garden court",new(34,3.25f,-11),new(40,7,-17),new(54,18,29),ShopPixels),
            ("Collector hall",new(-32,3.25f,-9),new(-40,7,-19),new(54,18,25),ShopPixels),
            ("Collector cut",new(-37,4.75f,35),new(-40,7,45),new(54,18,25),ShopPixels)
        };

        internal static int PublicProbeCount=>probeLayout.Length;
        internal static (Vector3 Origin,int Edge) PublicProbe(int slot)
        {
            var p=probeLayout[slot];
            return (p.Origin,p.Edge);
        }

        // Exclude the players, moving equipment and reflected stand-ins.
        internal const int SurveyMask = ~((1 << 8) | (1 << RiverMirror.Return));
        private const int DeckPixels=256,ShopPixels=128;
        private const float SurveyNear=.06f,SurveyFar=4250;
        private const GraphicsFormat ProbeFormat=GraphicsFormat.R16G16B16A16_SFloat;
        // PC_RPAsset's authored distance, before RidgeCamera.Place varies it
        // with the observer. A public cube must not inherit that camera's zoom.
        private const float PublicShadowMetres=210;
        private const int ShadowAtlasPixels=4096,ShadowCascades=4;

        private static ReflectionProbe Shop(Transform root,string label,Vector3 point,Vector3 center,
                                            Vector3 size,int resolution)
        {
            var probe = new GameObject(label+" | local reflections").AddComponent<ReflectionProbe>();
            probe.transform.SetParent(root,false);
            probe.transform.localPosition = point;
            probe.center = center-point;
            probe.size = size;
            probe.blendDistance = resolution == DeckPixels ? .22f : 2;
            probe.boxProjection = true;
            probe.cullingMask = SurveyMask;
            probe.resolution = resolution;
            probe.hdr = true;
            probe.nearClipPlane = SurveyNear;
            probe.farClipPlane = SurveyFar;
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            probe.mode = ReflectionProbeMode.Custom;
            probe.customBakedTexture = RenderSettings.customReflectionTexture;
            return probe;
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        internal Camera? ProbeCapture { get; private set; }
        internal bool ProbeRendered { get; private set; }
        internal int ProbeFace { get; private set; }
        internal void ConfirmSurvey(int cycle=-1,int pov=-1,RidgeMap? expected=null)
        {
            var audience=presented;
            int actual=audience==null || audience.IsAllSeatsObserver ? RidgeWatch.All : audience.Seat;
            bool matches=expected==null || (audience!=null && actual==pov &&
                expected.SameSurvey(layout) && expected.SameSurvey(audience.Layout));
            bool ready=matches && ProbeAllowed && !SurveyPending;
            string code=layout.Survey.Code;
            Debug.Log($"PUBLIC BIND status={(ready ? "bound" : !matches ? "mismatched" : ProbeAllowed ? "incomplete" : "unavailable")} "+
                $"cubes={surveyReflections.Acquired}/{PublicProbeCount} cycle={cycle} pov={actual} survey={code} stamp={layout.Survey.SurveyStamp:X16} lobby={audience==null}");
            if(!ready)
                throw new InvalidOperationException("Unpublished or mismatched Watch reflection survey.");
        }
#endif

        private bool RenderProbe(Camera capture, RenderTexture texture)
        {
            if(GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
                throw new InvalidOperationException("Missing public reflection pipeline.");
            float viewerDistance=pipeline.shadowDistance;
            try
            {
                pipeline.shadowDistance=PublicShadowMetres;
                if(pipeline.shadowDistance!=PublicShadowMetres)
                    throw new InvalidOperationException("Public shadow distance unavailable.");
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                ProbeCapture=capture;
#endif
                // A distinct mask per face associates each callback with the
                // exact destination. Never publish or mip an incomplete set.
                for(int face=0;face<PlantPass.Window.CubeSides;face++)
                {
                    int bit=1<<face;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    ProbeFace=bit;
#endif
                    if(!capture.RenderToCubemap(texture,bit)) return false;
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                ProbeRendered=true;
#endif
                return true;
            }
            finally
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                ProbeCapture=null;
                ProbeFace=0;
#endif
                pipeline.shadowDistance=viewerDistance;
            }
        }

        // Workload identity, independent of the required plant limits and
        // completion proofs. A matching quality setting is not a memory limit.
        private static void ValidateShadows(int cascades,int main,int extra,float distance,float reach)
        {
            if(cascades!=ShadowCascades || main!=ShadowAtlasPixels || extra!=ShadowAtlasPixels ||
               !float.IsFinite(reach) || !(distance>0 && distance<=reach))
                throw new InvalidOperationException("Unexpected Watch shadow workload.");
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private void ValidateLighting(in RidgeWeather.Lighting light)
        {
            var sun=RenderSettings.sun;
            var viewer=Lens.GetUniversalAdditionalCameraData();
            if(GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline ||
               !AppliedQuality || EffectsDetail!=RidgeLocalSettings.EffectsDetail.Default ||
               workload.Resolution!=1 || workload.Rain!=1 || workload.Foliage!=1 ||
               pipeline.msaaSampleCount!=1 || pipeline.renderScale!=1 ||
               !pipeline.supportsMainLightShadows || !pipeline.supportsAdditionalLightShadows ||
               !pipeline.supportsSoftShadows || pipeline.mainLightRenderingMode!=LightRenderingMode.PerPixel ||
               pipeline.additionalLightsRenderingMode!=LightRenderingMode.PerPixel ||
               !viewer.renderShadows || !viewer.renderPostProcessing ||
               !rig.DeckMirror.GetUniversalAdditionalCameraData().renderShadows ||
               !sun || !sun.isActiveAndEnabled || sun.shadows!=LightShadows.Soft ||
               !bankBounce.isActiveAndEnabled || bankBounce.intensity!=light.BankReturn ||
               skyVolume.enabled!=(light.GradeWeight>0) || skyVolume.weight!=light.GradeWeight)
                throw new InvalidOperationException("Unexpected Watch lighting or quality.");
            ValidateShadows(pipeline.shadowCascadeCount,pipeline.mainLightShadowmapResolution,
                pipeline.additionalLightsShadowmapResolution,pipeline.shadowDistance,Lens.farClipPlane);
        }
#endif

        // One process-wide slot, including cuts and field replacement. A late
        // completion retains only its own disabled camera and unpublished cube.
        internal sealed class ProbeQueue
        {
            private Ticket? pending;
            private int? lastFrame;
            internal bool Outstanding=>pending!=null;
            internal bool Failed=>pending?.Failed==true;
            internal bool Available(int frame) => pending==null && frame!=lastFrame;

            internal Ticket Start(int frame)
            {
                if(!Available(frame)) throw new InvalidOperationException("Overlapping reflection survey.");
                lastFrame=frame;
                return pending=new Ticket(this);
            }

            internal sealed class Ticket
            {
                private readonly ProbeQueue queue;
                private bool cancelled;
                internal bool Complete { get; private set; }
                internal bool Failed { get; private set; }
                internal GameObject? Camera;
                internal RenderTexture? Cube;

                internal Ticket(ProbeQueue queue) => this.queue=queue;

                internal void Cancel()
                {
                    cancelled=true;
                    if(Complete && Cube!=null) { Discard(Cube); Cube=null; }
                }

                // An error or lost callback is not proof of completion. Keep
                // this one slot quarantined rather than freeing or resubmitting.
                internal void Resolve(bool confirmed)
                {
                    if(queue.pending!=this || Failed) return;
                    if(!confirmed) { Failed=true; return; }
                    try
                    {
                        if(Camera!=null) { Discard(Camera); Camera=null; }
                        Complete=true;
                        if(cancelled) Cancel();
                        queue.pending=null;
                    }
                    catch { Failed=true; throw; }
                }

                private static void Discard(Object value)
                {
#if UNITY_EDITOR
                    if(!Application.isPlaying) { Object.DestroyImmediate(value); return; }
#endif
                    Object.Destroy(value);
                }

                internal static bool FinalMip(int width,int height,int faces,int bytesPerFace) =>
                    width==1 && height==1 && faces==6 && bytesPerFace==4*sizeof(ushort);

                internal void FinishSubmission(bool started,bool mips)
                {
                    // An empty preflight has nothing to retire. Once any work
                    // was queued, an unwritten mip cannot fence even one face.
                    if(!mips) { Resolve(!started); return; }
                    // Read the final mip only, after all faces and mip writes.
                    // Never wait synchronously, including during shutdown.
                    try
                    {
                        var request=AsyncGPUReadback.Request(Cube!,Cube!.mipmapCount-1,
                            result=>Resolve(result.done && !result.hasError &&
                                FinalMip(result.width,result.height,result.layerCount,result.layerDataSize)));
                        if(request.hasError) throw new InvalidOperationException("Rejected public reflection readback.");
                    }
                    catch { Resolve(false); throw; }
                }
            }
        }

        private static readonly ProbeQueue probeQueue=new();

        private static void ValidateProbe(int slot,int edge,int mask,Vector3 origin,float near,float far)
        {
            if((uint)slot>=PublicProbeCount || edge!=PublicProbe(slot).Edge || mask!=SurveyMask ||
               !origin.Equals(PublicProbe(slot).Origin) ||
               near!=SurveyNear || far!=SurveyFar)
                throw new InvalidOperationException("Invalid public reflection camera or bounds.");
        }

#if UNITY_EDITOR
        // CPU-only controls for overlap, delayed callbacks, cancellation and
        // camera admission. No camera, render target or GPU request is created.
        public static void CheckProbeScheduling()
        {
            if(!Application.isBatchMode || Application.isPlaying || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null ||
               !RidgePlanting.Submissions.CensusOnly)
                throw new InvalidOperationException("Probe controls require the closed batch Null path.");
            static void Reject(Action operation)
            {
                try { operation(); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Invalid reflection work admitted.");
            }
            var origin=PublicProbe(1).Origin;
            for(int i=0;i<PublicProbeCount;i++)
            {
                var probe=PublicProbe(i);
                ValidateProbe(i,probe.Edge,SurveyMask,probe.Origin,SurveyNear,SurveyFar);
            }
            Reject(()=>ValidateProbe(PublicProbeCount,ShopPixels,SurveyMask,origin,SurveyNear,SurveyFar));
            Reject(()=>ValidateProbe(0,DeckPixels+1,SurveyMask,PublicProbe(0).Origin,SurveyNear,SurveyFar));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask,origin+Vector3.up,SurveyNear,SurveyFar));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask|(1<<8),origin,SurveyNear,SurveyFar));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask,Vector3.positiveInfinity,SurveyNear,SurveyFar));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask,origin,SurveyNear*2,SurveyFar));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask,origin,SurveyNear,SurveyFar-1));
            Reject(()=>ValidateProbe(1,ShopPixels,SurveyMask,origin,SurveyNear,SurveyFar+1));
            ValidateShadows(ShadowCascades,ShadowAtlasPixels,ShadowAtlasPixels,PublicShadowMetres,SurveyFar);
            Reject(()=>ValidateShadows(ShadowCascades-1,ShadowAtlasPixels,ShadowAtlasPixels,PublicShadowMetres,SurveyFar));
            Reject(()=>ValidateShadows(ShadowCascades,ShadowAtlasPixels,2*ShadowAtlasPixels,PublicShadowMetres,SurveyFar));
            Reject(()=>ValidateShadows(ShadowCascades,ShadowAtlasPixels,ShadowAtlasPixels,float.NaN,SurveyFar));
            RidgeWorkload.RequireFixedMirror(1280,720,1280,720);
            Reject(()=>RidgeWorkload.RequireFixedMirror(1280,720,1280,719));
            Reject(()=>RidgeWorkload.RequireFixedMirror(0,720,0,720));
            SurveyReflections.RequireEviction(false,true);
            SurveyReflections.RequireEviction(true,false);
            Reject(()=>SurveyReflections.RequireEviction(true,true));
            if(!ProbeQueue.Ticket.FinalMip(1,1,6,8) || ProbeQueue.Ticket.FinalMip(2,2,6,32) ||
               ProbeQueue.Ticket.FinalMip(1,1,5,8) || ProbeQueue.Ticket.FinalMip(1,1,6,4))
                throw new InvalidOperationException("Invalid reflection completion proof.");
            var interrupted=new ProbeQueue();
            interrupted.Start(0).FinishSubmission(false,false);
            if(interrupted.Outstanding) throw new InvalidOperationException("Empty preflight retained a cube.");
            var partial=interrupted.Start(1);
            partial.Cancel();
            partial.FinishSubmission(true,false);
            partial.Resolve(true);
            if(!interrupted.Failed || !interrupted.Outstanding || partial.Complete)
                throw new InvalidOperationException("Partial cube lost its quarantine.");
            Reject(()=>interrupted.Start(2));
            var queue=new ProbeQueue();
            if(queue.Outstanding || queue.Failed) throw new InvalidOperationException("Unexpected reflection owner.");
            var first=queue.Start(1);
            Reject(()=>queue.Start(1));
            first.Cancel();
            if(!queue.Outstanding) throw new InvalidOperationException("Cut dropped the outstanding reflection.");
            Reject(()=>queue.Start(2));
            first.Resolve(true);
            if(queue.Outstanding) throw new InvalidOperationException("Completed reflection still owns the queue.");
            Reject(()=>queue.Start(1));
            var next=queue.Start(2);
            first.Resolve(true);
            Reject(()=>queue.Start(3));
            next.Resolve(true);
            if(!next.Complete || next.Failed) throw new InvalidOperationException("Lost valid reflection proof.");
            var lost=queue.Start(3);
            lost.Resolve(false);
            lost.Cancel();
            lost.Resolve(true);
            Reject(()=>queue.Start(4));
            if(!lost.Failed || lost.Complete || !queue.Outstanding || !queue.Failed)
                throw new InvalidOperationException("Unconfirmed cube was released.");
            if(!new SurveyReflections().Pending(RidgeMap.Reference,true,new ReflectionProbe[PublicProbeCount]))
                throw new InvalidOperationException("Unstarted public reflections were declared ready.");
            Debug.Log("PASS CPU reflection slot, camera bounds, delayed cut, stale callback and failed proof. No GPU submissions.");
        }
#endif

        private void CaptureDeck(int slot,int edge)
        {
            var probe=probes[slot];
            var origin=probe.transform.position;
            ValidateProbe(slot,probe.resolution,probe.cullingMask,origin,probe.nearClipPlane,probe.farClipPlane);
            if(edge!=probe.resolution) throw new InvalidOperationException("Reflection projection changed.");
            bool census=RidgePlanting.Submissions.CensusOnly;
            RidgePlanting.Submissions.RequireDevice();
            if(!census && !ProbeAllowed)
                throw new InvalidOperationException("No bounded six-face plant submission.");
            if(!census && (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null ||
                !SystemInfo.supportsAsyncGPUReadback || edge>SystemInfo.maxCubemapSize ||
                !SystemInfo.IsFormatSupported(ProbeFormat,GraphicsFormatUsage.ReadPixels)))
                throw new InvalidOperationException("No verified reflection completion path.");
            float viewerReturn=bankBounce.intensity;
            var ticket=surveyReflections.Start(slot);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log($"PUBLIC ACQUIRE frame={Time.frameCount} slot={slot} edge={edge} survey={layout.Survey.Code} stamp={layout.Survey.SurveyStamp:X16}");
#endif
            bool mips=false;
            try
            {
                ticket.Camera=new GameObject("Local reflection capture");
                var capture=ticket.Camera.AddComponent<Camera>();
                capture.enabled=false;
                capture.clearFlags=CameraClearFlags.Skybox;
                capture.allowHDR=true;
                capture.allowMSAA=false;
                capture.transform.position=origin;
                capture.nearClipPlane=probe.nearClipPlane;
                capture.farClipPlane=probe.farClipPlane;
                if(!census)
                {
                    var lens=capture.GetUniversalAdditionalCameraData();
                    lens.renderShadows=true;
                    lens.renderPostProcessing=false;
                    lens.volumeLayerMask=0;
                    var cube=ticket.Cube=new RenderTexture(edge,edge,24,RenderTextureFormat.ARGBHalf,
                        RenderTextureReadWrite.Linear);
                    cube.name=probe.name;
                    cube.dimension=TextureDimension.Cube;
                    cube.useMipMap=true;
                    cube.autoGenerateMips=false;
                    cube.filterMode=FilterMode.Trilinear;
                    if(!cube.Create() || !cube.IsCreated() || cube.width!=edge || cube.height!=edge ||
                       cube.graphicsFormat!=ProbeFormat || cube.dimension!=TextureDimension.Cube ||
                       !cube.useMipMap || cube.autoGenerateMips || (edge>>(cube.mipmapCount-1))!=1)
                        throw new InvalidOperationException("Local reflection allocation failed.");
                }
                bankBounce.intensity=RidgeWeather.Lighting.ClearReturn;
                var lights=new ObserverLights();
                industry.CollectLights(lights);
                fleet.CollectLights(lights);
                effects.CollectLights(lights);
                CaptureSurvey(valley.ProbeGround(plants.Eye),plants,capture,new[]{origin},lights,
                    (camera,n)=>
                    {
                        if(census || !plants.SurveyStarted || n!=1 || !RenderProbe(camera,ticket.Cube!))
                            throw new InvalidOperationException("Incomplete public reflection.");
                        ticket.Cube!.GenerateMips();
                        mips=true;
                    });
            }
            catch
            {
                surveyReflections.Cancel();
                throw;
            }
            finally
            {
                try { bankBounce.intensity=viewerReturn; }
                finally
                {
                    // A rejected preflight must not queue even a readback.
                    // Conversely a partial draw can fail before RenderProbe.
                    ticket.FinishSubmission(plants.SurveyStarted,mips);
                }
            }
        }

        // A new survey can precede retirement of the last report. Its
        // geometry mask alone does not isolate lights on public receivers.
        internal sealed class ObserverLights
        {
            private readonly List<Light> active=new();
            private readonly List<ParticleSystemRenderer> wakes=new();
            internal void AddWake(ParticleSystemRenderer? wake)
            {
                if(wake!=null && wake.enabled && wake.gameObject.activeInHierarchy) wakes.Add(wake);
            }

            internal void Add(Light? light)
            {
                if(light!=null && light.isActiveAndEnabled) active.Add(light);
            }

            internal void Set(bool enabled)
            {
                foreach(var lamp in active) if(lamp!=null) lamp.enabled=enabled;
                foreach(var wake in wakes) if(wake!=null) wake.enabled=enabled;
            }
        }

        internal static void CaptureSurvey(ValleyScene.ProbeTerrain terrain,
            RidgePlanting.Submissions plants,Camera camera,ReadOnlySpan<Vector3> origins,
            ObserverLights lights,Action<Camera,int> render)
        {
            // This may follow a wet frame or a night on another map.
            var climate=Shader.GetGlobalVector(RidgeWeather.Climate);
            float waterCount=Shader.GetGlobalFloat(RidgeEffects.WaterCount);
            bool rendered=false,restored=false;
            try
            {
                Shader.SetGlobalVector(RidgeWeather.Climate,Vector4.zero);
                Shader.SetGlobalFloat(RidgeEffects.WaterCount,0);
                lights.Set(false);
                terrain.ShowSurvey(true);
                camera.cullingMask=SurveyMask;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlanting.LandscapeEnvelope.Probe(camera);
#endif
                plants.SubmitSurvey(camera.cullingMask,origins);
                // Returning normally would let SurveyReflections promote an
                // incomplete cube. Unwind through the existing restoration.
                if(plants.CensusActive)
                    throw new InvalidOperationException("Private plant census cannot acquire probe faces.");
                render(camera,origins.Length);
                rendered=true;
            }
            finally
            {
                // Restore the identical active mesh. No new cut, observer
                // transition or cache invalidation, including on failed capture.
                try
                {
                    Shader.SetGlobalVector(RidgeWeather.Climate,climate);
                    Shader.SetGlobalFloat(RidgeEffects.WaterCount,waterCount);
                    lights.Set(true);
                    terrain.ShowSurvey(false);
                    restored=true;
                }
                finally
                {
                    if(rendered && restored) plants.RestoreAndSubmitViewer();
                    else plants.CancelSurvey();
                }
            }
        }

        // The retained textures, active targets and survey owner commit
        // together, only after the last face and observer restoration succeed.
        internal enum ProbeOutcome { Unattempted, Acquired, SkyFallback, Unavailable }

        internal sealed class SurveyReflections
        {
            // Even the bridge and stations can see the rest of the map.
            // Keep the active survey and one return (lobby or alternate
            // survey). Never retain a viewer layout or mix their faces.
            private sealed class Survey
            {
                private readonly RidgeMap map;
                private readonly bool freePlacement,lobby;
                private readonly Texture? sky;
                internal readonly RenderTexture?[] Cubes;
                internal int Acquired;
                internal bool Published;

                internal Survey(RidgeMap layout,bool lobby,int count,Texture? sky)
                {
                    map=layout.Survey;
                    freePlacement=layout.FreePlacement;
                    this.lobby=lobby;
                    this.sky=sky;
                    Cubes=new RenderTexture?[count];
                }

                internal bool Matches(RidgeMap layout,bool menu,int count) =>
                    lobby==menu && freePlacement==layout.FreePlacement && Cubes.Length==count &&
                    ValleyScene.SameSurvey(map,layout.Survey);

                internal bool Resident()
                {
                    // A RenderTexture can lose its native storage without
                    // its managed reference changing. Null slots are explicit
                    // fallback outcomes, not lost allocations.
                    foreach(var cube in Cubes)
                        if(cube is not null && (cube==null || !cube.IsCreated())) return false;
                    return true;
                }

                internal Texture? Target(int slot) =>
                    slot>=Cubes.Length ? null : Cubes[slot]!=null ? Cubes[slot] : sky;

                internal void Retire()
                {
                    // Never release the borrowed sky. Unity retires owned
                    // targets after queued rendering, once detached.
                    foreach(var texture in Cubes)
                    {
                        if(texture==null) continue;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                        // The acquisition may be complete while a viewer still
                        // samples this set. Only committed sets have readers.
                        if(Published) { PlantPass.RetireSurface(texture); continue; }
#endif
#if UNITY_EDITOR
                        if(!Application.isPlaying) Object.DestroyImmediate(texture);
                        else
#endif
                            Object.Destroy(texture);
                    }
                    Array.Clear(Cubes,0,Cubes.Length);
                }
            }

            private Survey? active,previous,staged;
            private ProbeQueue.Ticket? inFlight;
            private bool suspended;
            // A callback releases the queue, but only Plan can publish all
            // faces together. A lost native target invalidates readiness too.
            internal bool Pending(RidgeMap layout,bool menu,ReflectionProbe[] probes)
            {
                if(suspended || staged!=null || inFlight!=null || probeQueue.Outstanding ||
                   probes.Length!=PublicProbeCount || active==null || active.Acquired!=probes.Length ||
                   !active.Matches(layout,menu,probes.Length) || !active.Resident()) return true;
                for(int i=0;i<probes.Length;i++)
                    if(!probes[i] || !probes[i].isActiveAndEnabled || probes[i].mode!=ReflectionProbeMode.Custom ||
                       probes[i].customBakedTexture!=active.Cubes[i]) return true;
                return false;
            }
            internal int Attempted=>active?.Cubes.Length ?? 0;
            internal int Acquired=>active?.Acquired ?? 0;
            internal ProbeOutcome Outcome(int slot) =>
                slot>=Attempted ? ProbeOutcome.Unattempted :
                active!.Cubes[slot]!=null ? ProbeOutcome.Acquired :
                active.Target(slot)!=null ? ProbeOutcome.SkyFallback : ProbeOutcome.Unavailable;

            internal static bool Stage(RenderTexture?[] radiance,int slot,bool rendered,RenderTexture? texture)
            {
                if(!rendered || texture==null)return false;
                radiance[slot]=texture;
                return true;
            }

            internal enum Work { Held, Return, Acquire }

            internal static void RequireEviction(bool replacing,bool inFlight)
            {
                if(replacing && inFlight)
                    throw new InvalidOperationException("Unresolved Watch views still own public reflections.");
            }

            internal Work Select(RidgeMap layout,bool menu,int total)
            {
                if(active?.Matches(layout,menu,total)==true && active.Resident()) return Work.Held;
                if(previous?.Matches(layout,menu,total)==true && previous.Resident()) return Work.Return;
                return Work.Acquire;
            }

            internal void Cancel()
            {
                // Only completed, detached cubes enter staged. The callback
                // owns an interrupted submission until it proves completion.
                inFlight?.Cancel();
                inFlight=null;
                staged?.Retire();
                staged=null;
            }

            internal void CancelChanged(RidgeMap layout,bool menu,int total)
            {
                if(staged!=null && (!staged.Matches(layout,menu,total) || !staged.Resident())) Cancel();
            }

            internal ProbeQueue.Ticket Start(int slot)
            {
                if(inFlight!=null || staged==null || staged.Acquired!=slot || slot>=staged.Cubes.Length)
                    throw new InvalidOperationException("Unexpected reflection submission.");
                return inFlight=probeQueue.Start(Time.frameCount);
            }

            // Never sample the old survey during a cut, or expose a partially
            // captured set. While the GPU owns a cube, only the viewer runs.
            internal int Plan(RidgeMap layout,bool menu,ReflectionProbe[] probes,Texture? sky)
            {
                int total=probes.Length;
                if(probeQueue.Failed)
                {
                    Cancel();
                    throw new InvalidOperationException("Reflection completion unavailable. Cube quarantined.");
                }
                CancelChanged(layout,menu,total);
                var work=Select(layout,menu,total);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // Keep at most two complete sets. Do not put an unlimited
                // sequence of replaced surveys behind a never-idle window.
                bool evict=work!=Work.Held && active!=null &&
                    (!active.Resident() || work==Work.Acquire && previous!=null);
                RequireEviction(evict,PlantPass.Surfaces?.InFlight ?? true);
#endif
                if(work!=Work.Acquire)
                {
                    Cancel();
                    if(work==Work.Return) Present(work,layout,menu,probes,sky,null);
                    else if(suspended) Bind(probes,active,sky);
                    suspended=false;
                    return -1;
                }
                if(!suspended)
                {
                    Bind(probes,null,sky);
                    suspended=true;
                }
                if(inFlight!=null)
                {
                    if(!inFlight.Complete) return -1;
                    var cube=inFlight.Cube;
                    var batch=staged ?? throw new InvalidOperationException("Missing reflection owner.");
                    if(cube==null || !cube.IsCreated() || !Stage(batch.Cubes,batch.Acquired,true,cube))
                    {
                        Cancel();
                        throw new InvalidOperationException("Lost public reflection before transfer.");
                    }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    Debug.Log($"PUBLIC RETIRED frame={Time.frameCount} slot={batch.Acquired} mip=complete");
#endif
                    batch.Acquired++;
                    inFlight.Cube=null;
                    inFlight=null;
                }
                if(staged!=null && staged.Acquired==total)
                {
                    var ready=staged;
                    staged=null;
                    try
                    {
                        Present(work,layout,menu,probes,sky,(count,targets)=>
                        {
                            Array.Copy(ready.Cubes,targets,count);
                            Array.Clear(ready.Cubes,0,count);
                        });
                    }
                    finally { ready.Retire(); suspended=false; }
                    return -1;
                }
                if(!probeQueue.Available(Time.frameCount)) return -1;
                if(staged==null)
                {
                    // At most two sets, even during an interrupted transition.
                    // Keep the healthy return when repairing a lost active cube.
                    if(active!=null && active.Resident()) { previous?.Retire(); previous=null; }
                    else { active?.Retire(); active=null; }
                    staged=new Survey(layout,menu,total,sky);
                }
                return staged.Acquired;
            }

            private static void Bind(ReflectionProbe[] probes,Survey? survey,Texture? sky)
            {
                for(int i=0;i<probes.Length;i++)
                    if(probes[i]) probes[i].customBakedTexture=survey!=null ? survey.Target(i) :
                        i<FirstWorkyard ? sky : null;
                ReflectionProbe.UpdateCachedState();
            }

            // Select and commit on the same main-thread presentation cut.
            internal void Present(Work work,RidgeMap layout,bool menu,ReflectionProbe[] probes,Texture? sky,
                Action<int,RenderTexture?[]>? acquire)
            {
                if(work==Work.Held) return;
                int count=probes.Length;
                bool reuse=work==Work.Return;
                var next=reuse ? previous! : new Survey(layout,menu,count,sky);
                try
                {
                    if(!reuse)
                    {
                        // A staged cube must not sample the last survey.
                        if(active!=null) Bind(probes,null,sky);
                        (acquire ?? throw new InvalidOperationException("Missing public capture."))(count,next.Cubes);
                        foreach(var cube in next.Cubes) if(cube!=null) next.Acquired++;
                    }
                    Bind(probes,next,sky);
                }
                catch
                {
                    // A repair may itself fail. Never put a released cube
                    // back into a probe or advertise it as acquired.
                    bool lost=active!=null && !active.Resident();
                    try { Bind(probes,lost ? null : active,sky); }
                    finally
                    {
                        if(lost) { active!.Retire(); active=null; }
                        if(!reuse) next.Retire();
                    }
                    throw;
                }
                // Keep the healthy return set through a lost active target
                // and any failed repair attempts.
                if(reuse) previous=null;
                if(active!=null && active.Resident())
                {
                    previous?.Retire();
                    previous=active;
                }
                else active?.Retire();
                next.Published=true;
                active=next;
            }

            internal void Clear(ReflectionProbe[] probes)
            {
                try
                {
                    Cancel();
                    suspended=false;
                    Bind(probes,null,null);
                }
                finally
                {
                    active?.Retire();
                    previous?.Retire();
                    active=previous=null;
                }
            }
        }

        public static Vector3 World(int x, int y, int station=0) =>
            new Vector3((x - RidgeLayout.OriginX) * .001f,0,(RidgeLayout.SouthY - y - station) * .001f);

        // Framing and previews can use a report before its first pose.
        // Pointer hits instead require a submitted sample below.
        public Vector3 Member(Contact unit) => Member(unit,motion.Visible(unit));
        internal Vector3 Member(DuelView report,Contact unit) => Member(unit,motion.Visible(report,unit));
        private Vector3 Member(Contact unit,bool sampled) => sampled
            ? motion[unit.Id].Position : RidgeFleetView.Afloat(unit.Kind)
            ? RidgeFleetView.Centre(layout,unit) : Ground(unit.X,unit.Y);

        internal bool FleetHit(DuelView v,Contact c,Ray ray,out float depth,RidgeSelection.History? save=null) =>
            fleet.Hit(v,c,ray,out depth,save);

        internal bool SpecialistHit(DuelView v,Contact c,Ray ray,out float depth,RidgeSelection.History? save=null) =>
            specialists.Hit(v,c,ray,out depth,save);

        internal RidgeIndustry.PickKit? StructureParts(Contact unit,Dictionary<Mesh,RidgeIndustry.PickMesh> meshes) =>
            specialists.StructureParts(unit,meshes);

        internal Vector3 SpecialistHitPoint(Contact unit,Vector3 ground,Vector3 from) =>
            specialists.Surface(unit,ground,from);

        internal void SpecialistPreview(DuelView view,RidgeSite site,Color ink) =>
            specialists.Preview(view,site,ink);

        internal Vector3 FleetHitPoint(DuelView v,Contact c,Vector3 ground,Vector3 from) =>
            fleet.Surface(v,c,ground,from);

        internal RidgeIndustry.PickKit? GuardParts(DuelView view,Contact unit) => roles.GuardParts(view,unit);

        internal Vector3? GuardServicePoint(Contact unit,GuardBrace side) =>
            motion.Visible(unit) ? roles.GuardServicePoint(unit,side,Lens) : null;

        internal RidgeCombatMount? PatrolLeaf(Contact unit) => roles.PatrolLeaf(unit);

        internal Vector3? SiteMuzzle(Contact unit, long serial, Vector3 aim) =>
            industry.Muzzle(unit, serial, aim);

        // Only service a currently presented surface. A terminal event can
        // still know a previous body, but never attach to a retired display.
        internal Vector3? DamagePoint(DuelView view,Contact target)
        {
            if (target.Kind == Hull.Lead || target.BuildTicks != 0 || target.Health <= 0 ||
                !motion.Visible(view,target)) return null;
            ref readonly var pose = ref motion[target.Id];
            if (pose.Faction != (view.FactionOf(target.Seat))) return null;
            if (RidgeFleetView.Afloat(target.Kind)) return fleet.DamagePoint(target);
            if (RidgeDesigns.Added(target.Kind)) return specialists.DamagePoint(target);
            if (!RidgeStats.Mobile(target.Kind)) return industry.DamagePoint(target);
            return roles.DamagePoint(view,target);
        }

        // The flight report uses east, south, elevation. Both the discharge
        // and the visible mount consume the same authorized launch direction.
        internal static Vector3 PatrolBore(in BattleEvent shot) =>
            new Vector3(shot.BoreX,shot.BoreZ,-shot.BoreY).normalized;

        internal void PatrolLaunch(DuelView view,Contact unit,in BattleEvent shot) =>
            roles.PatrolLaunch(view,unit,shot);

        internal Vector3 CombatPort(DuelView view, Contact unit, Vector3 ground, Vector3 aim) =>
            unit.Kind==Hull.Cutter ? fleet.Fire(view,unit,ground,aim,UnitTime)
                                  : roles.CombatPort(view,unit,ground,aim);

        internal UnityEngine.Pose? SupplySocket(DuelView view, Contact receiver) =>
            roles.SupplySocket(view, receiver);

        internal UnityEngine.Pose? SurveySocket(DuelView view,Contact unit,bool right) =>
            roles.SurveySocket(view,unit,right);

        internal UnityEngine.Pose? CuttingPoint(Contact unit,bool right) =>
            specialists.CuttingPoint(unit,right);

        internal Bounds OreBounds(RidgeMap map,int node) => industry.OreBounds(map,node);
        internal Vector3? OrePoint(int node,Vector3 from) => industry.OrePoint(node,from);
        internal bool Handoff(DuelView view,Contact unit,Vector3 point,bool rare,
            int receiver=0,Quaternion facing=default) =>
            roles.Handoff(view,unit,point,rare,receiver,facing);
        internal bool HasReceipts => roles.HasReceipts;
        internal RidgeRoles.Receipt? TakeReceipt(DuelView view,Contact unit) =>
            roles.TakeReceipt(view,unit);
        internal Vector3? CablePoint(DuelView view,int id) => industry.CablePoint(view,id);
        internal Vector3? WorkPoint(Contact site,bool network) => RidgeDesigns.Added(site.Kind)
            ? specialists.HoistPoint(site) : industry.WorkPoint(site,network);
        internal Vector3? AssemblyPoint(Contact site,int stroke) => specialists.AssemblyPoint(site,stroke);

        private static bool Small(DuelView view, Contact unit) =>
            (view.FactionOf(unit.Seat)) == Side.FarShore;

        // One physical centre and selection radius for picking, indicators,
        // camera inspection and hit effects. Screen-space assistance is separate.
        public static float Height(DuelView view, Contact unit)
        {
            if (RidgeDesigns.Added(unit.Kind)) return RidgeSpecialistView.Height(unit);
            var side=Small(view,unit) ? Side.FarShore : Side.Custodians;
            if (unit.Kind==Hull.Lead || RidgeFleetView.Afloat(unit.Kind))
            {
                // Keep the authored point of aim below raised instruments.
                float datum=unit.Kind!=Hull.Lead ? RidgeFleetView.Height(unit.Kind) :
                    side==Side.FarShore ? RidgeFilm.LintelGameHeight : .77f;
                return datum*view.Layout.Scale.For(side,unit.Kind).ScaleY;
            }
            if (RidgeStats.Mobile(unit.Kind))
                return .5f*RidgeWalkerFit.Top(side,unit);
            return RidgeIndustry.Height(view,unit);
        }
        public static float Radius(DuelView view, Contact unit)
        {
            if (RidgeDesigns.Added(unit.Kind)) return RidgeSpecialistView.Radius(unit);
            bool far=Small(view,unit);
            if (RidgeFleetView.Afloat(unit.Kind)) return RidgeFleetView.HalfLength(unit.Kind,far,view.Layout.Scale);
            if (!RidgeStats.Mobile(unit.Kind)) return RidgeIndustry.Radius(view,unit);
            var size=view.Layout.Scale.For(far ? Side.FarShore : Side.Custodians,unit.Kind);
            if (unit.Kind!=Hull.Lead) return .5f * Mathf.Max(size.WidthM,size.DepthM);
            return (far ? RidgeFilm.LintelGameRadius : .82f)*Mathf.Max(size.ScaleX,size.ScaleZ);
        }
        internal static Vector3 SpanPoint(RidgeMap map,int slot,int x,int y)
        {
            Vector3 p=World(x,y,map.Station);
            // Public spans retain the full plane through a breach. Unbuilt
            // field locations follow the terrain under this seat's proposal.
            p.y=((uint)slot<map.SpanCount && (map.BuiltMask.Contains(slot) || map.PublicSpan(slot))
                ? map.SpanDeckHeight(slot,x) : map.Grade(x,y))*.001f;
            return p;
        }

        public Vector3 Ground(int x, int y)
        {
            Vector3 p = World(x,y,layout.Station);
            p.y = valley.SurfaceY(p.x,p.z);
            return p;
        }
        internal bool PickSupport(DuelView v,Vector2 pixel) =>
            InputReport(v)!=null && Lens.pixelRect.Contains(pixel) && (Borrowed is { } prior ?
                prior.Support(v,pixel) : campuses.Pick(v,InputRay(pixel)));

        internal RidgeSelection.RayFrame CurrentRayFrame() =>
            SubmittedSequence!=0 && Surface.Matches(Lens) && SameProjection(Lens)
                ? submittedRay : new RidgeSelection.RayFrame(Lens);

        internal Ray InputRay(Vector2 pixel) => Borrowed?.ScreenRay(pixel) ?? CurrentRayFrame().ScreenRay(pixel);

        public bool TryTarget(Vector2 screen, out int x, out int y) =>
            TryGround(screen,out x,out y) && !layout.Blocked(x,y);

        // A quay is surveyed at the top of its lip. A ship sails on the
        // lower plane, irrespective of its draft or the visible sea floor.
        // Ignore vessel, foliage and dock renderers in both projections.
        internal bool CoastPick(Vector2 pixel,out int x,out int y,bool shore=false)
        {
            x=y=0;
            if (!Lens.pixelRect.Contains(pixel)) return false;
            var coast=layout.Coast;
            var ray=InputRay(pixel);
            if (ray.direction.y>=-.001f) return false;
            float level=(shore ? RidgeCoast.BankHeight : RidgeCoast.Water)*.001f;
            float distance=(level-ray.origin.y)/ray.direction.y;
            if (distance<0 || distance>(Borrowed?.Far ?? Lens.farClipPlane)) return false;
            var hit=ValleyScene.RayPoint(ray, distance);
            x=RidgeLayout.OriginX+Mathf.RoundToInt(hit.x*1000);
            y=layout.MainY-Mathf.RoundToInt(hit.z*1000);
            if (shore) return x>=coast.Left && x<=coast.Right && y>=coast.Top && y<=coast.Bottom;
            return coast.Wet(x,y) && valley.Ground(ray).y<=level+.001f;
        }

        // Construction needs the actual surface point even when a worker
        // could not stand on it. The seat's footprint probe decides fitness.
        internal bool TryGround(Vector2 screen, out int x, out int y)
        {
            x = y = 0;
            // ValleyScene's rescue camera clamps sky rays to a long horizontal
            // reach. At machine height that can still lie inside the map.
            if (!Lens.pixelRect.Contains(screen)) return false;
            var ray=InputRay(screen);
            if(ray.direction.y>=-.001f) return false;
            var hit = valley.Ground(ray);
            x = RidgeLayout.OriginX + Mathf.RoundToInt(hit.x*1000);
            y = layout.MainY - Mathf.RoundToInt(hit.z*1000);
            return true;
        }
        public Transform Actor(Side side) => side == Side.FarShore ? lintel.Root : april.Root;

        private void ResetLeads(int count)
        {
            foreach(var actor in leads) actor.Hide();
            if(assigned.Length!=count) assigned=new LeadActor?[count];
            else Array.Clear(assigned,0,count);
        }

        private LeadActor AssignLead(int seat,bool small)
        {
            foreach(var actor in leads)
                if(actor.Small==small && Array.IndexOf(assigned,actor)<0)
                    return assigned[seat]=actor;
            var extra=new LeadActor(april.Root.parent,carrier,small);
            leads.Add(extra);
            CameraPath.RegisterLead(extra.Root,small);
            return assigned[seat]=extra;
        }

        private void PresentLeads(DuelView match,float dt)
        {
            for(int seat=0;seat<match.SeatCount;seat++)
            {
                if(!fleet.LeadPose(match,motion,seat,out int id,out var pose) || motion.Actor(id) is not RidgeActorKey key)
                {
                    assigned[seat]?.Hide();
                    continue;
                }
                var actor=assigned[seat] ?? AssignLead(seat,match.FactionOf(seat)==Side.FarShore);
                actor.Place(pose,key,dt,UnitTime,layout.Scale);
            }
        }

        // Resolve input against this frame's roster, even when a reveal or
        // deletion arrived between Update and the preceding LateUpdate.
        public void SetMode(int mode) { requestedMode=mode; requestedFocus=null; }
        internal void OpenAt(int x,int y) => opening=(x,y);
        public void Focus(int id)
        {
            // Input and presentation can straddle a lost sighting, seat
            // change or replay seek. Never retarget a recycled numeric ID.
            requestedFocus=motion.Visible(id) ? motion.Actor(id) : null;
            requestedSession=motion.Frame.Session;
            requestedMode=-1;
        }

        internal void ApplyFocus(DuelView? match)
        {
            if (match != null)
            {
                if (requestedMode >= 0) CameraPath.Select(requestedMode);
                if(requestedFocus is { } target && motion.Frame.Session==requestedSession &&
                    RidgeCamera.Reported(match,target)) CameraPath.Focus(target.Id,keepRange:true);
            }
            requestedMode=-1;
            requestedFocus=null;
        }

        internal void NextLead()
        {
            if(presented==null) return;
            int after=CameraPath.Seat;
            if(CameraPath.FocusId!=0 && motion.Visible(CameraPath.FocusId))
                after=motion[CameraPath.FocusId].Seat;
            int id=motion.NextLead(after);
            if(id!=0) Focus(id);
        }

        private readonly RidgeBindings defaults=new RidgeBindings();
        public void Navigate(bool pointerBlocked = false)=>Navigate(pointerBlocked,defaults);
        internal void Navigate(bool pointerBlocked,RidgeBindings keys,bool keyboardAim=false)
        {
            var input=keyboardAim ? Vector2.zero : new Vector2(keys.Axis(RidgeKey.East,RidgeKey.West),
                keys.Axis(RidgeKey.North,RidgeKey.South));
            float motion=keys.Motion*.01f;
            float dt=Mathf.Min(.1f,Time.unscaledDeltaTime)*motion;
            CameraPath.Pan(input,dt,RidgeBindings.Shift);
            CameraPath.Tilt(keys.Axis(RidgeKey.Rise,RidgeKey.Lower)*38f*dt);
            if (keys.Down(RidgeKey.Lead)) NextLead();
            if (keys.Down(RidgeKey.Overview)) SetMode(0);
            if (keys.Down(RidgeKey.Upstream)) CameraPath.RiverView(false);
            if (keys.Down(RidgeKey.Downstream)) CameraPath.RiverView(true);
            float turn = !pointerBlocked && Input.GetMouseButton(2) ? Input.GetAxis("Mouse X") * 4 : 0;
            turn += keys.Axis(RidgeKey.Right,RidgeKey.Left)*Time.unscaledDeltaTime*65;
            CameraPath.Orbit(turn*motion);
            int zoom=keys.Axis(RidgeKey.ZoomIn,RidgeKey.ZoomOut);
            if (zoom!=0) CameraPath.Zoom(zoom*8*dt,Lens.pixelRect.center);
            else if (!pointerBlocked) CameraPath.Zoom(Input.mouseScrollDelta.y*motion,Input.mousePosition);
        }

        private static void Show(Transform root, bool visible)
        {
            if (root.gameObject.activeSelf != visible) root.gameObject.SetActive(visible);
        }

        internal void SurveySeat(DuelView report) => shroud.Observe(report);
        internal int SurveyState(DuelView report,int x,int y) => shroud.State(report,x,y);
        internal RidgeShroud Survey => shroud;
        internal RidgeScaleSnapshot Presentation { get; private set; } = RidgeScalePresentation.Default;
        internal event Action<RidgeScaleSnapshot,RidgeScaleSnapshot>? PresentationChanged;
        private DuelView? presented;

        // Events between the input poll and the next camera submission
        // still refer to the outgoing image. Retire one generation of
        // pick data before reposing any mounted assemblies.
        internal readonly struct InputSurface
        {
            internal readonly int Display;
            private readonly Rect viewport;
            private readonly uint generation;
            private readonly RenderTexture? target;
            internal InputSurface(Camera lens)
            {
                Display=lens.targetDisplay;
                viewport=lens.pixelRect;
                generation=RidgeDisplay.Generation;
                target=lens.targetTexture;
            }
            internal bool Matches(Camera lens) => generation==RidgeDisplay.Generation &&
                Display==lens.targetDisplay && viewport.Equals(lens.pixelRect) && ReferenceEquals(target,lens.targetTexture);
        }
        private Matrix4x4 submittedView,submittedProjection;
        private RidgeSelection.RayFrame submittedRay;
        private int preparedFrame;
        internal RidgeOutput.InputPass InputPass;
        internal InputSurface Surface { get; private set; }
        private ulong preparedSequence;
        private ulong sceneSequence;
        private int sceneFrame;
        private bool sceneFog;
        internal RidgeInputAcquisition.Submission Submitted { get; private set; }
        internal ulong SubmittedSequence => Submitted.Sequence;
        // A pause, display loss or cancelled submission can revoke a drag
        // without changing the motion session or the next viewport.
        private ulong motionSession;
        internal ulong InputSession { get; private set; }
        private RidgeSelection.History? history, currentPicks;
        internal RidgeSelection.History? Borrowed { get; private set; }

        // A large, queried frame can be projected once for hover, reticle
        // and button edges. This buffer becomes the outgoing interval at
        // retirement. A delayed edge must still read its own older buffer.
        internal RidgeSelection.History? PickRows(DuelView shown)
        {
            if(Borrowed!=null) return Borrowed;
            if(shown.Contacts.Length<RidgeSelection.History.IndexFrom(Lens) ||
                !ReferenceEquals(shown,motion.Frame.Report) || SubmittedSequence==0) return null;
            currentPicks??=new RidgeSelection.History();
            if(currentPicks.Stamp.Sequence!=SubmittedSequence)
                currentPicks.Save(this,shown,shown);
            return currentPicks;
        }

        internal RidgeSelection.History? RetireInput(DuelView next)
        {
            if(InputReport(next) is not { } shown) return null;
            // Terrain queries use the live valley. Retire the interval when
            // that surface itself is about to change under the saved ray.
            if(!ReferenceEquals(shown.Layout,next.Layout))
            {
                var a=shown.Layout;
                var b=next.Layout;
                if(a.OpenMask!=b.OpenMask || a.BuiltMask!=b.BuiltMask || a.ClearedMask!=b.ClearedMask ||
                    a.CableMask!=b.CableMask || a.SpanCount!=b.SpanCount) return null;
                for(int i=0;i<a.SpanCount;i++)
                    if(a.SpanNearY(i)!=b.SpanNearY(i) || a.SpanFarY(i)!=b.SpanFarY(i)) return null;
            }
            if(shown.HomePad!=next.HomePad) return null;
            if(currentPicks!=null && currentPicks.Stamp.Sequence==SubmittedSequence &&
                (ReferenceEquals(shown,next) || shown.Tick!=next.Tick))
            {
                (history,currentPicks)=(currentPicks,history);
                currentPicks?.Clear();
            }
            else
            {
                // A different same-tick publication must mark replaced
                // rows lost even when they retain the same numeric ID.
                history??=new RidgeSelection.History();
                history.Save(this,shown,next);
            }
            if(CameraPath.Cuts(shown)) rig.SaveApertures(history.Apertures);
            if(shown.HomeWorks.Phase!=SitePhase.None) campuses.Pick(shown,default,history);
            return history;
        }

        private void ReleaseCurrent()
        {
            EndInput();
            currentPicks?.Clear();
            Submitted=default;
            preparedSequence=0;
            InputPass=default;
            Surface=default;
            submittedRay=default;
        }

        internal void RevokeInput()
        {
            InputSession++;
            ReleaseCurrent();
            history?.Clear();
        }

        // A render-graph marker alone cannot certify a view. Couple the
        // actual terrain, fog, actor and vegetation consumers to the same
        // authorized report before arming any pointer for its camera.
        private bool SceneReady(DuelView current,int frame)
        {
            var sample=motion.Frame;
            return sceneSequence!=0 && sceneFrame==frame && sceneSequence==sample.Sequence &&
                ReferenceEquals(sample.Report,current) && plants.ViewerComplete && !plants.Deferred &&
                (shroud.Coverage(current)!=null)==sceneFog &&
                Company.Completed(sample,motion.Groups.Company.Count);
        }

        internal bool PrepareView(DuelView current,int frame)
        {
            if(!SceneReady(current,frame))
            {
                RevokeInput();
                return false;
            }
            PrepareInput(frame);
            return true;
        }

        internal bool CompletedView(DuelView current,int frame) =>
            SceneReady(current,frame) && preparedFrame==frame &&
            SubmittedSequence==sceneSequence && ReferenceEquals(InputReport(current),current);

        internal (long indices,long main,long mirror,long saved,long fitted) Routing
        {
            get
            {
                var routes=plants.SubmittedRoutes;
                return (routes.Work.Indices,routes.MainIndices,routes.MirrorIndices,
                    plants.FittedIndices,plants.FittedRows);
            }
        }

        internal void PrepareInput(int frame)
        {
            ReleaseCurrent();
            if(motionSession!=motion.Frame.Session)
            {
                motionSession=motion.Frame.Session;
                InputSession++;
            }
            var lens=Lens;
            submittedView=lens.worldToCameraMatrix;
            submittedProjection=lens.projectionMatrix;
            submittedRay=new RidgeSelection.RayFrame(lens);
            Surface=new InputSurface(lens);
            preparedFrame=frame;
            preparedSequence=motion.Frame.Sequence;
            InputPass.Arm(frame,preparedSequence);
        }

        private bool SameProjection(Camera lens) =>
            submittedView.Equals(lens.worldToCameraMatrix) &&
                submittedProjection.Equals(lens.projectionMatrix);

        // Only the matching tactical callback can release the prepared
        // sample to input. A mirror or probe may render first.
        internal bool SubmitInput(Camera camera,int frame,double at)
        {
            if(preparedSequence==0 || camera!=Lens) return false;
            var sequence=preparedSequence;
            preparedSequence=0;
            if(!InputPass.Consume(frame,sequence) || frame!=preparedFrame || sequence!=motion.Frame.Sequence ||
                !Surface.Matches(camera) || !SameProjection(camera)) return false;
            if(history!=null && !history.Follows(this)) history.Clear();
            Submitted=new RidgeInputAcquisition.Submission(sequence,at,history?.Stamp ?? default);
            return SubmittedSequence!=0;
        }

        internal DuelView? InputReport(DuelView current)
        {
            var frame=motion.Frame;
            if(SubmittedSequence!=0 && !Surface.Matches(Lens))
            {
                // Restoring the old dimensions cannot revive its pixels.
                RevokeInput();
                return null;
            }
            if(SubmittedSequence==0 || SubmittedSequence!=frame.Sequence ||
                !RidgeSelection.SameSession(frame.Report,current) ||
                frame.Report.ConfigRevision!=current.ConfigRevision || frame.Report.Config.Fog!=current.Config.Fog)
                return null;
            return SameProjection(Lens) ? frame.Report : null;
        }

        internal bool AcceptsInput(DuelView current,in RidgeInputAcquisition.Edge edge,double now) =>
            edge.Submission!=0 && edge.Submission==Submitted.For(edge.Time) && edge.DelayMs(now)>=0 &&
            edge.Display==Surface.Display && InputReport(current)!=null &&
            (edge.Submission==SubmittedSequence || history!=null && history.Stamp.Sequence==edge.Submission);

        internal bool BeginInput(DuelView current,in RidgeInputAcquisition.Edge edge,double now)
        {
            if(!AcceptsInput(current,edge,now)) return false;
            Borrowed=edge.Submission==SubmittedSequence ? null : history;
            return true;
        }

        internal void EndInput() => Borrowed=null;

        internal bool PresentedPose(DuelView report,Contact unit) =>
            SubmittedSequence!=0 && SubmittedSequence==motion.Frame.Sequence &&
            motion.Presented(report,unit,Company);

        internal bool TryPose(DuelView report,Contact unit,out Vector3 position)
        {
            bool visible=PresentedPose(report,unit);
            position=visible ? motion[unit.Id].Position : default;
            return visible;
        }
        private bool collecting;

        // A stopped local replay and an authoritative pause are distinct.
        // Only the owner of the exact presented report may commit a fit.
        // A changed physical identity must arrive via a reconstructed match.
        internal bool ReplacePresentation(DuelView stopped,RidgeScaleSnapshot next,
            string expectedRevision,bool replayHeld=false)
        {
            if (stopped == null || !ReferenceEquals(stopped,presented) || stopped.Map != Arena.Ridge ||
                (!stopped.Paused && !replayHeld) || expectedRevision != Presentation.PresentationRevision ||
                next.PhysicalRevision != stopped.Layout.Scale.PhysicalRevision ||
                next.Fits.Count != RidgeScalePresentation.Default.Fits.Count) return false;
            ApplyPresentation(next,stopped);
            return true;
        }

        private void ApplyPresentation(RidgeScaleSnapshot next,DuelView? report)
        {
            var previous = Presentation;
            if (previous.PresentationRevision == next.PresentationRevision) return;
            RevokeInput();
            const string entrance = "Lift-public/entrance";
            bool lintel = previous.Component(entrance).Height != next.Component(entrance).Height;
            try
            {
                scenery.Replace(next);
                industry.Replace(next,report);
                if (lintel)
                {
                    valley.ClearWards();
                    if (report != null) valley.BindSurvey(report);
                }
            }
            catch
            {
                scenery.Replace(previous);
                industry.Replace(previous,report);
                if (lintel)
                {
                    valley.ClearWards();
                    if (report != null) valley.BindSurvey(report);
                }
                throw;
            }
            Presentation = next;
            collecting = true;
            PresentationChanged?.Invoke(previous,next);
        }

        private void BindPresentation(DuelView? report)
        {
            if (collecting) { scenery.Collect(); collecting = false; }
            var physical = report?.Layout.Scale ?? RidgeScale.Default;
            if (Presentation.PhysicalRevision != physical.PhysicalRevision ||
                report == null || presented == null || report.Tick < presented.Tick ||
                !RidgeSelection.SamePerspective(presented,report) ||
                !ReferenceEquals(report.Layout.Survey,presented.Layout.Survey))
            {
                if (report!=null) plants.Clear();
                else if (presented!=null) ReleasePlantView();
                var next = ReferenceEquals(physical,RidgeScale.Default)
                    ? RidgeScalePresentation.Default : RidgeScalePresentation.Attach(physical);
                ApplyPresentation(next,null);
            }
            presented = report;
        }

        // A frame reset can reuse the public survey. Ending a view must
        // also drop its cached terrain and the active lens reference.
        private void ReleasePlantView()
        {
            plants.SetTerrain(null);
            plants.Clear();
        }

        private bool preserveLens;
        internal void CutView(long through,bool preserve=false)
        {
            RevokeInput();
            RidgeMetalHistory.Cut(Lens);
            ReleasePlantView();
            // ReadWatch has collected the filtered reports for this tick.
            // Keep each observer’s history when removing the outgoing overlay.
            // ResetRidge / Present(null) owns session teardown.
            presented = null;
            shroud.CutDisplay();
            wear.Cut();
            industry.Present(null,motion.Groups);
            specialists.Clear();
            fleet.Clear();
            effects.CutView(through);
            campuses.Present(null); // Audience and west share seat 0. Retire the outgoing steering sample.
            roles.Begin(null,motion.Groups);
            preserveLens=preserve;
            motion.Clear();
            Company.Clear();
            requestedMode=-1;
            requestedFocus=null;
            opening=null;
        }

        public void Present(DuelView? match, Side chosen, bool fullMap=false, int speed=RidgeWatch.Minimum,
            bool playbackPaused=false)
        {
            sceneSequence=0;
            if(match==null) RevokeInput();
            else ReleaseCurrent();
            float dt = Mathf.Min(.1f,PresentationDelta);
            float time = Time.time;
            effects.LastContacts(match);
            if (match==null && presented!=null) RidgeMetalHistory.Cut(Lens);
            BindPresentation(match);
            layout = match?.Layout ?? RidgeMap.Reference;
            CameraPath.Observe(match);
            var lighting=valley.Illuminate(match?.Config,match?.Tick ?? 0);
            Atmosphere(lighting);
            workload.Present(rig);
            output.Update(workload.Resolution, match);
            if(workload.Trim && workload.Reclaim>=RidgeWorkload.Stage.Uploads) Company.ReclaimMetal();
            valley.Budget(workload);
            specialists.Budget(workload);
            valley.BindSurvey(match);
            valley.PresentPassages(match);
            float poseDelta = dt;
            bool framedWorks=false;
            if (match == null)
            {
                motion.Clear();
                Company.Clear();
                if(assigned.Length!=0) ResetLeads(0);
                Show(april.Root,true);
                Show(lintel.Root,true);
                // On the same steel deck as the live encounter, away from the white stripe.
                april.Root.SetPositionAndRotation(new Vector3(-3,0,1), Quaternion.Euler(0,125,0));
                lintel.Root.SetPositionAndRotation(new Vector3(3,0,1), Quaternion.Euler(0,224,0));
            }
            else
            {
                bool sampleTick = false;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // Only the fixed-rate, paused Watch recorder requests exact poses.
                // Ordinary replay and live performance trials retain interpolation.
                sampleTick = playbackPaused && Time.captureDeltaTime > 0;
#endif
                poseDelta = motion.Advance(match,valley,dt*speed/RidgeWatch.Scale,lintel.Model.Stride,sampleTick);
                if (motion.NewSession)
                {
                    Company.Clear();
                    if(preserveLens) CameraPath.SwitchObserver(match);
                    else
                    {
                        // The initial home lens needs the actual roofs before
                        // the first image. Keep them out of public cube capture.
                        framedWorks=(!fullMap || opening.HasValue) && RidgeCampusScene.Reported(match);
                        if(framedWorks) campuses.Present(match);
                        try { CameraPath.Start(match,fullMap,opening); }
                        finally { if(framedWorks) campuses.Drawing(false); }
                    }
                    preserveLens=false;
                    ResetLeads(match.SeatCount);
                }
            }
            // The landscape, reflected water and units share one display
            // time. Camera input and lobby animation keep their own clocks.
            UnitTime = match == null ? time : motion.Seconds;
            valley.Present(UnitTime,-1,true,false,true);
            Shader.SetGlobalFloat("_FieldTime",UnitTime);
            if(match!=null) PresentLeads(match,poseDelta);
            else
            {
                april.Mount(default,UnitTime,layout.Scale);
                lintel.Model.SetLintelGameplay(false);
                lintel.Model.Pose(0,.075f,0);
            }
            Side own = match?.Own ?? chosen;
            ApplyFocus(match);
            opening=null;
            CameraPath.Present(match != null,own,dt,time);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            ProbeRendered=false;
            bool render=PlantPass.RequirePresentation(Lens,rig.DeckMirror);
            if(!render)
            {
                // A setup cut updates terrain, pose, camera and seat memory.
                // No survey, plant jobs, mist, weather, actor or effect draws.
                surveyReflections.CancelChanged(layout,presented==null,probes.Length);
                shroud.BeginFrame(match,fullMap);
                valley.PrepareShopShadows(Lens.transform.position);
                return;
            }
            bool study=RidgePlanting.LandscapeEnvelope.Active;
            if(study)
            {
                ValidateLighting(lighting);
                if(pilotSurvey==null || skyFrames>=skyLimit || ProbeInFlight || surveyReflections.Attempted!=0 ||
                   !ReferenceEquals(layout.Survey,pilotSurvey) ||
                   layout.Width!=pilotSurvey.Width || layout.Height!=pilotSurvey.Height)
                    throw new InvalidOperationException("Unqualified landscape.");
                if(arcDigest.Length!=0 || regionCuts!=null)
                {
                    // Include the first, uncaptured settle. Reject drift before staging any work.
                    int index=Math.Max(0,skyFrames-1);
                    var p=regionCuts?.Pose(index) ?? MotionPose(arcDigest,pilotSurvey,index);
                    var orientation=Quaternion.Euler(p.pitch,p.yaw,0);
                    var eye=p.focus-orientation*Vector3.forward*p.range;
                    if(!((CameraPath.SurveyCentre-p.focus).sqrMagnitude<.000001f &&
                       Mathf.Abs(CameraPath.Distance-p.range)<.001f && (Lens.transform.position-eye).sqrMagnitude<.000004f &&
                       Quaternion.Angle(Lens.transform.rotation,orientation)<.1f))
                        throw new InvalidOperationException("Unmeasured motion camera.");
                }
                skyFrames++;
            }
#endif
            bool cubes=ProbeAllowed;
            int slot=cubes ? surveyReflections.Plan(layout,presented==null,probes,RenderSettings.customReflectionTexture) : -1;
            bool acquire=slot>=0;
            int edge=acquire ? probes[slot].resolution : 0;
            rig.Reflect(deferBinding:true);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(study && skyLimit>2)
            {
                bool reflected=rig.DeckMirror.isActiveAndEnabled;
                // Never suppress a conservative mirror. Check the independent
                // wet witnesses and require the settle to match its first sample.
                if(arcDigest.Length!=0 && !reflected && MirrorRequired(arcDigest,Math.Max(0,skyFrames-2)))
                    throw new InvalidOperationException("Missing expected motion mirror.");
                if(skyFrames==1) settledMirror=reflected;
                else if((skyFrames==2 || (arcDigest.Length==0 && (regionCuts==null || skyFrames==skyLimit))) &&
                    reflected!=settledMirror)
                    throw new InvalidOperationException("Water coverage changed at the identical motion origin.");
            }
#endif
            valley.PreparePlantViews(Lens,rig.DeckMirror,edge,plants,match);
            plants.Begin(Lens,!workload.Speculate,acquire,rig.DeckMirror,motion);
            var ground=shroud.BeginFrame(match,fullMap);
            valley.FrameShops(plants,UnitTime,workload.Foliage,ground);
            foreach(var actor in leads)
                if(actor.Root.gameObject.activeSelf) actor.Model.SetLens(Lens);
            // Dry paving uses the current public roof bounds even on the
            // first frame. Bind them before the first local cube.
            weather.BindCourts(valley.PublicCourts);
            // Capture before enabling any destructible site or combat light.
            // Deferred plant work has no public draw. Keep the unpublished
            // prefix and retry the very same slot after retirement.
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(study)
            {
                if(acquire) throw new InvalidOperationException("Cube capture is closed.");
                // Watch uploads the bounded study after validating its final pose.
            }
            else
#endif
            {
                if(!acquire) plants.Submit();
                else if(!plants.Deferred) CaptureDeck(slot,edge);
            }
            wear.Present(match);
            industry.Present(match,motion.Groups);
            specialists.Present(match,motion);
            shroud.Present(ground,Lens,EffectsDetail,motion,specialists);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(match!=null && RidgeShroud.Required(match,fullMap)!=(shroud.Coverage(match)!=null))
                throw new InvalidOperationException("Watch shroud disagrees with the authorized view.");
#endif
            if(framedWorks) campuses.Drawing(true);
            else campuses.Present(match);
            fleet.Present(match,motion);
            scenery.Present(UnitTime);
            weather.Present(lighting.Conditions,Lens,workload.Rain,EffectsDetail);
            rig.PublishReflections();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(!study)
#endif
                if(!plants.Deferred) valley.DrawBlades(Lens);
            roles.Begin(match,motion.Groups,Lens,rig.DeckMirror);
            if (match != null)
            {
                Company.Begin(Lens,rig.DeckMirror,motion.Frame);
                bool retained = roles.CanRetain && Company.TryRetain(motion.Groups.Company.Count);
                if (!retained)
                {
                    using var trays=roles.StageTrays(Company);
                    foreach (var c in motion.Groups.Company)
                    {
                        ref readonly var pose = ref motion[c.Id];
                        Quaternion rotation = pose.Rotation;
                        // The head may traverse independently of a Heavy's armoured
                        // front. Only use a visible contact, never order coordinates.
                        int focus = c.FiringAt > 0 ? c.FiringAt : c.AttackId;
                        var aim = (c.Kind is Hull.Patrol or Hull.Heavy) && focus > 0 && motion.Visible(focus)
                            ? motion[focus].Position - pose.Position : Vector3.zero;
                        var deck = roles.Add(c,pose.Faction,pose.Position,rotation,pose.Travel,pose.Weight,aim);
                        Company.Add(new RidgeActorKey(match,c),pose.Position,rotation,pose.Travel,pose.Weight,deck,
                            pose.ContactPlane,pose.Flight,RidgeCondition.Loss(c),
                            snapshot:layout.Scale,interpolation:pose.Interpolation);
                    }
                    fleet.Riders(match,Company,roles);
                }
                Company.Draw();
                roles.Draw(retained);
            }
            // Authorized exposures now sample this frame's mounted sockets.
            effects.Present(match,motion,speed,playbackPaused);
            if(match!=null)
            {
                sceneFog=RidgeShroud.Required(match,fullMap);
                sceneFrame=Time.frameCount;
                sceneSequence=motion.Frame.Sequence;
            }
        }

        public void Dispose()
        {
            try { surveyReflections.Clear(probes); }
            finally { DisposeViewer(); }
        }

        private void DisposeViewer()
        {
            motion.Dispose();
            ReleasePlantView();
            output.Dispose();
            workload.Dispose();
            RenderSettings.ambientMode = oldAmbient;
            RenderSettings.ambientSkyColor = oldSky;
            RenderSettings.ambientEquatorColor = oldHorizon;
            RenderSettings.ambientGroundColor = oldDeck;
            skyVolume.enabled=false;
            skyVolume.sharedProfile=null;
            Object.Destroy(skyProfile);
            Object.Destroy(skyVolume.gameObject);
            weather.Dispose();
            wear.Dispose();
            shroud.Dispose();
            effects.Dispose();
            fleet.Dispose();
            roles.Dispose();
            campuses.Dispose();
            specialists.Dispose();
            industry.Dispose();
            Company.Dispose();
            foreach(var actor in leads) actor.Dispose();
            rig.Dispose();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            valley.PreservePendingSurvey(probeQueue);
#endif
            valley.Dispose();
            Object.Destroy(scenery);
            Object.Destroy(carrier);
        }
    }
}
