#nullable enable
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Ridge's service pads and ore faces are terrain obstacles.
    // Their occupants, loads and firing bearings come only from this seat's view.
    internal sealed class RidgeIndustry : IDisposable
    {
        internal const float PadHeight = .17f, SiteHeight = .60f;
        internal const float SiteRadius = RidgeLayout.PadHalfX * .001f;
        private const float Roof = 3.455f, TowerBearing = 2.36f;
        private const int Batches = 3;
        private readonly Transform root;
        private readonly Material works;
        private readonly Mesh slab;
        private readonly RidgeField ground;
        private RidgeMap? survey;
        private readonly Transform[] pads = new Transform[RidgeLayout.PadCount];
        private readonly Transform[] trays = new Transform[RidgeLayout.MaxSites];
        private readonly Transform[,] loads = new Transform[RidgeLayout.MaxSites, Batches];
        private readonly Transform?[] wrecks = new Transform?[RidgeEconomy.Capacity];
        private readonly Transform?[] scrap = new Transform?[RidgeEconomy.Capacity];
        private readonly Transform?[] chassis = new Transform?[RidgeEconomy.Capacity];
        private readonly Wreck[] placed = new Wreck[RidgeEconomy.Capacity];
        private int visibleWrecks;
        private readonly Building?[] buildings = new Building?[RidgeLayout.PadCount];
        private readonly Contact?[] contacts = new Contact?[RidgeLayout.PadCount];
        private int seat = -1, tick = -1;

        internal static float Height(Hull kind) => kind == Hull.Base ? 2.35f : 1.82f;
        internal static float Radius(Hull kind) => kind == Hull.Tower ? RidgeLayout.TowerHalf * .001f : SiteRadius;

        // Same bearing and socket as the authored WatchTower Turret/Muzzle.
        internal static Vector3 Muzzle(Hull kind, Vector3 ground, Vector3 direction) =>
            ground + Vector3.up * (PadHeight + (kind == Hull.Base ? Roof : TowerBearing) + .48f)
                + direction * 1.03f;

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

        internal RidgeIndustry(Transform parent, RidgeField field)
        {
            ground = field;
            root = Child(parent, "Ridge | service yards");
            Show(root, false);
            works = Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");

            // One site join. Valley's wet paving needs its paint byte and edge UVs.
            // Size instances to the navigation footprints without scaling any kit.
            var plate = new ValleyMesh();
            plate.Housing(Vector3.down * .15f,
                new Vector3(SiteRadius * 2, .30f, RidgeLayout.PadHalfZ * .002f),
                .15f, .022f, 0x027a7f80);
            slab = plate.Bake("Ridge | shared loading slab");
            for (int i = 0; i < pads.Length; i++)
            {
                var pad = RidgeMap.Reference.Pad(i);
                bool tower = RidgeLayout.Structure(i) == Hull.Tower;
                pads[i] = Pad(field.Ground(pad.X, pad.Y), "Service pad " + i,
                    tower ? RidgeLayout.TowerHalf : RidgeLayout.PadHalfX,
                    tower ? RidgeLayout.TowerHalf : RidgeLayout.PadHalfZ);
            }
            for (int i = 0; i < RidgeLayout.MaxSites; i++)
            {
                var site = RidgeMap.Reference.Site(RidgeMap.ReserveBase(i));
                var face = Pad(field.Ground(site.X, site.Y), "Assay face " + i,
                    RidgeLayout.PadHalfX, RidgeLayout.NodeHalfZ);
                // The open ends face the five pickup lanes. Home ore loads north,
                // the two exposed deposits load south toward the upper crossing.
                trays[i] = Child(face, "Assay skids");
                if (site.Type == 0) trays[i].localRotation = Quaternion.Euler(0, 180, 0);
                for (int j = 0; j < Batches; j++)
                {
                    Assay(trays[i], Vector3.right * ((j - 1) * 1.75f), RidgeLayout.IsRare(site.Type),
                        out loads[i, j]);
                }
            }
        }

        private Transform Assay(Transform parent, Vector3 offset, bool rare, out Transform load)
        {
            var tray = RidgeKit.Place(parent, "AssayTray", offset, works);
            var floor = tray.Find("Load") ?? throw new InvalidOperationException("Missing assay floor");
            load = RidgeKit.Place(floor, rare ? "AssayRare" : "AssayAlloy", Vector3.zero, works);
            return tray;
        }

        // Only observed wrecks. A recoverable hull may have no payable scrap. A hit event is not a salvage grant.
        // Recycle whole skids, including their LOD groups, without colliders
        // or static probe participation. Reposition before the water pass.
        private void PresentWrecks(Wreck[] seen)
        {
            int slot = 0;
            foreach (var w in seen)
            {
                if (w.Amount <= 0 && !w.Reusable) continue;
                var tray = wrecks[slot];
                if (tray == null)
                {
                    wrecks[slot] = tray = Assay(root, Vector3.zero, false, out var load);
                    scrap[slot] = load;
                    var drum=RidgeKit.Place(tray,"QuayReel",new Vector3(-.38f,.29f,-.22f),works);
                    drum.localRotation=Quaternion.Euler(-70,32,11);
                    drum.localScale=Vector3.one*.57f;
                    chassis[slot]=drum;
                    // The intact 1.42 x 1.53 m skid becomes a compact .42 m
                    // radius load beside a worker at the 1.30 m service point.
                    tray.localScale = Vector3.one * .4f;
                }
                var old = placed[slot];
                if (old.Id != w.Id || old.X != w.X || old.Y != w.Y)
                {
                    tray.localPosition = ground.Ground(w.X, w.Y);
                    tray.localRotation = Quaternion.Euler(0, (w.Id % 12) * 30f, 0);
                    placed[slot] = w;
                }
                Show(scrap[slot]!,w.Amount>0);
                Show(chassis[slot]!,w.Reusable);
                Show(tray, true);
                slot++;
            }
            for (int i = slot; i < visibleWrecks; i++)
            {
                Show(wrecks[i]!, false);
                placed[i] = default;
            }
            visibleWrecks = slot;
        }

        private Transform Pad(Vector3 ground, string label, int halfX, int halfZ)
        {
            var site = Child(root, label);
            site.localPosition = ground + Vector3.up * PadHeight;
            var basePlate = Child(site, "Bearing plate");
            basePlate.localScale = new Vector3((float)halfX / RidgeLayout.PadHalfX, 1,
                                               (float)halfZ / RidgeLayout.PadHalfZ);
            basePlate.gameObject.AddComponent<MeshFilter>().sharedMesh = slab;
            basePlate.gameObject.AddComponent<MeshRenderer>().sharedMaterial = works;
            return site;
        }

        internal void Present(DuelView? view)
        {
            // A new match may reuse every numerical id from the previous one.
            if (seat >= 0 && (view == null || view.Map != Arena.Ridge || view.Seat != seat || view.Tick < tick))
            {
                Show(root, false);
                PresentWrecks(Array.Empty<Wreck>());
                foreach (var building in buildings) building?.Hide();
                Array.Clear(contacts, 0, contacts.Length);
                seat = tick = -1;
            }
            if (view == null || view.Map != Arena.Ridge)
                return;
            if (!ReferenceEquals(survey,view.Layout))
            {
                PresentWrecks(Array.Empty<Wreck>());
                survey = view.Layout;
                for (int i = 0; i < pads.Length; i++)
                {
                    var p = survey.Pad(i);
                    pads[i].localPosition = ground.Ground(p.X,p.Y) + Vector3.up * PadHeight;
                }
                for (int i = 0; i < trays.Length; i++)
                {
                    bool supported=i<survey.SiteTotal;
                    Show(trays[i].parent,supported);
                    if(!supported) continue;
                    var p = survey.Site(i);
                    trays[i].parent.localPosition = ground.Ground(p.X,p.Y) + Vector3.up * PadHeight;
                }
            }
            seat = view.Seat;
            tick = view.Tick;
            PresentWrecks(view.Wrecks);

            // A builder also carries the pad index. Only its structure can occupy
            // the socket. Never use array position or infer visibility from seat.
            Array.Clear(contacts, 0, contacts.Length);
            foreach (var c in view.Units)
                if (c.Health > 0 && (uint)c.Pad < contacts.Length &&
                    c.Kind is Hull.Base or Hull.Depot or Hull.Tower)
                    contacts[c.Pad] = c;

            for (int i = 0; i < contacts.Length; i++)
            {
                var u = contacts[i];
                var building = buildings[i];
                if (u == null)
                {
                    building?.Hide();
                    continue;
                }
                Side side = u.Seat == view.Seat ? view.Own : view.Rival;
                if (building == null || building.Faction != side || building.Kind != u.Kind)
                {
                    building?.Remove();
                    buildings[i] = building = new Building(pads[i], side, u, works);
                }
                building.Present(u, view);
            }

            for (int i = 0; i < RidgeLayout.MaxSites; i++)
            {
                int left = i < view.Remaining.Length && view.Layout.Active(view.Config,i) && view.Observed(i) ? view.Remaining[i] : -1;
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

        private sealed class Building
        {
            internal readonly Side Faction;
            internal readonly Hull Kind;
            private readonly Transform site, delivery, frame, fittings;
            private readonly Transform? head;
            private readonly Transform? fieldRack, payOut, receiver, cases, lid;
            private readonly Light? loadingLight;
            private readonly Quaternion rest;
            private int id = -1, buildTime, lastShot;

            internal Building(Transform pad, Side side, Contact u, Material works)
            {
                Faction = side;
                Kind = u.Kind;
                bool custodian = side == Side.Custodians;
                bool watch = Kind == Hull.Tower;
                bool office = Kind == Hull.Base;
                site = Child(pad, side + " | " + Kind);
                Show(site, false);
                delivery = Child(site, "Construction delivery");
                frame = Child(site, "Support");
                fittings = Child(site, "Commissioned fittings");
                rest = Quaternion.Euler(0, u.Seat == 0 ? 90 : -90, 0);
                string tower = custodian ? "WatchTowerCU" : "WatchTowerFS";
                if (watch)
                {
                    RidgeKit.Place(delivery, "QuayReel", Vector3.up * .51f, works);
                    var support = RidgeKit.Place(frame, tower, Vector3.zero, works);
                    head = Turret(support);
                    head.SetParent(fittings, false);
                    return;
                }

                // Both command shells fit inside the service pad. The depot's four fixed feet lie inside 3.854 x 2.474 m. Only the
                // eave projects 205 mm beyond the apron, above 3.25 m clearance.
                RidgeKit.Place(delivery, "FreightRack", Vector3.down * .015f, works);
                string cover = office ? (custodian ? "CommandArchCU" : "CommandDrumFS") :
                    (custodian ? "DockCanopyCU" : "DockCanopyFS");
                RidgeKit.Place(frame, cover, Vector3.zero, works);
                if (!office) site.localRotation = Quaternion.Euler(0, 180, 0);
                if (custodian) Custodian(fittings, works, office, u.Seat);
                else FarShore(fittings, works, office);
                // The authored amber strip lies at (0,3.12,-1.81). Use the
                // waterfront task-light settings below it, after probe capture.
                var lamp = Child(fittings, "Loading light");
                lamp.localPosition = !office ? new Vector3(0, 3.07f, -1.81f) :
                    new Vector3(0, custodian ? 2.79f : 2.15f, -1.59f);
                lamp.localRotation = Quaternion.Euler(90, 0, 0);
                var light = loadingLight = lamp.gameObject.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = 109;
                light.innerSpotAngle = 60;
                light.range = 4.85f;
                light.intensity = 9.8f;
                light.shadows = LightShadows.None;
                if (!office)
                {
                    // Field proposals on an ordinary depot. The stock skid's
                    // feet begin at .015 and its service surface is at 1.38.
                    // All fittings share the hidden/destroyed site's lifetime.
                    fieldRack = RidgeKit.Place(fittings, "FreightRack", Vector3.up * (Roof - .015f), works);
                    var mount = Child(fieldRack, "Service bearing");
                    mount.localPosition = Vector3.up * 1.38f;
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
                        receiver.localScale = new Vector3(2, 2, .16f);
                    }
                    Show(fieldRack, false);
                    return;
                }

                // The same linked, rotating head also defends the command bay.
                var prefab = Resources.Load<GameObject>("Valley/Kits/" + tower)
                    ?? throw new InvalidOperationException("Missing " + tower);
                head = Object.Instantiate(Turret(prefab.transform), fittings, false);
                head.localPosition = Vector3.up * Roof;
                foreach (var part in head.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = 8;
            }

            private static Transform Turret(Transform tower) => tower.Find("Turret")
                ?? throw new InvalidOperationException("Missing watch tower bearing");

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
                    receiver.SetLocalPositionAndRotation(Vector3.up * (active ? 1.02f : .58f * .16f),
                        active ? Quaternion.Euler(0, 56 * Mathf.Sin(seconds), 0) : Quaternion.Euler(-90, 0, 0));
                }
                if (cases != null && lid != null)
                {
                    Show(cases, !installing);
                    Show(lid, !installing);
                    lid.localRotation = Quaternion.Euler(180, active ? 90 : 0, 0);
                }
            }

            // CU-K01/K11. A glazed service booth faces home ore. The outpost
            // uses a separate measuring counter, with the window at its real sill.
            private static void Custodian(Transform parent, Material works, bool office, int seat)
            {
                if (office)
                {
                    var booth = RidgeKit.Place(parent, "PublicLift", Vector3.forward * .45f, works);
                    RidgeGlass.Place(booth, RidgeGlass.PublicCar);
                    return;
                }
                // EastWeighBay spans z -1.70..2.8725. Turn its long axis onto
                // the 5.30 m pad, seat the counter's +6 mm feet and let the rear
                // wall enclose one post. The counter clears the opposite post.
                float sign = seat == 0 ? -1 : 1;
                var bay = RidgeKit.Place(parent, "EastWeighBay", new Vector3(-.28f * sign, -.006f, 0), works);
                bay.localRotation = Quaternion.Euler(0, sign * 90, 0);
                RidgeGlass.Place(bay, "EastShopGlass");
            }

            // FS-K03/04. These are skidded service bays, not a scaled-down kiln.
            // Reuse the same reel/axle seating and handcart pivot as LoadingBay.
            private static void FarShore(Transform parent, Material works, bool office)
            {
                RidgeKit.Place(parent, "FreightRack", new Vector3(0, -.015f, .93f), works);
                if (office)
                {
                    var dolly = RidgeKit.Place(parent, "QuayDolly", new Vector3(-1.19f, 0, -.86f), works);
                    var reel = RidgeKit.Place(dolly, "QuayReel", new Vector3(1.291f, .989f, 0), works);
                    reel.localScale = Vector3.one * .91f;
                }
                else
                {
                    var rack = RidgeKit.Place(parent, "FreightRack", new Vector3(0, -.015f, -.93f), works);
                    rack.localRotation = Quaternion.Euler(0, 180, 0);
                }
            }

            internal void Present(Contact u, DuelView view)
            {
                if (id != u.Id)
                {
                    id = u.Id;
                    buildTime = Math.Max(u.BuildTicks, view.Config.Duration(u.Kind));
                    lastShot = 0;
                    if (head != null) head.localRotation = rest;
                }
                bool complete = u.BuildTicks == 0;
                bool assembled = u.BuildTicks <= buildTime / 2;
                Show(delivery, !assembled);
                Show(frame, assembled);
                Show(fittings, complete);
                if (Kind == Hull.Depot) FieldService(complete ? u.FieldStage : 0, view.Tick);
                Show(site, true);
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

                // The shaft turns only on an authorized fire event. Never follow
                // an unseen target's live position or a hidden shooter's bearing.
                for (int i = view.Events.Length - 1; i >= 0; i--)
                {
                    var shot = view.Events[i];
                    if (shot.Serial <= lastShot) break;
                    if (shot.Source != id) continue;
                    lastShot = shot.Serial;
                    Vector3 line = new Vector3(shot.TX - shot.X, 0, shot.Y - shot.TY);
                    if (line.sqrMagnitude > 0) head.rotation = Quaternion.LookRotation(line);
                    break;
                }
            }

            internal void Hide()
            {
                Show(site, false);
                id = -1;
            }

            internal void Remove()
            {
                Hide();
                Object.Destroy(site.gameObject);
            }
        }

        public void Dispose()
        {
            Show(root, false);
            Object.Destroy(root.gameObject);
            Object.Destroy(slab);
        }
    }
}
