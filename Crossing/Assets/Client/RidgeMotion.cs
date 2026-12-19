#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Presentation follows complete authorized snapshots, never a predicted
    // destination. Keep two ticks of interpolation slack at 30 Hz. Each track
    // belongs to one uninterrupted period of visibility for a single ID.
    internal sealed class RidgeMotion
    {
        internal struct Pose
        {
            public Vector3 Position;
            public float Heading, Travel, Weight, Height, Radius, Damage;
            public Hull Kind;
            public Side Faction;
            public int Seat;
            internal Vector4 ContactPlane, Flight;
            internal int Transfers;
            internal float Facing, TurnRate, Gait;
            internal float RampPitch;
            internal bool BackingOff;
            public Quaternion Rotation => Quaternion.Euler(0,Heading,0);
        }

        internal enum Rig { Heavy, Light, Carrier, Lintel }

        // A diagonal carries one rigid plane. Keep the support plane in body
        // coordinates, hand it to the other diagonal at the edge of travel.
        internal static void Plant(ref Vector4 contact, ref Vector4 flight, ref int swaps, Vector3 delta,
            float previous, float current, float dt, int id, Rig rig=Rig.Heavy, float lintelStride=0)
        {
            // World radii enclose the ankle bearings. The carrier is full
            // size, the same link mesh in a company has a shorter stride.
            bool small = rig==Rig.Lintel;
            float scale = small ? RidgeFilm.LintelGameScale : rig==Rig.Carrier ? 1 : RidgeCompany.Scale;
            float radius = small ? .09f*scale : rig==Rig.Heavy ? .66f : .55f*scale;
            float cycle = small ? lintelStride : rig==Rig.Heavy ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle;
            float limit = cycle*scale*.25f;
            // Lintel's 42.5 mm links have less outward reach than fore-aft
            // travel. Bound the stance and its incoming swing by one ellipse.
            float Cost(Vector2 v) { if(small) v.x*=1.3f; return v.magnitude; }
            float yaw = Mathf.DeltaAngle(previous,current) * Mathf.Deg2Rad;
            float length = delta.magnitude + radius * Mathf.Abs(yaw);
            if(length<.000001f && Mathf.Abs(contact.w)<=1) return;
            float diagonal = contact.w == 0 ? ((id & 1) == 0 ? 1 : -1) : Mathf.Sign(contact.w);
            Vector2 shift = new Vector2(contact.x,contact.y) * scale;
            Vector2 swing = new Vector2(flight.x,flight.y) * scale;
            float tilt = Mathf.Asin(flight.z), elapsed = flight.w;
            if (rig!=Rig.Heavy && length<=.00001f) elapsed=0;
            float edge = limit-(small ? .0002f : .002f);
            float lead = limit-(small ? .001f : .009f);
            float angle = Mathf.Asin(contact.z);
            float extent = Cost(shift) + radius * Mathf.Abs(angle), remaining = edge;
            // Subdivide only at a possible touchdown. Account for all travel
            // between display frames without changing the actor or the clock.
            float bound=small ? length*1.3f : length;
            int count = bound + extent < edge ? 1 :
                Mathf.Clamp(Mathf.CeilToInt(bound/(small ? .001f : .004f)),1,192);
            float step = yaw/count;
            float c = Mathf.Cos(step), s = Mathf.Sin(step);
            float initial = previous * Mathf.Deg2Rad;
            Vector2 move = new Vector2(Mathf.Cos(initial)*delta.x - Mathf.Sin(initial)*delta.z,
                Mathf.Sin(initial)*delta.x + Mathf.Cos(initial)*delta.z) / count;
            Vector2 Rotate(Vector2 v) => new Vector2(c*v.x-s*v.y,s*v.x+c*v.y);
            for(int i=0;i<count;i++)
            {
                move = Rotate(move);
                Vector2 next = Rotate(shift)-move;
                float turn = angle+step;
                float size = Cost(next) + radius*Mathf.Abs(turn);
                float h=small ? Cost(move)+radius*Mathf.Abs(step) : length/count;
                remaining=edge+(size<extent ? size : -size);
                // A new direction must also retarget the airborne sole.
                // Mirroring the previous stand would retain old offsets.
                if(length>.00001f)
                {
                    float left=edge+(size<extent ? extent : -extent);
                    float blend=Mathf.Clamp01(h/Mathf.Max(left,.000001f));
                    swing+=(move*(lead/h)-swing)*blend;
                    tilt+=(-step*(lead/h)-tilt)*blend;
                    elapsed+=h;
                }
                if(size>=edge)
                {
                    diagonal=-diagonal;
                    swaps++;
                    float cap=Mathf.Min(1,limit/size);
                    next*=cap; turn*=cap;
                    (next,swing)=(swing,next);
                    (turn,tilt)=(tilt,turn);
                    size=Cost(next) + radius*Mathf.Abs(turn);
                    elapsed=0;
                }
                shift=next; angle=turn; extent=size;
            }
            float phase=Mathf.Clamp01(2*Mathf.Min(elapsed,remaining)/(lead+edge));
            float arc=phase*(2-phase);
            float lower=Mathf.Max(0,Mathf.Abs(contact.w)-1-dt*12);
            float lift=length<=.00001f ? lower : arc*arc;
            if (rig!=Rig.Heavy && dt>0)
            {
                // The final fractions of a degree of target tracking can
                // otherwise leave a leg at full lift for half a second.
                // Settle the unloaded pair as speed falls, retaining the
                // ordinary descent limit on an abrupt brake.
                float speed=length/dt;
                float height=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.003f,.24f,speed));
                lift=Mathf.Min(lift,Mathf.Max(lower,height));
                if (height==0) elapsed=0;
            }
            flight=new Vector4(swing.x/scale,swing.y/scale,Mathf.Sin(tilt),elapsed);
            contact=new Vector4(shift.x/scale,shift.y/scale,
                Mathf.Sin(angle),diagonal*(1+lift));
        }

        // A land order ends at the physical bank. The route may reverse on
        // the very next tick. Back clear while lifting the plate, then turn
        // under the same clock as the hull, its crew and the picking volume.
        private static void Ferry(DuelView view,Contact boat,ref Pose pose,float heading,float dt,bool first)
        {
            const float stowed=-84, degreesPerSecond=120;
            if(!first && (view.Paused || view.Winner>=0)) return;
            if(first || !pose.BackingOff) pose.Heading=heading;
            else if(pose.RampPitch==stowed)
            {
                pose.Heading=Mathf.MoveTowardsAngle(pose.Heading,heading,dt*degreesPerSecond);
                pose.BackingOff=Mathf.Abs(Mathf.DeltaAngle(pose.Heading,heading))>.001f;
            }
            bool landed=RidgeFleetView.Landed(view,boat,pose.Position,pose.Rotation);
            float target=landed ? 0 : stowed;
            pose.RampPitch=first ? target : Mathf.MoveTowards(pose.RampPitch,target,dt*degreesPerSecond);
            if(landed) pose.BackingOff=true;
        }

        private sealed class Track
        {
            public Pose Pose;
            private readonly (int tick, Vector3 position)[] samples = new (int, Vector3)[6];
            private int count, head;

            // A lifted workshop can return in a new place with its original
            // identity even if no intermediate report reached this observer.
            public bool Relocated(Contact unit,int station)
            {
                if (!RidgeDesigns.Added(unit.Kind) || !RidgeDesigns.Building(unit.Kind)) return false;
                var site = RidgeField.World(unit.X,unit.Y,station);
                return site.x != Pose.Position.x || site.z != Pose.Position.z;
            }

            public void Start(DuelView view, Contact unit, ValleyScene valley)
            {
                count = head = 0;
                float facing = unit.Seat == 0 ? 90 : -90;
                if (RidgeDesigns.Added(unit.Kind)) facing = RidgeSpecialistView.Heading(unit);
                Vector3 point;
                if (RidgeFleetView.Afloat(unit.Kind))
                {
                    point = RidgeFleetView.Centre(view.Layout,unit);
                    facing = RidgeFleetView.Heading(view.Layout,unit,facing);
                }
                else
                {
                    point = RidgeField.World(unit.X,unit.Y,view.Layout.Station);
                    point.y = Surface(valley,point,unit.Kind);
                    if (!RidgeStats.Mobile(unit.Kind))
                        point = RidgeIndustry.Bearing(view.Layout,unit,point,out _);
                }
                Pose = new Pose
                {
                    Position = point, Heading = facing, Facing = facing,
                    Seat = unit.Seat, Kind = unit.Kind,
                    Faction = unit.Seat == view.Seat ? view.Own : view.Rival,
                    Height = RidgeField.Height(view,unit), Radius = RidgeField.Radius(view,unit)
                };
                if(unit.Kind==Hull.Ferry) Ferry(view,unit,ref Pose,facing,0,true);
            }

            public void Push(int tick, Contact unit, int station)
            {
                // Condition is a current observation. Do not interpolate an
                // injury, replay an old hit, or delay a same-tick repair.
                if (unit.Kind == Hull.Lead)
                    Pose.Damage = unit.Maximum > 0 ? Mathf.Clamp01(1f - unit.Health / (float)unit.Maximum) : 0;
                if (RidgeDesigns.Added(unit.Kind))
                {
                    // Seating cargo or opening a parasol changes framing in place.
                    Pose.Height = RidgeSpecialistView.Height(unit);
                    Pose.Radius = RidgeSpecialistView.Radius(unit);
                }
                if (count == 0) count = 1;
                else if (tick > samples[head].tick)
                {
                    head = (head + 1) % samples.Length;
                    count = Mathf.Min(count + 1,samples.Length);
                }
                samples[head] = (tick,RidgeField.World(unit.X,unit.Y,station));
            }

            public Vector3 Sample(float clock)
            {
                var a = samples[head];
                var b = a;
                for (int i = 1; i < count && a.tick > clock; i++)
                {
                    b = a;
                    a = samples[(head + samples.Length - i) % samples.Length];
                }
                return Vector3.Lerp(a.position,b.position,Mathf.InverseLerp(a.tick,b.tick,clock));
            }
        }

        // Bound storage by concurrent observations, not the highest serial
        // ever produced. Removed IDs are absent from the next frame's map.
        private const int Capacity = RidgeSiting.MaxContacts;
        private Dictionary<int,Track> live = new(Capacity), next = new(Capacity);
        private readonly Stack<Track> spare = new(Capacity);
        // A real shore contact can be visible while its ferry ramp is still
        // lowering. Draw and pick that ID once at its crossing pose. Never
        // feed the deck position back into terrain or interpolation samples.
        internal sealed class Passenger { internal Pose Pose; }
        private readonly Dictionary<int,Passenger> passengers = new();
        internal void Disembark(int id,Passenger passenger) => passengers.Add(id,passenger);
        private readonly int[] leads = new int[2];
        private DuelView? latest;
        private const float Rate = Duel.Rate;
        private float clock;
        public float Seconds => Mathf.Max(0,clock) / Rate;
        public bool NewSession { get; private set; }
        public ref readonly Pose this[int id]
        {
            get
            {
                if(passengers.Count!=0 && passengers.TryGetValue(id,out var passenger)) return ref passenger.Pose;
                return ref live[id].Pose;
            }
        }
        public bool Visible(int id) => live.ContainsKey(id);
        public int Lead(int seat) => leads[seat];

        public void Clear()
        {
            passengers.Clear();
            foreach (var track in live.Values) spare.Push(track);
            live.Clear();
            latest = null;
            clock = 0;
            leads[0] = leads[1] = 0;
        }

        private void Observe(DuelView view, ValleyScene valley)
        {
            leads[0] = leads[1] = 0;
            foreach (var unit in view.Units)
            {
                if (live.TryGetValue(unit.Id,out var track))
                {
                    live.Remove(unit.Id);
                    // A different opening site repositions the same IDs at
                    // tick zero. It is a placement, not travel across the map.
                    if (view.Tick == 0 && view.Layout.FreePlacement || track.Pose.Kind != unit.Kind ||
                        track.Relocated(unit,view.Layout.Station))
                        track.Start(view,unit,valley);
                }
                else
                {
                    track = spare.Count == 0 ? new Track() : spare.Pop();
                    // Forget old heading, terrain, stride and every sample on
                    // reveal. An invisible interval must never become a path.
                    track.Start(view,unit,valley);
                }
                track.Push(view.Tick,unit,view.Layout.Station);
                next.Add(unit.Id,track);
                if (unit.Kind == Hull.Lead) leads[unit.Seat] = unit.Id;
            }
            foreach (var missing in live.Values) spare.Push(missing);
            live.Clear();
            (live,next) = (next,live);
            latest = view;
        }

        internal static float Surface(ValleyScene valley, Vector3 p, Hull kind) =>
            valley.SurfaceY(p.x,p.z) + (kind != Hull.Lead && RidgeStats.Mobile(kind) ? .002f : 0);

        public float Advance(DuelView view, ValleyScene valley, float frameDelta, float lintelStride)
        {
            // A visible ferry must renew each transfer from this report.
            passengers.Clear();
            NewSession = latest == null || view.Tick < latest.Tick ||
                latest.Seat != view.Seat || latest.Own != view.Own || latest.PublicAudience != view.PublicAudience;
            float prior = clock;
            if (NewSession)
            {
                Clear();
                clock = view.Tick - 2;
            }
            // A paused step must expose the current tick immediately. Repeated
            // snapshots (including configuration changes) may update the roster
            // at that tick but must not advance stride, turn rate or idle phase.
            if (view.Paused || view.Winner >= 0) clock = view.Tick;
            else if (!NewSession && view.Tick > 0)
            {
                // Let late packets consume the cushion without extrapolating.
                float gap = view.Tick - clock;
                float rate = gap > 3.5f ? 1.10f : gap < 1.5f ? .90f : 1;
                clock = Mathf.Clamp(clock + frameDelta * Rate * rate, view.Tick - 4, view.Tick);
            }
            if (view != latest) Observe(view,valley);
            float dt = NewSession ? 0 : Mathf.Clamp((clock - prior) / Rate,0,.1f);
            if (dt <= 0) return 0;
            foreach (var unit in view.Units)
            {
                if (!RidgeStats.Mobile(unit.Kind)) continue;
                var track = live[unit.Id];
                Vector3 p = track.Sample(clock);
                ref Pose pose = ref track.Pose;
                Vector3 delta = p - pose.Position;
                delta.y = 0;
                bool moving = delta.sqrMagnitude > 1e-12f;
                float previous = pose.Heading;
                Vector3 facing = delta;
                int target = unit.FiringAt > 0 ? unit.FiringAt : unit.AttackId;
                if (RidgeStats.Marine(unit.Kind))
                {
                    // A vessel backs out of a slip without swinging its stern
                    // through a pier. Gun aim is independent of hull bearing.
                    p.y = RidgeFleetView.Water;
                    pose.Position = p;
                    float heading=RidgeFleetView.Heading(view.Layout,unit,previous);
                    if(unit.Kind==Hull.Ferry) Ferry(view,unit,ref pose,heading,dt,false);
                    else pose.Heading=heading;
                    pose.Facing = pose.Heading;
                    pose.Weight = moving ? 1 : 0;
                    pose.Travel += delta.magnitude;
                    continue;
                }
                bool cutting=unit.Kind==Hull.Worker && unit.State==Work.Fell &&
                    unit.AimSite>=0 && unit.WorkTicks>0 && !moving;
                // Extraction and transfers have an observed bearing at rest.
                // The other seat need not know the seam or transfer partner.
                bool working = !moving && RidgeDesigns.Industrial(unit.Kind);
                if ((unit.Kind==Hull.Heavy || cutting || working) && (unit.FaceX!=0 || unit.FaceY!=0))
                    facing=new Vector3(unit.FaceX,0,-unit.FaceY);
                else if (!moving && target > 0 && live.TryGetValue(target,out var opponent))
                    facing = opponent.Sample(clock) - p;
                if (facing.sqrMagnitude > 1e-12f)
                    pose.Facing = Mathf.Atan2(facing.x,facing.z) * Mathf.Rad2Deg;
                pose.Heading = Mathf.SmoothDampAngle(previous,pose.Facing,
                    ref pose.TurnRate,.085f,RidgeDesigns.Landmark(unit.Kind) ? 64f : 390f,dt);

                if (moving)
                {
                    // WalkerPose and Lintel both plant along local +Z. Back
                    // through the first part of a reversal, then advance as
                    // the hull turns. A stop never resets the stride.
                    float yaw = Mathf.LerpAngle(previous,pose.Heading,.5f);
                    Vector3 forward = Quaternion.Euler(0,yaw,0) * Vector3.forward;
                    pose.Travel += Vector3.Dot(delta,forward);
                }
                if (unit.Kind != Hull.Lead)
                {
                    pose.Gait = Mathf.MoveTowards(pose.Gait, moving ? 1 : 0, dt * 6);
                    pose.Weight = Mathf.SmoothStep(0,1,pose.Gait);
                }
                else pose.Weight = Mathf.MoveTowards(pose.Weight, moving ? 1 : 0, dt * 10);
                if (unit.Kind==Hull.Lead || !RidgeDesigns.Added(unit.Kind))
                {
                    Rig rig=unit.Kind==Hull.Lead ? (pose.Faction==Side.FarShore ? Rig.Lintel : Rig.Carrier) :
                        RidgeCompany.Armoured(unit.Kind,pose.Faction) ? Rig.Heavy : Rig.Light;
                    Plant(ref pose.ContactPlane,ref pose.Flight,ref pose.Transfers,delta,previous,pose.Heading,dt,unit.Id,rig,lintelStride);
                }
                // Stopped actors retain the sampled height.
                p.y = moving ? Surface(valley,p,unit.Kind) : pose.Position.y;
                pose.Position = p;
            }
            return dt;
        }
    }
}
