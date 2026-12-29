#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    /// <summary>
    /// Both cameras look at the same physical span. Nothing in this renderer
    /// issues orders, selects lanes, or decides the fate of a squad member.
    /// </summary>
    public sealed class ValleyScene : IDisposable
    {
        private static readonly int Clock = Shader.PropertyToID("_ValleySeconds");
        private static readonly int Failure = Shader.PropertyToID("_ValleyCollapse");
        private static readonly int SunVector = Shader.PropertyToID("_ValleySun");
        private static readonly int Quality = Shader.PropertyToID("_ValleyQuality");
        private static readonly Vector3 SunDirection = new Vector3(-.72f, .46f, .50f).normalized;
        private const string Folder = "Valley/";

        private readonly List<Object> owned = new List<Object>();
        private readonly Transform basin;
        private readonly Material fieldStone, fieldWorks, fieldTrees, fieldApron;
        private Material? courtFinish;
        private readonly Material riverMaterial;
        private Transform? distantGround, reflectedGround, channelBed, upperCurrent;
        private RidgePlanting? uplandForest;
        private readonly ValleyTerrain.SkylineSites? skylineSites;
        private float riverEnd=float.PositiveInfinity;
        internal readonly RiverMirror.Footprint FixedWater = new(), SurveyWater = new();
        private ValleyBlades? blades;
        internal void DrawBlades(Camera lens)
        {
            if(shelfMap!=null && basin.localToWorldMatrix.isIdentity)
                (blades??=new ValleyBlades(Paint("ValleyBlades"))).Draw(shelfMap,fieldStone,lens,basin.gameObject.layer,northTrees?.BladeStones(strata));
        }
        private GameObject?[] homes = Array.Empty<GameObject?>();
        private (int X,int Y)[] wardSites = Array.Empty<(int,int)>();
        private readonly List<Transform> forks = new();
        // Retain the planting batches by actual outcrop. Cull the standing
        // timber independently for each seat without touching the stone.
        private readonly RidgePlanting?[] forkTrees=new RidgePlanting?[RidgeFeature.Limit];
        private readonly Transform?[] features=new Transform?[RidgeFeature.Limit];
        private readonly bool[] standing=new bool[RidgeFeature.Limit];
        private readonly float daylight;
        private readonly Color warmKey;
        private RidgeMap? chart;
        private int chartSeat = -1;
        private bool chartPaired;
        private RidgeIdentity[] chartParticipants = Array.Empty<RidgeIdentity>();
        public Material CampusMaterial => fieldWorks;
        internal Material CampusFoliage => fieldTrees;
        private RidgePlanting.Submissions.HighlandView? highlandSample;
        internal RidgePlanting.Submissions.HighlandView InspectHighland(Camera lens,DuelView report)
        {
            if(!Application.isBatchMode || highlandSample!=null)
                throw new InvalidOperationException("Expected one offscreen highland sample.");
            return highlandSample=new RidgePlanting.Submissions.HighlandView(lens,report);
        }
        private readonly RidgeWaterfront? waterfront;
        private Transform? publicWorks;
        internal Transform? PublicCourts => publicWorks;
        private RidgePlanting? planting;
        // The surveyed channel, supports and northern tiles retire together.
        private readonly List<Transform> northTiles = new();
        private RidgePlanting? northTrees;
        private ValleyStrata? strata;
        private RidgePlanting.GroundCover? groundCover;

        internal (int Green,int Sedge,int Width,int Height) GroundCoverStudy => groundCover?.Snapshot ?? default;

        // After BindSurvey, before plants.Begin. The mirror has this frame's
        // direct projection with a guard band and its own target resolution.
        // Neither observer's lens, shroud nor occupation enters the public cube.
        internal RidgeFootingCuts? Footings;
        internal void PreparePlantViews(Camera lens,Camera mirror,int maxProbeFacePixels,
            RidgePlanting.Submissions plants,DuelView? view)
        {
            // The strand, occupied lots and active wards also own plants.
            // Pass the same real optics to every scheduled owner.
            // The queried ground is in world metres only under an identity
            // basin. A transformed inspection or an incomplete binding must
            // keep all potentially contributing plants.
            // The bound textures can still describe the previous observer.
            // Use this report's CPU directory and the committed apron mesh.
            var cuts=Footings?.Prepare(view);
            bool current=cuts!=null || (fieldStone.GetVector("_FootingGrid").w==0 &&
                fieldApron.GetVector("_FootingGrid").w==0);
            bool exact=current && basin.localToWorldMatrix.isIdentity &&
                SameSurvey(shelfMap,view?.Layout ?? RidgeMap.Reference) &&
                (dockBank is not { } bank || bank.filter.transform.localToWorldMatrix.isIdentity);
            plants.SetTerrain(exact ? shelfMap : null,lens.transform.position,cuts,occupied);
            plants.SetFootprint(RidgePlanting.ViewerFootprint(lens,mirror),maxProbeFacePixels);
            if(highlandSample is { } sample)
            {
                if(!basin.localToWorldMatrix.isIdentity || !ReferenceEquals(sample.Report,view) ||
                   !SameSurvey(shelfMap,sample.Report.Layout) || northTrees==null)
                    throw new InvalidOperationException("Unbound highland survey.");
                sample.Field=northTrees;
                plants.Highland=sample;
                highlandSample=null;
            }
        }
        private RidgeMap? shelfMap;
        private readonly Transform[] spans = new Transform[ValleyCollapse.Sections];
        private readonly Transform[][]? crossings;
        private readonly DeckShelter? shelter;
        private readonly Transform?[] sills = new Transform?[RidgeMap.MaxPassages];
        private Transform? sillSource;
        private readonly Material?[] fieldPlates = new Material?[ValleyCollapse.Sections];
        private bool paintedSpans;
        private readonly List<(Transform lamp, float z, bool tower)> bearingLights = new();
        private Texture2D? flow;
        private readonly Transform?[,] service = new Transform?[RidgeMap.MaxPassages, 2]; // Float and reel kits
        private readonly Transform[,] spools = new Transform[RidgeMap.MaxPassages, 2];
        private readonly (bool open, int bank, Side faction, float progress, Vector3 origin,
                          bool ends, int lane, Quaternion angle, Vector3 scale, bool shoes, float service, float extension)?[] shown =
            new (bool, int, Side, float, Vector3, bool, int, Quaternion, Vector3, bool, float, float)?[RidgeMap.MaxPassages];
        private readonly List<Transform> inspection = new();
        private readonly Transform gate;
        private readonly Transform antenna;
        private readonly Transform halo;
        private readonly Transform stubs;
        private readonly Transform spray;
        private readonly ValleyDebris debris;
        private ValleyWaves? waves;
        private readonly Light sun;
        private readonly Light flash;
        private readonly Light landing;
        private const float ShopShadowStrength=.95f;
        private readonly List<(Light lamp, Vector3 centre)> shopLights = new();
        private readonly List<(MeshCollider surface, Rect area)> ridges = new List<(MeshCollider, Rect)>();
        private Bounds landscape;
        private readonly Material sky;
        private readonly Material priorSky;
        private readonly Light priorSun;
        private readonly AmbientMode priorAmbient;
        private readonly Texture priorCube;
        private readonly DefaultReflectionMode priorMode;
        private readonly Texture2D rock = Load<Texture2D>("rock_face_03_Diffuse");
        private float previousAge = float.NaN;
        private bool? previousQuality;
        private readonly int loadingFrame = Time.frameCount;
        internal static readonly bool PrimeEffects =
            Array.IndexOf(Environment.GetCommandLineArgs(), "-river-skip-warmup") < 0;

        private bool retired,initialized;
        private static int? cutFrame;
        // At most one refused scene may own queued native work. A fresh
        // scene must never stack another world on top of a failed reader.
        private static (List<Object> assets,DeckShelter? shelter,ValleyWaves? waves)? interrupted;
        internal bool WideRiver { get; }
        public ValleyScene(Transform root, bool flushDeck=false)
        {
            if(interrupted.HasValue || ValleyComposite.Outstanding)
                throw new InvalidOperationException("An interrupted landscape still owns GPU resources.");
            WideRiver = flushDeck;
            basin = Child("Meridian basin", root);
            priorSky = RenderSettings.skybox;
            priorSun = RenderSettings.sun;
            priorAmbient = RenderSettings.ambientMode;
            priorCube = RenderSettings.customReflectionTexture;
            priorMode = RenderSettings.defaultReflectionMode;
            try
            {
                sky = Paint("ValleySky");
                sun = Sunlight(basin, flushDeck);
                daylight=sun.intensity;
                warmKey=sun.color;
                RenderSettings.skybox = sky;
                RenderSettings.sun = sun;
                var reflections = Load<Cubemap>("HighRidge");
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = reflections;
                Shader.SetGlobalTexture("_CrossingReflection", reflections);
                if (flushDeck) Shader.SetGlobalTexture("_RidgeClouds", Load<Texture2D>("wasteland_clouds_puresky_2k"));
                Debug.Log($"Valley HDR {reflections.width} {reflections.format} {reflections.mipmapCount} mips, {QualitySettings.activeColorSpace}");
                Vector3 key = -sun.transform.forward;
                Shader.SetGlobalVector(SunVector, new Vector4(key.x,key.y,key.z,flushDeck ? 1 : 0));
                DynamicGI.UpdateEnvironment();
                flash = Lamp("Fracture arc", new Vector3(-1.85f, 1.03f, -1.4f), new Color(1, .58f, .27f), 0, 15);
                landing = Lamp("Transfer lock", new Vector3(27.5f, 1.82f, -7), new Color(.21f, .79f, 1), 8, 6,
                    new Vector3(-1, -.68f, 0));
                foreach (int side in new[] { -1, 1 })
                {
                    // Aim a grazing strip from the existing amber kick-plate housing.
                    if (flushDeck)
                        inspection.Add(Lamp("Inspection strip", new Vector3(side * .85f, .139f, 4.69f * side),
                            new Color(1, .775f, .536f), 17.5f, 8.7f, new Vector3(-.12f * side, .08f, -side)).transform);
                    var tower = Lamp("Span work light", new Vector3(7.65f * side, 3.58f, -5.13f), new Color(1, .75f, .45f), 24, 11,
                        new Vector3(-.55f * side, -1, .94f));
                    var pier = Lamp("Abutment lamp", new Vector3(7.64f * side, -2.48f, -5.34f),
                        new Color(1, .47f, .152f), 8.2f, 6.8f, new Vector3(-.55f * side, -.85f, .16f));
                    if (flushDeck)
                    {
                        bearingLights.Add((tower.transform, tower.transform.localPosition.z, true));
                        bearingLights.Add((pier.transform, pier.transform.localPosition.z, false));
                    }
                }

                Material apron = fieldApron = Surface("Apron", 0);
                Material stone = fieldStone = Surface("Basalt", 1);
                stone.SetFloat("_SurveyWater",ValleyFall.Water);
                Material alloy = fieldWorks = Surface("Field works", 2);
                Material foliage = fieldTrees = Surface("Wind breaks", 3);
                if (flushDeck)
                {
                    alloy.SetFloat("_FlushDeck",1);
                    apron.SetFloat("_FlushDeck",1);
                    stone.SetFloat("_FlushDeck",1);
                    foliage.SetFloat("_FlushDeck",1);
                    foliage.SetTexture("_BranchMap", Load<Texture2D>("Grove"));
                    foliage.SetTexture("_BranchBump", Load<Texture2D>("Grove_nor_gl"));
                    foliage.SetTexture("_FrondMap", Load<Texture2D>("Understory"));
                    foliage.SetTexture("_FrondBump", Load<Texture2D>("Understory_nor_gl"));
                    var bark=Load<Texture2D>("pine_tree_01_bark_diff_1k");
                    var relief=Load<Texture2D>("pine_tree_01_bark_nor_gl_1k");
                    alloy.SetTexture("_Bark",bark);
                    alloy.SetTexture("_BarkBump",relief);
                    foliage.SetTexture("_Bark",bark);
                    foliage.SetTexture("_BarkBump",relief);
                    BindBankLitter(stone,alloy,foliage);
                    stone.SetTexture("_Canopy",Load<Texture2D>("Canopy"));
                    stone.SetFloat("_CanopyMix",1);
                    planting = new RidgePlanting(foliage,basin.gameObject.layer);
                    // Public landings never encode the civilization or occupied basin.
                    waterfront=RidgeWaterfront.Build(basin, alloy, foliage);
                    RidgeVerge.Build(basin, alloy, foliage, stone);
                }
                foreach (var ridge in ValleyTerrain.Outcrops(flushDeck))
                {
                    Mesh mesh = ridge.Stone.Bake(ridge.Name, true);
                    Transform group = Draw(ridge.Name, mesh, stone, true);
                    var surface = group.gameObject.AddComponent<MeshCollider>();
                    surface.sharedMesh = mesh;
                    Bounds extent = mesh.bounds;
                    landscape.Encapsulate(extent);
                    ridges.Add((surface, Rect.MinMaxRect(extent.min.x, extent.min.z, extent.max.x, extent.max.z)));
                    Draw(ridge.Name + " canopy", ridge.Canopy, foliage).SetParent(group, false);
                }
                // Ridge scenery stays outside the height and picking meshes.
                if (flushDeck)
                    skylineSites=ValleyTerrain.Skylines(basin,alloy,RiverMirror.Landscape,RiverMirror.Return);
                Material water = Paint("ValleyRiver");
                water.SetFloat("_Sheltered", flushDeck ? 1 : 0);
                water.SetTexture("_Detail", Resources.Load<Texture2D>("CurrentDetail"));
                water.SetFloat("_Still", Array.IndexOf(Environment.GetCommandLineArgs(), "-river-still") >= 0 ? 1 : 0);
                if (RiverMirror.Lit) water = Resources.Load<Material>("RiverLit");
                riverMaterial=water;
                foreach (Mesh strip in RiverBanks.FixedSurfaces(flushDeck,FixedWater))
                    Draw("Current",strip,water,false).gameObject.layer=4;
                // The standalone span has no survey binding. The playable valley
                // waits for the actual first report, which can itself be the lobby.
                if (!flushDeck)
                {
                    Draw("Approaches",ValleyTerrain.Aprons(),apron,false);
                    Draw("Channel bed",RiverBanks.Bottom(null),stone,false);
                    DrawChannel(null,float.PositiveInfinity);
                }

                if (flushDeck)
                {
                    shelter=new DeckShelter();
                    crossings=new Transform[RidgeMap.MaxPassages][];
                    crossings[0]=spans;
                    crossings[1]=new Transform[spans.Length];
                    for(int site=2;site<crossings.Length;site++)crossings[site]=Array.Empty<Transform>();
                }
                for (int i = 0; i < spans.Length; i++)
                {
                    spans[i] = Draw("Primary span " + i, ValleyWorks.Span(i, false, flushDeck), alloy);
                    Transform bypass = Draw("North span " + i, ValleyWorks.Span(i, true, flushDeck), alloy);
                    if (!flushDeck) bypass.localPosition = ValleyCollapse.Center(i) + Vector3.forward * ValleyWorks.RescueStation;
                    if (crossings == null) continue;
                    // Layer 8 participates in the actual river mirror, never the
                    // static cubemaps. Field sites share the five flush deck
                    // meshes and material. Only the originals own mesh lifetime.
                    spans[i].gameObject.layer = bypass.gameObject.layer = 8;
                    crossings[1][i] = bypass;
                }
                gate = Draw("North interlock", ValleyWorks.Barricades(), alloy);
                stubs = Draw("Broken connections", ValleyCollapse.Stubs(), alloy);
                spray = Draw("Breakup", ValleyCollapse.Spray(), Paint("ValleySpray"), false);
                debris = new ValleyDebris(basin, alloy, owned);

                var station = new Vector3(32, 0, -7);
                var windows = flushDeck ? new ValleyMesh() : null;
                var relay = ValleyWorks.Relay(windows);
                var office = Draw("East relay", relay, alloy);
                office.localPosition = station;
                if (windows != null)
                {
                    relay.PlaceChildren(office, alloy);
                    var panes = Draw("Relay observation band", windows, RidgeGlass.Clear, false);
                    panes.SetParent(office, false);
                    RidgeGlass.Finish(panes);
                }
                antenna = Draw("Aerial", ValleyWorks.Aerial(), alloy);
                if (flushDeck) antenna.gameObject.layer = 8;
                antenna.localPosition = station + Vector3.up * 4.73f;
                halo = Draw("Garrison lights", ValleyWorks.Halo(), alloy, false);
                halo.localPosition = station;
                Present(0, -1, true, false, true);
                initialized=true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Present(float seconds, float collapseAge, bool detourAvailable, bool occupied, bool quality)
        {
            Shader.SetGlobalFloat(Clock, seconds);
            waves?.Present(collapseAge);
            if (previousQuality != quality)
            {
                previousQuality = quality;
                Shader.SetGlobalFloat(Quality, quality ? 1 : 0);
                sun.shadows = quality ? LightShadows.Soft : LightShadows.Hard;
            }
            Active(gate, crossings == null && !detourAvailable);
            Active(halo, occupied);
            landing.intensity = occupied ? 16 + 3 * Mathf.Sin(seconds * 3) : 7;
            antenna.localRotation = Quaternion.Euler(0, seconds * 14, 0);

            float age = collapseAge < 0 ? -1 : Mathf.Min(collapseAge, 4.4f);
            // Submit the inactive spray material once on the first camera pass.
            // Its vertices clip out until discovery. This prepares the actual
            // Metal pipeline before the incident without a global shader warmup.
            Active(spray, (PrimeEffects && Time.frameCount == loadingFrame) || (age >= 0 && age < 4.4f));
            if (age == previousAge) return;
            previousAge = age;
            flash.intensity = age < 0 ? 0 : 235 * Mathf.Exp(-age * 13) +
                61 * Mathf.Exp(-Mathf.Abs(age - .22f) * 31);
            Shader.SetGlobalFloat(Failure, age);
            Active(stubs, age >= .52f);
            debris.Present(age);
            for (int i = 0; i < spans.Length; i++) ValleyCollapse.Move(spans[i], i, age);
        }

        // Only the seat's known map may change a physical deck. A concealed
        // worksite cannot keep an active crew, shadow or reflection. Movement
        // and picking already use this map, so no new colliders are involved.
        private readonly (ValleyFall.Deck deck,float halfWidth)[] elevatedDecks =
            new (ValleyFall.Deck,float)[RidgeMap.MaxPassages];
        private int elevatedCount;
        private (MeshFilter filter,Mesh original,Mesh ground,ValleyMesh? surface)? dockBank;
        private List<ValleyMesh.Apron> occupied=new(), observed=new();

        // A previous view can still own material cuts when a new survey
        // requests its first workyard cube. The shader gates both textures
        // on grid.w. Keep the textures and the viewer geometry untouched.
        internal readonly struct ProbeTerrain
        {
            private readonly MeshFilter? filter;
            private readonly Mesh? original,visible;
            private readonly Material stone,apron;
            private readonly Vector4 stoneGrid,apronGrid,wearGrid;
            private readonly List<(Light lamp,Vector3 centre)> lights;
            private readonly Vector3 viewer;
            private readonly Light sun;
            private readonly float daylight,viewerLight,seconds;
            private readonly Color warmKey,viewerColor;
            private readonly List<(Transform lamp,bool active)> inspection;
            private readonly bool publicSpan;
            private readonly Vector4 deckBounds;
            private readonly Texture? deckRows;

            internal ProbeTerrain(MeshFilter? filter,Mesh? original,Material stone,Material apron,
                                  List<(Light lamp,Vector3 centre)> lights,Vector3 viewer,
                                  Light sun,float daylight,Color warmKey,
                                  List<Transform> strips,RidgeMap layout)
            {
                this.sun=sun;
                this.daylight=daylight;
                this.warmKey=warmKey;
                // Both spotlights follow the viewer's reported bridge.
                // Freeze the original survey during all six faces.
                inspection=strips.ConvertAll(t=>(t,t.gameObject.activeSelf));
                publicSpan=layout.Survey.Open(0);
                deckBounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
                deckRows=Shader.GetGlobalTexture(DeckShelter.RowsId);
                viewerLight=sun.intensity;
                viewerColor=sun.color;
                seconds=Shader.GetGlobalFloat(Clock);
                this.lights=lights;
                this.viewer=viewer;
                this.filter=filter;
                this.original=original;
                visible=filter?.sharedMesh;
                this.stone=stone;
                this.apron=apron;
                stoneGrid=stone.GetVector("_FootingGrid");
                wearGrid=stone.GetVector("_WearGrid");
                apronGrid=apron.GetVector("_FootingGrid");
            }

            internal void ShowSurvey(bool show)
            {
                // The retained survey has one lighting state. Entering a
                // replay late must not bake that frame's sun, wind or water
                // into every later view. Restore before viewer submission.
                // No sampling across the observer boundary. Plant preparation
                // binds a matching fresh survey or restored viewer sheet.
                stone.SetVector(RidgePlanting.GroundCover.Eye,Vector4.zero);
                stone.SetTexture("_GroundCoverMap",null);
                sun.intensity=show ? daylight : viewerLight;
                sun.color=show ? warmKey : viewerColor;
                Shader.SetGlobalFloat(Clock,show ? 0 : seconds);
                // Layer 8 is absent from these faces. Its lighting and
                // sheltered weather must also be independent of the viewer.
                Shader.SetGlobalVector(DeckShelter.BoundsId,show ? Vector4.zero : deckBounds);
                Shader.SetGlobalTexture(DeckShelter.RowsId,show ? null : deckRows);
                foreach(var (lamp,active) in inspection) Active(lamp,show ? publicSpan : active);
                if(filter!=null && visible!=original) filter.sharedMesh=show ? original : visible;
                // Reacquiring lost graphics resources can happen on a
                // held report. Hide the history without discarding it.
                if(wearGrid.z>0) stone.SetVector("_WearGrid",show ? Vector4.zero : wearGrid);
                if(stoneGrid.w>0) stone.SetVector("_FootingGrid",show ? Vector4.zero : stoneGrid);
                if(apronGrid.w>0) apron.SetVector("_FootingGrid",show ? Vector4.zero : apronGrid);
                SetShopShadows(lights,show ? null : viewer);
            }
        }

        internal ProbeTerrain ProbeGround(Vector3 viewer) => new(dockBank?.filter,dockBank?.original,
            fieldStone,fieldApron,shopLights,basin.InverseTransformPoint(viewer),sun,daylight,warmKey,
            inspection,chart ?? RidgeMap.Reference);

        // The bank cut and dry approach share this observer boundary.
        internal static bool InstalledApron(DuelView v,Contact c,out ShoreSite site)
        {
            site=default;
            return c.Kind==Hull.Dock && c.Health>0 && v.Player(c.Seat) &&
                RidgeFleetView.Assembled(c) &&
                v.Layout.Coast.TryDock(c.X,c.Y,out site,heading:c.Heading);
        }

        internal static void ObserveAprons(DuelView? v,List<ValleyMesh.Apron> cuts)
        {
            cuts.Clear();
            if(v==null)return;
            var map=v.Layout;
            foreach(var c in v.Units)
            {
                if(!InstalledApron(v,c,out var site))continue;

                // Both installations occupy the paving and clear its rock.
                // Only DockCU has BluewayApron's tapered shoe and 4.03 m
                // cheeks. DockFS sits flush on an uninterrupted bearing.
                var faction=v.FactionOf(c.Seat);
                bool shoe=faction==Side.Custodians;
                const int rear=-1450, half=4050, front=ValleyTerrain.TalusReach;
                var pier=site.Pier;
                // RidgeLanding wraps a load-bearing skirt and drain around
                // the dry sill. Clear that same reported surface as foliage.
                // Never extend its extra width along the wet slip.
                var firm=RidgeFootingCuts.FirmExtent(pier);
                var factor=RidgeKit.Factor(map.Scale.For(faction,Hull.Dock));
                if(site.Heading%900==0 && (site.DX==0 || site.DY==0) && factor.x==1 && factor.z==1)
                {
                    // Preserve the original millimetre boundaries exactly.
                    Rect Footprint(int back,int width,int ahead)
                    {
                        var box=site.Bounds(back,ahead,width);
                        var a=RidgeField.World(box.L,box.B,map.Station);
                        var b=RidgeField.World(box.R,box.T,map.Station);
                        return Rect.MinMaxRect(a.x,a.z,b.x,b.z);
                    }
                    cuts.Add(new ValleyMesh.Apron(Footprint(rear,half,front),
                        Footprint(-pier.DryLength,pier.DockHalf,pier.WetLength),true,shoe,
                        Footprint(firm.Rear,firm.Half,0)));
                    continue;
                }

                // Display places the shell back from the rounded fleet centre
                // by the scaled pier offset. Apply the shell scale only once.
                var bearing=Quaternion.Euler(0,RidgeFleetView.Heading(map,c,0),0);
                var lip=RidgeFleetView.Centre(map,c)+bearing*(Vector3.back*(pier.Offset*.001f));
                // Rock runout is a survey distance perpendicular to the
                // shoreline, independent of the pier's angle and depth.
                var n=site.Normal;
                var toe=RidgeField.World(site.X+Mathf.RoundToInt((float)n.X*front),
                    site.Y+Mathf.RoundToInt((float)n.Y*front),map.Station);
                var normal=new Vector3((float)n.X,0,-(float)n.Y);
                cuts.Add(new ValleyMesh.Apron(half*.001f*factor.x,rear*.001f*factor.z,
                    pier.DockHalf*.001f,-pier.DryLength*.001f,lip,bearing,normal,toe,
                    pier.WetLength*.001f,shoe,
                    Rect.MinMaxRect(-firm.Half*.001f,firm.Rear*.001f,firm.Half*.001f,0)));
            }
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // A frozen unoccupied cut cannot acquire a dock. The real shelf,
        // picker and plant stands retain their own complete native inputs.
        internal void RetireLandscapeBuilder(DuelView report)
        {
            ObserveAprons(report,observed);
            if(!ValleyComposite.Supervised || !ReferenceEquals(report.Layout,chart) ||
               !report.IsPublished || !report.PublicAudience || report.Units.Length!=0 ||
               occupied.Count!=0 || observed.Count!=0 || dockBank is not { } bank ||
               bank.filter.sharedMesh!=bank.original || bank.surface==null)
                throw new InvalidOperationException("Only a static unoccupied survey can release its apron source.");
            Debug.Log($"STATIC CUT detached vertices={bank.surface.VertexCount} indices={bank.surface.IndexCount}");
            dockBank=(bank.filter,bank.original,bank.ground,null);
        }
#endif

        private void PresentAprons(DuelView? v)
        {
            if(dockBank is not { } bank)return;
            ObserveAprons(v,observed);
            bool same=occupied.Count==observed.Count;
            for(int i=0;same && i<occupied.Count;i++)same=occupied[i].Same(observed[i]);
            if(same)return;
            var old=bank.filter.sharedMesh;
            Mesh? candidate=null;
            try
            {
                if(bank.surface==null) throw new InvalidOperationException("Cannot modify a frozen public survey.");
                var clipped=observed.Count==0 ? null : bank.surface.WithoutAprons(observed);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                var admitted=RidgePlanting.LandscapeEnvelope.BeforeApron(bank.ground,bank.original,old,clipped);
#endif
                if(clipped!=null)
                {
                    candidate=new Mesh { name=bank.original.name };
                    clipped.Upload(candidate,false);
                    owned.Add(candidate);
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlanting.LandscapeEnvelope.BindApron(bank.filter,candidate ?? bank.original,admitted);
#else
                bank.filter.sharedMesh=candidate ?? bank.original;
#endif
            }
            catch
            {
                if(candidate!=null) { owned.Remove(candidate);RetireNative(candidate); }
                throw;
            }
            // Commit only the cut actually bound, so failures can retry.
            (occupied,observed)=(observed,occupied);
            if(old!=bank.original){owned.Remove(old);RetireNative(old);}
        }

        // A free accounting slot has no physical presence. Allocate its
        // sections only on first use and share the native panel meshes.
        // One material per rest station keeps the paint attached even when
        // Loose borrows a panel, without a per-span material or property block.
        private Transform[] PassageParts(int span)
        {
            var parts = crossings![span];
            if (parts.Length != 0) return parts;
            parts = crossings[span] = new Transform[spans.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (fieldPlates[i] == null)
                {
                    var finish = fieldPlates[i] = new Material(fieldWorks) { name = "Field plate " + i };
                    owned.Add(finish);
                    MarkPlate(finish, i);
                }
                var section = parts[i] = Object.Instantiate(spans[i], basin, false);
                section.name = "Field span " + span + " / " + i;
                section.GetComponent<MeshRenderer>().sharedMaterial = fieldPlates[i];
                Active(section, false);
            }
            return parts;
        }

        private void MarkPlate(Material finish, int section) =>
            finish.SetVector("_SpanBay", new Vector4(ValleyCollapse.Center(section).x, paintedSpans ? 1 : 0, 0, 0));

        // Trace the wake from the same cliffs, bars and footings we draw.
        // Only the public survey enters here. Occupied sites and seat reports
        // must never change these meshes or the waterline.
        private void DrawChannel(RidgeMap? map,float mouth)
        {
            Transform Place(string name,ValleyMesh mesh,Material finish)
            {
                var part=Draw(name,mesh,finish);
                if (WideRiver) northTiles.Add(part);
                return part;
            }

            var leaves=new ValleyMesh();
            // Cliffs routes trees under the quay and inner setbacks to a
            // separate builder. Never upload those excluded trees.
            ValleyTerrain.Outcrop? excluded=WideRiver
                ? new ValleyTerrain.Outcrop("Setback",new ValleyMesh(),new ValleyMesh()) : null;
            var cliffs=ValleyTerrain.Cliffs(leaves,WideRiver,excluded,excluded,map);
            var banks=new RiverBanks();
            if (map!=null) RidgeBanks.Dress(cliffs,leaves,map);
            cliffs.Waterline(banks);
            if (map!=null) RidgeBanks.Bars(cliffs,leaves,banks,mouth,map);
            Place(WideRiver ? "Surveyed channel" : "Ravine",cliffs,fieldStone);
            Place(WideRiver ? "Surveyed bank trees" : "Wind breaks",leaves,fieldTrees);

            var main=ValleyWorks.Foundations(WideRiver,free:map?.FreePlacement==true);
            Place("Abutments",main,fieldWorks);
            main.Waterline(banks);
            if (map!=null)
            {
                foreach (var (lamp,z,tower) in bearingLights)
                {
                    Vector3 p=lamp.localPosition;
                    p.z=!map.FreePlacement ? z : tower ? ValleyWorks.WorkLightZ(z) : z*ValleyWorks.PierScale;
                    lamp.localPosition=p;
                }
            }
            bool first=flow==null;
            flow=banks.Bake(WideRiver,flow);
            if (first) owned.Add(flow);
            if (!RiverMirror.Lit) riverMaterial.SetTexture("_Banks",flow);
            waves??=new ValleyWaves(flow,prepare:!WideRiver);
        }

        private void SeatSills(int span, in ValleyFall.Deck deck, bool visible)
        {
            var pair = sills[span];
            if (!visible)
            {
                if (pair != null) Active(pair, false);
                return;
            }
            if (pair == null)
            {
                pair = sills[span] = sillSource == null
                    ? sillSource = Draw("Field bearings", ValleyWorks.FieldSills(), fieldWorks)
                    : Object.Instantiate(sillSource, basin, false);
                pair.name = "Field bearings " + span;
                pair.gameObject.layer = 8;
            }
            pair.localScale = new Vector3(deck.Along(1), 1, 1);
            pair.SetLocalPositionAndRotation(deck.Origin, deck.Rotation);
            Active(pair, true);
        }

        // Read the same physical fittings used by the seated report. Loose
        // parts borrow their meshes only. Picking and lane ownership stay here.
        internal Transform? PassagePart(int span, int section) => crossings == null ? null : PassageParts(span)[section];
        internal Transform? SignalPost(int bank) => features[RidgeFeature.Service(bank)];
        internal Transform LooseFitting(ValleyFall.Part kind) => debris.Source(kind);
        internal Transform BrokenEnds => stubs;

        public void PresentPassages(DuelView? v)
        {
            // RidgeIndustry installs this report's footing cuts AFTER
            // reflection preparation. A clean previous grid proves nothing
            // if a reported structure could create a new aperture.
            SurveyWater.PendingCuts=v!=null && v.Contacts.Length!=0;
            PresentAprons(v);
            if (crossings == null) return;
            var map = v?.Layout ?? RidgeMap.Reference;
            if(waterfront!=null)waterfront.BindBanks(map,v);
            if (paintedSpans != map.FreePlacement)
            {
                paintedSpans = map.FreePlacement;
                for (int j = 0; j < fieldPlates.Length; j++)
                    if (fieldPlates[j] is { } plate) MarkPlate(plate, j);
            }
            bool coverChanged=false;
            float extension=0;
            elevatedCount=0;
            foreach (var lamp in inspection) Active(lamp, map.Open(0));
            for (int i = 0; i < crossings.Length; i++)
            {
                var site = v != null && i < v.Passages.Length ? v.Passages[i] : default;
                bool open = map.Open(i);
                if(i>=map.SpanCount || i>=2 && !open && !site.Built && site.Builder<=0)
                {
                    if(shown[i].HasValue)
                    {
                        foreach(var part in crossings[i])Active(part,false);
                        if(sills[i] is { } sill) Active(sill,false);
                        for(int k=0;k<2;k++)if(service[i,k]!=null)Active(service[i,k]!,false);
                        coverChanged=true;
                        shown[i]=null;
                    }
                    continue;
                }
                // Rebuild the pick list before the pose cache. Any number of
                // the known open decks can share the upper level.
                int lane = ValleyFall.Deck.Lane(map, i, site, v);
                var deck = ValleyFall.Deck.Survey(map, i, site, lane);
                // The inclined deck and each surviving approach have their
                // own analytic support and ray tests on the viewer's map.
                if (i==RidgeMap.Upstream) extension=deck.Extension;
                else if (open && deck.Origin.y>0) elevatedDecks[elevatedCount++]=(deck,lane*.001f);
                int bank = 0;
                Side faction = default;
                float progress = 0;
                if (!open && v != null && site.Builder > 0 && v.InPlay(site.Side))
                {
                    // En route, the order is only a refundable reservation.
                    // Another crew's work is visible at contact without its job clock.
                    bool own = site.Side == v.Seat;
                    bool working = RidgeEffects.SiteVisible(site, v) && (!own || site.Left > 0 && site.Left < site.Total);
                    if (working)
                    {
                        foreach (var actor in v.Units)
                        {
                            if (actor.Id != site.Builder || actor.Seat != site.Side || !RidgeBridgePermit.Builder(actor.Kind)) continue;
                            bank = actor.X < map.SpanX(i) ? -1 : 1;
                            faction = v.FactionOf(site.Side);
                            if (own) progress = 1 - (float)site.Left / site.Total;
                            break;
                        }
                    }
                }
                bool ends = site.Built || bank!=0;
                // A new deck can touch either civil alignment's outer steel.
                // Keep the trolley within its own service strip on that map.
                float serviceOffset = deck.ServiceOffset(lane);
                // Unity's approximate Quaternion equality misses small
                // endpoint edits that leave the midpoint unchanged.
                var pose = (open, bank, faction, progress, deck.Origin, ends,
                    lane, deck.Rotation, deck.Scale, deck.FieldShoes, serviceOffset, deck.Extension);
                if (shown[i] is { } old && old.Equals(pose)) continue;
                coverChanged=true;
                shown[i] = pose;
                StageService(i, deck, bank, faction, progress, serviceOffset);
                SeatSills(i, deck, deck.FieldShoes && ends);
                if (!open && !ends && crossings[i].Length == 0) continue;
                float gap = i>=2 ? ValleyCollapse.HalfSteel : RidgeMap.GapHalf(i) * .001f;
                var parts = PassageParts(i);
                for (int j = 0; j < parts.Length; j++)
                {
                    Vector3 p = ValleyCollapse.Center(j);
                    bool show = open || ends && Mathf.Abs(p.x)>=gap;
                    float hinge = 0;
                    Quaternion rotation = Quaternion.identity;
                    if (!show && bank != 0)
                    {
                        if ((RidgeMap.OriginalPassages & (1 << i)) != 0)
                        {
                            // Lift the replacement leaf from the working end.
                            // Its far shoe stays clear until the server opens it.
                            rotation = Quaternion.AngleAxis(-bank * Mathf.Lerp(77, 60, progress), Vector3.forward);
                            hinge=bank*gap;
                            show = true;
                        }
                        else show = ValleyCollapse.Laid(j, bank, progress);
                    }
                    var part = parts[j];
                    if (show)
                    {
                        var seated = deck.Seat(p,rotation,hinge);
                        if (!part.localScale.Equals(deck.Scale)) part.localScale=deck.Scale;
                        if (!part.localPosition.Equals(seated.position) || !part.localRotation.Equals(seated.rotation))
                            part.SetLocalPositionAndRotation(seated.position, seated.rotation);
                    }
                    Active(part, show);
                }
            }
            if(coverChanged)
            {
                shelter!.Begin();
                for(int i=0;i<crossings.Length;i++)
                    shelter.Gather(crossings[i],i==RidgeMap.Upstream ? extension : 0);
                shelter.Publish();
            }
        }

        internal Transform? ActiveSpool(int span,int end)
        {
            if ((uint)span >= RidgeMap.MaxPassages || (uint)end >= 2) return null;
            var reel = spools[span,end];
            return reel != null && reel.gameObject.activeInHierarchy ? reel : null;
        }

        private void StageService(int i, in ValleyFall.Deck deck, int bank, Side faction, float progress, float offset)
        {
            for (int k = 0; k < service.GetLength(1); k++)
            {
                bool reel = faction == Side.FarShore;
                bool visible = bank != 0 && k == (reel ? 1 : 0);
                var cart = service[i,k];
                if (cart != null) Active(cart, visible);
                if (!visible) continue;
                if (cart == null)
                {
                    // Reuse the waterfront's wheeled service kits. FS-U04
                    // pays out two reels. CU-U01 carries two inverted, closed
                    // shell cassettes. These are fittings, not new units.
                    cart = service[i,k] = Child(reel ? "Shuttle | reel tender" : "Cradle | float tender", basin);
                    cart.gameObject.layer = 8;
                    RidgeCart.Tender(cart,fieldWorks,reel,spools,i);
                }
                // Between the road shoulders, inside the surveyed barrier.
                // Both banks keep the centreline free for the actual worker.
                cart.SetLocalPositionAndRotation(deck.ServicePoint(bank, i == 0 ? -offset : offset),
                    deck.Rotation * Quaternion.Euler(0, 90 * bank, 0));
                if (reel)
                {
                    Quaternion payOut = Quaternion.AngleAxis(-720 * progress, Vector3.forward);
                    spools[i,0].localRotation = spools[i,1].localRotation = payOut;
                }
            }
        }

        private void DrawWatershed(RidgeMap survey)
        {
            var trees = northTrees = new RidgePlanting(fieldTrees, basin.gameObject.layer);
            var exterior=new RidgeGrove.ReturnWood(survey);
            foreach (var tile in ValleyTerrain.Hinterland(survey))
            {
                // As with Outcrops, retain CPU triangles until PhysX has
                // cooked the floor. Draw(builder) discards them on upload.
                var mesh = tile.Stone.Bake(tile.Name, true);
                var surface = Draw(tile.Name, mesh, fieldStone, true);
                northTiles.Add(surface);
                tile.Stone.BindWatershedLod(surface,fieldStone,owned,northTiles);
                exterior.Add(mesh,tile.Canopy);
                var bounds=mesh.bounds;
                // Reuse the actual grounded triangles for order rays and
                // dynamic poses, keeping non-walkable ornament off the mesh.
                float edge = .001f * survey.LandMargin + 2;
                const float south = .001f*(RidgeLayout.SouthY - RidgeLayout.MaxY - RidgeMap.MaxStation) - 2;
                float upper = .001f*((RidgeLayout.SouthY-survey.Top)
                    + RidgeMap.MaxStation) + 2;
                if (bounds.min.z<upper && bounds.max.z>south && bounds.min.x<edge && bounds.max.x> -edge)
                {
                    var collider=surface.gameObject.AddComponent<MeshCollider>();
                    collider.sharedMesh=mesh;
                    landscape.Encapsulate(bounds);
                    ridges.Add((collider,Rect.MinMaxRect(bounds.min.x,bounds.min.z,bounds.max.x,bounds.max.z)));
                }
                else mesh.UploadMeshData(true);
                trees.Add(tile.Canopy,basin);
                if (tile.Stone.Plants != null)
                    trees.Add(tile.Stone,basin,fieldWorks);
                if (tile.Canopy.HasFaces)
                {
                    var canopy = Draw(tile.Name + " canopy", tile.Canopy, fieldTrees);
                    northTiles.Add(canopy);
                }
            }
        }

        internal static bool SameSurvey(RidgeMap? a, RidgeMap b) =>
            a!=null && a.FreePlacement==b.FreePlacement && !RiverChanged(a,b);

        private void BindSurface(ref Transform? part,string name,Mesh mesh,Material material,int layer)
        {
            if (part==null)
            {
                part=Draw(name,mesh,material,false);
                part.gameObject.layer=layer;
                return;
            }
            Mesh old;
            try
            {
                var filter=part.GetComponent<MeshFilter>();
                old=filter.sharedMesh;
                owned.Add(mesh);
                filter.sharedMesh=mesh;
            }
            catch
            {
                owned.Remove(mesh);
                RetireNative(mesh);
                throw;
            }
            owned.Remove(old);
            RetireNative(old);
        }

        // The watercourse follows the entire public survey. Seat changes
        // and new structures on that survey never require another channel.
        internal static bool RiverChanged(RidgeMap? before,RidgeMap? after) =>
            before==null ? after!=null : !before.SameSurvey(after);

        // The mirror borrows the dry bank. Watershed tiles use their visible
        // mesh for picking too. Unregister and unbind either kind before the
        // next cook, while Unity defers native destruction to frame end.
        internal static void DetachPicker(MeshCollider picker,Mesh ground,
            List<(MeshCollider surface,Rect area)> picks)
        {
            if(picker.gameObject.activeSelf || !ground || picker.sharedMesh!=ground)
                throw new InvalidOperationException("Cannot retire an active or unrelated ground mesh.");
            picks.RemoveAll(r=>r.surface==picker);
            picker.sharedMesh=null;
            if(ground.isReadable)ground.UploadMeshData(true);
        }

        internal static Mesh DetachTile(MeshFilter filter,List<(MeshCollider surface,Rect area)> picks)
        {
            if(filter.gameObject.activeSelf) throw new InvalidOperationException("Cannot retire an active terrain tile.");
            Mesh mesh=filter.sharedMesh;
            // The tidal picker has already released its separate dry mesh.
            if(filter.TryGetComponent<MeshCollider>(out var picker) && picker.sharedMesh!=null)
                DetachPicker(picker,mesh,picks);
            filter.sharedMesh=null;
            return mesh;
        }

        private void RetireShelf()
        {
            groundCover?.Retire();
            groundCover=null;
            northTrees=null;
            SurveyWater.Clear();
            // Destroy is deferred until frame end. Retire the previous picking
            // surfaces synchronously, including shared edges on both banks.
            if(dockBank is { } previous)
            {
                previous.filter.gameObject.SetActive(false);
                var picker=previous.filter.GetComponent<MeshCollider>();
                DetachPicker(picker,previous.ground,ridges);
                // The active surface retires with northTiles below.
                if(previous.filter.sharedMesh!=previous.original)
                {
                    owned.Remove(previous.original);
                    RetireNative(previous.original);
                }
                owned.Remove(previous.ground);
                RetireNative(previous.ground);
                dockBank=null;
            }
            occupied.Clear();
            observed.Clear();
            // Distant LODs can be children of an earlier entry. Detach
            // children first, including in EditMode with immediate destruction.
            for(int i=northTiles.Count-1;i>=0;i--)
            {
                var tile=northTiles[i];
                tile.gameObject.SetActive(false);
                Mesh mesh=DetachTile(tile.GetComponent<MeshFilter>(),ridges);
                owned.Remove(mesh);
                RetireNative(mesh);
                RetireNative(tile.gameObject);
            }
            northTiles.Clear();
            landscape = new Bounds();
            foreach (var ridge in ridges) landscape.Encapsulate(ridge.surface.sharedMesh.bounds);
        }

        private void BindShelf(RidgeMap next)
        {
            var retiredBank=dockBank?.surface;
            RetireShelf();
            // The new divide follows the same seeded regional folds as the
            // fine tiles. Equal dimensions alone do not identify a coastline.
            bool shoreChanged=RiverChanged(shelfMap,next);
            shelfMap=null; // Publish only after both the ground and district are complete.
            float mouth=(next.MainY-next.ShelfTop)*.001f;
            bool changeEnd=mouth!=riverEnd;
            DrawChannel(next,mouth);
            BindSurface(ref upperCurrent,"Current",RiverBanks.UpperSurface(next,SurveyWater),riverMaterial,4);
            BindSurface(ref channelBed,"Channel bed",RiverBanks.Bottom(next).Bake("Channel bed"),
                fieldStone,basin.gameObject.layer);
            if ((changeEnd || shoreChanged) && !RiverMirror.Lit) ValleySea.Cut(riverMaterial,next);
            riverEnd=mouth;
            if (changeEnd || shoreChanged)
            {
                var footprints=skylineSites!.Place(next);
                var forest=new ValleyMesh();
                ValleyMesh Range(bool mirror) =>
                    ValleyTerrain.Aprons(true,mouth,next,mirror,mirror ? null : forest,footprints);
                BindSurface(ref distantGround,"Approaches",Range(false).Bake("Approaches"),fieldStone,RiverMirror.Landscape);
                BindSurface(ref reflectedGround,"Reflected divide",Range(true).Bake("Reflected divide"),fieldStone,RiverMirror.Return);
                uplandForest=null;
                if (forest.Plants!=null)
                {
                    uplandForest=new RidgePlanting(fieldTrees,RiverMirror.Landscape,false);
                    uplandForest.Add(forest,basin);
                }
            }
            DrawWatershed(next);
            // A remembered breach changes only the five live centre bays.
            // Batch the rest once, even if the first report already has two
            // surviving halves. Their cut ends are not additional landings.
            void FixedSteel(string label, RidgeMap.TidalSpan crossing)
            {
                var span=Draw(label,ValleyWorks.Tributary(next,crossing),fieldWorks);
                span.gameObject.layer=8;
                northTiles.Add(span);
            }
            FixedSteel("Upstream | approaches and tied arches",next.UpstreamDeck);
            foreach(ref readonly var crossing in next.TidalSpans)
                if(!next.UpstreamSection(crossing)) FixedSteel("Tributary span",crossing);
            foreach (int side in new[]{-1,1})
            {
                var line=Draw("Upland feeder",ValleyTerrain.UtilityLines(next,side),fieldWorks,false);
                line.gameObject.layer=RiverMirror.Landscape;
                northTiles.Add(line);
            }
            var coast=next.Coast;
            var chart=new ValleySea.Chart(next,coast);
            var water=ValleySea.Build(basin,next,riverMaterial,chart,SurveyWater);
            northTiles.Add(water);
            owned.Add(water.GetComponent<MeshFilter>().sharedMesh);
            var canopy=new ValleyMesh();
            // Each completed page is an unreadable static mesh owned by
            // this shelf. Roll back its resources if construction aborts.
            int firstPage=northTiles.Count,pages=0;
            void DiscardPage(Transform tile)
            {
                tile.gameObject.SetActive(false);
                var mesh=tile.GetComponent<MeshFilter>().sharedMesh;
                owned.Remove(mesh);
                ValleyMesh.DiscardFailed(mesh,tile.gameObject);
            }
            void InstallPage(ValleyMesh page)
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                var pageBudget=RidgePlanting.LandscapeEnvelope.BeforePage(pages+1,page);
#endif
                var tile=Draw($"Inland stone {pages+1}",page,fieldStone,true);
                try { northTiles.Add(tile); }
                catch { DiscardPage(tile); throw; }
                pages++;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlanting.LandscapeEnvelope.Page(pageBudget,tile.GetComponent<MeshFilter>().sharedMesh);
#endif
            }
            try
            {
                var (bank,scenery)=ValleyTerrain.Estuary(next,coast,InstallPage,canopy,chart,retiredBank);
                ValleyMesh.WeatherTidalStone(bank);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                var allocation=RidgePlanting.LandscapeEnvelope.BeforeBake(bank,pages);
#endif
                var ground=bank.Ground.Bake("Tidal approaches",true);
                Mesh? visual=null;
                Transform? shore=null;
                MeshFilter filter;
                MeshCollider collider;
                try
                {
                    visual=bank.Surface.Bake("Tidal approaches and waterline strata");
                    shore=Child(visual.name,basin);
                    (filter,collider)=AttachTidalBank(shore.gameObject,ground,visual);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    // The bank is built before Watch attaches to the ordinary game.
                    // Prove the actual uploads while failures still retire both meshes.
                    RidgePlanting.LandscapeEnvelope.Built(next,allocation,collider.sharedMesh,filter.sharedMesh,fieldStone);
#endif
                    owned.Add(ground);
                    owned.Add(visual);
                    northTiles.Add(shore);
                    // The lobby has no report and can never place a dock.
                    // Keep its native bank, picker and mirror, not the cutter.
                    dockBank=(filter,visual,ground,this.chart==null ? null : bank.Surface);
                }
                catch
                {
                    if(shore!=null) RetireNative(shore.gameObject);
                    owned.Remove(ground);
                    if(visual!=null) owned.Remove(visual);
                    RetireNative(visual);
                    RetireNative(ground);
                    throw;
                }
                ConfigureRenderer(shore.gameObject,fieldStone,true);
                SurveyWater.BindBank(filter,visual,collider,fieldStone);
                var bounds=ground.bounds;
                landscape.Encapsulate(bounds);
                ridges.Add((collider,Rect.MinMaxRect(bounds.min.x,bounds.min.z,bounds.max.x,bounds.max.z)));
                if(bank.Ground.Plants!=null) northTrees!.Add(bank.Ground,basin,fieldWorks);
                if(bank.Surface.Plants!=null) northTrees!.Add(bank.Surface,basin,fieldWorks);
                foreach (var tile in scenery)
                {
                    northTiles.Add(Draw(tile.Name,tile.Geometry,fieldStone,tile.Shadows));
                    if(tile.Geometry.Plants!=null) northTrees!.Add(tile.Geometry,basin,fieldWorks);
                    if(tile.Geometry.Strata is { } stone)
                        northTrees!.AddStrata(stone,basin,fieldStone,strata??=ValleyStrata.Load(owned));
                }
                northTrees!.Add(canopy,basin);
            }
            catch
            {
                while(pages>0)
                {
                    int index=firstPage+ --pages;
                    var tile=northTiles[index];
                    northTiles.RemoveAt(index);
                    DiscardPage(tile);
                }
                throw;
            }
        }

        internal void BindSurfaceWear(Texture2D? cells, Texture2D? patches, Vector4 grid)
        {
            fieldStone.SetTexture("_WearCells",cells);
            fieldStone.SetTexture("_WearPatches",patches);
            fieldStone.SetVector("_WearGrid",grid);
        }

        // Only this observer's terrain materials receive the current cuts.
        internal void BindFootingCuts(Texture2D? cuts, Vector4 grid, Vector4 shape)
        {
            void Bind(Material ground)
            {
                ground.SetTexture("_FootingCuts",cuts);
                ground.SetVector("_FootingGrid",grid);
                ground.SetVector("_FootingShape",shape);
            }
            Bind(fieldStone);
            Bind(fieldApron);
        }

        // The simulation owns XZ movement. Use the same static rock triangles for
        // placement and picking, excluding foliage and the other bank furniture.
        // The inland shelf and feeder slopes keep their own terrain and
        // deck support. Only the charted banks and their tidal approaches
        // use the marine surface, including its negative dry heights.
        private static bool OnSeaChart(RidgeCoast coast,int x,int y) =>
            x>=coast.Left && x<=coast.Right && y>=coast.Top && y<=coast.Bottom &&
            (y<=coast.ShelfTop || Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart);

        public float SurfaceY(float x, float z)
        {
            // A vessel follows the waterline. Seabed, rubble and cosmetic
            // vegetation never contribute to the support or approach height.
            if (shelfMap?.Coast is { } coast)
            {
                int sx=RidgeLayout.OriginX+Mathf.RoundToInt(x*1000);
                int sy=shelfMap.MainY-Mathf.RoundToInt(z*1000);
                if ((chart ?? shelfMap).TidalSupport(sx,sy,out int height)) return height*.001f;
                if (OnSeaChart(coast,sx,sy))
                    return coast.Grade(sx,sy)*.001f;
            }
            for(int i=0;i<elevatedCount;i++)
            {
                ref readonly var surface = ref elevatedDecks[i];
                if(surface.deck.Supports(x,z,surface.halfWidth))return surface.deck.Origin.y;
            }
            if (!landscape.Contains(new Vector3(x, 0, z))) return 0;
            float y = 0;
            foreach (var ridge in ridges)
            {
                // Rect.Contains excludes its upper edge. PhysX can give
                // ownership of a shared edge to either neighbouring tile.
                if (x < ridge.area.xMin - .001f || x > ridge.area.xMax + .001f ||
                    z < ridge.area.yMin - .001f || z > ridge.area.yMax + .001f) continue;
                float top = landscape.max.y + 1;
                var down = new Ray(new Vector3(x, top, z), Vector3.down);
                if (ridge.surface.Raycast(down, out RaycastHit hit, top - y)) y = hit.point.y;
            }
            // The zero lower bound above misses the newly exposed negative
            // terraces. Use their public support, never the submerged bed.
            if (y==0 && shelfMap!=null)
            {
                int sx=RidgeLayout.OriginX+Mathf.RoundToInt(x*1000);
                int sy=shelfMap.MainY-Mathf.RoundToInt(z*1000);
                if (shelfMap.Contains(sx,sy))
                    y=Mathf.Clamp(shelfMap.Grade(sx,sy)*.001f,ValleyFall.Water,0);
            }
            return y;
        }

        // A distant ray can almost cancel the camera origin. Rounding the
        // product before the sum can move an otherwise identical hit across a
        // command millimetre. Widen the operands before the multiply.
        internal static float RayCoordinate(float origin, float direction, float distance) =>
            (float)((double)origin + (double)direction * distance);

        internal static Vector3 RayPoint(Ray ray, float distance)
        {
            Vector3 start = ray.origin, unit = ray.direction;
            return new Vector3(RayCoordinate(start.x, unit.x, distance),
                               RayCoordinate(start.y, unit.y, distance),
                               RayCoordinate(start.z, unit.z, distance));
        }

        // Set an analytic far limit, then allow any nearer deck or terrain
        // triangle to win the pick. Protect both surveyed landing levels
        // and the sloping shoulders of the tidal arms on oblique rays.
        internal static float GroundLimit(Ray ray,RidgeMap? map,float mouth)
        {
            float distance=-ray.origin.y/Mathf.Min(ray.direction.y,-.001f);
            if(map==null || ray.direction.y>=-.001f) return distance;
            float plane=(ValleyFall.Water-ray.origin.y)/ray.direction.y;
            if(plane<0) return distance;
            var point=RayPoint(ray,plane);
            var level=RayPoint(ray,distance);
            var coast=map.Coast;
            // A ray through a negative dry return can enter the chart
            // at grade zero, then cross the inland seam before reaching
            // water. Keep that bank in range for the collider below.
            bool Chart(Vector3 p)=>OnSeaChart(coast,
                RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                map.MainY-Mathf.RoundToInt(p.z*1000));
            if(distance<0 || level.z>=mouth || Chart(point) || Chart(level)) return plane;
            bool Low(Vector3 p)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                return map.Contains(x,y) && (map.Grade(x,y)<0 || RiverBanks.InTributary(map,p));
            }
            // A near bank can be below zero but above water. Probe both
            // ends so an oblique ray out of the cut still hits its side.
            if(Low(level) || Low(point)) return plane;
            bool Closed(Vector3 p)
            {
                float n=p.z*1000+map.Station;
                return n>RidgeMap.OldNorth && n<RidgeMap.ShelfEntry && Mathf.Abs(p.x)*1000<RidgeMap.ReliefShoe;
            }
            return Closed(point) && Closed(level) && RiverBanks.InChannel(map,point) ? plane : distance;
        }

        public Vector3 Ground(Ray ray)
        {
            float distance=GroundLimit(ray,shelfMap,riverEnd);
            // The dry bank collider can be closer. Give it the nearest
            // inclined public deck as a limit instead of the channel floor.
            if(shelfMap!=null && ray.direction.y<-.001f)
            {
                double x=RidgeLayout.OriginX+1000d*ray.origin.x,y=shelfMap.MainY-1000d*ray.origin.z;
                double dx=1000d*ray.direction.x,dy=-1000d*ray.direction.z;
                double nearest=double.PositiveInfinity;
                foreach(ref readonly var span in (chart ?? shelfMap).TidalSpans)
                {
                    double h=span.Elevation(x,y),approach=span.Elevation(x+dx,y+dy)-h-1000d*ray.direction.y;
                    if(approach<=0) continue;
                    double at=(1000d*ray.origin.y-h)/approach;
                    if(at>=0 && at<nearest && span.Contains(x+at*dx,y+at*dy)) nearest=at;
                }
                if(nearest<double.PositiveInfinity) distance=(float)nearest;
            }
            foreach (var ridge in ridges)
                if (ridge.surface.Raycast(ray, out RaycastHit hit, distance)) distance = hit.distance;
            for(int i=0;ray.direction.y<-.001f && i<elevatedCount;i++)
            {
                ref readonly var surface = ref elevatedDecks[i];
                float at=(surface.deck.Origin.y-ray.origin.y)/ray.direction.y;
                if(at<0 || at>=distance)continue;
                Vector3 point=RayPoint(ray, at);
                if(surface.deck.Supports(point.x,point.z,surface.halfWidth))distance=at;
            }
            return RayPoint(ray, distance);
        }

        private static void Active(Transform item, bool enabled)
        {
            if (item.gameObject.activeSelf != enabled) item.gameObject.SetActive(enabled);
        }

        private static Transform Child(string name, Transform root)
        {
            Transform child = new GameObject(name).transform;
            child.SetParent(root, false);
            return child;
        }

        internal static Light Sunlight(Transform basin, bool wideRiver)
        {
            Transform source = Child("Evening sun", basin);
            // Daylight crosses the canopy diagonally. Keep the shadow key,
            // sky and specular reflection on the same world-space ray.
            Vector3 direction = wideRiver ? RidgeWeather.Lighting.Daylight : SunDirection;
            source.rotation = Quaternion.LookRotation(-direction, Vector3.up);
            var light = source.gameObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1, .87f, .725f);
            // The key, retained public cube and weather share the same
            // clear-day reference. Preserve the original rescue light.
            light.intensity = 1.88f * (wideRiver ? RidgeWeather.Lighting.ClearGain : 1f);
            // A blocked beam contributes no direct light. The exposed
            // hemisphere and indirect bank return remain independent.
            light.shadowStrength = wideRiver ? 1f : .91f;
            light.shadowNearPlane = .15f;
            if (wideRiver)
            {
                // URP 17.7 slope-scale mode adds bias on top of a 2.5
                // raster slope floor. At High, the full 7x7 tent scales
                // the normal inset by 3.5 as well. Limit each extra
                // offset to a quarter texel at that widest kernel. A
                // larger inset detaches thin limbs in the low sun.
                const float extra = .25f, radius = 3.5f;
                light.shadowBias = extra / (5 * radius - 2.5f);
                light.shadowNormalBias = extra / radius;
                light.GetUniversalAdditionalLightData().usePipelineSettings = false;
            }
            else
            {
                light.shadowBias = .047f;
                light.shadowNormalBias = .19f;
            }
            return light;
        }

        private Light Lamp(string label, Vector3 position, Color color, float intensity, float range,
            Vector3? direction = null)
        {
            Transform emitter = Child(label, basin);
            emitter.localPosition = position;
            Light light = emitter.gameObject.AddComponent<Light>();
            light.type = direction.HasValue ? LightType.Spot : LightType.Point;
            if (direction.HasValue)
            {
                emitter.localRotation = Quaternion.LookRotation(direction.Value);
                light.spotAngle = 123f;
                light.innerSpotAngle = 62f;
                // The small door lights need one tile each. Keep the main
                // crossing strips at full size in the same URP shadow atlas.
                if (WideRiver && Mathf.Abs(position.z) > 45 && Application.isPlaying)
                {
                    light.GetUniversalAdditionalLightData().additionalLightsShadowResolutionTier =
                        UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierMedium;
                    shopLights.Add((light,position));
                }
            }
            light.shadows = LightShadows.Soft;
            light.shadowBias = .045f;
            light.shadowNormalBias = .17f;
            light.shadowNearPlane = .08f;
            light.shadowStrength = ShopShadowStrength;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            return light;
        }

        // The arcade and hall spots see whole blocks of the combined district
        // meshes. Keep their pools of light, fading only their contact shadows
        // between the inspection and tactical views. Crossing lights stay live.
        private Texture2D? parcels, soil, bankFloor;
        private RenderTexture? parcelTint, parcelRelief;
        private bool speculate=true;
        private ValleyResidency residency;
        internal void Budget(RidgeWorkload workload)
        {
            speculate=workload.Speculate;
#if CROSSING_DIAGNOSTICS
            residency.Record(workload.Reclaim,fieldStone,rock,parcels,soil);
#endif
            if (!workload.Trim || workload.Reclaim<RidgeWorkload.Stage.Distant) return;
            // Only retired lots. The seat's standing flags, matrices and
            // replanting data survive and drawing resumes on the next report.
            for (int i=0;i<forkTrees.Length;i++)
                if (!standing[i] && forkTrees[i]?.RetireDrawCache()==true) break;
            if (workload.Reclaim<RidgeWorkload.Stage.Uploads) return;
            if (workload.DropUpload(parcels)) return;
            workload.DropUpload(soil);
        }

        // The ground atlas, its observed cover and both reflection paths
        // share a physical extent. No per-pixel road field is required.
        private void BindGround(RidgeMap layout)
        {
            // Two texels per metre, aligned across survey widths.
            const int minimumWidth=1024, south=128, border=16;
            const int step=ValleyTerrain.ParcelStep, halfPitch=step/2;
            const int shoulder=minimumWidth*halfPitch-RidgeLayout.FieldHalfWidth;
            const int block=256, span=halfPitch*block;
            const float pitch=ValleyTerrain.ParcelPitch;
            // Cover both tidal returns and the offshore capes, including
            // narrow surveys reloaded into a wider resident ground atlas.
            int width=Math.Max(minimumWidth,(layout.Margin+shoulder+span-1)/span*block);
            int parcelHeight=south+(layout.NorthEnd+RidgeMap.MaxStation)/step+border;
            int height=ValleyTerrain.SurveyRows(parcelHeight);
            if(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null)
                ValleyComposite.CheckPlan(width,height,SystemInfo.maxTextureSize,ValleyComposite.Outstanding);
            var routeExtent=new Vector4(width*pitch,height*pitch,width*pitch*.5f,south*pitch);
            fieldStone.SetVector("_RouteExtent",routeExtent);
            RidgeWorkload.PrepareWrite(ref parcels,owned);
            RidgeWorkload.PrepareWrite(ref soil,owned);
            var habitat=ValleyTerrain.BindParcels(layout,width,parcelHeight,south,
                fieldStone,ref parcels,ref soil,owned);
            ValleyTerrain.BindBankFloor(layout,fieldStone,ref bankFloor,owned);
            // The instanced shoulders sample the public soil and habitat.
            // Never read a report, a harvest amount, or a chosen start here.
            if (northTrees != null)
            {
                if (basin.localToWorldMatrix.isIdentity && fieldStone.GetFloat("_FlushDeck")>.5f &&
                    fieldStone.HasProperty(RidgePlanting.GroundCover.Eye))
                    groundCover=new RidgePlanting.GroundCover(fieldStone,owned,layout.LandMargin*.001f,routeExtent,parcelHeight*pitch);
                northTrees.AddVerges(ValleyTerrain.Verges(layout,habitat),basin,groundCover);
            }
            // Only a fixed survey assigns bearing rings and a haul street.
            // The free terrain never records a player's position or intent.
            bool fixedBays=!layout.FreePlacement;
            fieldStone.SetVector("_ShelfBays",fixedBays ? new Vector4(
                RidgeMap.BayInner, RidgeMap.BayOuter, layout.Spine-layout.Station, RidgeMap.BayWidth*.5f)*.001f
                : Vector4.zero);
            fieldStone.SetVector("_ShelfLanes",fixedBays ? new Vector4(
                RidgeMap.SpinalWidth*.5f, RidgeMap.Street-layout.Station, RidgeMap.StreetWidth*.5f, layout.GateRadius(1))*.001f
                : Vector4.zero);
        }

        private void BindDistrict(RidgeMap layout)
        {
            // XY joins the distant divide. ZW is the playable ground's
            // actual junction with the two tidal slopes on this survey.
            fieldStone.SetVector("_LandscapeRim",new Vector4(ValleyTerrain.FlankLimit(layout)*.001f,
                -ValleyTerrain.DivideReach,layout.LandMargin*.001f,
                (layout.MainY-layout.ShelfTop)*.001f));
            if(publicWorks!=null)
            {
                var retiring=publicWorks;
                shopLights.RemoveAll(item=>!item.lamp || item.lamp.transform.IsChildOf(retiring));
                publicWorks.gameObject.SetActive(false);
                RidgeSceneClock.Release(publicWorks);
                RetireNative(publicWorks.gameObject);
                publicWorks=null;
            }
            // Both markets share the same material across survey changes.
            if(courtFinish==null)
            {
                courtFinish=new Material(fieldWorks) { name="Market shell and apron" };
                courtFinish.SetFloat("_CourtFinish",1);
                owned.Add(courtFinish);
            }
            publicWorks=RidgeWorkyards.Build(basin,layout,fieldWorks,fieldTrees,courtFinish);
            // Resolve the market keys once per survey, after mounting
            // and turning each court. FrameShops works in basin metres.
            foreach(var key in publicWorks.GetComponentsInChildren<Light>(true))
                if(key.shadows==LightShadows.Soft && key.name==RidgeMarketLighting.Centre)
                    shopLights.Add((key,basin.InverseTransformPoint(key.transform.position)));
            BindGround(layout);
            // All potential loading aprons are physical neutral surfaces.
            // Their appearance and their picking mask must not reveal occupancy.
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                Vector4 Pair(int a,int b)
                {
                    if(layout.FreePlacement) return Vector4.zero;
                    var p=layout.Pad(a);
                    var q=layout.Pad(b);
                    return new Vector4(Mathf.Abs(p.X-RidgeLayout.OriginX),layout.MainY-p.Y,
                        Mathf.Abs(q.X-RidgeLayout.OriginX),layout.MainY-q.Y)*.001f;
                }
                fieldStone.SetVector(bank==0 ? "_InlandWorks" : "_InlandEast",
                    Pair(RidgeLayout.Yard(bank),RidgeLayout.Candidate(bank,0)));
                fieldStone.SetVector(bank==0 ? "_OuterWorks" : "_OuterEast",
                    Pair(RidgeLayout.Candidate(bank,1),RidgeLayout.Candidate(bank,2)));
            }
            ComposeParcels();
        }

        // Project the actual public terrain triangles into the survey in XZ.
        // Their interpolated route distances, cuts and shelf tags remain the
        // authority. The named pass omits observation, lighting and weather.
        // SameSurvey above keeps this off the frame and perspective paths.
        private void ComposeParcels()
        {
            // Under pressure avoid speculative distant survey bakes.
            var mode=residency.Select(ValleyComposite.Select(Environment.GetCommandLineArgs(),
                SystemInfo.copyTextureSupport),speculate);
            ValleyComposite.Compose(mode,fieldStone,parcels,soil,ridges,owned,ref parcelTint,ref parcelRelief);
        }

        // A visual replacement is local to the surveyed lot. Preserve its
        // seat's standing state and work progress, including under fog.
        internal bool RedressGrove(int id,int variant)
        {
            if (chart==null || !RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(chart,id)) return false;
            var wood=new ValleyMesh();
            var group=RidgePlanting.StandingGrove(fieldTrees);
            group.Add(ValleyTerrain.Woodlot(chart.Survey,RidgeFeature.Bank(id),
                RidgeFeature.GroveIndex(id),wood,variant),basin);
            group.Add(wood,basin,fieldWorks);
            group.Damage(forkTrees[id]?.Loss ?? 0);
            group.ObserveCuts(chart);
            forkTrees[id]=group;
            slash?.Forget();
            return true;
        }

        internal bool TryGroveTrunk(int id,Vector3 near,out Vector3 root,out float height)
        {
            if ((uint)id<forkTrees.Length && !RidgeFeature.Relay(id) && forkTrees[id] is RidgePlanting lot)
                return lot.TryTrunk(near,RidgeFeature.IsGrove(id),out root,out height);
            root=default;
            height=0;
            return false;
        }

        // The lintels and glazing are part of the baked ward. A changed
        // header must rebuild that source too, independently of car meshes.
        internal void ClearWards()
        {
            for (int side=0;side<homes.Length;side++)
            {
                var ward=homes[side];
                if (ward!=null)
                {
                    ward.SetActive(false);
                    RidgeSceneClock.Release(ward.transform);
                    RetireNative(ward);
                }
                homes[side]=null;
            }
        }

        // A replay can reuse the same survey and viewer with different
        // districts. Only bank and faction affect these baked assemblies.
        private bool SameDistricts(DuelView state)
        {
            if (chartPaired!=state.Paired || chartParticipants.Length!=state.SeatCount) return false;
            for (int seat=0;seat<state.SeatCount;seat++)
                if (chartParticipants[seat].Bank!=state.BankOf(seat) ||
                    chartParticipants[seat].Faction!=state.FactionOf(seat)) return false;
            return true;
        }

        // Civil stations are public bank landmarks. Use the first local
        // district's style even after elimination, independently of the viewer.
        internal static Side SignalStyle(DuelView state,int bank)
        {
            for (int seat=0;seat<state.SeatCount;seat++)
                if (state.BankOf(seat)==bank) return state.FactionOf(seat);
            return Side.Custodians;
        }

        internal RidgeWeather.Lighting Illuminate(RidgeConfig? rules,int tick)
        {
            var light=new RidgeWeather.Lighting(rules,tick,warmKey);
            sun.intensity=daylight*light.Strength;
            sun.color=light.Key;
            return light;
        }

        private static void CheckCut(int? previous,int frame,bool deferred)
        {
            if(deferred && previous==frame)
                throw new InvalidOperationException("Another landscape cut awaits deferred destruction.");
        }

        // The reference map can itself be played. Its lobby upload has no
        // editable shore, so even that transition must acquire a fresh one.
        internal static bool NeedsShelf(RidgeMap? current,RidgeMap next,bool fromLobby,bool toMatch) =>
            !SameSurvey(current,next) || fromLobby && toMatch;

        internal void BindSurvey(DuelView? state)
        {
            if(retired || ValleyComposite.Outstanding)
                throw new InvalidOperationException("Terrain binding attempted during unresolved ground work.");
            // WithPassages shares the original public survey. A reversible
            // lane change must not rebuild all rock, tree and home batches.
            if (state != null && chart != state.Layout && SameSurvey(chart,state.Layout))
                chart = state.Layout;
            if (shelfMap==null || state==null || chart!=state.Layout || chartSeat!=state.Seat || !SameDistricts(state))
            {
                if (chart==null && state==null && shelfMap!=null)
                {
                    if (speculate && residency.Deferred) ComposeParcels();
                    return;
                }
                var layout=state?.Layout ?? RidgeMap.Reference;
                slash?.Forget();
                bool rebuild=NeedsShelf(shelfMap,layout,chart==null,state!=null);
                if(rebuild)
                {
                    // Deferred Destroy must run between heavyweight shelf cuts.
                    // Rebinding the same survey, seats, passages and dynamic
                    // aprons remains independent of this guard.
                    CheckCut(cutFrame,Time.frameCount,Application.isPlaying);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(PlantPass.Surfaces is { InFlight:true } or { Failed:true })
                        throw new InvalidOperationException("Watch still owns terrain readers.");
#endif
                    cutFrame=Time.frameCount;
                }
                foreach (var item in forks)
                {
                    item.gameObject.SetActive(false);
                    var mesh=item.GetComponent<MeshFilter>().sharedMesh;
                    owned.Remove(mesh);
                    RetireNative(mesh);
                    RetireNative(item.gameObject);
                }
                forks.Clear();
                for(int k=0;k<features.Length;k++)
                {
                    if(features[k]!=null && RidgeFeature.Relay(k))
                    {
                        features[k]!.gameObject.SetActive(false);
                        RetireNative(features[k]!.gameObject);
                    }
                    features[k]=null;
                    forkTrees[k]=null;
                    standing[k]=false;
                }
                ClearWards();
                chart=state?.Layout;
                // The placement mode is match data. Preserve it on the public
                // terrain copy without importing any seat's footing or crew.
                if (rebuild)
                {
                    var publicMap=layout.FreePlacement ? layout.Survey.WithSites(Array.Empty<RidgeSite>()) : layout.Survey;
                    try
                    {
                        BindShelf(publicMap);
                        BindDistrict(publicMap);
                        shelfMap=publicMap;
                    }
                    catch
                    {
                        shelfMap=null;
                        if(!ValleyComposite.Outstanding) RetireShelf();
                        throw;
                    }
                }
                else if (state==null)
                {
                    northTrees?.ClearOccupied();
                    if(dockBank is { } bank)dockBank=(bank.filter,bank.original,bank.ground,null);
                }
                if (chart==null || state==null) return;
                chartSeat=state.Seat;
                chartPaired=state.Paired;
                chartParticipants=state.Participants.ToArray();
                if (homes.Length!=state.SeatCount)
                {
                    homes=new GameObject?[state.SeatCount];
                    wardSites=new (int,int)[state.SeatCount];
                }

                for (int side=0;side<RidgeMap.Banks;side++)
                {
                    // The forest is the removable obstacle, including trunks,
                    // small trees and ground growth. No static rock is left
                    // behind, even for a previously unseen change of report.
                    for (int i=0;i<chart.GroveCount;i++)
                        RedressGrove(RidgeFeature.Grove(side,i),0);
                    for (int i=0;i<chart.CoverCount;i++)
                    {
                        int id=side*RidgeFeature.PerBank+i;
                        var cut=ValleyTerrain.Approach(chart,side,i);
                        forks.Add(Draw(cut.Name,cut.Stone,fieldStone));
                        var group=new RidgePlanting(fieldTrees,8);
                        group.Add(cut.Canopy,basin);
                        forkTrees[id]=group;
                        if (cut.Canopy.HasFaces)
                        {
                            var foliage=Draw(cut.Name+" firs",cut.Canopy,fieldTrees);
                            foliage.gameObject.layer=8;
                            features[id]=foliage;
                            forks.Add(foliage);
                        }
                    }
                    // The control face is surveyed at the rock edge. Keep the
                    // cable station just inside, clear of the usable lane.
                    var point=chart.ServicePoint(side);
                    int orientation=side==0?1:-1;
                    float x=(point.X-RidgeLayout.OriginX)*.001f-.92f*orientation;
                    float z=(chart.MainY-point.Y)*.001f;
                    var post=Child("Civil signal office",basin);
                    post.localPosition=new Vector3(x,SurfaceY(x,z),z);
                    post.localRotation=Quaternion.Euler(0,90*orientation,0);
                    post.gameObject.layer=8;
                    var faction=SignalStyle(state,side);
                    RidgeBuildingFit.Signal(post,faction,fieldWorks,chart.Scale);
                    features[RidgeFeature.Service(side)]=post;
                }
            }
            // A survey entered under pressure can remain unchanged for an
            // entire match. Restore its deferred distant pair once, after
            // resolving any same-frame survey switch.
            if (speculate && residency.Deferred && shelfMap!=null) ComposeParcels();
            BindHomes(state);
            Span<float> cutting=stackalloc float[RidgeFeature.Limit];
            cutting.Clear();
            northTrees?.Occupied(state,cutting);
            for(int i=0;i<features.Length;i++)
            {
                bool show=i>=state.Features.Length || state.Features[i].Health>0;
                standing[i]=show;
                if (RidgeFeature.IsGrove(i) && forkTrees[i] is RidgePlanting lot)
                {
                    lot.ObserveCuts(state.Layout);
                    float lost=i<state.Features.Length
                        ? 1-state.Features[i].Health/(float)RidgeFeature.Strength(state.Config,i) : 0;
                    lot.Damage(Mathf.Max(lost,cutting[i]));
                }
                if(features[i]!=null) Active(features[i]!,show);
            }
        }

        private void BindHomes(DuelView state)
        {
            for(int seat=0;seat<state.SeatCount;seat++)
            {
                var ward=homes[seat];
                (int X,int Y) site;
                if (state.Layout.FreePlacement)
                {
                    var home=RidgeHomestead.FoundingHQ(state,seat);
                    if(home==null)
                    {
                        if (ward!=null && ward.activeSelf) ward.SetActive(false);
                        continue;
                    }
                    site=(home.X,home.Y);
                }
                else
                {
                    int pad=state.HomeFor(seat);
                    if(pad<0)
                    {
                        if (ward!=null && ward.activeSelf) ward.SetActive(false);
                        continue;
                    }
                    site=state.Layout.Pad(pad);
                }
                if(ward!=null && wardSites[seat]!=site)
                {
                    // Setup can move a founding HQ several times at tick
                    // zero. The ward caches world poses, including its trees.
                    ward.SetActive(false);
                    RidgeSceneClock.Release(ward.transform);
                    RetireNative(ward);
                    ward=null;
                }
                if(ward==null)
                {
                    wardSites[seat]=site;
                    int bank=state.BankOf(seat);
                    Vector3 entry=new Vector3((bank==0?-1:1)*ValleyTerrain.WardBank(state.Layout),
                        ValleyTerrain.WardHeight(state.Layout),(state.Layout.MainY-site.Y)*.001f);
                    homes[seat]=RidgeSettlements.HomeWard(basin,fieldWorks,fieldTrees,
                        state.FactionOf(seat),bank,entry);
                }
                else if(!ward.activeSelf) ward.SetActive(true);
            }
        }

        internal static void DrawRooted(RidgePlanting.Submissions plants,RidgeShroud.Ground masked,
                                        RidgePlanting? field,int feature=-1)
        {
            if(field==null) return;
            field.RootSurvey(masked,feature);
            plants.AddGround(field);
        }

        internal void FrameShops(RidgePlanting.Submissions plants,float seconds,float foliage,RidgeShroud.Ground masked)
        {
            if(chart!=null && (chart.ClearedMask!=0 || !chart.CutPatches.IsEmpty))
                (slash??=new ReportedSlash()).Bind(this,chart,plants.Eye,masked);
            else slash?.Forget();
            foreach (var home in homes) RidgeSettlements.DrawHome(home,plants,seconds);
            // Standing and damage already use this observer's last report.
            // Filter individual crowns too, except for a currently reported
            // woodlot whose entire footprint the shroud explicitly reveals.
            for(int i=0;i<forkTrees.Length;i++)
                if(standing[i]) DrawRooted(plants,masked,forkTrees[i],i);
            plants.Add(planting);
            waterfront?.DrawBanks(plants,masked);
            DrawRooted(plants,masked,northTrees);
            plants.Add(uplandForest,foliage);
            PrepareShopShadows(plants.Eye);
        }

        private ReportedSlash? slash;

        // A single viewer-only, non-colliding detail mesh. Keep the public
        // landscape and the cube immutable. Do not spend per-frame work
        // rebuilding the terrain, or retain a shroud or report between views.
        private sealed class ReportedSlash
        {
            private readonly List<(Vector3 Foot,Vector3 End,Vector3 Up,float Height,int Key,float Range)> marks=new();
            private readonly HashSet<(int,int)> sampled=new();
            private readonly List<int> shown=new(),next=new();
            private Transform? part;
            private object? cuts;
            private ulong lots;
            private int inland,coast;
            private Vector3 origin;

            internal void Forget()
            {
                if(part!=null) Active(part,false);
                cuts=null;
                marks.Clear();
                shown.Clear();
                next.Clear();
                sampled.Clear();
            }

            internal void Bind(ValleyScene scene,RidgeMap map,Vector3 eye,RidgeShroud.Ground ground)
            {
                if(!scene.basin.localToWorldMatrix.isIdentity ||
                   ground.View!=null && !ReferenceEquals(ground.View.Layout,map))
                {
                    Forget();
                    return;
                }
                int north=scene.northTrees?.StemRevision ?? 0,shore=scene.waterfront?.StemRevision ?? 0;
                bool changed=!ReferenceEquals(cuts,map.CutIdentity) || lots!=map.ClearedMask ||
                    north!=inland || shore!=coast || (origin-eye).sqrMagnitude>12*12;
                if(changed)
                {
                    Forget();
                    origin=eye;
                    Collect(scene,map);
                    cuts=map.CutIdentity;
                    lots=map.ClearedMask;
                    inland=north;
                    coast=shore;
                }
                if(!changed && !ground.Changed && ground.Roots.Active) return;

                // Only complete pieces, never a partial stump at a page
                // boundary. One close stump costs at most 330 vertices,
                // a complete windrow at most 364. Both fit in 384.
                next.Clear();
                int left=ushort.MaxValue;
                for(int i=0;i<marks.Count;i++)
                {
                    var mark=marks[i];
                    var root=Matrix4x4.Translate(mark.Foot);
                    if(ground.Roots.HiddenRoot(root)) continue;
                    if(mark.Height==0 && (ground.Roots.HiddenRoot(Matrix4x4.Translate(mark.End)) ||
                        ground.Roots.HiddenRoot(Matrix4x4.Translate((mark.End+mark.Foot)*.5f)))) continue;
                    int cost=mark.Range<38*38 ? 384 : mark.Height>0 ? 56 : 168;
                    if(left<cost) continue;
                    left-=cost;
                    next.Add(i);
                }
                if(!changed && next.Count==shown.Count)
                {
                    int n=0;
                    while(n<next.Count && next[n]==shown[n]) n++;
                    if(n==next.Count) return;
                }
                if(part!=null) Active(part,false);
                var surface=new ValleyMesh();
                foreach(int i in next)
                {
                    var mark=marks[i];
                    bool near=mark.Range<38*38;
                    if(mark.Height>0)
                        ValleyTerrain.Slash.Stump(surface,mark.Foot,mark.Up,mark.End-mark.Foot,mark.Height,mark.Key,near);
                    else
                        ValleyTerrain.Slash.Windrow(surface,mark.Foot,mark.End,mark.Up,mark.Key,(mark.Key&3)!=0,near);
                }
                if(surface.VertexCount>ushort.MaxValue)
                    throw new InvalidOperationException("Cleared timber exceeded its detail page.");
                if(surface.HasFaces)
                {
                    if(part==null)
                    {
                        var mesh=surface.Bake("Cleared timber",true);
                        part=scene.Draw("Cleared timber",mesh,scene.fieldWorks,true);
                        part.gameObject.layer=8;
                    }
                    else
                    {
                        var mesh=part.GetComponent<MeshFilter>().sharedMesh;
                        mesh.Clear();
                        surface.Upload(mesh,true);
                        Active(part,true);
                    }
                }
                shown.Clear();
                shown.AddRange(next);
            }

            private void Collect(ValleyScene scene,RidgeMap map)
            {
                // Detail range is for the sub-metre wood only. Large-scale
                // loss of the actual stand does not depend on this page.
                const int reach=156;
                Rect area=Rect.MinMaxRect(origin.x-reach,origin.z-reach,origin.x+reach,origin.z+reach);
                int lot=-1;
                void Take(Vector3 foot,float height)
                {
                    float d=(foot-origin).sqrMagnitude;
                    if(d>reach*reach || height<.7f) return;
                    var (x,y)=Point(map,foot);
                    if(!sampled.Add((x,y))) return;
                    Place(scene,map,foot,height,lot,d);
                }
                scene.northTrees?.FormerStems(map,false,area,Take);
                scene.waterfront?.FormerStems(map,area,Take);
                for(int id=0;id<scene.forkTrees.Length;id++)
                {
                    if(!RidgeFeature.IsGrove(id) || scene.forkTrees[id] is not RidgePlanting trees) continue;
                    bool whole=!scene.standing[id] && map.Cleared(id);
                    lot=whole ? id : -1;
                    trees.FormerStems(map,whole,area,Take);
                }
                // Sample the union of known, completed strips. Fixed world
                // cells prevent duplicates where adjacent stations overlap.
                // Neither the start point nor an unfinished extension is read.
                const int step=1600;
                var (cx,cy)=Point(map,origin);
                foreach(var p in map.CutPatches)
                {
                    if(p.L>cx+reach*1000 || p.R<cx-reach*1000 ||
                       p.T>cy+reach*1000 || p.B<cy-reach*1000) continue;
                    for(int u=Mathf.CeilToInt(p.L/(float)step)*step;u<=p.R;u+=step)
                    for(int v=Mathf.CeilToInt(p.T/(float)step)*step;v<=p.B;v+=step)
                    {
                        if(!sampled.Add((u,v))) continue;
                        uint seed=ValleyTerrain.PlantMix(unchecked((uint)u),v);
                        int x=u+(int)(seed%1101)-550,y=v+(int)((seed>>16)%1101)-550;
                        if(!map.CutAt(x,y)) { x=u; y=v; }
                        Vector3 foot=RidgeField.World(x,y,map.Station);
                        foot.y=map.Grade(x,y)*.001f;
                        float d=(foot-origin).sqrMagnitude;
                        if(d<=reach*reach) Place(scene,map,foot,0,-1,d);
                    }
                }
                marks.Sort((a,b)=>{
                    // Favour the felled wood slightly, without losing
                    // nearby slash to distant trunks on long clearings.
                    int r=(a.Range*(a.Height>0 ? .72f : 1)).CompareTo(b.Range*(b.Height>0 ? .72f : 1));
                    if(r!=0) return r;
                    r=a.Foot.x.CompareTo(b.Foot.x);
                    return r!=0 ? r : a.Foot.z.CompareTo(b.Foot.z);
                });
            }

            private static (int X,int Y) Point(RidgeMap map,Vector3 p) =>
                (RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),map.MainY-Mathf.RoundToInt(p.z*1000));

            private void Place(ValleyScene scene,RidgeMap map,Vector3 root,float height,int lot,float range)
            {
                var (x,y)=Point(map,root);
                bool Support(int a,int b)
                {
                    if(!map.Contains(a,b) || map.RiverWet(a,b) || map.Grade(a,b)<=RidgeCoast.Water) return false;
                    if(map.CutAt(a,b)) return true;
                    if(lot<0 || !map.Cleared(lot)) return false;
                    foreach(var q in map.GroveBodies(RidgeFeature.Bank(lot),RidgeFeature.GroveIndex(lot)))
                        if(Math.Abs(a-q.X)<=q.Width && Math.Abs(b-q.Y)<=q.Depth) return true;
                    return false;
                }
                if(!Support(x,y)) return;
                var up=ValleyTerrain.StandUp(map,x,y,250);
                if(up.y<.69f) return;
                root.y=map.Grade(x,y)*.001f;
                if(scene.northTrees?.OnFooting(root)==true) return;
                int key=unchecked((int)ValleyTerrain.PlantMix((uint)x,y));
                // Follow the observed lip, never the direction of an
                // unseen worker or the next point in a crew's order.
                int In(int a,int b)=>Support(a,b) ? 1 : 0;
                int dx=In(x+960,y)-In(x-960,y),dz=In(x,y-960)-In(x,y+960);
                float angle=dx==0 && dz==0 ? (key&255)*(2*Mathf.PI/256) :
                    Mathf.Atan2(-dx,dz)+(key<0 ? Mathf.PI : 0)+(key%67)*.005f;
                var fall=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
                if(height>0)
                {
                    marks.Add((root,root+fall,up,height,key,range));
                    // A completed woodlot has no lane stations. Let
                    // individual boles leave a loose fan of their own.
                    if(lot<0 || height<1.5f) return;
                    root+=fall*Mathf.Clamp(.041f*height,.28f,.68f);
                    var (tx,ty)=Point(map,root);
                    if(!Support(tx,ty)) return;
                    root.y=map.Grade(tx,ty)*.001f;
                    if(scene.northTrees?.OnFooting(root)==true) return;
                }
                float length=.68f+.82f*((key>>8)&255)/255;
                var end=root+fall*length;
                var (u,v)=Point(map,end);
                if(!Support(u,v)) return;
                end.y=map.Grade(u,v)*.001f;
                if(scene.northTrees?.OnFooting(end)==true) return;
                var mid=(root+end)*.5f;
                var (a,b)=Point(map,mid);
                if(!Support(a,b) || scene.northTrees?.OnFooting(mid)==true ||
                    Mathf.Abs(map.Grade(a,b)*.001f-mid.y)>.048f) return;
                var support=ValleyTerrain.StandUp(map,a,b,250);
                if(support.y<.71f) return;
                marks.Add((root,end,support,0,key,range));
            }
        }

        internal void PrepareShopShadows(Vector3 eye) =>
            SetShopShadows(shopLights,basin.InverseTransformPoint(eye));

        // A retained public cube must never bake the first viewer's shadow fade.
        internal static void SetShopShadows(List<(Light lamp,Vector3 centre)> lights,Vector3? eye)
        {
            foreach (var (lamp, centre) in lights)
            {
                if (!lamp || !lamp.isActiveAndEnabled) continue;
                float strength=ShopShadowStrength;
                if(eye.HasValue)
                    strength=Mathf.SmoothStep(strength,0f,Mathf.InverseLerp(47,68,Vector3.Distance(eye.Value,centre)));
                var mode = strength > 0 ? LightShadows.Soft : LightShadows.None;
                if (lamp.shadowStrength != strength) lamp.shadowStrength = strength;
                if (lamp.shadows != mode) lamp.shadows = mode;
            }
        }

        private static T Load<T>(string name) where T : Object
        {
            T result = Resources.Load<T>(Folder + name);
            if (!result) throw new InvalidOperationException("Missing valley resource " + name);
            return result;
        }

        private Material Paint(string shaderName)
        {
            var paint = new Material(Load<Shader>(shaderName)) { name = shaderName };
            if (paint.HasProperty("_Stone")) paint.SetTexture("_Stone", rock);
            owned.Add(paint);
            return paint;
        }

        // Linear channels accompanying the registered pigment and normals.
        // Only the bank material projects them onto the dry and wet shore.
        internal static void BindBankHeights(Material paint)
        {
            paint.SetTexture("_StoneHeight",Load<Texture2D>("rock_face_03_Displacement"));
            paint.SetTexture("_SoilHeight",Load<Texture2D>("rocky_terrain_02_Displacement"));
            paint.SetTexture("_AsphaltHeight",Load<Texture2D>("worn_asphalt_Displacement"));
        }

        internal static void BindBankLitter(Material ground,Material wood,Material trees)
        {
            // Physical spans of Forest Leaves 02 and Brown Mud Rocks 01 in metres.
            const float repeat=3.001f, ballast=1.300f;
            var response=Load<Texture2D>("BankLitterResponse");
            void Register(Material surface)
            {
                surface.SetFloat("_LitterMetres",repeat);
                surface.SetTexture("_LitterResponse",response);
            }
            ground.SetTexture("_Litter",Load<Texture2D>("BankLitter"));
            ground.SetFloat("_BallastMetres",ballast);
            ground.SetTexture("_Ballast",Load<Texture2D>("BankBallast"));
            ground.SetTexture("_BallastResponse",Load<Texture2D>("BankBallastResponse"));
            // Ground 024 has no published span. Scale its sticks and leaf
            // fragments at 2.4 m. Stony Dirt Path uses its surveyed width.
            ground.SetFloat("_LoamMetres",2.400f);
            ground.SetTexture("_Loam",Load<Texture2D>("BankLoam"));
            ground.SetTexture("_LoamResponse",Load<Texture2D>("BankLoamResponse"));
            ground.SetFloat("_TrackBedMetres",2.170f);
            ground.SetTexture("_TrackBed",Load<Texture2D>("BankTrackBed"));
            ground.SetTexture("_TrackBedResponse",Load<Texture2D>("BankTrackBedResponse"));
            Register(ground);
            Register(wood);
            Register(trees);
        }

        private Material Surface(string name, int kind)
        {
            Material paint = Paint("ValleySurface");
            paint.name = name;
            paint.SetTexture("_Asphalt", Load<Texture2D>("worn_asphalt_Diffuse"));
            paint.SetTexture("_Plate", Load<Texture2D>("metal_plate_02_Diffuse"));
            paint.SetTexture("_Soil", Load<Texture2D>("rocky_terrain_02_Diffuse"));
            foreach (var scan in new[] { ("Stone","rock_face_03"), ("Soil","rocky_terrain_02"),
                                         ("Asphalt","worn_asphalt"), ("Plate","metal_plate_02") })
            {
                paint.SetTexture("_" + scan.Item1 + "Bump", Load<Texture2D>(scan.Item2 + "_nor_gl"));
                paint.SetTexture("_" + scan.Item1 + "Rough", Load<Texture2D>(scan.Item2 + "_Rough"));
            }
            if (kind==1) BindBankHeights(paint);
            paint.SetFloat("_Surface", kind);
            return paint;
        }

        // AddComponent<MeshCollider> cooks an existing MeshFilter immediately.
        // Install the dry picker before exposing the unreadable visual mesh.
        internal static (MeshFilter filter,MeshCollider collider) AttachTidalBank(
            GameObject owner,Mesh ground,Mesh visual)
        {
            var collider=owner.AddComponent<MeshCollider>();
            // PhysX warns that its fast midphase can miss hits on the expanded dry mesh.
            collider.cookingOptions &= ~MeshColliderCookingOptions.UseFastMidphase;
            collider.sharedMesh=ground;
            var filter=owner.AddComponent<MeshFilter>();
            filter.sharedMesh=visual;
            return (filter,collider);
        }

        private Transform Draw(string label, ValleyMesh builder, Material material, bool shadows = true)
            => Draw(label, builder.Bake(label), material, shadows);

        private Transform Draw(string label, Mesh mesh, Material material, bool shadows)
        {
            // Keep the fresh mesh local until its child can be transferred.
            // A failed child never reaches northTiles on the next survey cut.
            GameObject? child=null;
            try
            {
                child=new GameObject(label);
                var transform=child.transform;
                transform.SetParent(basin,false);
                child.AddComponent<MeshFilter>().sharedMesh=mesh;
                ConfigureRenderer(child,material,shadows);
                owned.Add(mesh);
                return transform;
            }
            catch
            {
                ValleyMesh.DiscardFailed(mesh,child);
                throw;
            }
        }

        private static void ConfigureRenderer(GameObject owner,Material material,bool shadows)
        {
            var renderer = owner.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // Private, single-shot player. Even a failure before the first camera
        // claim can follow the parcel bake. Require the successful final drain
        // and independently recheck both viewer slots and the public queue.
        private struct LandscapeLifetime
        {
            private PlantPass.Window? drained;
            internal RidgeField.ProbeQueue? Probes;

            internal void Confirm(PlantPass.Window? window)
            {
                if(window is not { Failed:false, InFlight:false, Pending:0 })
                    throw new InvalidOperationException("Unconfirmed landscape viewer completion.");
                drained=window;
            }

            internal bool CanRelease(PlantPass.Window? current,bool supervised) =>
                Probes is { Outstanding:false, Failed:false } &&
                (supervised
                    ? drained is { Failed:false, InFlight:false, Pending:0 } &&
                      (current==null || ReferenceEquals(current,drained))
                    : current is null or { Failed:false, InFlight:false });
        }
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private LandscapeLifetime lifetime;
        internal void ConfirmLandscapeDrain()
        {
            if(!ValleyComposite.Supervised || !ValleyComposite.GroundReady)
                throw new InvalidOperationException("Ground not retired at final landscape drain.");
            lifetime.Confirm(PlantPass.Surfaces);
        }
        internal void PreservePendingSurvey(RidgeField.ProbeQueue probes) => lifetime.Probes=probes;
#endif
#if UNITY_EDITOR
        // CPU only. Run with the private Null census. Keep these checks while
        // the interrupted pilot owns surfaces outside the two camera markers.
        public static void CheckLandscapeTeardown()
        {
            if(!Application.isBatchMode || Application.isPlaying ||
                SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null || !RidgePlanting.Submissions.CensusOnly)
                throw new InvalidOperationException("Landscape teardown checks require the closed Null census.");
            var window=new PlantPass.Window();
            var probes=new RidgeField.ProbeQueue();
            var state=new LandscapeLifetime { Probes=probes };
            void Check(bool expected)
            {
                if(state.CanRelease(null,true)!=expected || state.CanRelease(window,true)!=expected)
                    throw new InvalidOperationException("Incorrect landscape retirement.");
            }
            void Reject()
            {
                try { state.Confirm(window); }
                catch(InvalidOperationException) { Check(false); return; }
                throw new InvalidOperationException("An unresolved camera was declared drained.");
            }
            Check(false); // Interrupted after baking, before any camera marker.
            CheckCut(1,2,true);
            CheckCut(1,1,false);
            bool refused=false;
            try { CheckCut(1,1,true); }
            catch(InvalidOperationException) { refused=true; }
            if(!refused || !state.CanRelease(window,false))
                throw new InvalidOperationException("Incorrect ordinary survey turnover.");
            int water=window.Reserve(true),command=window.Reserve(false);
            window.MarkSubmitted(water);
            window.MarkSubmitted(command);
            int retiredViews=0;
            window.WhenIdle(()=>retiredViews++);
            if(state.CanRelease(window,false)) throw new InvalidOperationException("Released active viewers.");
            Reject();
            window.Resolve(water,true);
            if(state.CanRelease(window,false) || retiredViews!=0)
                throw new InvalidOperationException("Released active command view.");
            Reject();
            window.Resolve(command,true);
            if(!state.CanRelease(window,false) || retiredViews!=1)
                throw new InvalidOperationException("Completed command view failed to retire.");
            state.Confirm(window);
            Check(true);
            if(state.CanRelease(new PlantPass.Window(),true))
                throw new InvalidOperationException("A replacement viewer reused the old proof.");
            var pending=probes.Start(1);
            pending.Cancel();
            Check(false);
            pending.Resolve(true);
            Check(true);
            var failed=probes.Start(2);
            failed.Resolve(false);
            failed.Resolve(true);
            Check(false);
            state.Probes=new RidgeField.ProbeQueue();
            int next=window.Reserve(true);
            window.MarkSubmitted(next);
            window.Resolve(next,false);
            window.Resolve(next,true);
            if(state.CanRelease(window,false))
                throw new InvalidOperationException("Failed camera proof admitted ordinary retirement.");
            Reject();
            Debug.Log("PASS CPU landscape teardown: first bake, both cameras, cancellation and failed proofs.");
        }
#endif

        private static void RetireNative(Object? resource)
        {
            if(!resource) return;
            if(Application.isPlaying) Object.Destroy(resource);
            else Object.DestroyImmediate(resource);
        }

        public void Dispose()
        {
            if(retired) return;
            retired=true;
            if(sun && RenderSettings.sun==sun) RenderSettings.sun=priorSun;
            if(sky && RenderSettings.skybox==sky)
            {
                RenderSettings.skybox=priorSky;
                RenderSettings.ambientMode=priorAmbient;
                RenderSettings.defaultReflectionMode=priorMode;
                RenderSettings.customReflectionTexture=priorCube;
            }
            if(basin) basin.gameObject.SetActive(false);
            bool held=initialized && ValleyComposite.Owns(parcelTint,parcelRelief);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            var window=PlantPass.Surfaces;
            bool supervised=ValleyComposite.Supervised;
            held|=initialized && WideRiver && !lifetime.CanRelease(window,supervised);
#endif
            if(held)
            {
                // Keep the one failed player's assets until process exit.
                // Both parcel targets are also in owned. Neither Release nor
                // the general Destroy loop may run on an unproven reader.
                interrupted=(owned,shelter,waves);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(!supervised && !ValleyComposite.Outstanding && window is { InFlight:true, Failed:false } &&
                   lifetime.Probes is { Outstanding:false, Failed:false })
                {
                    window.WhenIdle(()=>
                    {
                        if(!lifetime.CanRelease(window,false)) return;
                        ReleaseOwned();
                        interrupted=null;
                    });
                    return;
                }
#endif
                Debug.LogError("Unproved terrain work retained until player exit.");
                return;
            }
            ReleaseOwned();
        }

        private void ReleaseOwned()
        {
            shelter?.Dispose();
            waves?.Dispose();
            if (basin)
            {
                RidgeSceneClock.Release(basin);
                RetireNative(basin.gameObject);
            }
            shopLights.Clear();
            chart=shelfMap=null;
            planting=northTrees=uplandForest=null;
            strata=null;
            Array.Clear(forkTrees,0,forkTrees.Length);
            dockBank=null;
            blades=null;
            FixedWater.Clear();
            SurveyWater.Clear();
            groundCover=null;
            northTiles.Clear();
            ridges.Clear();
            // Owned includes both resident chains. Queue them with the
            // material and meshes, never Release a live camera's textures.
            foreach (Object asset in owned) RetireNative(asset);
            owned.Clear();
        }
    }
}
