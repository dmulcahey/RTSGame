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
    // Both lenses use the authored groups, including the instanced trays.
    internal sealed partial class RidgeRoles : IDisposable
    {
        private const int Limit = RidgeCapacity.Render.Walkers;
        private const int MovingLayer = 8;
        private const float Scale = RidgeCompany.Scale;
        private static readonly int FieldTime = Shader.PropertyToID("_FieldTime");
        private readonly Transform root;
        private readonly Material surface, bronze, winding;
        private readonly Dictionary<(Hull kind,Side side,bool world),ObjectPool<Fitting>> pools = new(16);
        private readonly RidgeRigParts parts = new();
        private Workers? workers;
        private RidgeMotion.ReportGroups? groups;
        private readonly Dictionary<int, Fitting> live = new(Limit);
        // Keep publication order for both the common same-slot lookup and
        // retirement. A consumed slot cannot authorize a second binding.
        private List<Fitting?> prior = new(Limit), next = new(Limit);
        private DuelView? report;
        private RidgePresentationFrame frame;
        private float time;
        private long retired;
        private bool readable;
        internal bool CanRetain { get; private set; }
        // A retained roster keeps its clock and outstanding unloads. Count
        // them only after Pose has advanced (or retired) the actual load.
        private int receipts;
        internal bool HasReceipts => readable && !Pending && receipts>0;
        private RidgeScaleSnapshot scale = RidgeScale.Default;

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
        }

        // Old recordings and scaled matches can reuse the same scene. A
        // fitting never inherits a different gauge or mechanism from a pool.
        private ObjectPool<Fitting> PoolFor(Hull kind,Side faction,bool worldScale)
        {
            var key = (kind,faction,worldScale);
            if (pools.TryGetValue(key,out var pool)) return pool;
            pool = CreatePool(kind,faction,worldScale);
            pools.Add(key,pool);
            return pool;
        }

        // Keep the factory closure on the first use of a pool.
        private ObjectPool<Fitting> CreatePool(Hull kind,Side faction,bool worldScale)
        {
            if (kind is not (Hull.Worker or Hull.Heavy or Hull.Patrol or Hull.Scout))
                throw new ArgumentOutOfRangeException(nameof(kind));
            bool metal = kind==Hull.Heavy && faction==Side.FarShore;
            var fit = RidgeWalkerFit.For(faction,kind,worldScale,scale);
            var cargo = kind==Hull.Worker ? workers ??= new Workers(root,surface) : null;
            return new ObjectPool<Fitting>(
                () => new Fitting(root,kind,faction,metal ? bronze : surface,metal ? winding : surface,fit,parts,cargo),
                actionOnRelease: item => item.Hide(),
                actionOnDestroy: item => DestroyOwned(item.Deck.gameObject),
                defaultCapacity: 8, maxSize: Limit);
        }

        // A lensless fitting is also the direct reference for socket and mesh checks.
        public void Begin(DuelView? view,RidgeMotion.ReportGroups current,Camera? lens=null,Camera? mirror=null)
        {
            if(view!=null && current.Frame.Report!=null && !ReferenceEquals(view,current.Frame.Report))
                throw new InvalidOperationException("Equipment and pose require the same report.");
            // A failed company submission may have skipped Draw. No part
            // of that sample can reach the lobby, a retry or a new gauge.
            bool interrupted = Pending || (report!=null && !readable);
            if (interrupted)
            {
                Retire(prior);
                Retire(next);
                collectors?.Clear();
            }
            if (view != null && scale.PhysicalRevision != view.Layout.Scale.PhysicalRevision)
            {
                Draw(); // Retire against the outgoing pools before replacing their fits.
                foreach (var pool in pools.Values) pool.Dispose();
                pools.Clear();
                scale = view.Layout.Scale;
                collectors=null;
            }
            // Equipment is independent of the lenses. Reuse only a completed
            // land roster at precisely the same pose and effect clock. A ferry
            // still needs fresh socket placement and per-lens ramp receivers.
            float nextTime=view!=null ? Shader.GetGlobalFloat(FieldTime) : 0;
            bool batch = view!=null && lens!=null && CanInstance &&
                root.localToWorldMatrix.Equals(Matrix4x4.identity);
            CanRetain = batch==batchTrays && view!=null && time==nextTime && view.IsPublished && ReferenceEquals(view,report) &&
                ReferenceEquals(view,current.Frame.Report) && current.Frame.Follows(frame) &&
                current.Frame.Delta==0 && current.Frame.Seconds==frame.Seconds &&
                retired==view.EffectsThrough && !current.HasFerry && view.Residents.Length==0 &&
                !interrupted && live.Count+(collectors?.Count ?? 0)==current.Company.Count;
            batchTrays=batch;
            primary=lens;
            reflection=mirror;
            readable = CanRetain;
            if (!CanRetain) receipts=0;
            groups = current;
            // The only sample without an actor can fall between two reads
            // of a held tick. Retire its state when the reader missed a frame.
            if (view != null && (retired != view.EffectsThrough || report==null ||
                (frame.Report!=null ? !current.Frame.Follows(frame) : !RidgeSelection.SameSession(report,view))))
            {
                collectors?.Clear();
                foreach (var item in live.Values) item.Reset();
                retired = view.EffectsThrough;
            }
            report=view;
            frame=view==null ? default : current.Frame;
            if (view == null)
            {
                // RidgeField can return straight to the lobby without Draw.
                Draw();
                return;
            }
            time = nextTime;
        }

        public Vector4 Add(Contact unit, Side faction, Vector3 position, Quaternion heading,
                           float distance, float weight, Vector3 aim = default)
        {
            if (report==null || unit.Health <= 0 ||
                unit.Kind is not (Hull.Worker or Hull.Heavy or Hull.Patrol or Hull.Scout))
                return default;

            var key=new RidgeActorKey(report,unit);
            if(key.Faction!=faction) throw new InvalidOperationException("Walker faction disagrees with the presented seat.");
            // Resolve disclosure before consulting cargo or choosing a representation.
            bool reports=report.Reports(unit);
            bool carried=unit.Kind==Hull.Worker && reports;
            int amount=carried ? unit.Cargo : 0, rounds=carried ? unit.AmmoPack : 0;
            if (batchTrays && unit.Kind==Hull.Worker && unit.WorldScale && amount==0 && rounds==0 &&
                CanBatch(key))
                return (collectors ??= new Collectors(this)).Add(key,position,heading,distance,weight,time);

            bool clamped=unit.Kind==Hull.Scout && unit.WorldScale && groups!.Restrained(unit.Id);
            if (batchTrays && unit.Kind==Hull.Scout && unit.WorldScale)
            {
                var old=Direct(key);
                return (collectors ??= new Collectors(this)).AddScout(key,position,heading,distance,weight,time,
                    unit.Detail.Deployed,clamped,old?.Scout!=null ? old.Instrument : null);
            }

            var fitting = Bind(key,unit.WorldScale);
            if (unit.Kind == Hull.Worker)
                fitting.Load(amount,amount>0 && unit.CargoKind==1,rounds);
            var deck = fitting.Pose(position, heading, distance, weight, time);
            if (unit.Kind==Hull.Worker && reports && fitting.Ready(time)) receipts++;
            if (clamped) fitting.Reset();
            var hold=unit.Kind==Hull.Patrol && unit.WorldScale && unit.Detail.Deployed &&
                report.CombatRules.HasBraces() ? new Hold(report,unit,faction) : (Hold?)null;
            fitting.Posture(unit.Detail.Deployed && !clamped,position,heading,time,surface,unit.Detail.DamagedBraces,hold);
            fitting.Weapon?.Track(position, aim,
                reports ? unit.Rounds : 0, time);
            return deck;
        }

        internal Vector4 Aboard(in RidgeActorKey passenger, Vector3 position, Quaternion heading,
                                float distance, float weight, bool worldScale=false)
        {
            // A berth carries identity and role. Stores and weapon state are
            // stowed until the server returns a field contact on disembarkation.
            var fitting = Bind(passenger,worldScale);
            var deck = fitting.Pose(position, heading, distance, weight, time);
            fitting.Posture(false,position,heading,time,surface,GuardBrace.None,null);
            fitting.Weapon?.Track(position, Vector3.zero, 0, time);
            return deck;
        }

        private bool CanBatch(in RidgeActorKey key) => Direct(key)?.Carrying!=true;

        private Fitting? Direct(in RidgeActorKey key)
        {
            if (!live.TryGetValue(key.Id,out var old)) return null;
            // An unconsumed direct slot remains the owner through Load, the
            // post-draw discharge, flight and final receipt. A stale released
            // tuple alone never pins a Worker after an uncredited delivery.
            if (old.Row>=prior.Count || prior[old.Row]!=old)
                throw new ArgumentException("Duplicate walker in the presented roster.",nameof(key));
            return old.Key.Equals(key) ? old : null;
        }

        private Fitting Bind(in RidgeActorKey key,bool worldScale)
        {
            if (collectors?.Pending(key.Id)==true)
                throw new ArgumentException("Duplicate walker in the presented roster.",nameof(key));
            int row=next.Count;
            // The company may decline retention after our Begin.
            if (row==0) receipts=0;
            var fitting = row<prior.Count ? prior[row] : null;
            if (fitting==null || fitting.Key.Id!=key.Id) live.TryGetValue(key.Id,out fitting);
            if (fitting!=null)
            {
                int old=fitting.Row;
                if (old>=prior.Count || prior[old]!=fitting)
                    throw new ArgumentException("Duplicate walker in the presented roster.",nameof(key));
                prior[old]=null;
                if (fitting.Kind!=key.Kind || fitting.Faction!=key.Faction || fitting.Fit.Scaled!=worldScale)
                {
                    // A failed replacement must not leave a pooled alias.
                    live.Remove(key.Id);
                    PoolFor(fitting.Kind,fitting.Faction,fitting.Fit.Scaled).Release(fitting);
                    fitting=null;
                }
            }
            if (fitting==null)
            {
                fitting=PoolFor(key.Kind,key.Faction,worldScale).Get();
                live[key.Id]=fitting;
            }
            if (!fitting.Key.Equals(key)) fitting.Rebind(key);
            if (fitting.Scout!=null && collectors?.Posture(key) is { } priorPose)
            {
                fitting.Instrument=priorPose;
                // A folded stroke skips local writes. The pooled links may
                // still carry another actor's pose when direct drawing resumes.
                if (priorPose.Folded) fitting.Scout.Pose(0,Quaternion.identity);
            }
            fitting.Row=row;
            next.Add(fitting);
            return fitting;
        }

        internal RidgeCombatMount? PatrolLeaf(Contact unit) =>
            report!=null && unit.Kind==Hull.Patrol && CurrentFitting(report,unit) is { Faction:Side.FarShore } item
                ? item.Weapon : null;

        // The shield and retracting tube turn independently of the chassis.
        // Reuse the building picker so both follow the visible LOD and recoil.
        private readonly Dictionary<Mesh,RidgeIndustry.PickMesh> mountedMeshes=new();
        private Fitting? CurrentFitting(DuelView view,Contact unit) =>
            readable && !Pending && report!=null && RidgeSelection.CanReadPose(report,view,unit) &&
            live.TryGetValue(unit.Id,out var item) && item.Key.Equals(new RidgeActorKey(view,unit)) &&
            item.Deck.gameObject.activeInHierarchy ? item : null;

        internal RidgeIndustry.PickKit? GuardParts(DuelView view,Contact unit)
        {
            var item=CurrentFitting(view,unit);
            if(item==null) return null;
            return item.Picking ??= new RidgeIndustry.PickKit(item.Deck,mountedMeshes);
        }

        internal Vector3? GuardServicePoint(Contact unit,GuardBrace side,Camera lens)
        {
            if(report==null || !report.CombatRules.HasBraces() ||
                unit.Kind!=Hull.Patrol || !unit.WorldScale || !unit.Detail.Deployed || unit.Health<=0 ||
                !ReferenceEquals(report.ReportedContact(unit.Id),unit)) return null;
            return CurrentFitting(report,unit)?.ServicePoint(side,lens,mountedMeshes);
        }

        // Reuse the mounted deck's actual sway, pitch and bounce. Deck is
        // rooted at the fitting socket, while the chip is in chassis metres.
        internal Vector3? DamagePoint(DuelView view,Contact unit)
        {
            if ((unit.Kind is Hull.Worker or Hull.Scout) && readable && !Pending && report!=null && collectors!=null &&
                RidgeSelection.CanReadPose(report,view,unit) && root.gameObject.activeInHierarchy &&
                collectors.DamagePoint(new RidgeActorKey(view,unit),unit) is { } point) return point;
            var item=CurrentFitting(view,unit);
            if(item==null) return null;
            Vector3 mark = RidgeCondition.DeckPoint(unit,item.Faction);
            return item.DeckPoint(mark);
        }

        // The caller authorizes a reporting scout or a currently identified
        // jammer. Resolve only the attached instrument in this frame.
        internal UnityEngine.Pose? SurveySocket(DuelView view,Contact unit,bool right)
        {
            if (unit.Kind!=Hull.Scout || unit.Health<=0) return null;
            if (readable && !Pending && report!=null && collectors!=null &&
                RidgeSelection.CanReadPose(report,view,unit) && root.gameObject.activeInHierarchy &&
                collectors.Socket(new RidgeActorKey(view,unit),right) is { } sight) return sight;
            return CurrentFitting(view,unit)?.SurveySocket(right);
        }

        // Only the current, continuously disclosed fitting may react. A
        // vanished shooter has no fallback transform and no target lookup.
        internal void PatrolLaunch(DuelView view,Contact unit,in BattleEvent shot)
        {
            if (unit.Kind!=Hull.Patrol || !unit.WorldScale || unit.Health<=0 ||
                shot.Phase!=RidgeEventPhase.Launch || shot.Source!=unit.Id ||
                shot.Tick>view.Tick || shot.Serial<=view.EffectsThrough || !unit.InSighting(shot) ||
                !ReferenceEquals(report,view) || !ReferenceEquals(view.ReportedContact(unit.Id),unit)) return;
            CurrentFitting(view,unit)?.Weapon?.PatrolLaunch(RidgeField.PatrolBore(shot),time,
                (view.Tick-shot.Tick)/(float)Duel.Rate);
        }

        internal Vector3 CombatPort(DuelView view, Contact unit, Vector3 ground, Vector3 aim)
        {
            var faction = view.FactionOf(unit.Seat);
            if (CurrentFitting(view,unit)?.Weapon is RidgeCombatMount weapon)
                return weapon.Fire(ground, aim, time);
            return RidgeCombatMount.LastPort(unit.Kind, faction, Fitting.Socket(unit.Kind,faction), ground, aim,unit.WorldScale,unit.Scale);
        }

        internal readonly struct Receipt
        {
            internal readonly int Site;
            internal readonly Vector3 Shoe;
            internal readonly Quaternion Facing;
            internal readonly bool Rare;

            internal Receipt(int site,Vector3 shoe,Quaternion facing,bool rare) =>
                (Site,Shoe,Facing,Rare) = (site,shoe,facing,rare);
        }

        internal bool Handoff(DuelView view, Contact unit, Vector3 point, bool rare, int receiver, Quaternion facing)
        {
            if (unit.Kind!=Hull.Worker || unit.Health<=0 || !view.Reports(unit) ||
                CurrentFitting(view,unit) is not { } item) return false;
            bool ready=item.Ready(time);
            if (!item.Handoff(new Receipt(receiver,point,facing,rare),time)) return false;
            if (ready) receipts--;
            if (item.Ready(time)) receipts++;
            return true;
        }

        internal Receipt? TakeReceipt(DuelView view,Contact unit)
        {
            if (!HasReceipts || !view.Reports(unit) || CurrentFitting(view,unit)?.TakeReceipt(time) is not { } result)
                return null;
            receipts--;
            return result;
        }

        // Called only on an observed change of pack. Draw has already
        // retired lost IDs and bound both lenses to this frame's fittings.
        internal UnityEngine.Pose? SupplySocket(DuelView view, Contact receiver)
        {
            if (!view.Reports(receiver) || receiver.Health <= 0 ||
                CurrentFitting(view,receiver) is not { } item) return null;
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

        private void Retire(List<Fitting?> order)
        {
            foreach (var gone in order)
            {
                if (gone==null) continue;
                live.Remove(gone.Key.Id);
                PoolFor(gone.Kind,gone.Faction,gone.Fit.Scaled).Release(gone);
            }
            order.Clear();
        }

        public void Draw(bool retained=false)
        {
            if (retained && (!CanRetain || Pending || !readable))
                throw new InvalidOperationException("Cannot retain incomplete equipment.");
            if (collectors!=null)
            {
                readable=false;
                collectors.Draw(retained,primary,reflection,root.gameObject.activeInHierarchy,frame);
                readable=report!=null;
            }
            if (retained) return;
            // Only continuously observed IDs can keep a fitting. Retire all
            // other renderers and their shadows before either camera draws.
            if (live.Count!=next.Count) Retire(prior);
            else prior.Clear();
            (prior,next)=(next,prior);
            if (prior.Count==0) receipts=0;
            readable = report!=null;
        }

        public void Dispose()
        {
            readable=false;
            receipts=0;
            collectors=null;
            primary=reflection=null;
            root.gameObject.SetActive(false);
            live.Clear();
            prior.Clear();
            next.Clear();
            foreach (var pool in pools.Values) pool.Dispose();
            pools.Clear();
            parts.Dispose();
            DestroyOwned(bronze);
            DestroyOwned(winding);
            DestroyOwned(root.gameObject);
        }

        internal static void DestroyOwned(Object item)
        {
#if UNITY_EDITOR
            // EditMode has no end-of-frame destruction queue.
            if (!Application.isPlaying) { Object.DestroyImmediate(item); return; }
#endif
            Object.Destroy(item);
        }

        // All five moving kits use the same finish and layer. Bind their
        // renderers once per field. Clones retain the authored LOD groups.
        private sealed class Workers
        {
            private readonly Transform shelf;
            private readonly Material surface;
            private Transform? cu, fs, alloy, rare, reel;

            internal Workers(Transform parent, Material surface)
            {
                this.surface = surface;
                shelf = new GameObject("Worker templates") {layer=MovingLayer}.transform;
                shelf.gameObject.SetActive(false);
                shelf.SetParent(parent,false);
            }

            internal static string TrayKey(Side side) => side==Side.FarShore ? "CollectorFS" : "CollectorCU";
            internal Transform Tray(Transform parent, Side side) =>
                Mount(parent,ref (side==Side.FarShore ? ref fs : ref cu),TrayKey(side));
            internal Transform Ore(Transform parent, bool isRare) => isRare
                ? Mount(parent,ref rare,"AssayRare") : Mount(parent,ref alloy,"AssayAlloy");
            internal Transform Reel(Transform parent) => Mount(parent,ref reel,"QuayReel");

            private Transform Mount(Transform parent,ref Transform? template,string key)
            {
                template ??= RidgeKit.Place(shelf,key,Vector3.zero,surface);
                var part = Object.Instantiate(template,parent,false);
                part.name=key;
                return part;
            }
        }

        private readonly struct Hold
        {
            internal readonly int X,Y,Bearing;
            internal readonly RidgeMap? Map;
            internal Hold(DuelView report,Contact unit,Side faction)
            {
                X=unit.X; Y=unit.Y; Bearing=Duel.FlightBearing(unit.FaceX,unit.FaceY);
                Map=faction==Side.FarShore && report.CombatRules==RidgeCombatRules.Grounded ? report.Layout : null;
            }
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
                ? RidgeCombatMount.HeavySocket : RidgeWalkerFit.Clips;
            private readonly Transform? anchor, survey;
            private readonly Workers? workers;
            private readonly Vector3 bearing;
            internal readonly RidgeWalkerFit Fit;
            internal readonly RidgeScoutRig? Scout;
            private Quaternion frame, pitchRotation;
            internal RidgeScoutRig.Posture Instrument;
            private float reelRadius;
            private Transform? alloy, rare, secondAlloy, secondRare, pack, support;
            private (int amount, bool rare, int rounds) displayed;
            internal readonly Transform Deck;
            internal RidgeActorKey Key { get; private set; }
            internal int Row;
            private readonly float cycle;
            private readonly Vector3 socketArm;
            private float seed;
            private bool active;
            internal readonly RidgeCombatMount? Weapon;
            internal RidgeIndustry.PickKit? Picking;
            internal Transform? Coupling => Kind == Hull.Worker ? pack : Weapon?.Magazine;
            internal UnityEngine.Pose? SurveySocket(bool right)
            {
                if (survey==null || !survey.gameObject.activeInHierarchy) return null;
                if (Scout!=null) return Scout.Socket(right);
                // Measured in prefab metres on ScoutPaddleCU's two opal
                // windows and ScoutFanFS's lens. Read the live yaw and scale.
                var local = Faction==Side.Custodians
                    ? new Vector3(right ? .309f : -.309f,.421f,-.040f)
                    : new Vector3(.159f,.663f,-.105f);
                return new UnityEngine.Pose(survey.TransformPoint(local),survey.rotation);
            }
            internal readonly Hull Kind;
            internal readonly Side Faction;

            internal Fitting(Transform parent, Hull kind, Side faction, Material surface, Material drum,
                RidgeWalkerFit fit,RidgeRigParts parts,Workers? workers)
            {
                Fit = fit;
                Kind = kind;
                Faction = faction;
                cycle = Cycle(kind,faction);
                socketArm = Socket(kind,faction) - Pivot;
                Deck = new GameObject(kind == Hull.Worker ? "Load coupling" :
                    kind == Hull.Scout ? "Survey coupling" : "Weapon coupling")
                    { layer = MovingLayer }.transform;
                Deck.SetParent(parent, false);
                Deck.gameObject.SetActive(false);
                // RidgeKit binds the shared material and propagates the moving
                // layer to each LOD renderer, keeping it out of static probes.
                if (kind == Hull.Worker)
                {
                    this.workers = workers;
                    var tray = workers!.Tray(Deck,faction);
                    tray.localScale = fit.Body;
                    anchor = tray.Find("Load");
                    // The coupling neutralises chassis scale. Read the rail
                    // envelope on the mounted basket before that correction.
                    var basket = tray.GetComponentInChildren<MeshFilter>(true);
                    railRise = 1.8f * basket.sharedMesh.bounds.size.y * fit.Body.y;
                    if (!anchor) throw new InvalidOperationException(tray.name + " needs its Load anchor");
                    // The physical floor follows the tray. Keep the shared
                    // supply reels round and batches at their stock size.
                    anchor.gameObject.layer = MovingLayer;
                    anchor.localScale = new Vector3(Scale/fit.Body.x,Scale/fit.Body.y,Scale/fit.Body.z);
                }
                else if (kind == Hull.Scout && faction == Side.Custodians)
                {
                    var mount = RidgeKit.Place(Deck,"ScoutMountCU",Vector3.zero,surface);
                    mount.localScale = Scale * Vector3.one;
                    var hinge = mount.Find("Bearing");
                    if (!hinge) throw new InvalidOperationException("ScoutMountCU needs its Bearing anchor");
                    bearing = hinge.localPosition;
                    survey = RidgeKit.Place(mount,"ScoutPaddleCU",Vector3.zero,surface);
                    if (fit.Scaled)
                        Scout = new RidgeScoutRig(survey,bearing,fit,Socket(kind,faction).y*fit.Body.y,null);
                }
                else if (kind == Hull.Scout)
                {
                    survey = RidgeKit.Place(Deck,"ScoutFanFS",Vector3.zero,surface);
                    survey.localScale = Scale * Vector3.one;
                    if (fit.Scaled)
                    {
                        Scout = new RidgeScoutRig(survey,Vector3.zero,fit,Socket(kind,faction).y*fit.Body.y,parts);
                        survey = Scout.Lens;
                    }
                }
                else Weapon = new RidgeCombatMount(Deck,kind,faction,surface,drum,fit,parts);
            }

            // These are field fittings on the current walkers. Keep the
            // tracking head, ammunition sockets and muzzle clear of the hold.
            // The support is pooled with this fitting, never shared between
            // live identities. Bind its native LOD renderers on first loss.
            private sealed class SupportFinish
            {
                private static readonly int Broken=Shader.PropertyToID("_BrokenSupport");
                private static readonly MaterialPropertyBlock block=new();
                private Transform? port,starboard;
                private Renderer[]? left,right;
                private GuardBrace shown;

                internal void Bind(int side,Transform part)
                {
                    if(side<0) port=part;
                    else starboard=part;
                }

                internal void Show(GuardBrace damaged)
                {
                    var change=shown^damaged;
                    if(change==GuardBrace.None) return;
                    if((change&GuardBrace.Port)!=0)
                        Apply(left??=port!.GetComponentsInChildren<Renderer>(true),(damaged&GuardBrace.Port)!=0);
                    if((change&GuardBrace.Starboard)!=0)
                        Apply(right??=starboard!.GetComponentsInChildren<Renderer>(true),(damaged&GuardBrace.Starboard)!=0);
                    shown=damaged;
                }

                private static void Apply(Renderer[] levels,bool broken)
                {
                    // These two dedicated native parts do not carry the
                    // shell's health block. Keep their intact mesh and bounds.
                    if(broken)
                    {
                        // The wing and shin each have one native frame across
                        // LODs. Their bounds differ slightly as fittings drop
                        // out. Use a single rest frame even across a fade.
                        var envelope=levels[0].localBounds;
                        for(int i=1;i<levels.Length;++i) envelope.Encapsulate(levels[i].localBounds);
                        var centre=envelope.center;
                        block.SetVector(Broken,new Vector4(centre.x,centre.y,centre.z,1/envelope.extents.z));
                    }
                    foreach(var part in levels) part.SetPropertyBlock(broken ? block : null);
                }
            }
            private SupportFinish? finish;

            // The Ward and the original Braced Sweep have yaw-only contacts.
            // Only the Grounded Sweep also articulates the swept receiver.
            private sealed class HoldMount
            {
                private readonly Vector3 socket,receiver,foot;
                private readonly Transform? shoe;
                private readonly Transform plate;
                private RidgeIndustry.PickKit? service;
                private readonly float gauge;
                private Transform? shoulder,ankle;

                internal HoldMount(Vector3 socket,Vector3 receiver,Transform plate,Transform? shoe=null)
                {
                    this.socket=socket;
                    this.receiver=receiver;
                    this.shoe=shoe;
                    this.plate=plate;
                    if(shoe!=null) { foot=shoe.localPosition; gauge=shoe.localScale.x; }
                }

                // A paid refit services the outer wing fold or the forward
                // face of one shin rail. The local probe selects the feature.
                // Only the active native LOD's solid mesh supplies a point.
                internal Vector3? ServicePoint(Camera lens,Dictionary<Mesh,RidgeIndustry.PickMesh> meshes)
                {
                    if(!plate.gameObject.activeInHierarchy) return null;
                    service??=new RidgeIndustry.PickKit(plate,meshes);
                    service.Invalidate();
                    var from=shoe==null
                        ? new Vector3(.48f,1,socket.x<0 ? .72f : -.72f)
                        : new Vector3(-1,.047f,.306f);
                    var ray=new Ray(plate.TransformPoint(from),plate.TransformVector(shoe==null ? Vector3.down : Vector3.right).normalized);
                    return service.Hit(lens,Time.frameCount,ray,out float at,solidOnly:true) ? ray.GetPoint(at) : (Vector3?)null;
                }

                internal void Seat((double R,double F,double U) shift)
                {
                    var end=foot+new Vector3((float)shift.R,(float)shift.U,(float)shift.F)*.001f;
                    shoe!.SetLocalPositionAndRotation(end,Quaternion.identity);
                    var run=end-receiver;
                    plate.localRotation=Quaternion.LookRotation(run,Vector3.Cross(Vector3.forward,run));
                    plate.localScale=new Vector3(gauge,gauge,run.magnitude/plate.Find("Ankle").localPosition.z);
                }

                internal void FollowDeck()
                {
                    if(shoulder!=null) shoulder.gameObject.SetActive(false);
                    if(ankle!=null) ankle.gameObject.SetActive(false);
                    if(shoe!=null) shoe.SetLocalPositionAndRotation(foot,Quaternion.identity);
                }

                // Report new renderers so picking snapshots the complete mount.
                internal bool Level(Transform post,Quaternion slope,Material surface)
                {
                    bool created=shoulder==null;
                    var start=RidgeKit.BeforeFit(slope*socket,post.localScale);
                    if(shoe==null)
                    {
                        shoulder??=RidgeKit.Place(post,RidgeCivicModel.Brace,start,surface);
                        var run=receiver-start;
                        shoulder.SetLocalPositionAndRotation(start,Quaternion.FromToRotation(Vector3.up,run));
                        // The native Ward jack ends at +850 mm along its ram.
                        shoulder.localScale=new Vector3(.16f,run.magnitude/.85f,.16f);
                    }
                    else
                    {
                        shoulder??=RidgeKit.Place(post,RidgeKilnModel.Hip,start,surface);
                        Link(shoulder,start,receiver,.5f*gauge);
                        var planted=slope*foot;
                        shoe.SetLocalPositionAndRotation(planted,slope);
                        // The native shoe's centre boss extends 24.5 mm above
                        // its pin. Inside it no extension is needed.
                        bool extend=(planted-foot).magnitude>.0245f*gauge;
                        if(extend)
                        {
                            created|=ankle==null;
                            ankle??=RidgeKit.Place(post,RidgeKilnModel.Hip,foot,surface);
                            Link(ankle,foot,planted,.38f*gauge);
                        }
                        if(ankle!=null) ankle.gameObject.SetActive(extend);
                    }
                    shoulder.gameObject.SetActive(true);
                    return created;
                }

                private static void Link(Transform arm,Vector3 start,Vector3 end,float radius)
                {
                    var run=end-start;
                    arm.SetLocalPositionAndRotation(start,Quaternion.FromToRotation(Vector3.forward,run));
                    arm.localScale=new Vector3(radius,radius,run.magnitude/arm.Find("Knee").localPosition.z);
                }
            }

            private HoldMount? port,starboard;
            private Quaternion? supportSlope;
            private Hold planted;
            private Quaternion inclination;

            private void Retract()
            {
                if(planted.Map==null) return;
                port!.Seat(default);
                starboard!.Seat(default);
                planted=default;
            }

            internal Vector3? ServicePoint(GuardBrace side,Camera lens,Dictionary<Mesh,RidgeIndustry.PickMesh> meshes)
            {
                var mount=side==GuardBrace.Port ? port : side==GuardBrace.Starboard ? starboard : null;
                return mount?.ServicePoint(lens,meshes);
            }

            internal void Posture(bool deployed,Vector3 position,Quaternion heading,float seconds,Material surface,
                GuardBrace failures,Hold? contact)
            {
                if (survey != null)
                {
                    float sweep=deployed ? 1 : 0;
                    if (Faction==Side.Custodians || Scout!=null)
                    {
                        if (!Instrument.Advance(deployed,seconds,Scout!=null,out float raise,out sweep)) return;
                        if (Scout!=null)
                        {
                            Scout.Pose(raise,RidgeScoutRig.Posture.Yaw(sweep,seconds));
                            return;
                        }
                        if (Instrument.Folding)
                        {
                            var fold=Quaternion.Euler(Mathf.SmoothStep(-78,0,raise),0,0);
                            survey.SetLocalPositionAndRotation(bearing-fold*bearing,fold);
                            return;
                        }
                    }
                    survey.SetLocalPositionAndRotation(Vector3.zero,RidgeScoutRig.Posture.Yaw(sweep,seconds));
                    return;
                }
                if (Kind is not (Hull.Patrol or Hull.Heavy)) return;
                if (deployed && support==null)
                {
                    support=Support(surface);
                    // The picker snapshots the attached renderers, including
                    // inactive ones. New shoulder links also invalidate it.
                    Picking=null;
                }
                if (support == null) return;
                finish?.Show(deployed ? failures : GuardBrace.None);
                if (support.gameObject.activeSelf != deployed) support.gameObject.SetActive(deployed);
                // Planted supports stay on their feet through deck vibration.
                var hold=contact.GetValueOrDefault();
                if(hold.Map==null) Retract();
                if (!deployed) return;
                if(supportSlope.HasValue && (!contact.HasValue || hold.Map!=null))
                {
                    port!.FollowDeck();
                    starboard!.FollowDeck();
                    supportSlope=null;
                }
                if(!contact.HasValue)
                {
                    support.SetPositionAndRotation(position,heading);
                    return;
                }
                var yaw=Quaternion.Euler(0,hold.Bearing*.1f,0);
                if(hold.Map!=null)
                {
                    // Keep the prepared stance only for the same public
                    // survey, scale, position and chassis bearing.
                    if(!ReferenceEquals(planted.Map,hold.Map) || planted.X!=hold.X ||
                        planted.Y!=hold.Y || planted.Bearing!=hold.Bearing)
                    {
                        var grade=RidgePatrolPose.Measure(hold.Map,hold.X,hold.Y,hold.Bearing,
                            Side.FarShore,deployed:true);
                        inclination=grade.Up==0 ? yaw : yaw*Quaternion.FromToRotation(Vector3.up,
                            new Vector3((float)grade.Right,(float)grade.Up,(float)grade.Forward));
                        port!.Seat(grade.AnkleShift(true));
                        starboard!.Seat(grade.AnkleShift(false));
                        planted=hold;
                    }
                    support.SetPositionAndRotation(position,inclination);
                    return;
                }
                support.SetPositionAndRotation(position,yaw);
                var slope=Quaternion.Inverse(yaw)*heading;
                if(supportSlope.HasValue && supportSlope.Value.Equals(slope)) return;
                if(port!.Level(support,slope,surface) | starboard!.Level(support,slope,surface)) Picking=null;
                supportSlope=slope;
            }

            private Transform Support(Material surface)
            {
                var post = new GameObject("Field hold") { layer = MovingLayer }.transform;
                if(Kind==Hull.Patrol) finish=new SupportFinish();
                post.SetParent(Deck,false);
                // Place a leg's bearings separately. The shoe must remain
                // round and seated even if the hip is made taller or wider.
                bool struts = Fit.Scaled && Faction==Side.FarShore;
                post.localScale = struts ? Vector3.one : Fit.Support;
                if (Fit.Scaled && Kind==Hull.Patrol && Faction==Side.Custodians)
                    post.localScale = new Vector3(Fit.Support.x,Fit.Support.y,Fit.Support.x);
                for (int s = -1; s <= 1; s += 2)
                {
                    if (Faction == Side.Custodians)
                    {
                        // Cordon's shallow cheeks leave the back open. A
                        // Citadel seats two broad returns under its bearing.
                        if (Kind == Hull.Patrol)
                        {
                            // Keep the leaf clear of the moving shoulder. Its inner face
                            // seats on the PatrolCU pad at (±.30,.993,.424), even where
                            // the screen and deck have different horizontal scales.
                            const float angle = 27;
                            float offset = .38f * post.localScale.x - .30f * Fit.Body.x;
                            float depth = .433f * Fit.Body.z - offset * Mathf.Tan(angle * Mathf.Deg2Rad);
                            var anchor = new Vector3(s*.38f,.875f,depth/post.localScale.z);
                            var turn = Quaternion.Euler(0,s*angle,0);
                            var crest = RidgeKit.Place(post,RidgeCivicModel.WardScreen,anchor,surface);
                            crest.localRotation = turn;
                            crest.localScale = new Vector3(.175f,.189f,.22f);
                            var cheek = RidgeKit.Place(post,RidgeCivicModel.Wing,
                                anchor + turn * new Vector3(0,.36f,.068f),surface);
                            cheek.localRotation = turn * Quaternion.Euler(0,-90,-90);
                            cheek.localScale = Vector3.one * .254f;
                            finish!.Bind(s,cheek);
                            // Seat the ram inside the fixed saddle and the
                            // folded wing, crossing the matching screen.
                            var saddle=Vector3.Scale(new Vector3(s*.16f,.94f,.18f),Fit.Body);
                            var end=cheek.localPosition+cheek.localRotation*(new Vector3(.48f,.285f,0)*.254f);
                            Mount(s,new HoldMount(saddle,end,cheek));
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

                void Mount(int side,HoldMount mount)
                {
                    if(side<0) port=mount;
                    else starboard=mount;
                }

                void Brace(int side,int end)
                {
                    // Seat the Patrol's single pair on the fixed sidewalls below the bearing.
                    var pin = end == 0 ? new Vector3(side*.322f,.440f,0)
                        : new Vector3(side*.255f,.584f,end*.209f);
                    var foot = new Vector3(side*.665f,.07f,end*.338f);
                    float gauge = struts ? Mathf.Min(Fit.Body.x,Fit.Body.z) : 1;
                    if (struts)
                    {
                        pin = Vector3.Scale(pin,Fit.Body);
                        foot = Vector3.Scale(foot,new Vector3(Fit.Body.x,gauge,Fit.Body.z));
                    }
                    var link = RidgeKit.Place(post,RidgeKilnModel.Shank,pin,surface);
                    if(end==0) finish!.Bind(side,link);
                    // The long four-strut shin has a deeper heel. Pin it
                    // inside the shoe's upper course instead of below grade.
                    var ankle = foot + (struts && end!=0 ? .020f*gauge*Vector3.up : Vector3.zero);
                    var run = ankle-pin;
                    link.localRotation = Quaternion.LookRotation(run,Vector3.Cross(Vector3.forward,run));
                    float length = run.magnitude / link.Find("Ankle").localPosition.z;
                    link.localScale = struts ? new Vector3(gauge,gauge,length) : Vector3.one*length;
                    var shoe = RidgeKit.Place(post,end == 0 ? RidgeKilnModel.Pad : RidgeKilnModel.Shoe,foot,surface);
                    shoe.localScale = Vector3.one*gauge;
                    if(end==0) Mount(side,new HoldMount(
                        Vector3.Scale(new Vector3(side*.155f,.575f,0),Fit.Body),pin,link,shoe));
                }
            }

            internal void Load(int amount, bool isRare, int rounds)
            {
                if (displayed == (amount, isRare, rounds)) return;
                FinishHandoff();
                released = (displayed.amount, displayed.rare);
                displayed = (amount, isRare, rounds);
                if (rounds > 0)
                {
                    if (pack == null)
                    {
                        pack = workers!.Reel(anchor!);
                        pack.localRotation = Quaternion.Euler(0, 90, 0);
                        reelRadius = -pack.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds.min.y;
                    }
                    // FS-M01 carries the reel across the tray. Both flanges
                    // must stay on its floor at every authorized pack size.
                    float size = ReelScale(rounds);
                    pack.localScale = Vector3.one * size;
                    pack.localPosition = Vector3.up * (reelRadius * size);
                    pack.gameObject.SetActive(true);
                }
                else if (pack != null) pack.gameObject.SetActive(false);

                // A worker that never carried this load needs no renderers
                // for it. Keep each used kit for handoffs and the next load.
                if (alloy != null && (isRare || amount <= 0)) alloy.gameObject.SetActive(false);
                if (rare != null && (!isRare || amount <= 0)) rare.gameObject.SetActive(false);
                if (secondRare != null) secondRare.gameObject.SetActive(false);
                if (secondAlloy != null) secondAlloy.gameObject.SetActive(false);
                if (amount <= 0) return;

                // One centred bundle, then two side by side. Share the same
                // total displayed volume across the switch. A small minimum
                // keeps even the final single unit visible above the rim.
                float fraction = Mathf.Clamp01((float)amount / (isRare ? FullRare : FullAlloy));
                bool pair = fraction > .25f;
                float volume = Mathf.Lerp(.12f, 1f, fraction) * (pair ? 1 : 2);
                float scale = BatchScale * Mathf.Pow(volume, 1f / 3f);
                var batch = isRare
                    ? rare ??= workers!.Ore(anchor!,true)
                    : alloy ??= workers!.Ore(anchor!,false);
                batch.gameObject.SetActive(true);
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

            // Follow the actual load, with a moving landing on the worker and
            // a fixed receiving mouth at the dock. Never make another pile.
            private (int amount,bool rare) released;
            private Transform? parcel, companion;
            private readonly float railRise;
            private Vector3 rest;
            private float started, duration, fall;
            private Receipt transfer;
            private bool caught;
            private bool Unloading => transfer.Site!=0;
            internal bool Carrying => displayed.amount!=0 || parcel!=null;

            // The same clock that places the bundle also closes the clamp.
            // A view cut, a lost fitting or a second load cancels this one.
            internal bool Ready(float clock) =>
                Unloading && !caught && clock-started>=duration && parcel!=null;

            internal Receipt? TakeReceipt(float clock)
            {
                if (!Ready(clock)) return null;
                caught = true;
                return transfer;
            }

            internal bool Handoff(Receipt endpoint,float clock)
            {
                bool leaving = endpoint.Site!=0, isRare = endpoint.Rare;
                var load = leaving ? released : (displayed.amount,displayed.rare);
                if (load.amount<=0 || load.rare!=isRare || leaving!=(displayed.amount==0)) return false;
                FinishHandoff();
                transfer = endpoint;
                caught = false;
                started = clock;
                var batch = parcel = (isRare ? rare : alloy)!;
                rest = batch.localPosition;
                // Paired loads use the same equal and opposite floor offsets.
                companion = rest.x==0 ? null : isRare ? secondRare : secondAlloy;
                // Solve the time to rise above the higher of the two ends
                // and return to the lower one under the scene's gravity.
                float drop = Mathf.Abs(batch.parent.position.y - endpoint.Shoe.y);
                fall = Mathf.Max(.5f,-.5f*Physics.gravity.y);
                duration = Mathf.Sqrt(railRise/fall) + Mathf.Sqrt((drop+railRise)/fall);
                batch.gameObject.SetActive(true);
                if (companion!=null) companion.gameObject.SetActive(true);
                AdvanceHandoff(clock);
                return true;
            }

            private void AdvanceHandoff(float clock)
            {
                if (parcel==null) return;
                float age = clock-started;
                if (age<0 || age>=duration+(Unloading ? 3f/Duel.Rate : 0)) { FinishHandoff(); return; }
                float t = Mathf.Min(1,age/duration);
                Transform tray = parcel.parent;
                Vector3 terminal = transfer.Shoe;
                // Start and finish in the live socket, even while the
                // worker turns. Ease the horizontal stroke so the load
                // comes vertically through the mouth of the basket.
                float u = Unloading ? t : 1-t;
                Vector3 travel = Vector3.Lerp(tray.position,terminal,u*u*(3-2*u));
                travel.y = Mathf.Lerp(tray.position.y,terminal.y,u) +
                    fall * duration * duration * u * (1-u);
                // Seat a single or paired stack squarely on the receiver.
                // Decouple it from the departing Worker's pitch and yaw.
                var turn = Unloading ? Quaternion.Slerp(Quaternion.identity,
                    Quaternion.Inverse(tray.rotation)*transfer.Facing,u*u*(3-2*u)) : Quaternion.identity;
                Vector3 local = tray.InverseTransformPoint(travel);
                parcel.localRotation = turn;
                parcel.localPosition = local + turn*rest;
                if (companion!=null)
                {
                    companion.localRotation = turn;
                    companion.localPosition = local - turn*rest;
                }
            }

            private void FinishHandoff()
            {
                if (parcel==null) return;
                parcel.localPosition=rest;
                parcel.localRotation=Quaternion.identity;
                if (Unloading) parcel.gameObject.SetActive(false);
                if (companion!=null)
                {
                    companion.localPosition=-rest;
                    companion.localRotation=Quaternion.identity;
                    if (Unloading) companion.gameObject.SetActive(false);
                }
                parcel=companion=null;
            }

            // Rotate in the master's frame before applying the independent
            // scales, exactly as in the damage and body vertex shader.
            internal Vector3 DeckPoint(Vector3 mark)
            {
                var local = mark - Socket(Kind,Faction);
                if (!Fit.Scaled) return Deck.TransformPoint(local*Scale);
                return Deck.position + frame * Vector3.Scale(pitchRotation*local,Fit.Body);
            }

            internal void Rebind(in RidgeActorKey key)
            {
                Reset();
                Key=key;
                seed=GaitSeed(key.Id);
            }

            internal static float GaitSeed(int id) => Mathf.Repeat((id - 1) * .618034f, 1f);
            internal static float Cycle(Hull kind,Side faction) =>
                RidgeCompany.Armoured(kind,faction) ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle;
            internal static Vector3 TrayArm => RidgeWalkerFit.Clips - Pivot;

            internal static Vector4 SocketPose(in RidgeWalkerFit fit,float cycle,float seed,Vector3 socketArm,
                Vector3 position,Quaternion heading,float travel,float motion,float seconds,
                out Vector3 point,out Quaternion rotation,out Quaternion tilt)
            {
                // Like WalkerFactory.AprilMount, follow WalkerPose.hlsl's rigid
                // deck. The instanced walkers also have a per-serial gait seed.
                float phase = Mathf.Repeat(travel / fit.Stride / cycle + seed, 1f) * (2 * Mathf.PI);
                float idle = Mathf.Sin(1.69f * seconds + 2 * Mathf.PI * seed);
                float weight = Mathf.Clamp01(motion);
                float bounce = Mathf.Lerp(.0017f * idle, .0033f * Mathf.Cos(2 * phase - .27f), weight);
                float sway = .007f * Mathf.Sin(phase - .3f) * weight;
                float pitch = Mathf.Lerp(.0028f * idle, .017f + .0047f * Mathf.Sin(2 * phase), weight);
                tilt = Quaternion.AngleAxis(pitch * Mathf.Rad2Deg, Vector3.right);
                var socket = Pivot + new Vector3(sway, bounce, 0) + tilt * socketArm;
                point = position + heading * Vector3.Scale(socket,fit.Body);
                rotation = heading * (fit.Body.y==fit.Body.z ? tilt : fit.DeckTilt(pitch));
                // The chassis shader uses the master's pitch before scaling.
                return new Vector4(1 - 2 * tilt.x * tilt.x, 2 * tilt.x * tilt.w, bounce, sway);
            }

            internal Vector4 Pose(Vector3 position, Quaternion heading, float travel,
                                  float motion, float seconds)
            {
                frame = heading;
                var deck=SocketPose(Fit,cycle,seed,socketArm,position,heading,travel,motion,seconds,
                    out var point,out var rotation,out pitchRotation);
                Deck.SetPositionAndRotation(point,rotation);
                if (Kind==Hull.Worker) AdvanceHandoff(seconds);
                // Only this pool activates or hides the deck. Activate after
                // placing it, once per checkout, even on a key-only rebind.
                if (!active)
                {
                    Deck.gameObject.SetActive(true);
                    active=true;
                }
                return deck;
            }

            internal void Reset()
            {
                Retract();
                if (Kind == Hull.Worker) Load(0, false, 0);
                FinishHandoff();
                released=default;
                Instrument.Reset();
                Weapon?.Reset();
            }

            internal void Hide()
            {
                Deck.gameObject.SetActive(false);
                active=false;
                Key = default;
                Reset();
            }
        }
    }
}
