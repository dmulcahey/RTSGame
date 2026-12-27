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
        private readonly Transform distantGround, channelBed;
        private readonly Transform? reflectedGround;
        private RidgePlanting? uplandForest;
        private readonly List<Rect>? skylineSites;
        private readonly Transform? upperCurrent;
        private float riverEnd=float.PositiveInfinity;
        internal Bounds? SeaBounds => shelfMap?.Coast is { } coast ? ValleySea.MirrorBounds(shelfMap,coast) : null;
        private GameObject?[] homes = Array.Empty<GameObject?>();
        private (int X,int Y)[] wardSites = Array.Empty<(int,int)>();
        private Vector4 westDrive, eastDrive, driveEnds, driveBends;
        private bool drivesReady;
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
        private readonly RidgeWaterfront? waterfront;
        private Transform? publicWorks;
        internal Transform? PublicCourts => publicWorks;
        private readonly RidgePlanting? planting;
        // Only these original watershed tiles intersect the extended public
        // survey. Keep their instances, collider and mesh lifetimes together.
        private readonly List<Transform> northTiles = new();
        private RidgePlanting? northTrees;
        private RidgeMap? shelfMap, pavement;
        private readonly Transform? bankPines, innerPines;
        private readonly Transform ravine, windbreaks;
        private Transform? wildRavine, wildWindbreaks;
        private int? freeBankStation;
        private readonly Transform[] spans = new Transform[ValleyCollapse.Sections];
        private readonly Transform[][]? crossings;
        private readonly DeckShelter? shelter;
        private readonly Transform?[] sills = new Transform?[RidgeMap.MaxPassages];
        private Transform? sillSource;
        private readonly Material?[] fieldPlates = new Material?[ValleyCollapse.Sections];
        private bool paintedSpans;
        private readonly Transform? primarySeat, bypassSeat;
        private readonly RiverBanks? unseatedBanks;
        private readonly (Mesh primary, Mesh bypass, RiverBanks fixedBanks, ValleyMesh works)?[] bearings =
            new (Mesh, Mesh, RiverBanks, ValleyMesh)?[2];
        private readonly List<(Transform lamp, float z, bool tower)> bearingLights = new();
        private readonly Texture2D flow;
        private readonly Transform?[,] service = new Transform?[RidgeMap.MaxPassages, 2]; // Float and reel kits
        private readonly Transform[,] spools = new Transform[RidgeMap.MaxPassages, 2];
        private readonly (bool open, int bank, Side faction, float progress, float z, float y,
                          bool ends, int lane, float yaw, bool shoes, float service)?[] shown =
            new (bool, int, Side, float, float, float, bool, int, float, bool, float)?[RidgeMap.MaxPassages];
        private readonly List<Transform> inspection = new();
        private readonly Transform gate;
        private readonly Transform antenna;
        private readonly Transform halo;
        private readonly Transform stubs;
        private readonly Transform spray;
        private readonly ValleyDebris debris;
        private readonly ValleyWaves waves;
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

        internal bool WideRiver { get; }
        public ValleyScene(Transform root, bool flushDeck=false)
        {
            WideRiver = flushDeck;
            // Fixed CU/CW lookouts belong to the historical Quays study.
            // Generated matches instantiate the discovered faction's home below.
            bool districts = false;
            basin = Child("Meridian basin", root);
            priorSky = RenderSettings.skybox;
            priorSun = RenderSettings.sun;
            priorAmbient = RenderSettings.ambientMode;
            priorCube = RenderSettings.customReflectionTexture;
            priorMode = RenderSettings.defaultReflectionMode;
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
            Material alloy = fieldWorks = Surface("Field works", 2);
            Material foliage = fieldTrees = Surface("Wind breaks", 3);
            if (flushDeck)
            {
                alloy.SetFloat("_FlushDeck",1);
                apron.SetFloat("_FlushDeck",1);
                stone.SetFloat("_FlushDeck",1);
                stone.SetVector("_WardDriveSize",new Vector4(RidgeSettlements.DriveHalfWidth,RidgeSettlements.DriveReach,0,0));
                BindStreets(RidgeMap.Reference);
            }
            if (flushDeck)
            {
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
                planting = new RidgePlanting(foliage,basin.gameObject.layer);
                // Public landings never encode the civilization or occupied basin.
                waterfront=RidgeWaterfront.Build(basin, alloy, foliage);
                RidgeVerge.Build(basin, alloy, foliage, stone);
            }
            distantGround=Draw("Approaches", ValleyTerrain.Aprons(flushDeck), flushDeck ? stone : apron, false);
            if (flushDeck)
            {
                distantGround.gameObject.layer=RiverMirror.Landscape;
                reflectedGround=Draw("Reflected divide",ValleyTerrain.Aprons(true,reflected:true),stone,false);
                reflectedGround.gameObject.layer=RiverMirror.Return;
            }
            var banks = new RiverBanks();
            var leaves = new ValleyMesh();
            ValleyTerrain.Outcrop? conifers = flushDeck
                ? new ValleyTerrain.Outcrop("Quay pines",new ValleyMesh(),new ValleyMesh()) : (ValleyTerrain.Outcrop?)null;
            ValleyTerrain.Outcrop? inner = flushDeck
                ? new ValleyTerrain.Outcrop("Inner shore",new ValleyMesh(),new ValleyMesh()) : (ValleyTerrain.Outcrop?)null;
            ValleyMesh cliffs = ValleyTerrain.Cliffs(leaves, flushDeck, districts, conifers, inner);
            if (inner is ValleyTerrain.Outcrop lip && lip.Stone.HasFaces)
            {
                innerPines = Draw(lip.Name,lip.Stone,stone);
                Draw(lip.Name + " canopy",lip.Canopy,foliage).SetParent(innerPines,false);
            }
            if (conifers is ValleyTerrain.Outcrop pines && pines.Stone.HasFaces)
            {
                bankPines = Draw(pines.Name,pines.Stone,stone);
                Draw(pines.Name + " canopy",pines.Canopy,foliage).SetParent(bankPines,false);
            }
            if (flushDeck) RidgeBanks.Dress(cliffs, leaves, districts);
            cliffs.Waterline(banks);
            if (flushDeck) RidgeBanks.Bars(cliffs, leaves, banks);
            ravine = Draw("Ravine", cliffs, stone);
            windbreaks = Draw("Wind breaks", leaves, foliage);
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
            {
                DrawWatershed(districts, false);
                DrawWatershed(districts, true);
                skylineSites=ValleyTerrain.Skylines(basin,alloy,RiverMirror.Landscape,RiverMirror.Return);
                if (districts)
                {
                    RidgeEast.Build(basin, alloy, foliage, stone, planting!);
                    RidgeWest.Build(basin, alloy, foliage, stone);
                    // The two glazed fronts face away from the sun. Carry
                    // the light of the inhabited bays onto the wet paving.
                    var warm = new Color(1,.745f,.442f);
                    var door = new Vector3(.205f,-.694f,-.719f);
                    Lamp("West parcels",new Vector3(-27.245f,5.77f,65.783f),warm,32,6,
                        new Vector3(.406f,-.868f,-.285f)).spotAngle=81;
                    Lamp("West boarding", new Vector3(-24.781f,5.78f,67.280f),warm,27,6.45f,
                        new Vector3(.425f,-.67f,-.68f)).spotAngle=76;
                    // The booking light is recessed beneath the lintel, grazing
                    // the wet flags inside the curb at the west viewing angle.
                    Lamp("West booking", new Vector3(-23.247f,5.78f,72.957f),warm,38,11.3f,
                        new Vector3(.326f,-.308f,-.894f)).spotAngle=96;
                    Lamp("West dispatch", new Vector3(-18.437f,5.78f,76.340f),warm,29,6.48f,door).spotAngle=78;
                    var bench = new Vector3(.522f,-.77f,-.365f);
                    Lamp("West manifest",new Vector3(-26.613f,8.72f,70.626f),warm,5.2f,2.32f,bench).spotAngle=96;
                    Lamp("West weighbill",new Vector3(-24.410f,8.72f,73.772f),warm,7,2.5f,bench).spotAngle=101;
                    Lamp("West tally",new Vector3(-22.208f,8.72f,76.917f),warm,4.25f,2.1f,bench).spotAngle=87;
                    var market = new Vector3(-.74f,-1,.22f);
                    Lamp("East provisions",new Vector3(18.6f,3.06f,-56.7f),warm,27,6,market).spotAngle=91;
                    Lamp("East arcade",new Vector3(17.7f,3.36f,-74.6f),warm,34,6.4f,market).spotAngle=93;
                    Lamp("East pantry",new Vector3(18.97f,3.10f,-78.38f),warm,22,5.4f,new Vector3(.24f,-1,-.71f)).spotAngle=91;
                    Lamp("East produce",new Vector3(14.88f,3.47f,-76.61f),warm,20,5.8f,new Vector3(.54f,-1,-.64f)).spotAngle=90;
                    Lamp("East lift landing",new Vector3(16.4f,2.93f,-60.95f),
                        new Color(.39f,.67f,1),7,4,market);
                }
            }
            var bypassWorks = flushDeck ? new ValleyMesh() : null;
            ValleyMesh foundations = ValleyWorks.Foundations(flushDeck, bypassWorks);
            primarySeat = Draw("Abutments", foundations, alloy);
            if (bypassWorks != null)
            {
                unseatedBanks = banks;
                var fixedBanks = banks.WithFootings(foundations, 0);
                bypassSeat = Draw("Bypass | abutments and stays", bypassWorks, alloy);
                bypassSeat.gameObject.layer = 8;
                bypassSeat.localPosition = Vector3.forward * RidgeMap.Reference.BypassZ;
                bearings[0] = (primarySeat.GetComponent<MeshFilter>().sharedMesh,
                    bypassSeat.GetComponent<MeshFilter>().sharedMesh, fixedBanks, bypassWorks);
                banks = fixedBanks.WithFootings(bypassWorks, RidgeMap.Reference.BypassZ);
            }
            else foundations.Waterline(banks);
            flow = banks.Bake(flushDeck);
            owned.Add(flow);
            channelBed=Draw("Channel bed", RiverBanks.Bottom(flushDeck), stone, false);
            Material water = Paint("ValleyRiver");
            water.SetFloat("_Sheltered", flushDeck ? 1 : 0);
            water.SetTexture("_Banks", flow);
            water.SetTexture("_Detail", Resources.Load<Texture2D>("CurrentDetail"));
            water.SetFloat("_Still", Array.IndexOf(Environment.GetCommandLineArgs(), "-river-still") >= 0 ? 1 : 0);
            if (RiverMirror.Lit) water = Resources.Load<Material>("RiverLit");
            riverMaterial=water;
            foreach (Mesh strip in RiverBanks.Surfaces(flushDeck))
            {
                upperCurrent=Draw("Current", strip, water, false);
                upperCurrent.gameObject.layer = 4;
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
                Transform bypass = Draw("North span " + i, ValleyWorks.Span(i, true), alloy);
                bypass.localPosition = ValleyCollapse.Center(i) + Vector3.forward * (flushDeck ? RidgeMap.Reference.BypassZ : 26);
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
            waves = new ValleyWaves(flow, prepare: !flushDeck);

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
        }

        public void Present(float seconds, float collapseAge, bool detourAvailable, bool occupied, bool quality)
        {
            Shader.SetGlobalFloat(Clock, seconds);
            waves.Present(collapseAge);
            if (previousQuality != quality)
            {
                previousQuality = quality;
                Shader.SetGlobalFloat(Quality, quality ? 1 : 0);
                sun.shadows = quality ? LightShadows.Soft : LightShadows.Hard;
            }
            Active(gate, !detourAvailable);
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
        private (MeshFilter filter,Mesh original,Mesh ground,ValleyMesh surface)? dockBank;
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
                RidgeFleetView.Assembled(v,c) &&
                v.Layout.Coast is { } coast && coast.TryDock(c.X,c.Y,out site,
                    heading:v.Layout.WorldScale ? c.Heading : null);
        }

        internal static void ObserveAprons(DuelView? v,List<ValleyMesh.Apron> cuts)
        {
            cuts.Clear();
            if(v==null || v.Layout.Coast==null)return;
            var map=v.Layout;
            foreach(var c in v.Units)
            {
                if(!InstalledApron(v,c,out var site))continue;

                // Both installations occupy the paving and clear its rock.
                // Only DockCU has BluewayApron's tapered shoe and 4.03 m
                // cheeks. DockFS sits flush on an uninterrupted bearing.
                var faction=v.FactionOf(c.Seat);
                bool shoe=faction==Side.Custodians;
                bool clearSlip=map.Estuary || !shoe;
                const int rear=-1450, half=4050, front=ValleyTerrain.TalusReach;
                var pier=site.Pier;
                // RidgeLanding wraps a load-bearing skirt and drain around
                // the dry sill. Clear that same reported surface as foliage.
                // Never extend its extra width along the wet slip.
                bool landing=map.Estuary && map.WorldScale && c.WorldScale;
                var firm=RidgeFootingCuts.FirmExtent(pier);
                var factor=map.WorldScale ? RidgeKit.Factor(map.Scale.For(faction,Hull.Dock)) : Vector3.one;
                if(site.Heading%900==0 && factor.x==1 && factor.z==1)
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
                        Footprint(-pier.DryLength,pier.DockHalf,clearSlip ? pier.WetLength : front),clearSlip,shoe,
                        landing ? Footprint(firm.Rear,firm.Half,0) : null));
                    continue;
                }

                // Display places the shell back from the rounded fleet centre
                // by the scaled pier offset. Apply the shell scale only once.
                var bearing=Quaternion.Euler(0,RidgeFleetView.Heading(map,c,0),0);
                var lip=RidgeFleetView.Centre(map,c)+bearing*(Vector3.back*(pier.Offset*.001f));
                // Rock runout is a survey distance perpendicular to the
                // shoreline, independent of the pier's angle and depth.
                var toe=RidgeField.World(site.X+site.DX*front,site.Y+site.DY*front,map.Station);
                var normal=new Vector3(site.DX,0,-site.DY);
                cuts.Add(new ValleyMesh.Apron(half*.001f*factor.x,rear*.001f*factor.z,
                    pier.DockHalf*.001f,-pier.DryLength*.001f,lip,bearing,normal,toe,
                    clearSlip ? pier.WetLength*.001f : null,shoe,
                    landing ? Rect.MinMaxRect(-firm.Half*.001f,firm.Rear*.001f,firm.Half*.001f,0) : null));
            }
        }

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
                if(observed.Count!=0)
                {
                    var clipped=bank.surface.WithoutAprons(observed);
                    candidate=new Mesh { name=bank.original.name };
                    clipped.Upload(candidate,false);
                    owned.Add(candidate);
                }
                bank.filter.sharedMesh=candidate ?? bank.original;
            }
            catch
            {
                if(candidate!=null) { owned.Remove(candidate);Object.Destroy(candidate); }
                throw;
            }
            // Commit only the cut actually bound, so failures can retry.
            (occupied,observed)=(observed,occupied);
            if(old!=bank.original){owned.Remove(old);Object.Destroy(old);}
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

        // The same scene can load a historical replay after a free survey.
        // Swap only the two fixed batches, their light mounts and waterline.
        // No proposal, collapse or undisclosed installation changes them.
        private void BindBearings(RidgeMap map)
        {
            if (primarySeat == null || bypassSeat == null || unseatedBanks == null) return;
            bool change = paintedSpans != map.FreeSpans;
            if (!change && bypassSeat.localPosition.z == map.BypassZ) return;
            int index = map.FreeSpans ? 1 : 0;
            if (bearings[index] is not { } pair)
            {
                var north = new ValleyMesh();
                var main = ValleyWorks.Foundations(true, north, free: true);
                pair = (main.Bake("Fitted abutments"), north.Bake("Fitted stays"),
                    unseatedBanks.WithFootings(main, 0), north);
                owned.Add(pair.primary);
                owned.Add(pair.bypass);
                bearings[index] = pair;
            }
            if (change)
            {
                primarySeat.GetComponent<MeshFilter>().sharedMesh = pair.primary;
                bypassSeat.GetComponent<MeshFilter>().sharedMesh = pair.bypass;
                foreach (var (lamp, z, tower) in bearingLights)
                {
                    Vector3 p = lamp.localPosition;
                    p.z = !map.FreeSpans ? z : tower ? ValleyWorks.WorkLightZ(z) : z * ValleyWorks.PierScale;
                    lamp.localPosition = p;
                }
            }
            bypassSeat.localPosition = Vector3.forward * map.BypassZ;
            pair.fixedBanks.WithFootings(pair.works, map.BypassZ).Bake(true, flow);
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
            PresentAprons(v);
            if (crossings == null) return;
            var map = v?.Layout ?? RidgeMap.Reference;
            if(waterfront!=null)waterfront.BindBanks(map,v);
            BindBearings(map);
            if (paintedSpans != map.FreeSpans)
            {
                paintedSpans = map.FreeSpans;
                for (int j = 0; j < fieldPlates.Length; j++)
                    if (fieldPlates[j] is { } plate) MarkPlate(plate, j);
            }
            bool coverChanged=false;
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
                if (open && deck.Origin.y>0) elevatedDecks[elevatedCount++]=(deck,lane*.001f);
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
                            bank = actor.X < RidgeLayout.OriginX ? -1 : 1;
                            faction = v.FactionOf(site.Side);
                            if (own) progress = 1 - (float)site.Left / site.Total;
                            break;
                        }
                    }
                }
                bool ends = !map.Wilds || site.Built || bank!=0;
                // A new deck can touch either civil alignment's outer steel.
                // Keep the trolley within its own service strip on that map.
                float serviceOffset = deck.ServiceOffset(map, i, lane);
                // Unity's approximate Quaternion equality misses small
                // endpoint edits that leave the midpoint unchanged.
                var pose = (open, bank, faction, progress, deck.Origin.z, deck.Origin.y, ends,
                    lane, deck.Rotation.y, deck.FieldShoes, serviceOffset);
                if (shown[i] is { } old && old == pose) continue;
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
                    Quaternion rotation = Quaternion.identity;
                    if (!show && bank != 0)
                    {
                        if ((RidgeMap.OriginalPassages & (1 << i)) != 0)
                        {
                            // Lift the replacement leaf from the working end.
                            // Its far shoe stays clear until the server opens it.
                            rotation = Quaternion.AngleAxis(-bank * Mathf.Lerp(77, 60, progress), Vector3.forward);
                            Vector3 hinge = Vector3.right * (bank * gap);
                            p += hinge - rotation * hinge;
                            show = true;
                        }
                        else show = ValleyCollapse.Laid(j, bank, progress);
                    }
                    var part = parts[j];
                    if (show)
                    {
                        var seated = deck.Place(new Pose(p, rotation));
                        if (i>=2 && !part.localScale.Equals(deck.Scale)) part.localScale=deck.Scale;
                        if (!part.localPosition.Equals(seated.position) || !part.localRotation.Equals(seated.rotation))
                            part.SetLocalPositionAndRotation(seated.position, seated.rotation);
                    }
                    Active(part, show);
                }
            }
            if(coverChanged)
            {
                shelter!.Begin();
                foreach(var parts in crossings) shelter.Gather(parts);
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

        private void DrawWatershed(bool districts, bool north)
        {
            if (north) northTrees = new RidgePlanting(fieldTrees, basin.gameObject.layer);
            var trees = north ? northTrees : planting;
            foreach (var tile in ValleyTerrain.Hinterland(districts, north, shelfMap))
            {
                // As with Outcrops, retain CPU triangles until PhysX has
                // cooked the floor. Draw(builder) discards them on upload.
                var mesh = tile.Stone.Bake(tile.Name, true);
                var surface = Draw(tile.Name, mesh, fieldStone, true);
                if (north) northTiles.Add(surface);
                var bounds=mesh.bounds;
                // Reuse the actual grounded triangles for order rays and
                // dynamic poses, keeping non-walkable ornament off the mesh.
                const float edge = .001f * RidgeLayout.FieldHalfWidth + 2;
                const float south = .001f*(RidgeLayout.SouthY - RidgeLayout.MaxY - RidgeMap.MaxStation) - 2;
                float upper = .001f*((shelfMap==null ? RidgeMap.OldNorth : RidgeLayout.SouthY-shelfMap.Top)
                    + RidgeMap.MaxStation) + 2;
                if (bounds.min.z<upper && bounds.max.z>south && bounds.min.x<edge && bounds.max.x> -edge &&
                    (shelfMap != null || bounds.max.x>76 || bounds.min.x< -76))
                {
                    var collider=surface.gameObject.AddComponent<MeshCollider>();
                    collider.sharedMesh=mesh;
                    landscape.Encapsulate(bounds);
                    ridges.Add((collider,Rect.MinMaxRect(bounds.min.x,bounds.min.z,bounds.max.x,bounds.max.z)));
                }
                else mesh.UploadMeshData(true);
                trees!.Add(tile.Canopy,basin);
                if (shelfMap?.Wilds == true && tile.Stone.Plants != null)
                    trees.Add(tile.Stone,basin,fieldWorks);
                if (tile.Canopy.HasFaces)
                {
                    var canopy = Draw(tile.Name + " canopy", tile.Canopy, fieldTrees);
                    if (north) northTiles.Add(canopy);
                }
            }
        }

        internal static bool SameSurvey(RidgeMap? a, RidgeMap b) =>
            a!=null && a.FreePlacement==b.FreePlacement && a.SameSurvey(b);

        private void Rebind(Transform part,Mesh mesh)
        {
            var filter=part.GetComponent<MeshFilter>();
            var old=filter.sharedMesh;
            filter.sharedMesh=mesh;
            owned.Add(mesh);
            owned.Remove(old);
            Object.Destroy(old);
        }

        // Terrace cuts once depended only on station. V14 also turns the
        // whole feeder and low banks from public survey data. Reports and
        // occupied sites still share a single channel.
        internal static bool RiverChanged(RidgeMap? before,RidgeMap? after) =>
            (before?.Relief==true || after?.Relief==true) && before?.SameSurvey(after)!=true;

        private void BindShelf(RidgeMap? survey)
        {
            var next = survey != null && survey.Extended ? survey : null;
            // The home verges share this batch. Different surveys can have
            // the same station but different shoulders, roads and planting.
            if (next == null ? shelfMap == null : SameSurvey(shelfMap,next)) return;
            // Destroy is deferred until frame end. Retire the previous picking
            // surfaces synchronously, including shared edges on both banks.
            if(dockBank is { } previous)
            {
                // The active surface retires with northTiles below.
                if(previous.filter.sharedMesh!=previous.original)
                {
                    owned.Remove(previous.original);
                    Object.Destroy(previous.original);
                }
                owned.Remove(previous.ground);
                Object.Destroy(previous.ground);
                dockBank=null;
            }
            occupied.Clear();
            foreach (Transform tile in northTiles)
            {
                tile.gameObject.SetActive(false);
                if (tile.TryGetComponent<MeshCollider>(out var collider))
                    ridges.RemoveAll(r => r.surface == collider);
                Mesh mesh = tile.GetComponent<MeshFilter>().sharedMesh;
                owned.Remove(mesh);
                Object.Destroy(mesh);
                Object.Destroy(tile.gameObject);
            }
            northTiles.Clear();
            landscape = new Bounds();
            foreach (var ridge in ridges) landscape.Encapsulate(ridge.surface.sharedMesh.bounds);
            bool shoreChanged = (shelfMap?.Flanks == true || next?.Flanks == true) &&
                (shelfMap?.Flanks != next?.Flanks || shelfMap?.Margin != next?.Margin ||
                 shelfMap?.Station != next?.Station);
            bool riverChanged=RiverChanged(shelfMap,next);
            shelfMap = next;
            if (bankPines != null) Active(bankPines, next == null);
            if (innerPines != null) Active(innerPines, next?.Frontier != true);
            // Free shores extend to the public plain's edges.
            bool openBank = next?.Wilds == true;
            int? station = next?.FreeBanks == true ? next.Station : (int?)null;
            float mouth=next?.Coastal==true ? (next.MainY-next.ShelfTop)*.001f : float.PositiveInfinity;
            bool changeEnd=mouth!=riverEnd;
            bool changeCourse=riverChanged || station.HasValue!=freeBankStation.HasValue;
            if (changeEnd || riverChanged || freeBankStation != station)
            {
                void Retire(Transform? part)
                {
                    if (part == null) return;
                    Active(part,false);
                    var mesh=part.GetComponent<MeshFilter>().sharedMesh;
                    owned.Remove(mesh);
                    Object.Destroy(mesh);
                    Object.Destroy(part.gameObject);
                }
                Retire(wildRavine);
                Retire(wildWindbreaks);
                wildRavine=wildWindbreaks=null;
                freeBankStation=station;
            }
            if (openBank && wildRavine == null)
            {
                var hidden = new ValleyTerrain.Outcrop("Setback",new ValleyMesh(),new ValleyMesh());
                var leaves = new ValleyMesh();
                var cliffs = ValleyTerrain.Cliffs(leaves,true,false,hidden,hidden,next);
                RidgeBanks.Dress(cliffs,leaves,false,next);
                RidgeBanks.Bars(cliffs,leaves,new RiverBanks(),mouth,station.HasValue,next);
                wildRavine = Draw("Surveyed channel",cliffs,fieldStone);
                wildWindbreaks = Draw("Surveyed bank trees",leaves,fieldTrees);
            }
            Active(ravine,!openBank);
            Active(windbreaks,!openBank);
            if (wildRavine != null) Active(wildRavine,openBank);
            if (wildWindbreaks != null) Active(wildWindbreaks,openBank);
            if (changeEnd || changeCourse)
            {
                // Only the original headwater reach is displaced. Restore
                // every mesh when returning to the lobby or a legacy survey.
                if (upperCurrent!=null) Rebind(upperCurrent,RiverBanks.UpperSurface(mouth,station.HasValue,next));
                Rebind(channelBed,RiverBanks.Bottom(true,mouth,next?.Coast,station.HasValue,next).Bake("Channel bed"));
                if (changeEnd && !RiverMirror.Lit) ValleySea.Cut(riverMaterial,next);
                riverEnd=mouth;
            }
            if (changeEnd || shoreChanged)
            {
                var forest=new ValleyMesh();
                ValleyMesh Range(bool mirror) => next?.Coastal==true ?
                    ValleyTerrain.Aprons(true,mouth,next,mirror,mirror ? null : forest,skylineSites) :
                    ValleyTerrain.Aprons(true,reflected:mirror);
                Rebind(distantGround,Range(false).Bake("Approaches"));
                if (reflectedGround!=null) Rebind(reflectedGround,Range(true).Bake("Reflected divide"));
                uplandForest=null;
                if (forest.Plants!=null)
                {
                    uplandForest=new RidgePlanting(fieldTrees,RiverMirror.Landscape,false);
                    uplandForest.Add(forest,basin);
                }
            }
            DrawWatershed(false, true);
            if (next?.Flanks==true)
                foreach (int side in new[]{-1,1})
                {
                    var line=Draw("Upland feeder",ValleyTerrain.UtilityLines(next,side),fieldWorks,false);
                    line.gameObject.layer=RiverMirror.Landscape;
                    northTiles.Add(line);
                }
            if (next == null || !next.Frontier) return;
            if (next.Coast is { } coast)
            {
                var chart=new ValleySea.Chart(next,coast);
                var water=ValleySea.Build(basin,next,riverMaterial,chart);
                northTiles.Add(water);
                owned.Add(water.GetComponent<MeshFilter>().sharedMesh);
                var canopy=new ValleyMesh();
                var (bank,scenery)=ValleyTerrain.Estuary(next,coast,canopy,chart);
                ValleyMesh.WeatherTidalStone(bank);
                var ground=bank.Ground.Bake("Tidal approaches",true);
                owned.Add(ground);
                var visual=bank.Surface.Bake("Tidal approaches and waterline strata");
                owned.Add(visual);
                var shore=Child(visual.name,basin);
                var (filter,collider)=AttachTidalBank(shore.gameObject,ground,visual);
                ConfigureRenderer(shore.gameObject,fieldStone,true);
                northTiles.Add(shore);
                dockBank=(filter,visual,ground,bank.Surface);
                var bounds=ground.bounds;
                landscape.Encapsulate(bounds);
                ridges.Add((collider,Rect.MinMaxRect(bounds.min.x,bounds.min.z,bounds.max.x,bounds.max.z)));
                if(bank.Ground.Plants!=null) northTrees!.Add(bank.Ground,basin,fieldWorks);
                if(bank.Surface.Plants!=null) northTrees!.Add(bank.Surface,basin,fieldWorks);
                foreach (var tile in scenery)
                {
                    northTiles.Add(Draw(tile.Name,tile.Geometry,fieldStone,tile.Shadows));
                    if(tile.Geometry.Plants!=null) northTrees!.Add(tile.Geometry,basin,fieldWorks);
                }
                northTrees!.Add(canopy,basin);
                return;
            }
            northTiles.Add(Draw("Upper river divide",ValleyTerrain.Headwaters(next.Wilds),fieldStone,false));
            if (next.Wilds) return;
            for (int bank = 0; bank < RidgeMap.Banks; bank++)
            {
                var cut = ValleyTerrain.UpperCuts(next,bank);
                if (cut.Stone.HasFaces) northTiles.Add(Draw(cut.Name,cut.Stone,fieldStone));
                northTrees!.Add(cut.Canopy,basin);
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
        // triangle to win the pick. Only the closed v14 feeder can use its
        // water plane. Protect both surveyed landing levels on oblique rays.
        internal static float GroundLimit(Ray ray,RidgeMap? map,float mouth)
        {
            float distance=-ray.origin.y/Mathf.Min(ray.direction.y,-.001f);
            if(map==null || ray.direction.y>=-.001f || !map.Coastal && !map.Relief) return distance;
            float plane=(ValleyFall.Water-ray.origin.y)/ray.direction.y;
            if(plane<0) return distance;
            var point=RayPoint(ray,plane);
            var level=RayPoint(ray,distance);
            if(map.Coast is { } coast)
            {
                // A ray through a negative dry return can enter the chart
                // at grade zero, then cross the inland seam before reaching
                // water. Keep that bank in range for the collider below.
                bool Chart(Vector3 p)=>OnSeaChart(coast,
                    RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                    map.MainY-Mathf.RoundToInt(p.z*1000));
                if(distance<0 || level.z>=mouth || Chart(point) || map.Relief && Chart(level)) return plane;
            }
            if(!map.Relief) return distance;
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
            // One grazing key serves the terraces, mill and river. The valley
            // sky shares its world bearing and elevation with all receivers.
            Vector3 direction = wideRiver ? new Vector3(.0177f, .2849f, .9584f) : SunDirection;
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
            light.shadowBias = .047f;
            light.shadowNormalBias = .19f;
            light.shadowNearPlane = .15f;
            // URP otherwise replaces both biases with the pipeline defaults.
            // The low Ridge sun magnifies normal offset at ground contacts.
            if (wideRiver) light.GetUniversalAdditionalLightData().usePipelineSettings = false;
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
        private Texture2D? roadMask, parcels, soil, bankFloor;
        private RenderTexture? parcelTint, parcelRelief;
        private bool speculate=true;
        private ValleyResidency residency;
        internal void Budget(RidgeWorkload workload)
        {
            speculate=workload.Speculate;
            bool retired=ValleyResidency.Retire(workload.Reclaim,workload.Trim,pavement,fieldStone,
                ref parcels,ref soil,owned);
#if CROSSING_DIAGNOSTICS
            residency.Record(workload.Reclaim,fieldStone,rock,parcels,soil,retired);
#endif
            if (retired) return;
            if (!workload.Trim || workload.Reclaim<RidgeWorkload.Stage.Distant) return;
            // Only retired lots. The seat's standing flags, matrices and
            // replanting data survive and drawing resumes on the next report.
            for (int i=0;i<forkTrees.Length;i++)
                if (!standing[i] && forkTrees[i]?.RetireDrawCache()==true) break;
            if (workload.Reclaim<RidgeWorkload.Stage.Uploads) return;
            if (workload.DropUpload(roadMask) || workload.DropUpload(parcels)) return;
            workload.DropUpload(soil);
        }

        // Project public route segments into the existing wet pavement shader,
        // using the same texture upload as RidgeVerge. The mask stores metres
        // from a centre line. It never supplies collision or movement rules.
        private void RoadMask(RidgeMap layout)
        {
            // Two texels per metre on every board. Keep the same pixel
            // centres south of the shelf, including on a legacy re-load.
            const int width=1024, south=128, border=16;
            // Only the road mask reaches the coastal seams. Resizing the
            // inland fields would shift their lower-resolution mip levels.
            int parcelHeight=layout.Extended ? south+(layout.NorthEnd+RidgeMap.MaxStation)/500+border : 320;
            int height=parcelHeight+(layout.Coastal ? RidgeCoast.Apron/500 : 0);
            var pixels=new byte[width*height];
            Array.Fill(pixels,(byte)255);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
                foreach(var r in layout.Roads(bank))
                {
                    Vector2 Map(int x,int y)=>new Vector2((x-RidgeLayout.OriginX)*.002f+(width-1)*.5f,
                        (layout.MainY-y)*.002f+(south-.5f));
                    var a=Map(r.X,r.Y); var b=Map(r.U,r.V);
                    var delta=b-a;
                    float inverse=1/Mathf.Max(.000001f,delta.sqrMagnitude);
                    int fromX=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.x,b.x))-16);
                    int toX=Mathf.Min(width-1,Mathf.CeilToInt(Mathf.Max(a.x,b.x))+16);
                    int fromY=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.y,b.y))-16);
                    int toY=Mathf.Min(height-1,Mathf.CeilToInt(Mathf.Max(a.y,b.y))+16);
                    for(int y=fromY;y<=toY;y++)
                    for(int x=fromX;x<=toX;x++)
                    {
                        Vector2 d=new Vector2(x,y)-a;
                        d-=delta*Mathf.Clamp01(Vector2.Dot(d,delta)*inverse);
                        int value=Mathf.RoundToInt(d.magnitude*(255f/16));
                        int i=x+width*y;
                        if(value<pixels[i]) pixels[i]=(byte)value;
                    }
                }
            RidgeWorkload.PrepareWrite(ref roadMask,owned);
            if(roadMask==null)
            {
                roadMask=new Texture2D(width,height,TextureFormat.R8,false,true)
                {
                    name="Public service roads",wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear
                };
                owned.Add(roadMask);
            }
            else if (roadMask.height != height) roadMask.Reinitialize(width, height);
            roadMask.SetPixelData(pixels,0);
            roadMask.Apply(false,false);
            fieldStone.SetTexture("_RouteMap",roadMask);
            fieldStone.SetVector("_RouteExtent",new Vector4(width*.5f,height*.5f,width*.25f,south*.5f));
            if (layout.Wilds)
            {
                RidgeWorkload.PrepareWrite(ref parcels,owned);
                RidgeWorkload.PrepareWrite(ref soil,owned);
            }
            var habitat=ValleyTerrain.BindParcels(layout,pixels,width,parcelHeight,south,
                fieldStone,ref parcels,ref soil,owned);
            ValleyTerrain.BindBankFloor(layout,fieldStone,ref bankFloor,owned);
            BindBankLitter(layout,fieldStone,fieldWorks,fieldTrees);
            // The instanced shoulders sample the neutral road and soil maps.
            // Never read a report, a harvest amount, or a chosen start here.
            if (layout.Extended && northTrees != null)
                northTrees.Add(ValleyTerrain.Verges(layout,pixels,width,south,habitat),basin);
            // Legacy surveys retain their original soil and farm surfaces.
            // The crop texture is visual only. Roads and traversability stay independent.
            if (layout.Wilds) fieldStone.SetTexture("_Canopy",Load<Texture2D>("Canopy"));
            fieldStone.SetFloat("_CanopyMix",layout.Wilds ? 1f : 0f);
            // Only a fixed survey assigns bearing rings and a haul street.
            // The free terrain never records a player's position or intent.
            bool fixedBays=layout.Extended && !layout.FreePlacement;
            fieldStone.SetVector("_ShelfBays",fixedBays ? new Vector4(
                RidgeMap.BayInner, RidgeMap.BayOuter, layout.Spine-layout.Station, RidgeMap.BayWidth*.5f)*.001f
                : Vector4.zero);
            fieldStone.SetVector("_ShelfLanes",fixedBays ? new Vector4(
                RidgeMap.SpinalWidth*.5f, RidgeMap.Street-layout.Station, RidgeMap.StreetWidth*.5f, layout.GateRadius(1))*.001f
                : Vector4.zero);
        }

        private void BindStreets(RidgeMap layout)
        {
            // Repeated POV swaps must not stack the same verge instances.
            if (SameSurvey(pavement,layout)) return;
            pavement = layout;
            // XY joins the distant divide. ZW is the playable ground's
            // actual junction with the two tidal slopes on this survey.
            fieldStone.SetVector("_LandscapeRim",new Vector4(ValleyTerrain.EstuaryFlank*.001f,
                -ValleyTerrain.DivideReach,layout.Flanks ? layout.LandMargin*.001f : 0,
                layout.Flanks ? (layout.MainY-layout.ShelfTop)*.001f : 0));
            if(publicWorks!=null)
            {
                var retiring=publicWorks;
                shopLights.RemoveAll(item=>!item.lamp || item.lamp.transform.IsChildOf(retiring));
                publicWorks.gameObject.SetActive(false);
                RidgeSceneClock.Release(publicWorks);
                Object.Destroy(publicWorks.gameObject);
                publicWorks=null;
            }
            if(layout.WorkyardCount!=0)
            {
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
            }
            fieldStone.SetFloat("_BypassZ", layout.BypassZ);
            RoadMask(layout);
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
            ComposeParcels(layout);
        }

        // Project the actual public terrain triangles into the survey in XZ.
        // Their interpolated route distances, cuts and shelf tags remain the
        // authority. The named pass omits observation, lighting and weather.
        // SameSurvey above keeps this off the frame and perspective paths.
        private void ComposeParcels(RidgeMap layout)
        {
            // Under pressure avoid speculative distant survey bakes.
            var mode=residency.Select(ValleyComposite.Select(Environment.GetCommandLineArgs(),
                SystemInfo.copyTextureSupport),layout.Wilds,speculate);
            ValleyComposite.Compose(mode,layout,fieldStone,parcels,soil,ridges,owned,ref parcelTint,ref parcelRelief);
        }

        // A visual replacement is local to the surveyed lot. Preserve its
        // seat's standing state and work progress, including under fog.
        internal bool RedressGrove(int id,int variant)
        {
            if (chart==null || !RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(chart,id)) return false;
            var wood=new ValleyMesh();
            var group=RidgePlanting.StandingGrove(fieldTrees,chart);
            group.Add(ValleyTerrain.Woodlot(chart.Survey,RidgeFeature.Bank(id),
                RidgeFeature.GroveIndex(id),wood,variant),basin);
            group.Add(wood,basin,fieldWorks);
            group.Damage(forkTrees[id]?.Loss ?? 0);
            forkTrees[id]=group;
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
                    Object.Destroy(ward);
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

        internal void BindSurvey(DuelView? state)
        {
            if(state==null) SetWardDrives(default,default);
            // WithPassages shares the original public survey. A reversible
            // lane change must not rebuild all rock, tree and home batches.
            if (state != null && chart != state.Layout && SameSurvey(chart,state.Layout))
                chart = state.Layout;
            if (state==null || chart!=state.Layout || chartSeat!=state.Seat || !SameDistricts(state))
            {
                if (chart==null && state==null) return;
                foreach (var item in forks)
                {
                    item.gameObject.SetActive(false);
                    var mesh=item.GetComponent<MeshFilter>().sharedMesh;
                    owned.Remove(mesh);
                    Object.Destroy(mesh);
                    Object.Destroy(item.gameObject);
                }
                forks.Clear();
                for(int k=0;k<features.Length;k++)
                {
                    if(features[k]!=null && RidgeFeature.Relay(k))
                    {
                        features[k]!.gameObject.SetActive(false);
                        Object.Destroy(features[k]!.gameObject);
                    }
                    features[k]=null;
                    forkTrees[k]=null;
                    standing[k]=false;
                }
                ClearWards();
                chart=state?.Layout;
                // The placement mode is match data. Preserve it on the public
                // terrain copy without importing any seat's footing or crew.
                var publicMap=chart?.Survey;
                if (chart?.FreePlacement==true)
                    publicMap=chart.Survey.WithSites(Array.Empty<RidgeSite>());
                // Legacy games can return to the same hillside in the lobby.
                if(state==null && shelfMap==null) northTrees?.ClearOccupied();
                BindShelf(publicMap);
                if (chart==null || state==null || publicMap==null) { BindStreets(RidgeMap.Reference);return; }
                chartSeat=state.Seat;
                chartPaired=state.Paired;
                chartParticipants=state.Participants.ToArray();
                if (homes.Length!=state.SeatCount)
                {
                    homes=new GameObject?[state.SeatCount];
                    wardSites=new (int,int)[state.SeatCount];
                }
                BindStreets(publicMap);

                for (int side=0;side<RidgeMap.Banks;side++)
                {
                    // The forest is the removable obstacle, including trunks,
                    // small trees and ground growth. No static rock is left
                    // behind, even for a previously unseen change of report.
                    if (chart.Wilds)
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
                    if (chart.WorldScale)
                        RidgeBuildingFit.Signal(post,faction,fieldWorks,chart.Scale);
                    else
                    {
                        RidgeKit.Place(post,faction==Side.FarShore?"WatchTowerFS":"WatchTowerCU",Vector3.zero,fieldWorks);
                        RidgeKit.Place(post,"QuayReel",new Vector3(1.23f,.51f,0),fieldWorks);
                    }
                    features[RidgeFeature.Service(side)]=post;
                }
            }
            // A survey entered under pressure can remain unchanged for an
            // entire match. Restore its deferred distant pair once, after
            // resolving any same-frame survey switch.
            if (speculate && residency.Deferred && pavement!=null) ComposeParcels(pavement);
            BindHomes(state);
            if(drivesReady) PresentWardDrives();
            Span<float> cutting=stackalloc float[RidgeFeature.Limit];
            cutting.Clear();
            northTrees?.Occupied(state,cutting,westDrive,eastDrive,driveEnds,driveBends);
            for(int i=0;i<features.Length;i++)
            {
                bool show=i>=state.Features.Length || state.Features[i].Health>0;
                standing[i]=show;
                if (RidgeFeature.IsGrove(i) && forkTrees[i] is RidgePlanting lot)
                {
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
                    Object.Destroy(ward);
                    ward=null;
                }
                if(ward==null)
                {
                    wardSites[seat]=site;
                    int bank=state.BankOf(seat);
                    Vector3 entry=new Vector3((bank==0?-1:1)*ValleyTerrain.WardBank(state.Layout),
                        ValleyTerrain.WardHeight(state.Layout,bank,site.Y),(state.Layout.MainY-site.Y)*.001f);
                    homes[seat]=RidgeSettlements.HomeWard(basin,fieldWorks,fieldTrees,
                        state.FactionOf(seat),bank,entry,state.Layout.Survey);
                }
                else if(!ward.activeSelf) ward.SetActive(true);
            }
        }

        // The initial reflection is permanent. Keep the survey unmarked
        // for that draw, then update the two private approaches together.
        internal void PresentWardDrives(bool visible=true)
        {
            drivesReady=visible;
            // The shader has one approach per bank. Only paired matches
            // assign one ward to each. Clear both masks on every other cut.
            if(visible && chartPaired && chart?.Wilds==true && !chart.Flanks)
            {
                var west=RidgeSettlements.Drives(homes[0],out var left,out var westTurn);
                var east=RidgeSettlements.Drives(homes[1],out var right,out var eastTurn);
                SetWardDrives(west,east,new Vector4(left.x,left.y,right.x,right.y),
                    new Vector4(westTurn.x,westTurn.y,eastTurn.x,eastTurn.y));
            }
            else SetWardDrives(default,default);
        }

        private void SetWardDrives(Vector4 west,Vector4 east,Vector4 ends=default,Vector4 bends=default)
        {
            if(!westDrive.Equals(west)) fieldStone.SetVector("_WardDriveWest",west);
            if(!eastDrive.Equals(east)) fieldStone.SetVector("_WardDriveEast",east);
            if(!driveEnds.Equals(ends)) fieldStone.SetVector("_WardDriveEnds",ends);
            if(!driveBends.Equals(bends)) fieldStone.SetVector("_WardDriveBends",bends);
            westDrive=west;
            eastDrive=east;
            driveEnds=ends;
            driveBends=bends;
        }

        internal void FrameShops(RidgePlanting.Submissions plants,float seconds,float foliage,RidgeShroud.Ground masked)
        {
            foreach (var home in homes) RidgeSettlements.DrawHome(home,plants,seconds);
            for(int i=0;i<forkTrees.Length;i++) if(standing[i]) plants.Add(forkTrees[i]);
            plants.Add(planting);
            waterfront?.DrawBanks(plants,masked);
            plants.AddGround(northTrees);
            plants.Add(uplandForest,foliage);
            SetShopShadows(shopLights,basin.InverseTransformPoint(plants.Eye));
        }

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

        // The shared materials survive a change of survey. A return to a
        // legacy bank must clear the floor and both sources of rigid bark.
        internal static void BindBankLitter(RidgeMap layout,Material ground,Material wood,Material trees)
        {
            // Physical spans of Forest Leaves 02 and Brown Mud Rocks 01 in metres.
            const float repeat=3.001f, ballast=1.300f;
            bool bank=ValleyTerrain.BankSurface(layout);
            var response=bank ? Load<Texture2D>("BankLitterResponse") : null;
            void Register(Material surface)
            {
                surface.SetFloat("_LitterMetres",bank ? repeat : 0);
                surface.SetTexture("_LitterResponse",response);
            }
            ground.SetTexture("_Litter",bank ? Load<Texture2D>("BankLitter") : null);
            ground.SetFloat("_BallastMetres",bank ? ballast : 0);
            ground.SetTexture("_Ballast",bank ? Load<Texture2D>("BankBallast") : null);
            ground.SetTexture("_BallastResponse",bank ? Load<Texture2D>("BankBallastResponse") : null);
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
            collider.sharedMesh=ground;
            var filter=owner.AddComponent<MeshFilter>();
            filter.sharedMesh=visual;
            return (filter,collider);
        }

        private Transform Draw(string label, ValleyMesh builder, Material material, bool shadows = true)
            => Draw(label, builder.Bake(label), material, shadows);

        private Transform Draw(string label, Mesh mesh, Material material, bool shadows)
        {
            var child = Child(label, basin);
            owned.Add(mesh);
            child.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            ConfigureRenderer(child.gameObject,material,shadows);
            return child;
        }

        private static void ConfigureRenderer(GameObject owner,Material material,bool shadows)
        {
            var renderer = owner.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        public void Dispose()
        {
            SetWardDrives(default,default);
            shelter?.Dispose();
            waves.Dispose();
            ValleyComposite.Release(fieldStone,parcelTint,parcelRelief);
            if (RenderSettings.sun == sun) RenderSettings.sun = priorSun;
            if (RenderSettings.skybox == sky)
            {
                RenderSettings.skybox = priorSky;
                RenderSettings.ambientMode = priorAmbient;
                RenderSettings.defaultReflectionMode = priorMode;
                RenderSettings.customReflectionTexture = priorCube;
            }
            if (publicWorks!=null) publicWorks.gameObject.SetActive(false);
            shopLights.Clear();
            if (basin) Object.Destroy(basin.gameObject);
            foreach (Object asset in owned) Object.Destroy(asset);
            owned.Clear();
        }
    }
}
