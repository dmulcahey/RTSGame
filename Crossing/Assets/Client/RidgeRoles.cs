#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace Crossing
{
    // RidgeCompany owns the animated chassis and faction paint. Patrol keeps
    // its exposed sensor deck. These removable fittings sit behind the head.
    // Native kit LODGroups handle both the main camera and the river mirror.
    internal sealed class RidgeRoles : IDisposable
    {
        private const int Limit = RidgeEconomy.Capacity * 2;
        private const int MovingLayer = 8;
        private const float Scale = RidgeCompany.Scale;
        private static readonly int FieldTime = Shader.PropertyToID("_FieldTime");
        private readonly Transform root;
        private readonly ObjectPool<Fitting> trays, coils, fans, paddles;
        private Dictionary<int, Fitting> live = new(Limit), next = new(Limit);
        private int seat = -1;
        private Side own;
        private float time;

        public RidgeRoles(Transform parent)
        {
            var surface = Resources.Load<Material>("Valley/RidgeWorks");
            if (!surface) throw new InvalidOperationException("Missing Valley/RidgeWorks");
            root = new GameObject("Ridge | walker equipment") { layer = MovingLayer }.transform;
            root.SetParent(parent, false);
            trays = Pool(Hull.Worker);
            coils = Pool(Hull.Heavy);
            fans = Pool(Hull.Scout, Side.FarShore);
            paddles = Pool(Hull.Scout, Side.Custodians);

            ObjectPool<Fitting> Pool(Hull kind, Side faction = default) => new(
                () => new Fitting(root, kind, faction, surface),
                actionOnRelease: item => item.Hide(),
                actionOnDestroy: item => Object.Destroy(item.Deck.gameObject),
                defaultCapacity: 8, maxSize: Limit);
        }

        public void Begin(DuelView? view)
        {
            seat = view?.Seat ?? -1;
            if (view == null)
            {
                // RidgeField can return straight to the lobby without Draw.
                Draw();
                return;
            }
            own = view.Own;
            time = Shader.GetGlobalFloat(FieldTime);
        }

        public void Add(Contact unit, Side faction, Vector3 position, Quaternion heading,
                        float distance, float weight)
        {
            if (seat < 0 || unit.Health <= 0 ||
                unit.Kind is not (Hull.Worker or Hull.Heavy or Hull.Scout))
                return;

            var pool = PoolFor(unit.Kind, faction);
            Fitting fitting;
            if (live.TryGetValue(unit.Id, out var prior))
            {
                live.Remove(unit.Id);
                var previous = PoolFor(prior.Kind, prior.Faction);
                if (previous == pool) fitting = prior;
                else
                {
                    previous.Release(prior);
                    fitting = pool.Get();
                }
            }
            else fitting = pool.Get();
            next.Add(unit.Id, fitting);
            if (unit.Kind == Hull.Worker)
            {
                // Keep cargo across stops and redirects. Only owner snapshots
                // expose its amount, even while the other seat sees the hull.
                int amount = unit.Seat == seat && faction == own ? unit.Cargo : 0;
                bool rare = amount > 0 && unit.CargoKind == 1;
                fitting.Load(amount, rare, unit.Seat == seat && faction == own ? unit.AmmoPack : 0);
            }
            fitting.Pose(unit.Id, position, heading, distance, weight, time);
        }

        private ObjectPool<Fitting> PoolFor(Hull kind, Side faction) => kind switch
        {
            Hull.Worker => trays,
            Hull.Heavy => coils,
            Hull.Scout => faction == Side.FarShore ? fans : paddles,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        public void Draw()
        {
            // Only continuously observed IDs can keep a fitting. Retire all
            // other renderers and their shadows before either camera draws.
            foreach (var gone in live.Values) PoolFor(gone.Kind, gone.Faction).Release(gone);
            live.Clear();
            (live, next) = (next, live);
        }

        public void Dispose()
        {
            root.gameObject.SetActive(false);
            live.Clear();
            next.Clear();
            trays.Dispose();
            coils.Dispose();
            fans.Dispose();
            paddles.Dispose();
            Object.Destroy(root.gameObject);
        }

        private sealed class Fitting
        {
            // Dimensions here are in the original WalkerMesh.BuildDeck space.
            // The two strap clips top out at 1.081, the centre plate at 1.056.
            private const float CoilScale = .438f;
            // The two skids span the folded handles at x = ±.251. The
            // broader opening echoes the hollow worker mark at command zoom.
            // Keep the original fore/aft fit behind the scanning head.
            private static readonly Vector3 TraySize = new(.54f, .33f, .28f);
            private const float HandleTop = 1.0965f;
            // Fixed visual capacities of the kits. Both cover the full R1
            // range (100 at 200% yield). Retuning a future pickup must never
            // resize existing cargo, including after a worker is re-observed.
            private const int FullAlloy = 200, FullRare = 200;
            private const float BatchScale = .266f, HalfPitch = .173f;
            private static readonly Vector3 Pivot = new(0, .737f, 0);
            private static readonly Vector3 Socket = new(0, 1.081f, -.152f);
            private readonly Transform? alloy, rare;
            private Transform? secondAlloy, secondRare, pack;
            private (int amount, bool rare, int rounds) displayed = (-1, false, 0);
            internal readonly Transform Deck;
            internal readonly Hull Kind;
            internal readonly Side Faction;

            internal Fitting(Transform parent, Hull kind, Side faction, Material surface)
            {
                Kind = kind;
                Faction = faction;
                Deck = new GameObject(kind == Hull.Worker ? "Load coupling" :
                    kind == Hull.Scout ? "Survey coupling" : "Power coupling")
                    { layer = MovingLayer }.transform;
                Deck.SetParent(parent, false);
                Deck.gameObject.SetActive(false);
                // RidgeKit binds the shared material and propagates the moving
                // layer to each LOD renderer, keeping it out of static probes.
                if (kind == Hull.Worker)
                {
                    var seat = Vector3.up * ((HandleTop - Socket.y) * Scale);
                    var tray = RidgeKit.Place(Deck, "AssayTray", seat, surface);
                    tray.localScale = Scale * TraySize;
                    var anchor = tray.Find("Load");
                    if (!anchor) throw new InvalidOperationException("AssayTray needs its Load anchor");
                    var floor = seat + Vector3.Scale(tray.localScale, anchor.localPosition);
                    alloy = RidgeKit.Place(Deck, "AssayAlloy", floor, surface);
                    rare = RidgeKit.Place(Deck, "AssayRare", floor, surface);
                    // Use the Heavy's reel at the same deck socket for packaged rounds.
                    pack = RidgeKit.Place(Deck,"QuayReel",floor+Vector3.up*(.11f*Scale),surface);
                    pack.localRotation=Quaternion.Euler(-90,0,0);
                }
                else if (kind == Hull.Scout) SurveyHead(surface);
                else
                {
                    // Stand the bronze cable drum on the exposed centre plate.
                    // Its two .51 m flanges clear the folded extraction handles.
                    var centre = Vector3.up * ((.58f * CoilScale - .025f) * Scale);
                    var coil = RidgeKit.Place(Deck, "QuayReel", centre, surface);
                    coil.localScale = Vector3.one * (Scale * CoilScale);
                    coil.localRotation = Quaternion.Euler(-90, 0, 0);
                }
            }

            private void SurveyHead(Material surface)
            {
                // The docket's .03 m crossbar rests on both clips. Its panel
                // rises 41 degrees out of plane. Rake the head aft for the
                // overhead view and leave the articulated forward eye clear.
                bool fan = Faction == Side.FarShore;
                var hinge = Vector3.up * (.015f * 1.8f * Scale);
                var rake = Quaternion.Euler(-20, 0, 0);
                var upright = rake * Quaternion.Euler(-41.25f, 0, 0);
                var vane = RidgeKit.Place(Deck, "QuayDocket", hinge, surface);
                vane.localRotation = upright;
                vane.localScale = Scale * new Vector3(fan ? 1.04f : .8f, 1.8f, 1.8f);

                // FS-U02 exposes a half-round copper rim beyond the vane's
                // right edge. CU-U07 carries a high transverse signal paddle.
                var joint = fan ? new Vector3(.136f,.266f,-.033f) : new Vector3(0,.318f,-.014f);
                var head = RidgeKit.Place(Deck, fan ? "QuayReel" : "QuayDocket",
                    hinge + rake * (joint * Scale), surface);
                head.localRotation = fan ? rake : upright;
                head.localScale = Scale * (fan
                    ? new Vector3(.446f,.446f,.045f)
                    : new Vector3(1.93f,.30f,.30f));

                // Preserve both silhouettes at survey zoom. Handheld dockets
                // normally cull before the reel, leaving a disconnected disc.
                RetainFarVane(vane);
                if (!fan) RetainFarVane(head);
            }

            private static void RetainFarVane(Transform vane)
            {
                var group = vane.GetComponent<LODGroup>();
                var levels = group.GetLODs();
                levels[levels.Length - 1].screenRelativeTransitionHeight = 0;
                group.SetLODs(levels);
            }

            internal void Load(int amount, bool isRare, int rounds)
            {
                if (displayed == (amount, isRare, rounds)) return;
                displayed = (amount, isRare, rounds);
                pack!.gameObject.SetActive(rounds>0);
                if(rounds>0)
                    pack.localScale=Vector3.one*(Scale*Mathf.Lerp(.23f,.33f,rounds/(float)RidgeConfig.MagazineLimit));
                rare!.gameObject.SetActive(amount > 0 && isRare);
                alloy!.gameObject.SetActive(amount > 0 && !isRare);
                if (secondRare) secondRare!.gameObject.SetActive(false);
                if (secondAlloy) secondAlloy!.gameObject.SetActive(false);
                if (amount <= 0) return;

                // One centred bundle, then two side by side. Share the same
                // total displayed volume across the switch. A small minimum
                // keeps even the final single unit visible above the rim.
                float fraction = Mathf.Clamp01((float)amount / (isRare ? FullRare : FullAlloy));
                bool pair = fraction > .25f;
                float volume = Mathf.Lerp(.12f, 1f, fraction) * (pair ? 1 : 2);
                float scale = Scale * BatchScale * Mathf.Pow(volume, 1f / 3f);
                var batch = isRare ? rare! : alloy!;
                var point = batch.localPosition;
                point.x = pair ? -HalfPitch * Scale : 0;
                batch.localPosition = point;
                batch.localScale = Vector3.one * scale;
                if (!pair) return;

                // Reuse the original LODs and shared materials. Ordinary
                // loads never require a second renderer group.
                var other = isRare ? secondRare : secondAlloy;
                if (!other)
                {
                    other = Object.Instantiate(batch, Deck, false);
                    other.name = batch.name;
                    if (isRare) secondRare = other;
                    else secondAlloy = other;
                }
                point.x = HalfPitch * Scale;
                other!.localPosition = point;
                other.localScale = batch.localScale;
                other.gameObject.SetActive(true);
            }

            internal void Pose(int id, Vector3 position, Quaternion heading, float travel,
                               float motion, float seconds)
            {
                // Like WalkerFactory.AprilMount, follow WalkerPose.hlsl's rigid
                // deck. The instanced walkers also have a per-serial gait seed.
                float seed = Mathf.Repeat((id - 1) * .618034f, 1f);
                float phase = Mathf.Repeat(travel / Scale / .96f + seed, 1f) * (2 * Mathf.PI);
                float idle = Mathf.Sin(1.69f * seconds + 2 * Mathf.PI * seed);
                float weight = Mathf.Clamp01(motion);
                float bounce = Mathf.Lerp(.0017f * idle, .0033f * Mathf.Cos(2 * phase - .27f), weight);
                float sway = .007f * Mathf.Sin(phase - .3f) * weight;
                float pitch = Mathf.Lerp(.0028f * idle, .017f + .0047f * Mathf.Sin(2 * phase), weight);
                var tilt = Quaternion.AngleAxis(pitch * Mathf.Rad2Deg, Vector3.right);
                var socket = Pivot + new Vector3(sway, bounce, 0) + tilt * (Socket - Pivot);
                Deck.SetPositionAndRotation(position + heading * (socket * Scale), heading * tilt);
                if (!Deck.gameObject.activeSelf) Deck.gameObject.SetActive(true);
            }

            internal void Hide()
            {
                Deck.gameObject.SetActive(false);
                if (Kind == Hull.Worker) Load(0, false, 0);
            }
        }
    }
}
