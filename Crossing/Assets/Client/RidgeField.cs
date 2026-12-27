#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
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

            internal void Place(in RidgeMotion.Pose pose,in RidgeActorKey key,float dt,float time,bool scaled,
                RidgeScaleSnapshot scale)
            {
                Show(Root,true);
                Root.SetPositionAndRotation(pose.Position,pose.Rotation);
                if(Small)
                {
                    if(!actor.HasValue || !key.Equals(actor.Value)) fold=.075f;
                    actor=key;
                    Model.SetLintelGameplay(true,scaled,scale);
                    fold=Mathf.MoveTowards(fold,pose.Weight>0 ? .18f : .075f,dt*.72f);
                    Model.Pose(pose.Travel,fold,pose.Damage,pose.ContactPlane,pose.Flight);
                }
                else Mount(pose,time,scaled,scale);
            }

            internal void Mount(in RidgeMotion.Pose pose,float time,bool scaled,RidgeScaleSnapshot scale)
            {
                var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Lead,scaled,scale);
                float walking=pose.Travel/fit.Stride;
                var swing=pose.Flight;
                if(scaled) swing.w=-fit.Body.x/fit.Body.z;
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
        private readonly RidgeShroud shroud = new RidgeShroud();
        private readonly RidgeWeather weather = new RidgeWeather();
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
        private int requestedMode = -1, requestedFocus = -1;
        private (int X,int Y)? opening;

        public RidgeField(Transform root,RidgeLocalSettings settings)
        {
            this.settings=settings;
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
            industry = new RidgeIndustry(root,this,valley.CampusFoliage);
            CameraPath.BindIndustry(industry);
            specialists = new RidgeSpecialistView(root,industry,valley,shroud.ExposureQueue);
            fleet = new RidgeFleetView(root,settings);
            campuses=new RidgeCampusScene(root,valley.CampusMaterial);
            roles = new RidgeRoles(root);
            effects = new RidgeEffects(root,this);
            // Each public survey owns the local volumes sampled by glass and paving.
            probes = new[]
            {
                DeckReflection(root),
                Shop(root,"East lift",new Vector3(13,4,-66),new Vector3(21,8,-71),new Vector3(32,21,48)),
                Shop(root,"West booking",new Vector3(-19.89f,7.35f,70.61f),new Vector3(-23,7,72),new Vector3(26,14,26)),
                // FirstWorkyard begins here. These courts do not exist in the lobby.
                Shop(root,"Ferry market",new Vector3(39,3.25f,37),new Vector3(40,7,45),new Vector3(54,18,25)),
                Shop(root,"Garden court",new Vector3(34,3.25f,-11),new Vector3(40,7,-17),new Vector3(54,18,29)),
                Shop(root,"Collector hall",new Vector3(-32,3.25f,-9),new Vector3(-40,7,-19),new Vector3(54,18,25)),
                Shop(root,"Collector cut",new Vector3(-37,4.75f,35),new Vector3(-40,7,45),new Vector3(54,18,25))
            };
            for (int i=FirstWorkyard;i<probes.Length;i++) probes[i].customBakedTexture = null;
            output=new RidgeOutput(rig,settings,this);
            workload=RidgeWorkload.Open(settings);
        }

        private ReflectionProbe DeckReflection(Transform root)
        {
            // The bridge is intact for this encounter. Capture its shaded
            // girders, sky and deck once. Neither moving machine may be baked
            // into that view, or it will leave a ghost when it walks away.
            var point = new Vector3(0,1.25f,0);
            return Shop(root,"Span",point,point,new Vector3(16,3.1f,10.2f),256);
        }

        // Exclude the players, moving equipment and reflected stand-ins.
        private const int SurveyMask = ~((1 << 8) | (1 << RiverMirror.Return));

        private static ReflectionProbe Shop(Transform root,string label,Vector3 point,Vector3 center,
                                            Vector3 size,int resolution=128)
        {
            var probe = new GameObject(label+" | local reflections").AddComponent<ReflectionProbe>();
            probe.transform.SetParent(root,false);
            probe.transform.localPosition = point;
            probe.center = center-point;
            probe.size = size;
            probe.blendDistance = resolution == 256 ? .22f : 2;
            probe.boxProjection = true;
            probe.cullingMask = SurveyMask;
            probe.resolution = resolution;
            probe.hdr = true;
            probe.nearClipPlane = .06f;
            probe.farClipPlane = 4250;
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            probe.mode = ReflectionProbeMode.Custom;
            probe.customBakedTexture = RenderSettings.customReflectionTexture;
            return probe;
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        internal Camera? ProbeCapture { get; private set; }
#endif

        private bool RenderProbe(Camera capture, RenderTexture texture)
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            ProbeCapture=capture;
            try { return capture.RenderToCubemap(texture); }
            finally { ProbeCapture=null; }
#else
            return capture.RenderToCubemap(texture);
#endif
        }

        private void CaptureDeck(int count,RenderTexture?[] radiance)
        {
            // A late first visit or a switch during a shower must not
            // bake the viewer's bank return into the daylight survey.
            float viewerReturn=bankBounce.intensity;
            valley.PresentWardDrives(false);
            try
            {
                bankBounce.intensity=RidgeWeather.Lighting.ClearReturn;
                CapturePublicDeck(count,radiance);
            }
            finally
            {
                bankBounce.intensity=viewerReturn;
                valley.PresentWardDrives();
            }
        }

        private void CapturePublicDeck(int count,RenderTexture?[] radiance)
        {
            // OnAwake probes stay empty without a drawable. Render the
            // static scenery once, with one camera for every local position.
            var capture = new GameObject("Local reflection capture").AddComponent<Camera>();
            capture.enabled = false;
            capture.clearFlags = CameraClearFlags.Skybox;
            capture.allowHDR = true;
            capture.allowMSAA = false;
            try
            {
                // Only allocated when acquiring a new set of reflection probes.
                var origins=new Vector3[count];
                for(int i=0;i<count;i++) origins[i]=probes[i].transform.position;
                var lights=new ObserverLights();
                industry.CollectLights(lights);
                fleet.CollectLights(lights);
                effects.CollectLights(lights);
                CaptureSurvey(valley.ProbeGround(plants.Eye),plants,capture,origins,lights,
                    (camera,n)=>RenderSurvey(camera,n,radiance));
            }
            finally { Object.Destroy(capture.gameObject); }
        }

        // A new survey can precede retirement of the last report. Its
        // geometry mask alone does not isolate lights on public receivers.
        internal sealed class ObserverLights
        {
            private readonly List<Light> active=new();

            internal void Add(Light? light)
            {
                if(light!=null && light.isActiveAndEnabled) active.Add(light);
            }

            internal void Set(bool enabled)
            {
                foreach(var lamp in active) if(lamp!=null) lamp.enabled=enabled;
            }
        }

        internal static void CaptureSurvey(ValleyScene.ProbeTerrain terrain,
            RidgePlanting.Submissions plants,Camera camera,ReadOnlySpan<Vector3> origins,
            ObserverLights lights,Action<Camera,int> render)
        {
            // This may follow a wet frame or a night on another map.
            var climate=Shader.GetGlobalVector(RidgeWeather.Climate);
            try
            {
                Shader.SetGlobalVector(RidgeWeather.Climate,Vector4.zero);
                lights.Set(false);
                terrain.ShowSurvey(true);
                camera.cullingMask=SurveyMask;
                plants.SubmitSurvey(camera.cullingMask,origins);
                render(camera,origins.Length);
            }
            finally
            {
                // Restore the identical active mesh. No new cut, observer
                // transition or cache invalidation, including on failed capture.
                try
                {
                    Shader.SetGlobalVector(RidgeWeather.Climate,climate);
                    lights.Set(true);
                    terrain.ShowSurvey(false);
                }
                finally { plants.RestoreAndSubmitViewer(); }
            }
        }

        private void RenderSurvey(Camera capture,int count,RenderTexture?[] radiance)
        {
            for (int i=0;i<count;i++)
            {
                var probe = probes[i];
                var texture = new RenderTexture(probe.resolution,probe.resolution,24,
                    RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                {
                    name = probe.name, dimension = TextureDimension.Cube,
                    useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear
                };
                capture.transform.position = probe.transform.position;
                capture.nearClipPlane = probe.nearClipPlane;
                capture.farClipPlane = probe.farClipPlane;
                capture.cullingMask = probe.cullingMask;
                try
                {
                    bool rendered=texture.Create() && RenderProbe(capture,texture);
                    if(rendered) texture.GenerateMips();
                    if(!SurveyReflections.Stage(radiance,i,rendered,texture))
                        Debug.LogWarning("Local reflection capture unavailable for " + probe.name);
                }
                finally
                {
                    if(radiance[i]!=texture)
                    {
                        texture.Release();
                        Object.Destroy(texture);
                    }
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
#if UNITY_EDITOR
                        if(!Application.isPlaying) Object.DestroyImmediate(texture);
                        else
#endif
                            Object.Destroy(texture);
                    }
                    Array.Clear(Cubes,0,Cubes.Length);
                }
            }

            private Survey? active,previous;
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

            private static int Required(RidgeMap layout,int total) =>
                layout.WorkyardCount>0 ? total : FirstWorkyard;

            internal enum Work { Held, Return, Acquire }

            internal Work Select(RidgeMap layout,bool menu,int total)
            {
                int n=Required(layout,total);
                if(active?.Matches(layout,menu,n)==true && active.Resident()) return Work.Held;
                if(previous?.Matches(layout,menu,n)==true && previous.Resident()) return Work.Return;
                return Work.Acquire;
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
                int count=Required(layout,probes.Length);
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
                active=next;
            }

            internal void Clear(ReflectionProbe[] probes)
            {
                Bind(probes,null,null);
                active?.Retire();
                previous?.Retire();
                active=previous=null;
            }
        }

        private void PresentReflections(SurveyReflections.Work work)
        {
            if(work==SurveyReflections.Work.Held) return;
            surveyReflections.Present(work,layout,presented==null,probes,RenderSettings.customReflectionTexture,
                work==SurveyReflections.Work.Acquire ? CaptureDeck : null);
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

        internal Vector3 SpecialistHitPoint(DuelView view,Contact unit,Vector3 ground,Vector3 from) =>
            specialists.Surface(view,unit,ground,from);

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
                return unit.WorldScale ? datum*view.Layout.Scale.For(side,unit.Kind).ScaleY : datum;
            }
            if (RidgeStats.Mobile(unit.Kind))
                return unit.WorldScale ? .5f*RidgeWalkerFit.Top(side,unit) : .56f;
            return RidgeIndustry.Height(view,unit);
        }
        public static float Radius(DuelView view, Contact unit)
        {
            if (RidgeDesigns.Added(unit.Kind)) return RidgeSpecialistView.Radius(unit);
            bool far=Small(view,unit);
            if (RidgeFleetView.Afloat(unit.Kind)) return RidgeFleetView.HalfLength(unit.Kind,far,unit.WorldScale,view.Layout.Scale);
            if (!RidgeStats.Mobile(unit.Kind)) return RidgeIndustry.Radius(view,unit);
            if (unit.WorldScale)
            {
                var size=view.Layout.Scale.For(far ? Side.FarShore : Side.Custodians,unit.Kind);
                if (unit.Kind!=Hull.Lead) return .5f * Mathf.Max(size.WidthM,size.DepthM);
                return (far ? RidgeFilm.LintelGameRadius : .82f)*Mathf.Max(size.ScaleX,size.ScaleZ);
            }
            return unit.Kind!=Hull.Lead ? .51f : far ? RidgeFilm.LintelGameRadius : .82f;
        }
        internal static Vector3 SpanPoint(RidgeMap map,int x,int y)
        {
            Vector3 p=World(x,y,map.Station);
            p.y=map.DeckHeight(y)*.001f;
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
                prior.Support(v,pixel) : campuses.Pick(v,Lens.ScreenPointToRay(pixel)));

        internal Ray InputRay(Vector2 pixel) => Borrowed?.ScreenRay(pixel) ?? Lens.ScreenPointToRay(pixel);

        public bool TryTarget(Vector2 screen, out int x, out int y) =>
            TryGround(screen,out x,out y) && !layout.Blocked(x,y);

        // A quay is surveyed at the top of its lip. A ship sails on the
        // lower plane, irrespective of its draft or the visible sea floor.
        // Ignore vessel, foliage and dock renderers in both projections.
        internal bool CoastPick(Vector2 pixel,out int x,out int y,bool shore=false)
        {
            x=y=0;
            var coast=layout.Coast;
            if (coast==null || !Lens.pixelRect.Contains(pixel)) return false;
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
                actor.Place(pose,key,dt,UnitTime,layout.WorldScale,layout.Scale);
            }
        }

        // Resolve input against this frame's roster, even when a reveal or
        // deletion arrived between Update and the preceding LateUpdate.
        public void SetMode(int mode) { requestedMode = mode; requestedFocus = -1; }
        internal void OpenAt(int x,int y) => opening=(x,y);
        public void Focus(int id) { requestedFocus = id; requestedMode = -1; }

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
        private int preparedFrame;
        internal RidgeOutput.InputPass InputPass;
        internal InputSurface Surface { get; private set; }
        private ulong preparedSequence;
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
        }

        internal void RevokeInput()
        {
            InputSession++;
            ReleaseCurrent();
            history?.Clear();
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
                if (presented!=null || report!=null) plants.Clear();
                var next = ReferenceEquals(physical,RidgeScale.Default)
                    ? RidgeScalePresentation.Default : RidgeScalePresentation.Attach(physical);
                ApplyPresentation(next,null);
            }
            presented = report;
        }

        private bool preserveLens;
        internal void CutView(long through,bool preserve=false)
        {
            RevokeInput();
            RidgeMetalHistory.Cut(Lens);
            plants.Clear();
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
            requestedMode = requestedFocus = -1;
            opening=null;
        }

        public void Present(DuelView? match, Side chosen, bool fullMap=false, int speed=RidgeWatch.Minimum,
            bool playbackPaused=false)
        {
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
                        CameraPath.Start(match,fullMap);
                        if(fullMap && opening is { } yard)
                            CameraPath.SurveyFocus(yard.X,yard.Y,direct:true);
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
                april.Mount(default,UnitTime,false,layout.Scale);
                lintel.Model.SetLintelGameplay(false);
                lintel.Model.Pose(0,.075f,0);
            }
            Side own = match?.Own ?? chosen;
            if (match != null)
            {
                if (requestedMode >= 0) CameraPath.Select(requestedMode);
                if (requestedFocus >= 0) CameraPath.Focus(requestedFocus);
            }
            requestedMode = requestedFocus = -1;
            opening=null;
            CameraPath.Present(match != null,own,dt,time);
            // Keep original sector bounds for the six faces of a static capture.
            var capture=surveyReflections.Select(layout,presented==null,probes.Length);
            bool acquire=capture==SurveyReflections.Work.Acquire;
            plants.Begin(Lens,!workload.Speculate,acquire);
            var ground=shroud.BeginFrame(match,fullMap);
            valley.FrameShops(plants,UnitTime,workload.Foliage,layout.Flanks ? ground : default);
            foreach(var actor in leads)
                if(actor.Root.gameObject.activeSelf) actor.Model.SetLens(Lens);
            // Dry paving uses the current public roof bounds even on the
            // first frame. Bind them before the first local cube.
            weather.BindCourts(valley.PublicCourts);
            // Capture before enabling any destructible site or combat light.
            // A blocked public plant pass cannot seed a new cube. Release
            // stale survey bindings and retry acquisition after retirement.
            if(acquire && plants.Deferred)
            {
                if(surveyReflections.Attempted!=0) surveyReflections.Clear(probes);
            }
            else PresentReflections(capture);
            // A capture owns viewer dispatch in its finally, even on failure.
            if(!acquire) plants.Submit();
            wear.Present(match);
            industry.Present(match,motion.Groups);
            specialists.Present(match,motion);
            shroud.Present(ground,Lens,EffectsDetail,motion,specialists);
            campuses.Present(match);
            fleet.Present(match,motion);
            scenery.Present(UnitTime);
            weather.Present(lighting.Conditions,Lens,workload.Rain,EffectsDetail);
            rig.Reflect();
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
                            RidgeCompany.Armoured(c.Kind,pose.Faction),pose.ContactPlane,pose.Flight,RidgeCondition.Loss(c),
                            worldScale:c.WorldScale,snapshot:layout.Scale,interpolation:pose.Interpolation);
                    }
                    fleet.Riders(match,Company,roles);
                }
                Company.Draw();
                roles.Draw(retained);
            }
            // Authorized exposures now sample this frame's mounted sockets.
            effects.Present(match,motion,speed,playbackPaused);
        }

        public void Dispose()
        {
            motion.Dispose();
            plants.Clear();
            output.Dispose();
            workload.Dispose();
            RenderSettings.ambientMode = oldAmbient;
            RenderSettings.ambientSkyColor = oldSky;
            RenderSettings.ambientEquatorColor = oldHorizon;
            RenderSettings.ambientGroundColor = oldDeck;
            surveyReflections.Clear(probes);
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
            valley.Dispose();
            Object.Destroy(scenery);
            Object.Destroy(carrier);
        }
    }
}
