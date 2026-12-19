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

        // A diagonal carries one rigid plane. Keep the support plane in body
        // coordinates, hand it to the other diagonal at the edge of travel.
        internal static void Plant(ref Vector4 contact, ref Vector4 flight, ref int swaps, Vector3 delta,
            float previous, float current, float dt, int id)
        {
            const float radius = .66f; // world m enclosing ankle pivots at .75 scale
            const float limit = WalkerFactory.HeavyCycle * RidgeCompany.Scale * .25f;
            float yaw = Mathf.DeltaAngle(previous,current) * Mathf.Deg2Rad;
            float length = delta.magnitude + radius * Mathf.Abs(yaw);
            if(length<.000001f && Mathf.Abs(contact.w)<=1) return;
            float diagonal = contact.w == 0 ? ((id & 1) == 0 ? 1 : -1) : Mathf.Sign(contact.w);
            Vector2 shift = new Vector2(contact.x,contact.y) * RidgeCompany.Scale;
            Vector2 swing = new Vector2(flight.x,flight.y) * RidgeCompany.Scale;
            float tilt = Mathf.Asin(flight.z), elapsed = flight.w;
            const float edge = limit-.002f;
            const float lead = limit-.009f;
            float angle = Mathf.Asin(contact.z);
            float extent = shift.magnitude + radius * Mathf.Abs(angle), remaining = edge;
            // Subdivide only at a possible touchdown. Account for all travel
            // between display frames without changing the actor or the clock.
            int count = length + extent < edge ? 1 : Mathf.Clamp(Mathf.CeilToInt(length/.004f),1,192);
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
                float size = next.magnitude + radius*Mathf.Abs(turn);
                float h=length/count;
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
                    size=next.magnitude + radius*Mathf.Abs(turn);
                    elapsed=0;
                }
                shift=next; angle=turn; extent=size;
            }
            float phase=Mathf.Clamp01(2*Mathf.Min(elapsed,remaining)/(lead+edge));
            float arc=phase*(2-phase);
            float lift=length<=.00001f ? Mathf.Max(0,Mathf.Abs(contact.w)-1-dt*12) : arc*arc;
            flight=new Vector4(swing.x/RidgeCompany.Scale,swing.y/RidgeCompany.Scale,Mathf.Sin(tilt),elapsed);
            contact=new Vector4(shift.x/RidgeCompany.Scale,shift.y/RidgeCompany.Scale,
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
        private readonly int[] leads = new int[2];
        private DuelView? latest;
        private const float Rate = Duel.Rate;
        private float clock;
        public float Seconds => Mathf.Max(0,clock) / Rate;
        public bool NewSession { get; private set; }
        public ref readonly Pose this[int id] => ref live[id].Pose;
        public bool Visible(int id) => live.ContainsKey(id);
        public int Lead(int seat) => leads[seat];

        public void Clear()
        {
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

        public float Advance(DuelView view, ValleyScene valley, float frameDelta)
        {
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

                if (unit.Kind != Hull.Lead)
                {
                    if (moving)
                    {
                        // WalkerPose plants feet along local +Z. Back through
                        // the first part of a reversal, then advance as the
                        // hull turns. Never reset the phase on a stop or order.
                        float yaw = Mathf.LerpAngle(previous,pose.Heading,.5f);
                        Vector3 forward = Quaternion.Euler(0,yaw,0) * Vector3.forward;
                        pose.Travel += Vector3.Dot(delta,forward);
                    }
                    pose.Gait = Mathf.MoveTowards(pose.Gait, moving ? 1 : 0, dt * 6);
                    pose.Weight = Mathf.SmoothStep(0,1,pose.Gait);
                }
                else
                {
                    pose.Travel += delta.magnitude;
                    pose.Weight = Mathf.MoveTowards(pose.Weight, moving ? 1 : 0, dt * 10);
                }
                if (RidgeCompany.Armoured(unit.Kind,pose.Faction)) Plant(ref pose.ContactPlane,ref pose.Flight,ref pose.Transfers,delta,previous,pose.Heading,dt,unit.Id);
                // Stopped actors retain the sampled height.
                p.y = moving ? Surface(valley,p,unit.Kind) : pose.Position.y;
                pose.Position = p;
            }
            return dt;
        }
    }
}
