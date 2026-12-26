#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Ore faces belong to the survey. A foundation, its fittings and even
    // its bearing plate exist only for an authorized live building contact.
    internal sealed partial class RidgeIndustry : IDisposable
    {
        internal const float PadHeight = RidgeBatteryDatum.PadHeight, SiteHeight = .60f;
        internal const float SiteRadius = RidgeLayout.PadHalfX * .001f;
        internal const float WetRadius = 4.25f; // MarineOre crowns around a surveyed shoal
        private const float Roof = RidgeBuildingFit.Roof;
        private const int Batches = 3;
        private readonly Transform root;
        private readonly Material works, foliage;
        private readonly Mesh slab;
        private readonly RidgeFootingCuts cuts;
        private readonly RidgeBuildingCabin lifts = new();
        private readonly RidgeField ground;
        private RidgeMap? survey;
        private const int DryLimit = RidgeLayout.MaxSites - RidgeCoast.ShoalCount;
        private readonly Transform[] trays = new Transform[DryLimit];
        private readonly Transform[,] loads = new Transform[DryLimit, Batches];
        private const int Capacity = RidgeCapacity.Render.SiteCapacity;
        private Dictionary<int, Building> buildings = new(Capacity), next = new(Capacity);
        private readonly List<Building> idle = new(Capacity);
        private bool fog;
        private int tick = -1;
        private DuelView? perspective;

        internal static float Height(Hull kind) => kind == Hull.Base ? 2.35f : 1.82f;
        internal static float Radius(Hull kind) => kind == Hull.Tower ? RidgeLayout.TowerHalf * .001f : SiteRadius;
        internal static float Height(DuelView view, Contact u) => u.WorldScale
            ? .5f * view.Layout.Scale.For(view.FactionOf(u.Seat),u.Kind).HeightM
            : Height(u.Kind);
        internal static float Radius(DuelView view, Contact u)
        {
            if (!u.WorldScale) return Radius(u.Kind);
            var size = view.Layout.Scale.For(view.FactionOf(u.Seat),u.Kind);
            return .5f * Mathf.Max(size.WidthM,size.DepthM);
        }

        // Reference ground for the kit, picking, effects and labels. Keep
        // the sill over the actual centre grade and extend the skirt downhill.
        // Historical lots instead raised the whole site over their high lip.
        internal static Vector3 Bearing(DuelView view, Contact u, Vector3 surface, out float depth)
        {
            var map=view.Layout;
            depth = PlateDepth;
            if (u.WorldScale && !RidgeStats.Mobile(u.Kind))
            {
                // Blueprint and landing contacts can be local constructions.
                // Their footing still belongs to the presented survey.
                var footing = new RidgeSite(true,u.Id,u.Seat,u.Kind,u.X,u.Y,u.Heading,map.Scale,bank:view.BankOf(u.Seat)).Foundation(map);
                surface.y = footing.Floor * .001f;
                depth = Mathf.Max(depth, PadHeight + footing.Fill * .001f + .025f);
                return surface;
            }
            if (!map.FreePlacement || RidgeStats.Mobile(u.Kind)) return surface;
            var grade = new RidgeSite(u,bank:view.BankOf(u.Seat)).Grade(map);
            float top = Mathf.Max(surface.y + PadHeight, grade.High * .001f + .02f);
            depth = Mathf.Max(depth, top - grade.Low * .001f + .025f);
            surface.y = top - PadHeight;
            return surface;
        }

        internal const float PlateDepth = .30f;

        // Only a disclosed, commissioned weapon may supply a firing socket.
        internal Vector3? Muzzle(Contact unit, long serial, Vector3 aim)
        {
            if (!buildings.TryGetValue(unit.Id,out var site) || !unit.SameSighting(site.Observed))
                return null;
            var point = site.Muzzle(serial,aim);
            if (point.HasValue && pickKits.TryGetValue(site,out var kit)) kit.Invalidate();
            return point;
        }

        // Read the mounted kit's upper face, including the current tilt and
        // grade. Native levels share the same attachment and outer envelope.
        private static Vector3 Crown(Transform kit,bool reel=false)
        {
            // The shared reel has a valley between its tall end plates.
            // The foreground flange carries this vertex at both levels.
            if (reel) return kit.TransformPoint(new Vector3(0,.51f,-.424f));
            var mesh=kit.GetComponentInChildren<MeshFilter>(true);
            var bounds=mesh.sharedMesh.bounds;
            return mesh.transform.TransformPoint(bounds.center+Vector3.up*bounds.extents.y);
        }

        internal Vector3? OrePoint(int node,Vector3 from)
        {
            if ((uint)node>=trays.Length) return null;
            Transform? nearest=null;
            float range=float.PositiveInfinity;
            for (int i=0;i<Batches;i++)
            {
                var load=loads[node,i];
                if (!load.gameObject.activeInHierarchy) continue;
                float d=(load.position-from).sqrMagnitude;
                if (d>=range) continue;
                nearest=load;
                range=d;
            }
            // Pickup marks the lifting height over the centre of the batch.
            // The highest shared alloy chip and the rim of the rare sample
            // are off-axis, at these local offsets on all three native levels.
            if (nearest==null || survey==null) return null;
            var pickup=nearest.Find("Pickup");
            if (pickup==null) return null;
            return pickup.TransformPoint(RidgeLayout.IsRare(survey.Site(node).Type)
                ? new Vector3(-.309f,-.035f,-.08f) : new Vector3(-.09157f,0,.02639f));
        }

        internal Vector3? CablePoint(DuelView view,int id)
        {
            if (wreckReport!=view) return null;
            int slot=0;
            foreach (var w in view.Wrecks)
            {
                if (w.Amount<=0 && !w.Reusable) continue;
                if (w.Id==id) return slot<visibleWrecks ? remains[slot]?.Cable : null;
                slot++;
            }
            return null;
        }

        internal Vector3? WorkPoint(Contact unit,bool network) =>
            buildings.TryGetValue(unit.Id,out var site) && unit.SameSighting(site.Observed)
                ? site.WorkPoint(network) : null;

        private static Transform Child(Transform parent, string label)
        {
            // The main and water cameras see layer 8. Static probe bakes do not.
            var item = new GameObject(label) { layer = 8 };
            item.transform.SetParent(parent, false);
            return item.transform;
        }

        private static void Show(Transform item, bool active)
        {
            if (item.gameObject.activeSelf != active) item.gameObject.SetActive(active);
        }

        internal RidgeIndustry(Transform parent, RidgeField field, Material foliage)
        {
            ground = field;
            this.foliage = foliage;
            root = Child(parent, "Ridge | service yards");
            Show(root, false);
            works = Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");
            cuts = new RidgeFootingCuts(root,field.Valley,works);

            // One site join. Valley's wet paving needs its paint byte and edge UVs.
            // Size instances to the navigation footprints without scaling any kit.
            var plate = new ValleyMesh();
            plate.Housing(Vector3.down * (PlateDepth * .5f),
                new Vector3(SiteRadius * 2, PlateDepth, RidgeLayout.PadHalfZ * .002f),
                RidgeFootingCuts.Corner, RidgeFootingCuts.Bevel, 0x027a7f80);
            slab = plate.Bake("Ridge | shared loading slab");
            // Wet seams use the shipping view. Across every survey shape
            // only the preceding dry slots can ever require a loading pad.
            for (int i = 0; i < trays.Length; i++)
            {
                var site = RidgeMap.Reference.Site(RidgeMap.ReserveBase(i));
                var face = Pad(field.Ground(site.X, site.Y), "Assay face " + i,
                    RidgeLayout.PadHalfX, RidgeLayout.NodeHalfZ, out _);
                // The open ends face the five pickup lanes. Home ore loads north,
                // the two exposed deposits load south toward the upper crossing.
                trays[i] = Child(face, "Assay skids");
                if (site.Type == 0) trays[i].localRotation = Quaternion.Euler(0, 180, 0);
                bool rare = RidgeLayout.IsRare(site.Type);
                for (int j = 0; j < Batches; j++)
                    Assay(trays[i], Vector3.right * ((j - 1) * 1.75f), rare, out loads[i, j]);
            }
        }

        // A public survey fixes the arrangement once. Change the fill, never
        // the tray pitch, the order of depletion or the pickup's local frame.
        private void ArrangeLoads(int site, bool rare, System.Random draw)
        {
            int first = draw.Next(Batches), step = draw.Next(1, Batches), facing = draw.Next(4);
            for (int j = 0; j < Batches; j++)
            {
                int shape = (first + j * step) % Batches;
                int turn = (facing + j) % 4;
                float twist = (float)draw.NextDouble() * 2 - 1;
                float yaw = 3 * twist;
                var offset = Vector3.zero;
                var load = loads[site, j];
                if (rare)
                {
                    // Sealed canisters stay round and upright on the floor.
                    offset.z = (shape - 1) * .05f;
                }
                else
                {
                    // One displaced crest retains the full loading height.
                    // The spread mound and low bank expose different margins.
                    float width = 1, depth = 1, height = 1;
                    float side = draw.Next(2) == 0 ? -1 : 1;
                    if (shape == 0)
                    {
                        width = .84f;
                        depth = .95f;
                        offset.x = side * .085f;
                    }
                    else if (shape == 1)
                    {
                        height = .80f + .045f * twist;
                        yaw = twist;
                    }
                    else
                    {
                        width = .96f;
                        depth = .76f;
                        height = .58f + .05f * twist;
                        offset.z = side * .13f;
                    }
                    // A quarter-turn puts the heap's long axis across the rails.
                    load.localScale = (turn & 1) == 0 ? new Vector3(width, height, depth)
                        : new Vector3(1.075f * depth, height, .91f * width);
                }
                load.SetLocalPositionAndRotation(offset, Quaternion.Euler(0, 90 * turn + yaw, 0));
            }
        }

        private static Transform AssayFloor(Transform tray) =>
            tray.Find("Load") ?? throw new InvalidOperationException("Missing assay floor");

        private Transform Assay(Transform parent, Vector3 offset, bool rare, out Transform load)
        {
            var tray = RidgeKit.Place(parent, "AssayTray", offset, works);
            load = RidgeKit.Place(AssayFloor(tray), rare ? "AssayRare" : "AssayAlloy", Vector3.zero, works);
            return tray;
        }

        private Transform Pad(Vector3 ground, string label, int halfX, int halfZ, out Transform basePlate)
        {
            var site = Child(root, label);
            site.localPosition = ground + Vector3.up * PadHeight;
            basePlate = BearingPlate(site,halfX,halfZ);
            return site;
        }

        // The same slab and wet paving join every field kit to the terrain.
        internal Transform BearingPlate(Transform site, int halfX, int halfZ)
        {
            var basePlate = Child(site, "Bearing plate");
            basePlate.localScale = new Vector3((float)halfX / RidgeLayout.PadHalfX, 1,
                                               (float)halfZ / RidgeLayout.PadHalfZ);
            basePlate.gameObject.AddComponent<MeshFilter>().sharedMesh = slab;
            basePlate.gameObject.AddComponent<MeshRenderer>().sharedMaterial = works;
            return basePlate;
        }

        private Building Acquire(Contact contact, Side faction,int bank)
        {
            // Keep each bank’s native kit, LOD groups and rest bearing together.
            for (int i = idle.Count - 1; i >= 0; i--)
            {
                var candidate = idle[i];
                if (candidate.Seat != contact.Seat || candidate.Bank!=bank || candidate.Faction != faction || candidate.Kind != contact.Kind ||
                    candidate.WorldScale != contact.WorldScale)
                    continue;
                idle.RemoveAt(i);
                return candidate;
            }
            return Create(contact,faction,lifts.Scale,bank);
        }

        private Building Create(Contact contact,Side faction,RidgeScaleSnapshot scale,int bank)
        {
            var shape = new RidgeSite(contact,bank:bank);
            var plate = Pad(Vector3.zero, "Foundation", shape.LocalHalfX, shape.LocalHalfY, out var skirt);
            try { return new Building(plate, skirt, faction, contact, works, foliage, lifts, scale, bank); }
            catch
            {
                Show(plate,false);
                lifts.Release(plate);
                Object.Destroy(plate.gameObject);
                throw;
            }
        }

        // A physical replacement comes with a fresh report. Retire every
        // pooled footprint before the next acquisition. Cosmetic replacements
        // stage only changed weapons against the current authorized contacts.
        internal void Replace(RidgeScaleSnapshot scale,DuelView? view)
        {
            var old = lifts.Scale;
            bool physical = old.PhysicalRevision != scale.PhysicalRevision;
            var staged = new Dictionary<int,Building>();
            try
            {
                if (!physical && view != null)
                    foreach (var unit in view.Contacts)
                    {
                        if (!buildings.TryGetValue(unit.Id,out var prior) || prior.Matches(scale)) continue;
                        var current = Create(unit,view.FactionOf(unit.Seat),scale,view.BankOf(unit.Seat));
                        staged.Add(unit.Id,current);
                        current.Resume(prior,unit,view,ground);
                    }
                lifts.Replace(scale);
            }
            catch
            {
                foreach (var item in staged.Values) item.Remove();
                throw;
            }
            // A lift refresh replaces sharedMesh in place. PickKit captures
            // that pointer once, so discard both the binding and retired BVHs.
            if (physical || !old.Component("Lift-public/entrance").Equals(scale.Component("Lift-public/entrance")))
            {
                foreach (var item in buildings.Values) pickKits.Remove(item);
                foreach (var item in idle) pickKits.Remove(item);
                pickMeshes.Clear();
            }
            if (physical || view == null)
            {
                foreach (var item in buildings.Values) item.Remove();
                buildings.Clear();
                ClearWrecks();
                survey = null;
            }
            foreach (var (id,item) in staged)
            {
                buildings[id].Remove();
                buildings[id] = item;
            }
            for (int i=idle.Count-1;i>=0;i--)
                if (physical || !idle[i].Matches(scale))
                {
                    idle[i].Remove();
                    idle.RemoveAt(i);
                }
        }

        private void RetireMissing()
        {
            foreach (var old in buildings.Values)
            {
                old.Hide();
                if (idle.Count < Capacity) idle.Add(old);
                else old.Remove();
            }
            buildings.Clear();
        }

        internal void CollectLights(RidgeField.ObserverLights lights)
        {
            foreach(var site in buildings.Values) lights.Add(site.loadingLight);
        }

        internal void Present(DuelView? view,RidgeMotion.ReportGroups groups)
        {
            cuts.Present(view);
            // A new match may reuse every numerical id from the previous one.
            if (perspective!=null && (view == null || view.Map != Arena.Ridge ||
                !RidgeSelection.SamePerspective(perspective,view) || view.Tick < tick ||
                view.Config.Fog != fog || survey != view.Layout.Survey))
            {
                Show(root, false);
                ClearWrecks();
                RetireMissing();
                perspective=null;
                tick = -1;
            }
            if (view == null || view.Map != Arena.Ridge)
                return;
            if (!ReferenceEquals(survey,view.Layout.Survey))
            {
                ClearWrecks();
                survey = view.Layout.Survey;
                var arrangement = new System.Random(survey.Fingerprint);
                for (int i = 0; i < trays.Length; i++)
                {
                    bool supported=i<survey.DrySites;
                    Show(trays[i].parent,supported);
                    if(!supported) continue;
                    var p = survey.Site(i);
                    ArrangeLoads(i, RidgeLayout.IsRare(p.Type), arrangement);
                    // The three ore trays, their working sockets and slab share
                    // this frame. Reset it when switching to an older replay.
                    var fit = survey.WorldScale ? RidgeKit.Factor(survey.Scale.DryOre(p.Type)) : Vector3.one;
                    trays[i].parent.localScale = fit;
                    trays[i].parent.localPosition = ground.Ground(p.X,p.Y) + Vector3.up * (PadHeight * fit.y);
                }
            }
            perspective = view;
            tick = view.Tick;
            fog = view.Config.Fog;
            PresentWrecks(view);

            // Layout.Structures can contain remembered enemy locations.
            // Only today's contacts can create a renderer, lamp or shadow.
            foreach (var u in groups.Industry)
            {
                if (buildings.TryGetValue(u.Id, out var building) && building.Seat==u.Seat && building.Kind==u.Kind &&
                    building.Faction==view.FactionOf(u.Seat) && building.Bank==view.BankOf(u.Seat))
                    buildings.Remove(u.Id);
                else
                    building = Acquire(u,view.FactionOf(u.Seat),view.BankOf(u.Seat));
                building.Present(u, view, ground);
                next.Add(u.Id, building);
            }
            RetireMissing();
            (buildings, next) = (next, buildings);

            for (int i = 0; i < view.Layout.DrySites; i++)
            {
                int left = RidgeSelection.KnownNode(view,i) && view.Observed(i) ? view.Remaining[i] : -1;
                // Unknown leaves a neutral slab. Only an observed exhausted
                // deposit shows all three empty trays.
                Show(trays[i], left >= 0);
                if (left < 0) continue;
                int full = view.Layout.Deposit(view.Config,i);
                for (int j = 0; j < Batches; j++)
                    Show(loads[i, j], left > 0 && (long)left * Batches > (long)full * j);
            }
            Show(root, true);
        }

        internal Vector3? DamagePoint(Contact target) =>
            buildings.TryGetValue(target.Id,out var site) && target.SameSighting(site.Observed)
                ? site.DamagePoint : null;

        private sealed partial class Building
        {
            // FreightRack's authored origin is below the feet. These same
            // mounts serve the ground rack and the commissioned roof rig.
            private const float RackFeet = RidgeBuildingFit.RackFeet, RackTop = RidgeBuildingFit.RackTop;
            internal readonly Side Faction;
            internal readonly Hull Kind;
            internal readonly int Seat, Bank;
            internal readonly bool WorldScale;
            private readonly Transform plate, skirt, site, delivery, frame, fittings;
            internal Transform PickRoot => plate;
            private readonly RidgeCondition condition;
            internal Vector3 DamagePoint => condition.Point;
            private readonly Transform? head, muzzle;
            private readonly Transform? fieldRack, payOut, receiver, cases, lid;
            private readonly Transform? sampleTray, alloySample, rareSample;
            internal readonly Light? loadingLight;
            private readonly Quaternion rest;
            internal Contact? Observed { get; private set; }
            private int x, y, heading, buildTime;
            private long lastShot;

            private readonly RidgeBuildingCabin cabins;

            internal bool Matches(RidgeScaleSnapshot scale) => battery == null ||
                fit.Scale.Component(fit.Size.Key + "/gun").Equals(scale.Component(fit.Size.Key + "/gun"));

            internal void Resume(Building old, Contact u, DuelView view, RidgeField field)
            {
                Present(u,view,field);
                if (!u.SameSighting(old.Observed)) return;
                carKnown = old.carKnown;
                liftSeconds = old.liftSeconds;
                lastClock = old.lastClock;
                lastRepair = old.lastRepair;
                repairStart = old.repairStart;
                if (u.BuildTicks == 0)
                {
                    Operate(u,view,field.UnitTime);
                    if (old.battery != null) battery?.Resume(old.battery);
                }
            }

            internal Building(Transform pad, Transform skirt, Side side, Contact u, Material works,
                Material foliage, RidgeBuildingCabin lifts, RidgeScaleSnapshot scale,int bank)
            {
                cabins = lifts;
                Faction = side;
                Kind = u.Kind;
                Seat = u.Seat;
                Bank = bank;
                WorldScale = u.WorldScale;
                plate = pad;
                this.skirt = skirt;
                bool custodian = side == Side.Custodians;
                bool watch = Kind == Hull.Tower;
                bool office = Kind == Hull.Base;
                site = Child(pad, side + " | " + Kind);
                Show(site, false);
                delivery = Child(site, "Construction delivery");
                frame = Child(site, "Support");
                fittings = Child(site, "Commissioned fittings");
                rest = Quaternion.Euler(0, bank == 0 ? 90 : -90, 0);
                string tower = custodian ? "WatchTowerCU" : "WatchTowerFS";
                if (watch && !WorldScale)
                {
                    RidgeKit.Place(delivery, "QuayReel", Vector3.up * .51f, works);
                    var support = RidgeKit.Place(frame, tower, Vector3.zero, works);
                    head = Turret(support);
                    head.SetParent(fittings, false);
                    condition = new RidgeCondition(support,side);
                    muzzle = head.Find("Muzzle");
                    return;
                }

                if (watch)
                    RidgeKit.Place(delivery, "QuayReel", Vector3.up * .51f, works);
                else
                    RidgeKit.Place(delivery, "FreightRack", Vector3.down * RackFeet, works);
                string cover = office ? (custodian ? "CommandArchCU" : WorldScale ? "CommandKilnFS" : "CommandDrumFS") :
                    WorldScale && Kind == Hull.Depot ? (custodian ? "DepotCanopyCU" : "DepotCanopyFS") :
                    (custodian ? "DockCanopyCU" : "DockCanopyFS");
                var shell = RidgeKit.Place(frame, watch ? (custodian ? "WatchPierCU" : "CommandDrumFS") : cover,
                    Vector3.zero, works);
                condition = new RidgeCondition(shell,side);
                if (WorldScale)
                {
                    fit = new RidgeBuildingFit(side,Kind,scale);
                    Assemble(shell, works, foliage, lifts);
                }
                else
                {
                    if (!office) site.localRotation = Quaternion.Euler(0, 180, 0);
                    if (custodian) Custodian(fittings, works, foliage, office, bank);
                    else FarShore(fittings, works, office);
                }
                if (WorldScale && (office || watch))
                    battery = new Battery(fittings, works, fit, rest);
                if (watch) return;
                if (office)
                {
                    // One inspection tray on the CU sill or the FS rear rack.
                    // These are samples of available stock at the command desk.
                    sampleTray = RidgeKit.Place(fittings, "AssayTray", WorldScale ? fit.Sample : custodian
                        ? new Vector3(.92f, 0, -1.19f) : new Vector3(0, RackTop - RackFeet, .93f), works);
                    sampleTray.localScale = Vector3.one * .58f;
                    var shelf = AssayFloor(sampleTray);
                    alloySample = RidgeKit.Place(shelf, "AssayAlloy", Vector3.left * .304f, works);
                    rareSample = RidgeKit.Place(shelf, "AssayRare", Vector3.right * .304f, works);
                    alloySample.localScale = rareSample.localScale = Vector3.one * .46f;
                }
                // The authored amber strip lies at (0,3.12,-1.81). Use the
                // waterfront task-light settings below it, after probe capture.
                var lamp = Child(fittings, "Loading light");
                lamp.localPosition = WorldScale ? fit.Lamp : !office ? new Vector3(0, 3.07f, -1.81f) :
                    new Vector3(0, custodian ? 2.79f : 2.15f, -1.59f);
                // Cast the light past the attendant onto the receiving sill.
                lamp.localRotation = Quaternion.Euler(office && custodian ? 107 : 90, 0, 0);
                var light = loadingLight = lamp.gameObject.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = 109;
                light.innerSpotAngle = 60;
                light.range = 4.85f;
                light.intensity = 9.8f;
                light.shadows = LightShadows.None;
                if (!office)
                {
                    // All fittings share the hidden/destroyed site's lifetime.
                    fieldRack = RidgeKit.Place(fittings, "FreightRack", WorldScale ? fit.Receiver : Vector3.up * (Roof - RackFeet), works);
                    var mount = Child(fieldRack, "Service bearing");
                    mount.localPosition = Vector3.up * RackTop;
                    if (WorldScale)
                    {
                        // Keep a low skid under a full-size paid fitting.
                        // Child parts use the rigid deck datum, never the flattened rack scale.
                        fieldRack.localScale = fit.SkidScale;
                        mount.localScale = new Vector3(1, 1 / fit.SkidScale.y, 1);
                    }
                    payOut = RidgeKit.Place(mount, "QuayReel", Vector3.zero, works);
                    if (custodian)
                    {
                        // CU-U04 field case motif. Cross the closed covers
                        // when the service is active, stow them in line on loss.
                        cases = RidgeKit.Place(mount, "QuayTrough", Vector3.up * .4345f, works);
                        cases.localRotation = Quaternion.Euler(180, 0, 0);
                        lid = RidgeKit.Place(mount, "QuayTrough", Vector3.up * .869f, works);
                    }
                    else
                    {
                        // FS-U02 survey bearing, using the same thin bronze
                        // rim as the scout. No turret or firing socket.
                        receiver = RidgeKit.Place(mount, "QuayReel", Vector3.zero, works);
                        receiver.localScale = WorldScale ? fit.ReelScale : new Vector3(2, 2, .16f);
                    }
                    Show(fieldRack, false);
                    return;
                }

                if (WorldScale) return;
                // Historical recordings use the original fixed-elevation bearing.
                var prefab = RidgeKit.RequirePrefab(tower);
                head = Object.Instantiate(Turret(prefab.transform), fittings, false);
                head.localPosition = Vector3.up * Roof;
                muzzle = head.Find("Muzzle");
                foreach (var part in head.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = 8;
            }

            private static Transform Turret(Transform tower) => tower.Find("Turret")
                ?? throw new InvalidOperationException("Missing watch tower bearing");

            internal Vector3? Muzzle(long serial, Vector3 aim)
            {
                if (battery != null) return battery.Fire(serial, aim);
                if (head == null || muzzle == null || !muzzle.gameObject.activeInHierarchy) return null;
                if (serial == lastShot) return muzzle.position;
                // Watch can drain several receipts together. Sample the same
                // actual offset at the earlier bearing without turning the head back.
                return head.position + Quaternion.LookRotation(aim) *
                    head.InverseTransformDirection(muzzle.position - head.position);
            }

            private void FieldService(int stage, int tick)
            {
                if (fieldRack == null || payOut == null) return;
                bool installing = stage is 1 or 2, active = stage == 3;
                Show(fieldRack, installing || active || stage == 4);
                if (!fieldRack.gameObject.activeSelf) return;
                Show(payOut, installing);
                float seconds = (float)tick / Duel.Rate;
                // A stopped install parks the supply reel on its hub. A
                // commissioned but disabled link retains the actual fitting.
                if (installing)
                    payOut.SetLocalPositionAndRotation(stage == 1 ? Vector3.up * .51f : new Vector3(-.72f, .58f, 0),
                        stage == 1 ? Quaternion.Euler(0, 0, seconds * 80) : Quaternion.Euler(-90, 0, 0));
                if (receiver != null)
                {
                    Show(receiver, !installing);
                    receiver.SetLocalPositionAndRotation(Vector3.up * (active ? .51f * receiver.localScale.y : .58f * receiver.localScale.z),
                        active ? Quaternion.Euler(0, 56 * Mathf.Sin(seconds), 0) : Quaternion.Euler(-90, 0, 0));
                }
                if (cases != null && lid != null)
                {
                    Show(cases, !installing);
                    Show(lid, !installing);
                    lid.localRotation = Quaternion.Euler(180, active ? 90 : 0, 0);
                }
            }

            internal Vector3? WorkPoint(bool network)
            {
                if (!site.gameObject.activeInHierarchy) return null;
                if (delivery.gameObject.activeSelf) return Crown(delivery.GetChild(0),Kind==Hull.Tower);
                if (!fittings.gameObject.activeSelf) return Crown(frame.GetChild(0));
                if (network && fieldRack!=null && fieldRack.gameObject.activeSelf)
                {
                    var fitting=payOut!=null && payOut.gameObject.activeSelf ? payOut : receiver ?? lid;
                    if (fitting!=null && fitting.gameObject.activeInHierarchy)
                        return Crown(fitting,fitting==payOut || fitting==receiver);
                }
                if (loadingLight!=null) return loadingLight.transform.position;
                if (battery!=null) return battery.BearingPoint;
                return head!=null ? head.position : null;
            }

            // CU-B01. Keep the planted edges attached to the arch shoulders
            // or canopy, leaving the central turret and field rack unobstructed.
            private static void Garden(Transform parent, Material works, Material foliage, Vector3 seat, float yaw)
            {
                var bed = RidgeKit.Place(parent, "QuayTrough", seat, works);
                bed.localRotation = Quaternion.Euler(0, yaw, 0);
                var plants = RidgeKit.Place(bed, "NurseryTrough", Vector3.up * .432f, foliage);
                // Keep all authored levels through command zoom. Drop
                // only the tiny leaves at survey distance, retaining the rim.
                var group = plants.GetComponent<LODGroup>();
                var levels = group.GetLODs();
                int last = levels.Length - 1;
                float cutoff = last==0 ? .009f : Mathf.Min(.009f,levels[last-1].screenRelativeTransitionHeight*.5f);
                levels[last].screenRelativeTransitionHeight = Mathf.Max(cutoff,levels[last].screenRelativeTransitionHeight);
                group.SetLODs(levels);
            }

            // CU-K01/K11. A glazed service booth faces home ore. The outpost
            // uses a separate measuring counter, with the window at its real sill.
            private static void Custodian(Transform parent, Material works, Material foliage, bool office,
                                          int bank)
            {
                float edge = office ? 2.22f : 1.84f;
                float height = office ? 2.48f : Roof;
                Garden(parent, works, foliage, new Vector3(-edge, height, -.53f), 90);
                Garden(parent, works, foliage, new Vector3(edge, height, .49f), -90);
                if (office)
                {
                    var booth = RidgeKit.Place(parent, "PublicLift", Vector3.forward * .45f, works);
                    // Keep the rear bench clear of the receiving lane.
                    booth.localRotation = Quaternion.Euler(0, 32, 0);
                    RidgeGlass.Place(booth, RidgeGlass.PublicCar);
                    return;
                }
                // EastWeighBay spans z -1.70..2.8725. Turn its long axis onto
                // the 5.30 m pad, seat the counter's +6 mm feet and let the rear
                // wall enclose one post. The counter clears the opposite post.
                float sign = bank == 0 ? -1 : 1;
                var bay = RidgeKit.Place(parent, "EastWeighBay", new Vector3(-.28f * sign, -.006f, 0), works);
                bay.localRotation = Quaternion.Euler(0, sign * 90, 0);
                RidgeGlass.Place(bay, "EastShopGlass");
                // The canopy turns 180 degrees on a depot. Keep the outward
                // face of the inspection pane towards the south approach.
                Screen(parent, new Vector3(sign * .98f, 2.03f, .78f), 1.68f, 2.20f, rear: true);
            }

            // A fixed glazed windscreen occupies one jamb of the receiving
            // aperture. Size the flat pane to that opening, leaving the dolly
            // route open. RidgeGlass keeps the same transparent surface on
            // both lenses and excludes these moving-layer details from probes.
            private static void Screen(Transform parent, Vector3 centre, float width, float height, bool rear = false)
            {
                var pane = RidgeKit.Place(parent, rear ? "EastShopGlass" : RidgeGlass.Counter,
                    Vector3.zero, RidgeGlass.Clear);
                var frame = pane.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
                pane.localScale = new Vector3(width / frame.size.x, height / frame.size.y, 1);
                pane.localPosition = centre - Vector3.Scale(frame.center, pane.localScale);
                RidgeGlass.Finish(pane);
            }

            // FS-B01. Stow each dark service cassette flush on the command
            // hip. The depot has room to stand both on their transverse axles.
            private static void Cassette(Transform parent, Material works, bool office, float side)
            {
                var plate = RidgeKit.Place(parent, "AssayTray", Vector3.zero, works);
                if (office)
                {
                    plate.localPosition = new Vector3(1.70f * side, 3.01f, 0);
                    plate.localRotation = Quaternion.Euler(0, 0, -18.9f * side);
                    plate.localScale = Vector3.one * .91f;
                    return;
                }
                var bearing = new Vector3(1.97f * side, Roof + .166f, 0);
                RidgeKit.Place(parent, "QuayAxle", bearing, works);
                plate.localRotation = Quaternion.Euler(0, 0, -68 * side);
                plate.localPosition = bearing - plate.localRotation * new Vector3(.675f * side, .10f, 0);
            }

            // FS-K03/04. These are skidded service bays, not a scaled-down kiln.
            // Reuse the same reel/axle seating and handcart pivot as LoadingBay.
            private static void FarShore(Transform parent, Material works, bool office)
            {
                RidgeKit.Place(parent, "FreightRack", new Vector3(0, -RackFeet, .93f), works);
                Cassette(parent, works, office, -1);
                Cassette(parent, works, office, 1);
                if (office)
                {
                    var dolly = RidgeKit.Place(parent, "QuayDolly", new Vector3(-1.19f, 0, -1.02f), works);
                    var reel = RidgeKit.Place(dolly, "QuayReel", new Vector3(1.291f, .989f, 0), works);
                    reel.localScale = Vector3.one * .91f;
                    Screen(parent, new Vector3(1.035f, 1.70f, -1.57f), .85f, 1.05f);
                }
                else
                {
                    var cradle = RidgeKit.Place(parent, "AssayTray", new Vector3(-.86f, 0, -.80f), works);
                    RidgeKit.Place(AssayFloor(cradle), "QuayReel", Vector3.up * .51f, works);
                    Screen(parent, new Vector3(-.98f, 2.03f, -1.48f), 1.68f, 2.20f);
                    const float sill = RackTop - RackFeet, lintel = 3.125f;
                    Screen(parent, new Vector3(0, (sill + lintel) * .5f, .78f), 3.64f, lintel - sill, rear: true);
                }
            }

            internal void Present(Contact u, DuelView view, RidgeField field)
            {
                // The founding HQ may move while choosing a start. A rival
                // can reappear on the same pad with no intervening frame.
                if (!u.SameSighting(Observed) || x != u.X || y != u.Y || heading != u.Heading)
                {
                    x = u.X;
                    y = u.Y;
                    heading = u.Heading;
                    plate.localRotation = Quaternion.Euler(0, heading * .1f, 0);
                    var point = Bearing(view, u, field.Ground(x,y), out float depth);
                    plate.localPosition = point + Vector3.up * PadHeight;
                    var scale = skirt.localScale;
                    scale.y = depth / PlateDepth;
                    skirt.localScale = scale;
                    buildTime = u.BuildTotal > 0 ? u.BuildTotal : Math.Max(u.BuildTicks, view.Config.Duration(u.Kind));
                    lastShot = view.EffectsThrough;
                    carKnown = false;
                    battery?.Reset(lastShot);
                    if (head != null) head.localRotation = rest;
                }
                Observed = u;
                bool complete = u.BuildTicks == 0;
                condition.Show(u);
                bool assembled = u.BuildTicks <= buildTime / 2;
                Show(delivery, !assembled);
                Show(frame, assembled);
                if (sampleTray != null && alloySample != null && rareSample != null)
                {
                    // Never present a rival's unknown inventory as an empty desk.
                    bool owner = u.Seat == view.Seat;
                    Show(sampleTray, owner);
                    Show(alloySample, owner && view.Stock > 0);
                    Show(rareSample, owner && view.Rare > 0);
                }
                Show(fittings, complete);
                if (Kind == Hull.Depot) FieldService(complete ? u.FieldStage : 0, view.Tick);
                Show(site, true);
                Show(plate, true);
                if (WorldScale && complete) Operate(u, view, field.UnitTime);
                if (complete && loadingLight != null)
                {
                    // Reuse the existing threshold practical. Only the owner
                    // gets service and garrison state in the seat snapshot.
                    bool on = (u.GridHeld & RidgeGrid.Power) == 0;
                    var color = u.BlockedExit ? new Color(1,.09f,.035f) :
                        u.Evacuating ? new Color(1,.32f,.04f) :
                        u.HoldPost ? new Color(.38f,.74f,1) : new Color(1,.69f,.38f);
                    if (loadingLight.enabled != on) loadingLight.enabled = on;
                    if (loadingLight.color != color) loadingLight.color = color;
                }
                if (!complete || head == null) return;
                if (lastShot < view.EffectsThrough)
                {
                    lastShot = view.EffectsThrough;
                    head.localRotation = rest;
                }

                // The shaft turns only on an authorized fire event. Never follow
                // an unseen target's live position or a hidden shooter's bearing.
                for (int i = view.Events.Length - 1; i >= 0; i--)
                {
                    var shot = view.Events[i];
                    if (shot.Serial <= lastShot) break;
                    if (shot.Source != u.Id || !u.InSighting(shot)) continue;
                    lastShot = shot.Serial;
                    Vector3 line = new Vector3(shot.TX - shot.X, 0, shot.Y - shot.TY);
                    if (line.sqrMagnitude > 0) head.rotation = Quaternion.LookRotation(line);
                    break;
                }
            }

            internal void Hide()
            {
                condition.Clear();
                Show(plate, false);
                Observed = null;
            }

            internal void Remove()
            {
                Hide();
                if (upper != null) cabins.Release(plate);
                Object.Destroy(plate.gameObject);
            }
        }

        public void Dispose()
        {
            Show(root, false);
            cuts.Dispose();
            lifts.Dispose();
            Object.Destroy(root.gameObject);
            Object.Destroy(slab);
        }
    }
}
