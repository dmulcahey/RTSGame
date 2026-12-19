#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace Crossing
{
    // RidgeCompany owns the animated chassis and faction paint. The removable
    // fittings ride the two rear strap clips behind the optical bench.
    // Native kit LODGroups handle both the main camera and the river mirror.
    internal sealed class RidgeRoles : IDisposable
    {
        private const int Limit = RidgeEconomy.Capacity * 2;
        private const int MovingLayer = 8;
        private const float Scale = RidgeCompany.Scale;
        private static readonly int FieldTime = Shader.PropertyToID("_FieldTime");
        private readonly Transform root;
        private readonly Material surface, bronze, winding;
        private readonly ObjectPool<Fitting> cups, hoppers, fans, paddles;
        private readonly ObjectPool<Fitting> patrolCU, patrolFS, heavyCU, heavyFS;
        private Dictionary<int, Fitting> live = new(Limit), next = new(Limit);
        private int seat = -1;
        private bool audience;
        private Side own;
        private float time;
        private int retired;

        // Original kit metres. Both transport and magazine apply chassis scale once.
        internal static float ReelScale(int rounds) =>
            Mathf.Lerp(.23f, .33f, rounds / (float)RidgeConfig.MagazineLimit);

        public RidgeRoles(Transform parent)
        {
            surface = Resources.Load<Material>("Valley/RidgeWorks");
            if (!surface) throw new InvalidOperationException("Missing Valley/RidgeWorks");
            // One finish per shared part across all Far Shore Heavy instances.
            bronze = new Material(surface) { name = "Heavy | worn bronze" };
            winding = new Material(surface) { name = "Heavy | winding" };
            bronze.SetFloat("_BronzeFinish", 1);
            winding.SetFloat("_BronzeFinish", 2);
            root = new GameObject("Ridge | walker equipment") { layer = MovingLayer }.transform;
            root.SetParent(parent, false);
            cups = Pool(Hull.Worker, Side.FarShore);
            hoppers = Pool(Hull.Worker, Side.Custodians);
            heavyCU = Pool(Hull.Heavy, Side.Custodians);
            heavyFS = Pool(Hull.Heavy, Side.FarShore);
            patrolCU = Pool(Hull.Patrol, Side.Custodians);
            patrolFS = Pool(Hull.Patrol, Side.FarShore);
            fans = Pool(Hull.Scout, Side.FarShore);
            paddles = Pool(Hull.Scout, Side.Custodians);

            ObjectPool<Fitting> Pool(Hull kind, Side faction = default) => new(
                () => kind == Hull.Heavy && faction == Side.FarShore
                    ? new Fitting(root, kind, faction, bronze, winding)
                    : new Fitting(root, kind, faction, surface, surface),
                actionOnRelease: item => item.Hide(),
                actionOnDestroy: item => Object.Destroy(item.Deck.gameObject),
                defaultCapacity: 8, maxSize: Limit);
        }

        public void Begin(DuelView? view)
        {
            if (view != null && (retired != view.EffectsThrough || seat != view.Seat || own != view.Own || audience!=view.PublicAudience))
            {
                foreach (var item in live.Values) item.Reset();
                retired = view.EffectsThrough;
            }
            audience=view?.PublicAudience==true;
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
                        float distance, float weight, Vector3 aim = default)
        {
            if (seat < 0 || unit.Health <= 0 ||
                unit.Kind is not (Hull.Worker or Hull.Heavy or Hull.Patrol or Hull.Scout))
                return;

            var fitting = Bind(unit.Id, unit.Kind, faction);
            bool reports=audience || unit.Seat==seat && faction==own;
            if (unit.Kind == Hull.Worker)
            {
                // Keep cargo across stops and redirects for the owner and Full Watch.
                int amount = reports ? unit.Cargo : 0;
                bool rare = amount > 0 && unit.CargoKind == 1;
                fitting.Load(amount, rare, reports ? unit.AmmoPack : 0);
            }
            fitting.Pose(unit.Id, position, heading, distance, weight, time);
            fitting.Posture(unit.Detail.Deployed,position,heading,time,surface);
            fitting.Weapon?.Track(position, aim,
                reports ? unit.Rounds : 0, time);
        }

        internal void Aboard(Resident passenger, Side faction, Vector3 position, Quaternion heading,
                             float distance, float weight)
        {
            // A berth carries identity and role. Stores and weapon state are
            // stowed until the server returns a field contact on disembarkation.
            var fitting = Bind(passenger.Id, passenger.Kind, faction);
            if (passenger.Kind == Hull.Worker) fitting.Load(0, false, 0);
            fitting.Pose(passenger.Id, position, heading, distance, weight, time);
            fitting.Reset();
            fitting.Posture(false,position,heading,time,surface);
            fitting.Weapon?.Track(position, Vector3.zero, 0, time);
        }

        private Fitting Bind(int id, Hull kind, Side faction)
        {
            var pool = PoolFor(kind, faction);
            Fitting fitting;
            if (live.TryGetValue(id, out var prior))
            {
                live.Remove(id);
                var previous = PoolFor(prior.Kind, prior.Faction);
                if (previous == pool) fitting = prior;
                else
                {
                    previous.Release(prior);
                    fitting = pool.Get();
                }
            }
            else fitting = pool.Get();
            next.Add(id, fitting);
            return fitting;
        }

        internal RidgeCombatMount? PatrolLeaf(Contact unit) =>
            live.TryGetValue(unit.Id,out var item) && item.Kind==Hull.Patrol &&
            item.Faction==Side.FarShore ? item.Weapon : null;

        // Reuse the mounted deck's actual sway, pitch and bounce. Deck is
        // rooted at the fitting socket, while the chip is in chassis metres.
        internal Vector3? DamagePoint(DuelView view,Contact unit)
        {
            if (view.Seat!=seat || view.PublicAudience!=audience || view.Own!=own ||
                !live.TryGetValue(unit.Id,out var item) || item.Kind!=unit.Kind ||
                item.Faction!=(unit.Seat==seat ? own : view.Rival) || !item.Deck.gameObject.activeInHierarchy)
                return null;
            Vector3 mark = RidgeCondition.DeckPoint(unit,item.Faction);
            return item.Deck.TransformPoint((mark - Fitting.Socket(item.Kind,item.Faction)) * Scale);
        }

        // The caller authorizes a reporting scout or a currently identified
        // jammer. Resolve only the attached instrument in this frame.
        internal UnityEngine.Pose? SurveySocket(DuelView view,Contact unit,bool right) =>
            unit.Kind==Hull.Scout && unit.Health>0 && view.Seat==seat && view.PublicAudience==audience &&
            view.Own==own && live.TryGetValue(unit.Id,out var item) && item.Kind==unit.Kind &&
            item.Faction==(unit.Seat==seat ? own : view.Rival) ? item.SurveySocket(right) : null;

        internal Vector3 CombatPort(DuelView view, Contact unit, Vector3 ground, Vector3 aim)
        {
            var faction = unit.Seat == view.Seat ? view.Own : view.Rival;
            if (live.TryGetValue(unit.Id,out var item) && item.Kind == unit.Kind &&
                item.Faction == faction && item.Weapon != null)
                return item.Weapon.Fire(ground, aim, time);
            return RidgeCombatMount.LastPort(unit.Kind, faction, Fitting.Socket(unit.Kind,faction), ground, aim);
        }

        // Called only on an observed change of pack. Draw has already
        // retired lost IDs and bound both lenses to this frame's fittings.
        internal UnityEngine.Pose? SupplySocket(DuelView view, Contact receiver)
        {
            if (!view.Reports(receiver) || view.PublicAudience!=audience || view.Seat != seat || view.Own != own || receiver.Health <= 0 ||
                !live.TryGetValue(receiver.Id, out var item) || item.Kind != receiver.Kind ||
                item.Faction != (receiver.Seat==seat ? own : view.Rival) || !item.Deck.gameObject.activeSelf) return null;
            var reel = item.Coupling;
            if (reel == null || !reel.gameObject.activeInHierarchy) return null;
            // The worker carries its reel upright. A Heavy can hold the
            // same model on a horizontal or vertical axle. Read the actual
            // outside flange after the current fill, tilt and yaw were set.
            var socket = reel.parent;
            var mesh = reel.GetComponentInChildren<MeshFilter>(true);
            Bounds bounds = mesh.sharedMesh.bounds;
            Vector3 edge = Mathf.Abs(Vector3.Dot(socket.up, reel.forward)) > .9f
                ? new Vector3(.88f, 0, 1) : new Vector3(0, 1, .93f);
            Vector3 rim = mesh.transform.TransformPoint(bounds.center + Vector3.Scale(bounds.extents, edge));
            return new UnityEngine.Pose(rim, socket.rotation);
        }

        private ObjectPool<Fitting> PoolFor(Hull kind, Side faction) => kind switch
        {
            Hull.Worker => faction == Side.FarShore ? cups : hoppers,
            Hull.Heavy => faction == Side.FarShore ? heavyFS : heavyCU,
            Hull.Patrol => faction == Side.FarShore ? patrolFS : patrolCU,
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
            cups.Dispose();
            hoppers.Dispose();
            heavyCU.Dispose();
            heavyFS.Dispose();
            patrolCU.Dispose();
            patrolFS.Dispose();
            fans.Dispose();
            paddles.Dispose();
            Object.Destroy(bronze);
            Object.Destroy(winding);
            Object.Destroy(root.gameObject);
        }

        private sealed class Fitting
        {
            // Dimensions here are in the original WalkerMesh.BuildDeck space.
            // The two strap clips top out at 1.081, the centre plate at 1.056.
            // Fixed visual capacities of the kits. Both cover the full R1
            // range (100 at 200% yield). Retuning a future pickup must never
            // resize existing cargo, including after a worker is re-observed.
            private const int FullAlloy = 200, FullRare = 200;
            private const float BatchScale = .266f, HalfPitch = .173f;
            private static readonly Vector3 Pivot = new(0, .737f, 0);
            // The Heavy bearing rises .223 above its prefab origin.
            internal static Vector3 Socket(Hull kind, Side faction) =>
                kind==Hull.Patrol && faction==Side.FarShore
                ? Vector3.up*RidgeCombatMount.SeatHeight(false) : kind == Hull.Heavy
                ? RidgeCombatMount.HeavySocket : new Vector3(0, 1.081f, -.152f);
            private readonly Transform? alloy, rare, survey;
            private readonly Vector3 bearing;
            private float paddleClock = float.NaN, lift;
            private readonly float reelRadius;
            private Transform? secondAlloy, secondRare, pack, support;
            private (int amount, bool rare, int rounds) displayed = (-1, false, 0);
            internal readonly Transform Deck;
            internal readonly RidgeCombatMount? Weapon;
            internal Transform? Coupling => Kind == Hull.Worker ? pack : Weapon?.Magazine;
            internal UnityEngine.Pose? SurveySocket(bool right)
            {
                if (survey==null || !survey.gameObject.activeInHierarchy) return null;
                // Measured in prefab metres on ScoutPaddleCU's two opal
                // windows and ScoutFanFS's lens. Read the live yaw and scale.
                var local = Faction==Side.Custodians
                    ? new Vector3(right ? .309f : -.309f,.421f,-.040f)
                    : new Vector3(.159f,.663f,-.105f);
                return new UnityEngine.Pose(survey.TransformPoint(local),survey.rotation);
            }
            internal readonly Hull Kind;
            internal readonly Side Faction;

            internal Fitting(Transform parent, Hull kind, Side faction, Material surface, Material drum)
            {
                Kind = kind;
                Faction = faction;
                Deck = new GameObject(kind == Hull.Worker ? "Load coupling" :
                    kind == Hull.Scout ? "Survey coupling" : "Weapon coupling")
                    { layer = MovingLayer }.transform;
                Deck.SetParent(parent, false);
                Deck.gameObject.SetActive(false);
                // RidgeKit binds the shared material and propagates the moving
                // layer to each LOD renderer, keeping it out of static probes.
                if (kind == Hull.Worker)
                {
                    string key = faction == Side.FarShore ? "CollectorFS" : "CollectorCU";
                    var tray = RidgeKit.Place(Deck, key, Vector3.zero, surface);
                    tray.localScale = Scale * Vector3.one;
                    var anchor = tray.Find("Load");
                    if (!anchor) throw new InvalidOperationException(key + " needs its Load anchor");
                    // The physical floor and all loads share one scale and pivot.
                    // Parent every load on the moving layer, outside static probes.
                    anchor.gameObject.layer = MovingLayer;
                    alloy = RidgeKit.Place(anchor, "AssayAlloy", Vector3.zero, surface);
                    rare = RidgeKit.Place(anchor, "AssayRare", Vector3.zero, surface);
                    pack = RidgeKit.Place(anchor, "QuayReel", Vector3.zero, surface);
                    pack.localRotation = Quaternion.Euler(0, 90, 0);
                    reelRadius = -pack.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds.min.y;
                }
                else if (kind == Hull.Scout && faction == Side.Custodians)
                {
                    var mount = RidgeKit.Place(Deck,"ScoutMountCU",Vector3.zero,surface);
                    mount.localScale = Scale * Vector3.one;
                    var hinge = mount.Find("Bearing");
                    if (!hinge) throw new InvalidOperationException("ScoutMountCU needs its Bearing anchor");
                    bearing = hinge.localPosition;
                    survey = RidgeKit.Place(mount,"ScoutPaddleCU",Vector3.zero,surface);
                }
                else if (kind == Hull.Scout)
                {
                    survey = RidgeKit.Place(Deck,"ScoutFanFS",Vector3.zero,surface);
                    survey.localScale = Scale * Vector3.one;
                }
                else Weapon = new RidgeCombatMount(Deck,kind,faction,surface,drum);
            }

            // These are field fittings on the current walkers. Keep the
            // tracking head, ammunition sockets and muzzle clear of the hold.
            internal void Posture(bool deployed,Vector3 position,Quaternion heading,float seconds,Material surface)
            {
                if (survey != null)
                {
                    float sweep = deployed ? 1 : 0;
                    if (Faction == Side.Custodians)
                    {
                        // CU-Y51. Raise the mast before sweeping, centre it
                        // before folding. The mesh already leans back 12°.
                        const float stroke = .4f, swivel = .2f;
                        float target = deployed ? stroke + swivel : 0;
                        float elapsed = seconds - paddleClock;
                        paddleClock = seconds;
                        lift = elapsed >= 0 ? Mathf.MoveTowards(lift,target,elapsed) : target;
                        if (lift < stroke)
                        {
                            var fold = Quaternion.Euler(Mathf.SmoothStep(-78,0,lift/stroke),0,0);
                            survey.SetLocalPositionAndRotation(bearing - fold * bearing,fold);
                            return;
                        }
                        sweep = Mathf.SmoothStep(0,1,(lift-stroke)/swivel);
                    }
                    var yaw = sweep > 0 ? Quaternion.Euler(0,58 * sweep * Mathf.Sin(1.84f*seconds),0)
                        : Quaternion.identity;
                    survey.SetLocalPositionAndRotation(Vector3.zero,yaw);
                    return;
                }
                if (Kind is not (Hull.Patrol or Hull.Heavy)) return;
                if (deployed) support ??= Support(surface);
                if (support == null) return;
                if (support.gameObject.activeSelf != deployed) support.gameObject.SetActive(deployed);
                // Planted supports stay on their feet through deck vibration.
                if (deployed) support.SetPositionAndRotation(position,heading);
            }

            private Transform Support(Material surface)
            {
                var post = new GameObject("Field hold") { layer = MovingLayer }.transform;
                post.SetParent(Deck,false);
                post.localScale = Vector3.one * Scale;
                for (int s = -1; s <= 1; s += 2)
                {
                    if (Faction == Side.Custodians)
                    {
                        // Cordon's shallow cheeks leave the back open. A
                        // Citadel seats two broad returns under its bearing.
                        if (Kind == Hull.Patrol)
                        {
                            var anchor = new Vector3(s*.38f,.80f,.415f);
                            var turn = Quaternion.Euler(0,s*27,0);
                            var crest = RidgeKit.Place(post,RidgeCivicModel.WardScreen,anchor,surface);
                            crest.localRotation = turn;
                            crest.localScale = new Vector3(.175f,.189f,.22f);
                            var cheek = RidgeKit.Place(post,RidgeCivicModel.Wing,
                                anchor + turn * new Vector3(0,.36f,.068f),surface);
                            cheek.localRotation = turn * Quaternion.Euler(0,-90,-90);
                            cheek.localScale = Vector3.one * .254f;
                        }
                        else
                        {
                            var wing = RidgeKit.Place(post,RidgeCivicModel.Wing,new Vector3(s*.338f,.645f,.056f),surface);
                            wing.localScale = Vector3.one * .28f;
                            wing.localRotation = Quaternion.Euler(0,s > 0 ? 0 : 180,-6);
                        }
                    }
                    else if (Kind == Hull.Patrol) Brace(s,0);
                    else { Brace(s,-1); Brace(s,1); }
                }
                return post;

                void Brace(int side,int end)
                {
                    // Seat the Patrol's single pair on the fixed sidewalls below the bearing.
                    var pin = end == 0 ? new Vector3(side*.322f,.440f,0)
                        : new Vector3(side*.255f,.584f,end*.209f);
                    var foot = new Vector3(side*.665f,.07f,end*.338f);
                    var link = RidgeKit.Place(post,RidgeKilnModel.Shank,pin,surface);
                    var run = foot-pin;
                    link.localRotation = Quaternion.LookRotation(run,Vector3.Cross(Vector3.forward,run));
                    link.localScale = Vector3.one * (run.magnitude / link.Find("Ankle").localPosition.z);
                    RidgeKit.Place(post,end == 0 ? RidgeKilnModel.Pad : RidgeKilnModel.Shoe,foot,surface);
                }
            }

            internal void Load(int amount, bool isRare, int rounds)
            {
                if (displayed == (amount, isRare, rounds)) return;
                displayed = (amount, isRare, rounds);
                pack!.gameObject.SetActive(rounds > 0);
                if (rounds > 0)
                {
                    // FS-M01 carries the reel across the tray. Both flanges
                    // must stay on its floor at every authorized pack size.
                    float size = ReelScale(rounds);
                    pack.localScale = Vector3.one * size;
                    pack.localPosition = Vector3.up * (reelRadius * size);
                }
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
                float scale = BatchScale * Mathf.Pow(volume, 1f / 3f);
                var batch = isRare ? rare! : alloy!;
                var point = batch.localPosition;
                point.x = pair ? -HalfPitch : 0;
                batch.localPosition = point;
                batch.localScale = Vector3.one * scale;
                if (!pair) return;

                // Reuse the original LODs and shared materials. Ordinary
                // loads never require a second renderer group.
                var other = isRare ? secondRare : secondAlloy;
                if (!other)
                {
                    other = Object.Instantiate(batch, batch.parent, false);
                    other.name = batch.name;
                    if (isRare) secondRare = other;
                    else secondAlloy = other;
                }
                point.x = HalfPitch;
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
                float phase = Mathf.Repeat(travel / Scale / (RidgeCompany.Armoured(Kind,Faction) ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle) + seed, 1f) * (2 * Mathf.PI);
                float idle = Mathf.Sin(1.69f * seconds + 2 * Mathf.PI * seed);
                float weight = Mathf.Clamp01(motion);
                float bounce = Mathf.Lerp(.0017f * idle, .0033f * Mathf.Cos(2 * phase - .27f), weight);
                float sway = .007f * Mathf.Sin(phase - .3f) * weight;
                float pitch = Mathf.Lerp(.0028f * idle, .017f + .0047f * Mathf.Sin(2 * phase), weight);
                var tilt = Quaternion.AngleAxis(pitch * Mathf.Rad2Deg, Vector3.right);
                var socket = Pivot + new Vector3(sway, bounce, 0) + tilt * (Socket(Kind,Faction) - Pivot);
                Deck.SetPositionAndRotation(position + heading * (socket * Scale), heading * tilt);
                if (!Deck.gameObject.activeSelf) Deck.gameObject.SetActive(true);
            }

            internal void Reset()
            {
                paddleClock = float.NaN;
                Weapon?.Reset();
            }

            internal void Hide()
            {
                Deck.gameObject.SetActive(false);
                Reset();
                if (Kind == Hull.Worker) Load(0, false, 0);
            }
        }
    }
}
