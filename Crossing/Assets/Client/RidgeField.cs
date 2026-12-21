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
        private readonly Material paint;
        private readonly Transform walker;
        private readonly AmbientMode oldAmbient = RenderSettings.ambientMode;
        private readonly Color oldSky = RenderSettings.ambientSkyColor;
        private readonly Color oldHorizon = RenderSettings.ambientEquatorColor;
        private readonly Color oldDeck = RenderSettings.ambientGroundColor;
        private readonly ReflectionProbe[] probes;
        private readonly RenderTexture?[] radiance;
        private const int FirstWorkyard = 3;
        private int captured;
        private RidgeMap? reflectedSurvey;
        private bool reflectedFreePlacement, showingWorkyards;
        private readonly RidgeFilm april, lintel;
        private readonly RidgeIndustry industry;
        private readonly RidgeSpecialistView specialists;
        private readonly RidgeFleetView fleet;
        private readonly RidgeCampusScene campuses;
        private readonly RidgeRoles roles;
        private readonly RidgeEffects effects;
        private readonly RidgeSurfaceWear wear;
        private readonly RidgeShroud shroud = new RidgeShroud();
        private readonly RidgeWeather weather = new RidgeWeather();
        private readonly RidgeLocalSettings settings;
        internal int EffectsDetail => settings[RidgeLocalSettings.EffectsDetail];
        private readonly RidgeWorkload workload;
        internal void RecordPressure(ref MatchIssue.FlightFrame sample) => workload.Record(ref sample);
        private readonly VolumeProfile skyProfile;
        private readonly ColorAdjustments skyGrade;
        private readonly Volume skyVolume;
        private int lastLight=-1;
        private void Atmosphere(DuelView? state)
        {
            int phase=state==null?0:RidgeTactics.Phase(state.Config,state.Tick);
            if(phase==lastLight) return;
            lastLight=phase;
            skyVolume.enabled=phase!=0;
            skyGrade.postExposure.Override(phase switch {1=>-.25f,2=>-.50f,3=>-.33f,_=>0f});
            skyGrade.saturation.Override(phase==1?-18f:phase==2?-12f:0f);
            skyGrade.colorFilter.Override(phase switch {
                1=>new Color(.83f,.92f,1),2=>new Color(.74f,.84f,1),3=>new Color(1,.89f,.84f),_=>Color.white
            });
        }
        private float fold = .075f;
        private long lintelSighting;
        private readonly RidgeMotion motion = new RidgeMotion();
        internal RidgeCompany Company { get; }
        public Camera Lens => rig.Tactical;
        internal Camera EffectMirror => rig.DeckMirror;
        internal float UnitTime { get; private set; }
        public int Mode => CameraPath.Mode;
        internal RidgeCamera CameraPath { get; }
        private int requestedMode = -1, requestedFocus = -1;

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
            sky.intensity = .82f;
            sky.shadows = LightShadows.None;
            rig.Close.enabled = false;
            carrier = WalkerFactory.MakeCarrier();
            paint = WalkerFactory.Paint(false);
            paint.SetVector("_StripeTint", new Vector4(.045f,.19f,.62f,0));
            paint.SetFloat("_UnitSerial",0);
            walker = new GameObject("April | field carrier").transform;
            walker.SetParent(root,false);
            walker.gameObject.AddComponent<MeshFilter>().sharedMesh = carrier;
            walker.gameObject.AddComponent<MeshRenderer>().sharedMaterial = paint;
            april = new RidgeFilm(walker,false);
            lintel = new RidgeFilm(root,true);
            CameraPath = new RidgeCamera(rig,lintel.Root,walker,motion);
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
            // Separate local volumes. All are captured from the fixed
            // architecture once and reused by Lit glass and wet paving.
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
            radiance = new RenderTexture?[probes.Length];
            for (int i=FirstWorkyard;i<probes.Length;i++) probes[i].customBakedTexture = null;
            workload=RidgeWorkload.Open(settings);
        }

        private ReflectionProbe DeckReflection(Transform root)
        {
            // The bridge is intact for this encounter. Capture its shaded
            // girders, sky and deck once. Neither moving machine may be baked
            // into that view, or it will leave a ghost when it walks away.
            const int moving = 8;
            foreach (var actor in new[] {walker,lintel.Root})
                foreach (var part in actor.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = moving;
            var point = new Vector3(0,1.25f,0);
            return Shop(root,"Span",point,point,new Vector3(16,3.1f,10.2f),256);
        }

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
            // Never bake the players, moving equipment or the glass itself.
            probe.cullingMask = ~((1 << 8) | (1 << RiverMirror.Return));
            probe.resolution = resolution;
            probe.hdr = true;
            probe.nearClipPlane = .06f;
            probe.farClipPlane = 4250;
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            probe.mode = ReflectionProbeMode.Custom;
            probe.customBakedTexture = RenderSettings.customReflectionTexture;
            return probe;
        }

        private void CaptureDeck(int count)
        {
            // OnAwake probes stay empty without a drawable. Render the
            // static scenery once, with one camera for every local position.
            var capture = new GameObject("Local reflection capture").AddComponent<Camera>();
            capture.enabled = false;
            capture.clearFlags = CameraClearFlags.Skybox;
            capture.allowHDR = true;
            capture.allowMSAA = false;
            for (int i=captured;i<count;i++)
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
                if (texture.Create() && capture.RenderToCubemap(texture))
                {
                    texture.GenerateMips();
                    radiance[i] = texture;
                    probe.customBakedTexture = texture;
                }
                else
                {
                    texture.Release();
                    Object.Destroy(texture);
                    Debug.LogWarning("Using sky reflection for " + probe.name);
                }
            }
            captured = count;
            Object.Destroy(capture.gameObject);
        }

        private int ProbeCount => layout.WorkyardCount > 0 ? probes.Length : FirstWorkyard;

        private void PresentReflections()
        {
            // The real menu presents the reference valley before a player
            // enters a survey. Capture each static volume at most once.
            int count = ProbeCount;
            bool changed = captured < count;
            if (changed)
            {
                wear.Cut(); // Static probes must never cache observer history.
                valley.PresentWardDrives(false);
                try { CaptureDeck(count); }
                finally { valley.PresentWardDrives(); }
                if (count == probes.Length)
                {
                    reflectedSurvey = layout.Survey;
                    reflectedFreePlacement = layout.FreePlacement;
                    showingWorkyards = true;
                }
            }
            // Returning to this public survey can reuse its captures. Other
            // maps get the current sky, never the previous map's buildings.
            bool same = reflectedFreePlacement == layout.FreePlacement &&
                        ValleyScene.SameSurvey(reflectedSurvey,layout.Survey);
            if (same != showingWorkyards)
            {
                showingWorkyards = same;
                changed = true;
                for (int i=FirstWorkyard;i<probes.Length;i++)
                    probes[i].customBakedTexture = same ? radiance[i] : null;
            }
            // Newly assigned custom cubemaps otherwise stay out of URP's
            // culling data even when the renderer already sees the volume.
            if (changed) ReflectionProbe.UpdateCachedState();
        }

        public static Vector3 World(int x, int y, int station=0) =>
            new Vector3((x - RidgeLayout.OriginX) * .001f,0,(RidgeLayout.SouthY - y - station) * .001f);

        // Update may see a reinforcement before LateUpdate has its first
        // pose. Resolve the authorized contact, never the former array slot.
        public Vector3 Member(Contact unit) => motion.Visible(unit)
            ? motion[unit.Id].Position : RidgeFleetView.Afloat(unit.Kind)
            ? RidgeFleetView.Centre(layout,unit) : Ground(unit.X,unit.Y);

        internal bool FleetHit(DuelView v,Contact c,Ray ray,out float depth) =>
            fleet.Hit(v,c,ray,out depth);

        internal bool SpecialistHit(DuelView v,Contact c,Ray ray,out float depth) =>
            specialists.Hit(v,c,ray,out depth);

        internal RidgeIndustry.PickKit? StructureParts(Contact unit,Dictionary<Mesh,RidgeIndustry.PickMesh> meshes) =>
            specialists.StructureParts(unit,meshes);

        internal Vector3 SpecialistHitPoint(Contact unit,Vector3 ground,Vector3 from) =>
            specialists.Surface(unit,ground,from);

        internal void SpecialistPreview(DuelView view,RidgeSite site,Color ink) =>
            specialists.Preview(view,site,ink);

        internal Vector3 FleetHitPoint(DuelView v,Contact c,Vector3 ground,Vector3 from) =>
            fleet.Surface(v,c,ground,from);

        internal RidgeIndustry.PickKit? GuardParts(DuelView view,Contact unit) => roles.GuardParts(view,unit);

        internal RidgeCombatMount? PatrolLeaf(Contact unit) => roles.PatrolLeaf(unit);

        internal Vector3? SiteMuzzle(Contact unit, int serial, Vector3 aim) =>
            industry.Muzzle(unit, serial, aim);

        // Only service a currently presented surface. A terminal event can
        // still know a previous body, but never attach to a retired display.
        internal Vector3? DamagePoint(DuelView view,Contact target)
        {
            if (target.Kind == Hull.Lead || target.BuildTicks != 0 || target.Health <= 0 ||
                !motion.Visible(target)) return null;
            ref readonly var pose = ref motion[target.Id];
            if (pose.Faction != (target.Seat == view.Seat ? view.Own : view.Rival)) return null;
            if (RidgeFleetView.Afloat(target.Kind)) return fleet.DamagePoint(target);
            if (RidgeDesigns.Added(target.Kind)) return specialists.DamagePoint(target);
            if (!RidgeStats.Mobile(target.Kind)) return industry.DamagePoint(target);
            return roles.DamagePoint(view,target);
        }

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
        internal RidgeRoles.Receipt? TakeReceipt(DuelView view,Contact unit) =>
            roles.TakeReceipt(view,unit);
        internal Vector3? CablePoint(DuelView view,int id) => industry.CablePoint(view,id);
        internal Vector3? WorkPoint(Contact site,bool network) => RidgeDesigns.Added(site.Kind)
            ? specialists.HoistPoint(site) : industry.WorkPoint(site,network);
        internal Vector3? AssemblyPoint(Contact site,int stroke) => specialists.AssemblyPoint(site,stroke);

        private static bool Small(DuelView view, Contact unit) =>
            (unit.Seat == view.Seat ? view.Own : view.Rival) == Side.FarShore;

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
            Lens.pixelRect.Contains(pixel) && campuses.Pick(v,Lens.ScreenPointToRay(pixel));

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
            var ray=Lens.ScreenPointToRay(pixel);
            if (ray.direction.y>=-.001f) return false;
            float level=(shore ? RidgeCoast.BankHeight : RidgeCoast.Water)*.001f;
            float distance=(level-ray.origin.y)/ray.direction.y;
            if (distance<0 || distance>Lens.farClipPlane) return false;
            var hit=ray.GetPoint(distance);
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
            if (!Lens.pixelRect.Contains(screen) || Lens.ScreenPointToRay(screen).direction.y >= -.001f)
                return false;
            var hit = rig.Ground(screen);
            x = RidgeLayout.OriginX + Mathf.RoundToInt(hit.x*1000);
            y = layout.MainY - Mathf.RoundToInt(hit.z*1000);
            return true;
        }
        public Transform Actor(Side side) => side == Side.FarShore ? lintel.Root : walker;
        // Resolve input against this frame's roster, even when a reveal or
        // deletion arrived between Update and the preceding LateUpdate.
        public void SetMode(int mode) { requestedMode = mode; requestedFocus = -1; }
        public void Focus(int id) { requestedFocus = id; requestedMode = -1; }

        internal void NextLead()
        {
            int own=CameraPath.Seat;
            int first=Mode==2 ? own : 1-own;
            if(motion.Lead(first)==0) first=1-first;
            if(motion.Lead(first)!=0) SetMode(first==own ? 1 : 2);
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
                report.Seat != presented.Seat || report.PublicAudience != presented.PublicAudience ||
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
        internal void CutView(int through,bool preserve=false)
        {
            plants.Clear();
            // ReadWatch has already collected both ordinary reports for this
            // tick. Remove the outgoing overlay without erasing either bank.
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
        }

        public void Present(DuelView? match, Side chosen, bool fullMap=false, int speed=RidgeWatch.Minimum,
            bool playbackPaused=false)
        {
            float dt = Mathf.Min(.1f,Time.unscaledDeltaTime);
            float time = Time.time;
            effects.LastContacts(match);
            BindPresentation(match);
            layout = match?.Layout ?? RidgeMap.Reference;
            CameraPath.Observe(match);
            Atmosphere(match);
            workload.Present(rig);
            valley.Budget(workload);
            specialists.Budget(workload);
            valley.BindSurvey(match);
            valley.PresentPassages(match);
            float poseDelta = dt;
            float walking = 0, crawling = 0, weight = 0, active = 0;
            Vector4 carrierPlant=default, carrierSwing=default;
            Vector4 lintelPlant=default, lintelSwing=default;
            float aprilDamage = 0, lintelDamage = 0;
            bool scaledLeads = match?.Layout.WorldScale==true;
            var carrierFit = RidgeWalkerFit.For(Side.Custodians,Hull.Lead,scaledLeads,layout.Scale);
            lintel.SetLintelGameplay(match != null,scaledLeads,layout.Scale);
            if (match == null)
            {
                motion.Clear();
                Company.Clear();
                Show(walker,true);
                Show(lintel.Root,true);
                fold = .075f;
                // On the same steel deck as the live encounter, away from the white stripe.
                walker.SetPositionAndRotation(new Vector3(-3,0,1), Quaternion.Euler(0,125,0));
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
                poseDelta = motion.Advance(match,valley,dt*speed/RidgeWatch.Scale,lintel.Stride,sampleTick);
                if (motion.NewSession)
                {
                    Company.Clear();
                    if(preserveLens) CameraPath.SwitchObserver(match);
                    else CameraPath.Start(match,fullMap);
                    preserveLens=false;
                    fold = .075f;
                }
                int farSeat = match.Own == Side.FarShore ? match.Seat : 1 - match.Seat;
                // An authorized rider keeps the owner's zero serial aboard.
                long sighting = motion.Sighting(motion.Lead(farSeat)) ?? 0;
                if (sighting != lintelSighting) fold = .075f;
                lintelSighting = sighting;
                bool small=fleet.LeadPose(match,motion,farSeat,poseDelta,lintel.Stride,out var far);
                bool carrier=fleet.LeadPose(match,motion,1-farSeat,poseDelta,lintel.Stride,out var custodian);
                // Disable the entire rig, including its shadow, light and
                // reflected geometry. No substitute for a missing lead.
                if (!small && lintel.Root.gameObject.activeSelf) lintel.Pose(0,.075f,0);
                if (!carrier && walker.gameObject.activeSelf) april.Pose(0,0,0);
                Show(lintel.Root,small);
                Show(walker,carrier);
                if (small)
                {
                    lintel.Root.SetPositionAndRotation(far.Position,far.Rotation);
                    active = far.Weight;
                    lintelDamage = far.Damage;
                    crawling = far.Travel;
                    lintelPlant = far.ContactPlane;
                    lintelSwing = far.Flight;
                }
                else fold = .075f;
                if (carrier)
                {
                    walker.SetPositionAndRotation(custodian.Position,custodian.Rotation);
                    walking = custodian.Travel / carrierFit.Stride;
                    weight = custodian.Weight;
                    carrierPlant = custodian.ContactPlane;
                    carrierSwing = custodian.Flight;
                    if (scaledLeads) carrierSwing.w = -carrierFit.Body.x/carrierFit.Body.z;
                    aprilDamage = custodian.Damage;
                }
            }
            // The landscape, reflected water and units share one display
            // time. Camera input and lobby animation keep their own clocks.
            UnitTime = match == null ? time : motion.Seconds;
            valley.Present(UnitTime,-1,true,false,true);
            Shader.SetGlobalFloat("_FieldTime",UnitTime);
            if (walker.gameObject.activeSelf)
            {
                paint.SetFloat("_Motion",weight);
                paint.SetFloat("_Stride",walking);
                paint.SetVector("_HeavyPlant",carrierPlant);
                paint.SetVector("_HeavySwing",carrierSwing);
                april.SeatCarrier(walker,carrierFit,walking,weight,UnitTime);
                april.Pose(walking,weight,aprilDamage);
            }
            if (lintel.Root.gameObject.activeSelf)
            {
                fold = Mathf.MoveTowards(fold,active > 0 ? .18f : .075f,poseDelta*.72f);
                lintel.Pose(crawling,fold,lintelDamage,lintelPlant,lintelSwing);
            }
            Side own = match?.Own ?? chosen;
            if (match != null)
            {
                if (requestedMode >= 0) CameraPath.Select(requestedMode);
                if (requestedFocus >= 0) CameraPath.Focus(requestedFocus);
            }
            requestedMode = requestedFocus = -1;
            CameraPath.Present(match != null,own,dt,time);
            // Keep original sector bounds for the six faces of a static capture.
            plants.Begin(Lens,!workload.Speculate,captured<ProbeCount);
            valley.FrameShops(plants,UnitTime,workload.Foliage);
            if (walker.gameObject.activeSelf) april.SetLens(Lens);
            if (lintel.Root.gameObject.activeSelf) lintel.SetLens(Lens);
            // Capture before enabling any destructible site or combat light.
            PresentReflections();
            wear.Present(match);
            industry.Present(match,motion.Groups);
            specialists.Present(match,motion);
            shroud.Present(match,Lens,fullMap,EffectsDetail,motion,specialists);
            campuses.Present(match);
            fleet.Present(match,motion);
            scenery.Present(UnitTime);
            weather.Present(match,Lens,valley.PublicCourts,workload.Rain,EffectsDetail);
            rig.Reflect();
            roles.Begin(match,motion.Groups);
            if (match != null)
            {
                Company.Begin(Lens,rig.DeckMirror,UnitTime,poseDelta);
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
                    Company.Add(c.Id,c.Sighting,pose.Faction,pose.Position,rotation,pose.Travel,pose.Weight,deck,
                        RidgeCompany.Armoured(c.Kind,pose.Faction),pose.ContactPlane,pose.Flight,RidgeCondition.Loss(c),
                        kind:c.Kind,worldScale:c.WorldScale,snapshot:layout.Scale);
                }
                fleet.Riders(match,Company,roles);
                Company.Draw();
                roles.Draw();
            }
            // Authorized exposures now sample this frame's mounted sockets.
            effects.Present(match,speed,playbackPaused);
        }

        public void Dispose()
        {
            plants.Clear();
            workload.Dispose();
            RenderSettings.ambientMode = oldAmbient;
            RenderSettings.ambientSkyColor = oldSky;
            RenderSettings.ambientEquatorColor = oldHorizon;
            RenderSettings.ambientGroundColor = oldDeck;
            for (int i=0;i<probes.Length;i++)
            {
                if (probes[i]) probes[i].customBakedTexture = null;
                var texture = radiance[i];
                if (texture == null) continue;
                texture.Release();
                Object.Destroy(texture);
                radiance[i] = null;
            }
            if (captured != 0) ReflectionProbe.UpdateCachedState();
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
            lintel.Dispose();
            april.Dispose();
            rig.Dispose();
            valley.Dispose();
            Object.Destroy(scenery);
            Object.Destroy(paint);
            Object.Destroy(carrier);
        }
    }
}
