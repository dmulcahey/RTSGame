#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // Runtime uses only linked, authored assets. The moving deck stays at the
    // exact same pitch and phase as its walker. Its Y axis is the bearing.
    internal sealed class RidgeCombatMount
    {
        private readonly Transform deck, head, muzzle;
        internal Transform? Magazine => reel;
        private readonly Transform? portB, reel, barrel;
        private readonly Vector3 fullScale;

        // Both seats use the native centred QuayReel. Its local Z axle is
        // already part of the mesh. Only the external journals are built
        // into the rotating head. Dimensions are in the unscaled deck frame.
        internal readonly struct ReelSeat
        {
            internal readonly Vector3 Offset;
            internal readonly Quaternion Turn;
            internal readonly float HalfSpan, Radius;

            internal ReelSeat(bool flat, bool authoring = false)
            {
                // CU-N14 lies horizontal inside the blue liner. FS-N12
                // runs fore and aft on the same heading as its single tube.
                Offset = new Vector3(0,flat ? .071f : .084f,.047f);
                Turn = flat ? Quaternion.Euler(-90,0,0) : Quaternion.identity;
                HalfSpan = flat ? .055f : .143f;
                Radius = flat ? .171f : .106f;
                if (!authoring)
                {
                    // A round winding uses the limiting section, while the
                    // ends of the axle stay seated even as the load shrinks.
                    float radial = RingScale(flat), height = RiseScale(flat);
                    Offset = new Vector3(0, Offset.y * height, Offset.z * radial);
                    HalfSpan *= flat ? height : radial;
                    Radius *= flat ? radial : height;
                }
            }

            internal Vector3 FullScale(Bounds drum)
            {
                float radial = Radius / Mathf.Max(drum.extents.x,drum.extents.y);
                return new Vector3(radial,radial,HalfSpan/drum.extents.z);
            }

            // Retain the carrier's physical fill gauge. A smaller winding
            // still meets both bearings and never slides along the shaft.
            internal static Vector3 Loaded(Vector3 full,int rounds)
            {
                float fill = RidgeRoles.ReelScale(rounds) / RidgeRoles.ReelScale(RidgeConfig.MagazineLimit);
                return new Vector3(full.x*fill,full.y*fill,full.z);
            }
        }

        private Vector3 chassis, eventAim;
        private readonly bool scaled;
        private readonly Vector3 pivot;
        private Quaternion firingTurn;
        private float shotTime = float.NegativeInfinity;
        private int load = -1;
        private bool second, tubeSeated, worldBore;
        private const float RecoilSeconds = .16f;


        // Fixed rig anchor. The native kits and their socket transforms are
        // already fitted to each deck in author metres, including the well.
        internal const float Bearing = .223f;
        private const float Anchor = .810f;
        internal static readonly Vector3 HeavySocket = Vector3.up * (Anchor - Bearing);
        internal static float SeatHeight(bool flat) => flat ? .744f : .679f;
        internal static float RingScale(bool flat) => flat ? .171f / .222f : .306f / .283f;
        internal static float RiseScale(bool flat) =>
            ((flat ? .908f : .850f) - SeatHeight(flat)) / ((flat ? .460f : .457f) - Bearing);
        private static Vector3 SeatOffset(Hull kind, Side faction) => kind == Hull.Heavy
            ? Vector3.up * (SeatHeight(faction == Side.Custodians) - Anchor) : Vector3.zero;
        // Keep head travel independent of the undercarriage. The race
        // stays round at every yaw and the bore recoils on its own axis.
        private readonly Vector3 seatOffset;
        private readonly float recoilScale, headDepth;
        private readonly GuardTube tube;

        // The sliding tube and its turned lip use one round section. Extend
        // from the machined breech inside the receiver, never from the race
        // centre. The parent and the native muzzle socket keep their pivots.
        internal readonly struct GuardTube
        {
            internal readonly Vector3 Origin, Scale;
            internal GuardTube(RidgeWalkerFit fit,Vector3 muzzle)
            {
                const float breech = .076f;
                float length = (fit.GuardReach/fit.Head.z-breech)/(muzzle.z-breech);
                float gauge = .80f*fit.Head.x;
                Scale = new Vector3(gauge/fit.Head.x,gauge/fit.Head.y,length);
                Origin = new Vector3(0,muzzle.y*(1-Scale.y),breech*(1-length));
            }

            internal Vector3 AtRest(Vector3 point) => Origin + Vector3.Scale(Scale,point);
        }

        private static string Key(Hull kind, Side faction) => (kind,faction) switch
        {
            (Hull.Patrol,Side.Custodians) => "CombatPatrolCU",
            (Hull.Patrol,Side.FarShore) => "CombatPatrolFS",
            (Hull.Heavy,Side.Custodians) => "CombatHeavyCU",
            (Hull.Heavy,Side.FarShore) => "CombatHeavyFS",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        private static Transform Socket(Transform model, string name)
        {
            var socket = model.Find(name);
            if (!socket) throw new InvalidOperationException(model.name + " needs its " + name + " socket");
            return socket;
        }

        internal RidgeCombatMount(Transform deck, Hull kind, Side faction, Material surface, Material drum,
            RidgeWalkerFit fit,RidgeRigParts parts)
        {
            this.deck = deck;
            bool heavy = kind == Hull.Heavy;
            scaled = fit.Scaled;
            pivot = Hinge(kind,fit);
            // The Heavy chassis mesh now includes the fixed shoulder and bearing.
            head = RidgeKit.Place(deck, Key(kind,faction), Vector3.zero, surface);
            recoilScale = faction == Side.Custodians ? .68f : .86f;
            // The light rail uses a shorter stroke on the armored shoulder.
            // The legacy CU kit has a single rigid head fixed to its clips.
            if (!heavy) recoilScale *= RidgeCompany.Armoured(kind,faction) ? .5f : fit.Scaled ? 1 : 0;
            seatOffset = Vector3.Scale(SeatOffset(kind,faction),fit.Body);
            head.localPosition = seatOffset;
            // Traversal and magazine fill never resize the head. A new
            // physical scale replaces the entire fitting.
            head.localScale = fit.Head;
            headDepth = fit.Head.z;
            muzzle = Socket(head, "Muzzle");
            if (fit.Scaled && !heavy && faction==Side.Custodians)
            {
                barrel = RidgeRigParts.Link(head,"Sliding tube");
                parts.Bind(head,barrel);
                tube = new GuardTube(fit,muzzle.localPosition);
                barrel.localScale = tube.Scale;
                barrel.localPosition = tube.Origin;
                muzzle.SetParent(barrel,false);
            }
            if (heavy)
            {
                if (faction == Side.Custodians) portB = Socket(head, "PortB");
                var spindle = Socket(head, "Magazine");
                spindle.gameObject.layer = deck.gameObject.layer;
                var seat = new ReelSeat(faction == Side.Custodians);
                reel = RidgeKit.Place(spindle,"QuayReel",seat.Offset,drum);
                reel.localRotation = seat.Turn;
                var spindleScale = seat.FullScale(reel.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds);
                // The horizontal FS spindle has radial axes X and Y. Fit
                // the short section without shortening the axle. The CU
                // winding lies flat and both radial axes already match.
                if (faction == Side.FarShore)
                {
                    float clearance = Mathf.Min(fit.Head.x,fit.Head.y);
                    spindleScale.x *= clearance / fit.Head.x;
                    spindleScale.y *= clearance / fit.Head.y;
                }
                fullScale = spindleScale;
                reel.gameObject.SetActive(false);
            }
        }

        // Preserve the existing deck bearing while elevating the rigid head.
        // Solve in its unrotated frame. A paired bore has a lateral offset
        // and neither muzzle necessarily crosses the centre of the bearing.
        private static Vector3 Hinge(Hull kind,RidgeWalkerFit fit) =>
            kind==Hull.Heavy ? Vector3.up*(Bearing*fit.Head.y) : Vector3.zero;

        private static Quaternion Sight(Vector3 target,Vector3 socket)
        {
            float run=Mathf.Sqrt(Mathf.Max(0,target.x*target.x+target.z*target.z-socket.x*socket.x));
            float reach=Mathf.Sqrt(Mathf.Max(0,run*run+target.y*target.y-socket.y*socket.y));
            float yaw=Mathf.Atan2(target.x,target.z)-Mathf.Atan2(socket.x,run);
            float rise=Mathf.Atan2(target.y,run)-Mathf.Atan2(socket.y,reach);
            return Quaternion.Euler(-rise*Mathf.Rad2Deg,yaw*Mathf.Rad2Deg,0);
        }

        private void Point(Vector3 aim, float recoil,bool firing=false)
        {
            Quaternion turn;
            Vector3 station=seatOffset;
            if(scaled && firing)
            {
                // The launch axis is a world direction. Keep the bearing
                // seated as the hull turns and the deck pitches under it.
                turn=worldBore ? Quaternion.LookRotation(deck.InverseTransformDirection(eventAim)) : firingTurn;
                station+=pivot-turn*pivot;
            }
            else
            {
                aim.y = 0;
                var local = deck.InverseTransformDirection(aim);
                local.y = 0;
                turn = local.sqrMagnitude < 1e-8f ? Quaternion.identity : Quaternion.LookRotation(local);
            }
            var kick = Vector3.back * (recoilScale * recoil);
            if (barrel!=null)
            {
                head.localRotation = turn;
                Slide(kick,firing);
            }
            else head.SetLocalPositionAndRotation(station + turn * (kick * headDepth),turn);
        }

        private void Slide(Vector3 kick,bool firing)
        {
            // The head traverses every frame. Only recoil moves its child
            // along the bore. Re-seat once after each shot or rebind.
            if (tubeSeated && !firing) return;
            barrel!.localPosition = tube.Origin + kick*tube.Scale.z;
            tubeSeated = !firing;
        }

        private static float Stroke(float t) => .014f * (4*t*(1-t));

        // The flight owns its original world point. Traversal and recoil
        // stay on this visible deck, even when playback interpolates behind.
        internal void PatrolLaunch(Vector3 bore,float seconds,float age)
        {
            if (age<0 || age>=RecoilSeconds || bore==Vector3.zero) return;
            worldBore=true;
            eventAim=bore;
            shotTime=seconds-age;
            Point(bore,Stroke(age/RecoilSeconds),true);
        }

        internal void Track(Vector3 position, Vector3 aim, int rounds, float seconds)
        {
            chassis = position;
            // Replay only the short response to an already authorized exposure.
            // A simulation pause freezes the movement. Roster loss resets it.
            float t = (seconds - shotTime) / RecoilSeconds;
            bool kick = t >= 0 && t < 1;
            float slide = kick ? Stroke(t) : 0;
            Point(kick ? eventAim : aim,slide,kick);
            if (reel == null || load == rounds) return;
            load = rounds;
            if (rounds > 0) reel.localScale = ReelSeat.Loaded(fullScale,rounds);
            reel.gameObject.SetActive(rounds > 0);
        }

        // Called only by the non-redacted event branch. Keep the authorized
        // ground point even if the visible body has since taken another step.
        internal Vector3 Fire(Vector3 ground, Vector3 aim, float seconds)
        {
            worldBore = false;
            eventAim = aim;
            shotTime = seconds;
            Transform port = second && portB != null ? portB : muzzle;
            if(scaled)
            {
                // Aim is the complete displacement from the reported station.
                // Subtract the deck's current sway and pitch exactly once.
                Vector3 target=deck.InverseTransformPoint(chassis+aim)-seatOffset-pivot;
                var socket = barrel==null ? port.localPosition : tube.AtRest(port.localPosition);
                firingTurn=Sight(target,Vector3.Scale(socket,head.localScale)-pivot);
            }
            Point(aim,0,true);
            second = !second;
            return ground + (port.position - chassis);
        }

        internal const int Torn=2;
        internal static float LeafAngle(int i)=>Mathf.Lerp(.96f,Mathf.PI*2-.96f,i/13f);
        internal static Vector3 Break {
            get {
                float a=LeafAngle(Torn)+.196f;
                return new Vector3(.629f*Mathf.Sin(a),.170f,.064f+.88f*.629f*Mathf.Cos(a));
            }
        }
        internal Vector3 Tear => head.TransformPoint(Break);
        internal Vector3 Outward => head.TransformVector(new Vector3(Break.x,0,Break.z)).normalized;
        internal void Reset()
        {
            shotTime = float.NegativeInfinity;
            eventAim = Vector3.zero;
            worldBore = false;
            second = false;
            tubeSeated = false;
        }

        // Simultaneous losses may remove both bodies in one update. No old
        // transform survives a visibility break. Resolve only the neutral
        // offset from that source's own authored socket and event bearing.
        internal static Vector3 LastPort(Hull kind, Side faction, Vector3 socket,
                                         Vector3 ground, Vector3 aim, bool worldScale=false,RidgeScaleSnapshot? snapshot=null)
        {
            string key = Key(kind,faction);
            var asset = RidgeKit.RequirePrefab(key);
            Vector3 port = Socket(asset.transform,"Muzzle").localPosition;
            var fit = RidgeWalkerFit.For(faction,kind,worldScale,snapshot);
            if(worldScale)
            {
                var pivot=Hinge(kind,fit);
                var seat=Vector3.Scale(socket+SeatOffset(kind,faction),fit.Body)+pivot;
                if(fit.GuardReach>0) port=new GuardTube(fit,port).AtRest(port);
                var offset=Vector3.Scale(port,fit.Head)-pivot;
                return ground+seat+Sight(aim-seat,offset)*offset;
            }
            var yaw = aim.sqrMagnitude < 1e-8f ? Quaternion.identity : Quaternion.LookRotation(aim);
            return ground + yaw * (Vector3.Scale(socket + SeatOffset(kind,faction),fit.Body)
                + Vector3.Scale(port,fit.Head));
        }
    }
}
