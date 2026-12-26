#nullable enable
using System;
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
            internal Interval Interpolation;
            public float Heading, Travel, Weight, Height, Radius, Damage;
            public Hull Kind;
            public Side Faction;
            public int Seat;
            internal Vector4 ContactPlane, Flight;
            internal int Transfers;
            internal float Facing, TurnRate, Gait;
            internal float RampPitch;
            internal bool BackingOff, Aligning;
            internal Quaternion Incline;
            public Quaternion Rotation => Incline.w==0 ? Quaternion.Euler(0,Heading,0)
                : Incline * Quaternion.Euler(0,Heading,0);
        }

        // Grounding, picking and fittings consume the sampled CPU position.
        // Free workers also give Metal these same two authorized observations
        // and the same clamped clock fraction. Never extrapolate a sighting.
        internal readonly struct Interval
        {
            internal readonly Vector2 From,To;
            internal readonly float Fraction;
            internal Interval(Vector3 a,Vector3 b,float t)
            {
                From=new Vector2(a.x,a.z);
                To=new Vector2(b.x,b.z);
                Fraction=t;
            }
        }

        internal enum Rig { Heavy, Light, Carrier, Lintel }

        // A diagonal carries one rigid plane. Keep the support plane in body
        // coordinates, hand it to the other diagonal at the edge of travel.
        internal static void Plant(ref Vector4 contact, ref Vector4 flight, ref int swaps, Vector3 delta,
            float previous, float current, float dt, int id, Rig rig=Rig.Heavy, float lintelStride=0,
            Hull kind=Hull.Heavy, Side side=default, bool worldScale=false,RidgeScaleSnapshot? snapshot=null)
        {
            // World radii enclose the ankle bearings. The carrier is full
            // size, the same link mesh in a company has a shorter stride.
            bool small = rig==Rig.Lintel;
            bool leadRig = small || rig==Rig.Carrier;
            var frame = leadRig ? RidgeWalkerFit.For(small ? Side.FarShore : Side.Custodians,Hull.Lead,worldScale,snapshot)
                : RidgeWalkerFit.For(side,worldScale ? kind : rig==Rig.Heavy ? Hull.Heavy : Hull.Worker,worldScale,snapshot);
            // Solve the plane in physical metres. Convert each axis only
            // at the boundary of the deformer's author-space coordinates.
            float scale = frame.Stride, radius = frame.PlantRadius;
            float sx = frame.Body.x, sz = frame.Body.z;
            float cycle = small ? lintelStride : rig==Rig.Heavy ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle;
            float limit = cycle*scale*.25f;
            // Lintel's 42.5 mm links have less outward reach than fore-aft
            // travel. Bound the stance and its incoming swing by one ellipse.
            float Cost(Vector2 v) { if(small) v.x*=1.3f; return v.magnitude; }
            float yaw = Mathf.DeltaAngle(previous,current) * Mathf.Deg2Rad;
            float length = delta.magnitude + radius * Mathf.Abs(yaw);
            if(length<.000001f && Mathf.Abs(contact.w)<=1) return;
            float diagonal = contact.w == 0 ? ((id & 1) == 0 ? 1 : -1) : Mathf.Sign(contact.w);
            Vector2 shift = new Vector2(contact.x*sx,contact.y*sz);
            Vector2 swing = new Vector2(flight.x*sx,flight.y*sz);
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
            flight=new Vector4(swing.x/sx,swing.y/sz,Mathf.Sin(tilt),elapsed);
            contact=new Vector4(shift.x/sx,shift.y/sz,
                Mathf.Sin(angle),diagonal*(1+lift));
        }

        // Follow the accepted approach only when the seat knows its destination.
        // If the order changes, take the turn through the bank normal. A change
        // of course (even a reversal) must not snap the hull or the riders.
        internal static float FerryCourse(DuelView view,Contact boat,float course,float previous,float dt,ref bool aligning)
        {
            if(!view.Reports(boat)) { aligning=false; return course; }
            float step=dt*RidgeGangway.DegreesPerSecond;
            if(boat.State==Work.Land && boat.Speed>0 &&
                RidgeFleet.TryRamp(view.Layout,boat.TargetX,boat.TargetY,out var bank))
            {
                float dx=boat.X-boat.TargetX, dy=boat.Y-boat.TargetY;
                float turn=Mathf.Sqrt(dx*dx+dy*dy)/boat.Speed*RidgeGangway.DegreesPerSecond;
                float normal=Mathf.Atan2(-bank.DX,bank.DY)*Mathf.Rad2Deg;
                float offset=Mathf.Clamp(Mathf.DeltaAngle(normal,course),-turn,turn);
                if(dt>0) offset=Mathf.MoveTowards(Mathf.DeltaAngle(normal,previous),offset,step);
                aligning=true;
                return normal+offset;
            }
            if(!aligning || dt<=0) return course;
            float next=Mathf.MoveTowardsAngle(previous,course,step);
            aligning=Mathf.Abs(Mathf.DeltaAngle(next,course))>.001f;
            return next;
        }

        // A land order ends at the physical bank. The route may reverse on
        // the very next tick. Back clear while lifting the plate, then turn
        // under the same clock as the hull, its crew and the picking volume.
        private static void Ferry(DuelView view,Contact boat,ref Pose pose,float heading,float dt,bool first)
        {
            const float stowed=-RidgeGangway.StowedAngle, degreesPerSecond=RidgeGangway.DegreesPerSecond;
            if(!first && (view.Paused || view.Winner>=0)) return;
            if(first || !pose.BackingOff) pose.Heading=FerryCourse(view,boat,heading,
                pose.Heading,dt,ref pose.Aligning);
            else if(pose.RampPitch==stowed)
            {
                pose.Heading=Mathf.MoveTowardsAngle(pose.Heading,heading,dt*degreesPerSecond);
                pose.BackingOff=Mathf.Abs(Mathf.DeltaAngle(pose.Heading,heading))>.001f;
            }
            // A last-instant redirect can leave less turning time than a complete
            // approach. Lower the plate on actual berth contact while finishing
            // that turn. An interpolated bow passing the bank cannot open it.
            var gate=pose.Aligning ? Quaternion.Euler(0,heading,0) : pose.Rotation;
            bool landed=RidgeFleetView.Landed(view,boat,pose.Position,gate);
            float target=landed ? 0 : stowed;
            pose.RampPitch=first ? target : Mathf.MoveTowards(pose.RampPitch,target,dt*degreesPerSecond);
            if(landed && !pose.Aligning) pose.BackingOff=true;
        }

        private sealed class Track
        {
            public Pose Pose;
            public RidgeActorKey Key;
            public int CompanyIndex;
            public bool First { get; private set; }
            internal const int History=6;
            private readonly (int tick, Vector3 position, int heading)[] samples = new (int, Vector3, int)[History];
            private int count, head;

            // A lifted workshop can return in a new place with its original
            // identity even if no intermediate report reached this observer.
            public bool Relocated(Contact unit,int station,int tick)
            {
                // An in-place correction can replace a paused report. No
                // elapsed time means the integrator cannot consume this move.
                if(tick==samples[head].tick)
                {
                    var point=RidgeField.World(unit.X,unit.Y,station);
                    var prior=samples[head].position;
                    if(point.x!=prior.x || point.z!=prior.z) return true;
                }
                if (!RidgeDesigns.Building(unit.Kind) || !unit.WorldScale && !RidgeDesigns.Added(unit.Kind)) return false;
                // An in-place turn may put a different corner on the high
                // side of a grade. Recompute the footing from this report.
                if (unit.WorldScale && unit.Heading != samples[head].heading) return true;
                var site = RidgeField.World(unit.X,unit.Y,station);
                return site.x != Pose.Position.x || site.z != Pose.Position.z;
            }

            public void Start(DuelView view, Contact unit, ValleyScene valley,in RidgeActorKey key)
            {
                Key=key;
                count = head = 0;
                float facing = view.BankOf(unit.Seat) == 0 ? 90 : -90;
                if (unit.WorldScale && (RidgeDesigns.Added(unit.Kind) || !RidgeStats.Mobile(unit.Kind)))
                    facing = unit.Heading * .1f;
                else if (RidgeDesigns.Added(unit.Kind)) facing = RidgeSpecialistView.Heading(view,unit);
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
                        point = RidgeIndustry.Bearing(view,unit,point,out _);
                }
                Pose = new Pose
                {
                    Position = point, Heading = facing, Facing = facing,
                    Seat = key.Seat, Kind = key.Kind, Faction = key.Faction,
                    Height = RidgeField.Height(view,unit), Radius = RidgeField.Radius(view,unit)
                };
                if(unit.Kind==Hull.Ferry) Ferry(view,unit,ref Pose,facing,0,true);
                if (Walker(unit)) Pose.Incline = Incline(view.Layout,point,Pose.Faction,unit.Kind);
            }

            public void Push(int tick, Contact unit, int station, bool held)
            {
                // Condition is a current observation. Do not interpolate an
                // injury, replay an old hit, or delay a same-tick repair.
                if (unit.Kind == Hull.Lead)
                    Pose.Damage = unit.Maximum > 0 ? Mathf.Clamp01(1f - unit.Health / (float)unit.Maximum) : 0;
                if (unit.WorldScale && unit.Kind is Hull.Worker or Hull.Scout or Hull.Patrol or Hull.Heavy)
                    Pose.Height = .5f*RidgeWalkerFit.Top(Pose.Faction,unit);
                if (RidgeDesigns.Added(unit.Kind))
                {
                    // Seating cargo or opening a parasol changes framing in place.
                    Pose.Height = RidgeSpecialistView.Height(unit);
                    Pose.Radius = RidgeSpecialistView.Radius(unit);
                    if (held && unit.WorldScale && count > 0 && tick == samples[head].tick)
                        Pose.Heading = Pose.Facing = unit.Heading * .1f;
                }
                Push(tick,RidgeField.World(unit.X,unit.Y,station),unit.Heading);
            }

            private void Push(int tick,Vector3 point,int heading)
            {
                First=count==0;
                if (count == 0) count = 1;
                else if (tick > samples[head].tick)
                {
                    head = (head + 1) % samples.Length;
                    count = Mathf.Min(count + 1,samples.Length);
                }
                samples[head] = (tick,point,heading);
            }

            // Arrival and release happen on a stationary gate. Change
            // coordinates for the whole interpolation window, including
            // the last dry step. Stance and swing are already body-local.
            private void Reframe(in Pose ship,bool boarding)
            {
                Vector3 origin=ship.Position;
                Quaternion rotation=boarding ? Quaternion.Inverse(ship.Rotation) : ship.Rotation;
                float yaw=boarding ? -ship.Heading : ship.Heading;
                Vector3 Transform(Vector3 point)=>boarding ? rotation*(point-origin) : origin+rotation*point;
                for(int i=0;i<count;i++)
                {
                    int index=(head+samples.Length-i)%samples.Length;
                    var sample=samples[index];
                    // Ground samples store only XZ. The final steps are
                    // on the surveyed flat bank at the current sole height.
                    if(boarding) sample.position.y=Pose.Position.y;
                    sample.position=Transform(sample.position);
                    samples[index]=sample;
                }
                Pose.Position=Transform(Pose.Position);
                Pose.Interpolation=default;
                Pose.Heading+=yaw;
                Pose.Facing=Pose.Heading;
                Pose.Incline=default;
            }

            public void Board(in Pose ship,in Resident rider,in RidgeActorKey key,int tick,bool fresh,RidgeScaleSnapshot scale)
            {
                var point=RidgeGangway.Point(ship.Faction,rider.DeckSlot-1,rider.Ramp,scale);
                var size=scale.For(ship.Faction,Hull.Ferry);
                float heel=size.SourceDepth*.0005f-RidgeGangway.Inset*.001f;
                float lip=heel+RidgeGangway.PlateLength*.001f;
                float z=point.Z*.001f;
                float tread=RidgeRampSupport.Tread(heel,lip,z/size.ScaleZ)*size.ScaleY;
                var at=new Vector3(point.X*.001f,(RidgeCoast.BankHeight-RidgeCoast.Water)*.001f+tread,z);
                if(fresh)
                {
                    count=head=0;
                    Pose=new Pose { Position=at,Kind=key.Kind,Faction=key.Faction,Seat=key.Seat };
                }
                else if(Key.Host==0) Reframe(ship,true);
                Key=key;
                Pose.Damage=RidgeCondition.Loss(rider.Health,rider.Maximum);
                Push(tick,at,0);
            }

            public void Land(in Pose ship,DuelView view,Contact unit,in RidgeActorKey key)
            {
                Reframe(ship,false);
                Key=key;
                Pose.Height=RidgeField.Height(view,unit);
                Pose.Radius=RidgeField.Radius(view,unit);
            }

            public Vector3 Sample(float clock,out float heading,out Interval interval,bool orient=false)
            {
                var a = samples[head];
                var b = a;
                for (int i = 1; i < count && a.tick > clock; i++)
                {
                    b = a;
                    a = samples[(head + samples.Length - i) % samples.Length];
                }
                float t = Mathf.InverseLerp(a.tick,b.tick,clock);
                heading = orient ? Mathf.LerpAngle(a.heading*.1f,b.heading*.1f,t) : 0;
                interval=Key.Kind==Hull.Worker && Key.Host==0 && t>0 && t<1 &&
                    (a.position.x!=b.position.x || a.position.z!=b.position.z)
                    ? new Interval(a.position,b.position,t) : default;
                return Vector3.Lerp(a.position,b.position,t);
            }
        }

        // Bound storage by concurrent observations, not the highest serial
        // ever produced. Removed IDs are absent from the next frame's map.
        private const int Capacity = RidgeCapacity.Render.Contacts;
        private Dictionary<int,Track> live = new(Capacity), next = new(Capacity);
        // An owner report can authorize a stored crew without authorizing
        // a field actor. Never expose these tracks through Visible or picks.
        private Dictionary<int,Track> aboard = new(), loading = new();
        internal bool Rider(int host,int id,out Pose pose)
        {
            if(aboard.TryGetValue(id,out var track) && track.Key.Host==host)
            {
                pose=track.Pose;
                return true;
            }
            pose=default;
            return false;
        }
        private readonly Stack<Track> spare = new(Capacity);
        private readonly List<(Contact Unit,Track Actor)> movingActors=new();
        private readonly List<(Contact Unit,Track Actor)> boarding=new();

        // All renderers consume the same authorized report in publication
        // order. A classification is independent of camera, detail and pose.
        internal sealed class ReportGroups
        {
            internal RidgePresentationFrame Frame;
            internal readonly List<Contact> Company=new(),Fleet=new(),Industry=new(),Specialists=new();
            internal bool HasFerry { get; private set; }
            private readonly Dictionary<int,(Contact Mover,bool Crane)> lifts=new();

            private readonly HashSet<int> restrained=new();
            internal bool Restrained(int id) => restrained.Contains(id);

            internal void Clear()
            {
                Frame=default;
                Company.Clear();
                restrained.Clear();
                Fleet.Clear();
                HasFerry=false;
                Industry.Clear();
                Specialists.Clear();
                lifts.Clear();
            }

            internal void Add(DuelView view,Contact unit,bool mobile)
            {
                if(unit.Health<=0) return;
                bool specialist=RidgeDesigns.Added(unit.Kind);
                bool afloat=RidgeFleetView.Afloat(unit.Kind);
                if(mobile && !afloat && !specialist && unit.Kind!=Hull.Lead) Company.Add(unit);
                if(afloat)
                {
                    Fleet.Add(unit);
                    // Fleet.Present still updates every hull. Only ferries
                    // can add riders or ramp receivers to the company.
                    if(unit.Kind==Hull.Ferry) HasFerry=true;
                }
                if(!mobile && unit.Kind!=Hull.Dock && !specialist) Industry.Add(unit);
                if(!specialist) return;
                Specialists.Add(unit);
                // A visible Bailiff can have a private target. Only the
                // current authorized report can clamp the scout's mast.
                if(unit.Kind==Hull.Bailiff && view.Layout.WorldScale && unit.WorldScale &&
                   unit.Detail.Deployed && unit.Detail.Mode==FieldOp.Dislodge &&
                   view.Reports(unit) && unit.Detail.Target>0)
                    restrained.Add(unit.Detail.Target);
                if(unit.Kind!=Hull.Mover || !view.Reports(unit)) return;

                // Keep the first eligible mover for each reported site. A
                // paused pickup can keep folding at its original world-scale
                // site, but never drives an absent or held receiving crane.
                var d=unit.Detail;
                if(d.Total<=0 || d.Mode is not (FieldOp.Pack or FieldOp.Unload)) return;
                bool held=d.Offline || unit.RouteHeld;
                int id=d.Mode==FieldOp.Pack ? d.Partner : d.Destination;
                if(!held && view.ReportedContact(id) is {Kind:Hull.Crane} crane && crane.Seat==unit.Seat)
                    lifts.TryAdd(id,(unit,true));
                if(d.Load==0 && view.ReportedContact(d.Target) is { } site && site.Seat==unit.Seat &&
                   site.Detail.Partner==unit.Id && (!held || site.WorldScale && site.Kind!=Hull.Crane))
                    lifts.TryAdd(site.Id,(unit,false));
            }

            internal Contact? Lift(Contact site,out bool crane)
            {
                bool found=lifts.TryGetValue(site.Id,out var link);
                crane=link.Crane;
                return found ? link.Mover : null;
            }
        }
        internal readonly ReportGroups Groups=new();

        private void ClearGroups()
        {
            Groups.Clear();
            movingActors.Clear();
            boarding.Clear();
        }
        // A real shore contact can be visible while its ferry ramp is still
        // lowering. Draw and pick that ID once at its crossing pose. Never
        // feed the deck position back into terrain or interpolation samples.
        internal sealed class Passenger { internal Pose Pose; }
        private readonly Dictionary<int,Passenger> passengers = new();
        internal void Disembark(int id,Passenger passenger)
        {
            passenger.Pose.Interpolation=default;
            passengers.Add(id,passenger);
        }
        private int[] leads = Array.Empty<int>();
        private DuelView? latest;
        private const float Rate = Duel.Rate;
        private float clock;
        public float Seconds => Mathf.Max(0,clock) / Rate;
        public bool NewSession { get; private set; }
        private ulong sequence,session;
        internal RidgePresentationFrame Frame => Groups.Frame;
        private float Seal(DuelView report,float delta)
        {
            Groups.Frame=new RidgePresentationFrame(report,++sequence,session,Seconds,delta);
            return delta;
        }
        public ref readonly Pose this[int id]
        {
            get
            {
                if(passengers.Count!=0 && passengers.TryGetValue(id,out var passenger)) return ref passenger.Pose;
                return ref live[id].Pose;
            }
        }
        public bool Visible(int id) => live.ContainsKey(id);
        // Input may already have a replacement report before presentation
        // samples it. The old pose cannot supply a pick for a new sighting.
        internal bool Visible(Contact unit) => latest!=null && Visible(latest,unit);
        internal bool Visible(DuelView view,Contact unit) => latest!=null && unit.Health>0 &&
            live.TryGetValue(unit.Id,out var track) && ReferenceEquals(view.ReportedContact(unit.Id),unit) &&
            RidgeSelection.CanReadPose(latest,view,unit) && track.Key.Equals(new RidgeActorKey(view,unit));
        internal bool Presented(DuelView view,Contact unit,RidgeCompany company)
        {
            if(!ReferenceEquals(latest,view) || !Visible(view,unit)) return false;
            var track=live[unit.Id];
            return track.CompanyIndex<0 || company.PrimaryColor(Frame,track.CompanyIndex,track.Key);
        }
        internal RidgeActorKey? Actor(int id) => live.TryGetValue(id,out var track) || aboard.TryGetValue(id,out track)
            ? track.Key : null;
        public int Lead(int seat) => (uint)seat<(uint)leads.Length ? leads[seat] : 0;

        internal int NextLead(int after,bool includeCurrent=true)
        {
            if((uint)after>=(uint)leads.Length) return 0;
            int count=includeCurrent ? leads.Length : leads.Length-1;
            for(int i=1;i<=count;i++)
            {
                int id=leads[(after+i)%leads.Length];
                if(id!=0) return id;
            }
            return 0;
        }

        public void Clear()
        {
            ClearGroups();
            passengers.Clear();
            foreach (var track in live.Values) spare.Push(track);
            foreach (var track in aboard.Values) spare.Push(track);
            aboard.Clear();
            live.Clear();
            latest = null;
            session++;
            clock = 0;
            Array.Clear(leads,0,leads.Length);
        }

        private void Observe(DuelView view, ValleyScene valley)
        {
            ClearGroups();
            Array.Clear(leads,0,leads.Length);
            if(leads.Length!=view.SeatCount) leads=new int[view.SeatCount];
            bool continuous=view.Layout.WorldScale && latest!=null && view.Tick-latest.Tick<=Track.History;
            foreach (var unit in view.Contacts)
            {
                // A casualty can still be in the report for event resolution.
                // It cannot supply a pick or a track for a later use of its ID.
                if(unit.Health<=0) continue;
                var key=new RidgeActorKey(view,unit);
                if (live.TryGetValue(unit.Id,out var track))
                {
                    live.Remove(unit.Id);
                    // A different opening site repositions the same IDs at
                    // tick zero. It is a placement, not travel across the map.
                    if (view.Tick == 0 && view.Layout.FreePlacement || !track.Key.Equals(key) ||
                        track.Relocated(unit,view.Layout.Station,view.Tick))
                        track.Start(view,unit,valley,key);
                }
                else if(continuous && view.Reports(unit) && aboard.TryGetValue(unit.Id,out var rider) &&
                        rider.Key.CanTransfer(key,view) &&
                        (live.TryGetValue(rider.Key.Host,out var ship) || next.TryGetValue(rider.Key.Host,out ship)))
                {
                    aboard.Remove(unit.Id);
                    track=rider;
                    track.Land(ship.Pose,view,unit,key);
                }
                else
                {
                    track = spare.Count == 0 ? new Track() : spare.Pop();
                    // Forget old heading, terrain, stride and every sample on
                    // reveal. An invisible interval must never become a path.
                    track.Start(view,unit,valley,key);
                }
                track.Push(view.Tick,unit,view.Layout.Station,view.Paused || view.Winner>=0);
                next.Add(unit.Id,track);
                bool mobile=RidgeStats.Mobile(unit.Kind);
                int index=Groups.Company.Count;
                Groups.Add(view,unit,mobile);
                track.CompanyIndex=Groups.Company.Count>index ? index : -1;
                if(mobile) movingActors.Add((unit,track));
                if(view.Layout.WorldScale && unit.State==Work.Board) boarding.Add((unit,track));
                if (unit.Kind == Hull.Lead) leads[unit.Seat] = unit.Id;
            }
            if(view.Layout.WorldScale)
                foreach(var rider in view.Residents)
                {
                    if(rider.Health<=0 || (uint)(rider.DeckSlot-1)>=RidgeGangway.Stations ||
                        !next.TryGetValue(rider.Host,out var ship) || ship.Pose.Kind!=Hull.Ferry ||
                        view.ReportedContact(rider.Host) is not { Health:>0 } host || !view.Reports(host)) continue;
                    var key=RidgeActorKey.Passenger(ship.Key,rider);
                    Track track;
                    bool fresh=false;
                    if(continuous && aboard.TryGetValue(rider.Id,out var stored) && stored.Key.Equals(key))
                    {
                        aboard.Remove(rider.Id);
                        track=stored;
                    }
                    else if(continuous && live.TryGetValue(rider.Id,out var walker) && key.CanTransfer(walker.Key,latest!))
                    {
                        live.Remove(rider.Id);
                        track=walker;
                    }
                    else
                    {
                        fresh=true;
                        track=spare.Count==0 ? new Track() : spare.Pop();
                    }
                    track.Board(ship.Pose,rider,key,view.Tick,fresh,view.Layout.Scale);
                    loading.Add(rider.Id,track);
                }
            foreach(var missing in aboard.Values) spare.Push(missing);
            aboard.Clear();
            (aboard,loading)=(loading,aboard);
            foreach (var missing in live.Values) spare.Push(missing);
            live.Clear();
            (live,next) = (next,live);
            foreach(var (unit,track) in boarding)
                if(track.First && BackingIn(view,unit,track.Pose.Position,out float heading))
                    track.Pose.Heading=track.Pose.Facing=heading;
            latest = view;
        }

        internal static float Surface(ValleyScene valley, Vector3 p, Hull kind) =>
            valley.SurfaceY(p.x,p.z) + (kind != Hull.Lead && RidgeStats.Mobile(kind) ? .002f : 0);

        private static bool Walker(Contact unit) => unit.WorldScale &&
            unit.Kind is Hull.Worker or Hull.Scout or Hull.Patrol or Hull.Heavy or Hull.Lead;

        // Survey the two tread axes on the public grade. The actual scene
        // still owns centre elevation. A raised flat deck can cross terrain
        // at a different level, and a vertical shore edge is never a slope.
        internal static Vector3 Grade(RidgeMap map,Vector3 point,float reach)
        {
            int x = RidgeLayout.OriginX + Mathf.RoundToInt(1000*point.x);
            int y = map.MainY - Mathf.RoundToInt(1000*point.z);
            int span = Mathf.Max(1,Mathf.RoundToInt(1000*reach));
            if (Mathf.Abs(point.y-.001f*map.Grade(x,y))>.03f) return Vector3.up;
            float east = (map.Grade(x+span,y)-map.Grade(x-span,y))/(2f*span);
            float north = (map.Grade(x,y-span)-map.Grade(x,y+span))/(2f*span);
            if (east*east+north*north>.10f) return Vector3.up;
            return new Vector3(-east,1,-north);
        }

        private static Quaternion Incline(RidgeMap map,Vector3 point,Side side,Hull kind)
        {
            Vector3 normal = Grade(map,point,RidgeWalkerFit.For(side,kind,true,map.Scale).PlantRadius);
            return normal.x==0 && normal.z==0 ? default : Quaternion.FromToRotation(Vector3.up,normal);
        }

        private static void Turn(ref Pose pose,float dt) =>
            pose.Heading=Mathf.SmoothDampAngle(pose.Heading,pose.Facing,ref pose.TurnRate,
                .085f,RidgeDesigns.Landmark(pose.Kind) ? 64f : 390f,dt);

        // Drive ground and deck feet with one integrator. Only movement
        // relative to the current surface contributes to signed travel.
        private static void AnimateWalker(ref Pose pose,int id,bool worldScale,Vector3 delta,
            float previous,bool moving,float dt,float lintelStride,RidgeScaleSnapshot scale)
        {
            if (moving)
            {
                // WalkerPose and Lintel both plant along local +Z. Back
                // through the first part of a reversal, then advance as
                // the hull turns. A stop never resets the stride.
                float yaw = Mathf.LerpAngle(previous,pose.Heading,.5f);
                Vector3 forward = Quaternion.Euler(0,yaw,0) * Vector3.forward;
                pose.Travel += Vector3.Dot(delta,forward);
            }
            if (pose.Kind != Hull.Lead)
            {
                pose.Gait = Mathf.MoveTowards(pose.Gait, moving ? 1 : 0, dt * 6);
                pose.Weight = Mathf.SmoothStep(0,1,pose.Gait);
            }
            else pose.Weight = Mathf.MoveTowards(pose.Weight, moving ? 1 : 0, dt * 10);
            if (pose.Kind==Hull.Lead || !RidgeDesigns.Added(pose.Kind))
            {
                Rig rig=pose.Kind==Hull.Lead ? (pose.Faction==Side.FarShore ? Rig.Lintel : Rig.Carrier) :
                    RidgeCompany.Armoured(pose.Kind,pose.Faction) ? Rig.Heavy : Rig.Light;
                Plant(ref pose.ContactPlane,ref pose.Flight,ref pose.Transfers,delta,previous,pose.Heading,
                    dt,id,rig,lintelStride,pose.Kind,pose.Faction,worldScale,scale);
            }
        }

        // Back up the last step while on dry, unobstructed ground. In a
        // cold view on the approach adopt the observable bow alignment.
        private bool BackingIn(DuelView view,Contact unit,Vector3 point,out float heading)
        {
            heading=0;
            if(!unit.WorldScale || unit.State!=Work.Board || unit.BoardingId<=0 || !view.Reports(unit) ||
               !live.TryGetValue(unit.BoardingId,out var host) || host.Pose.Kind!=Hull.Ferry ||
               host.Pose.Seat!=unit.Seat) return false;
            var target=RidgeField.World(unit.TargetX,unit.TargetY,view.Layout.Station);
            float reach=Mathf.Max(1.2f,unit.Speed*.001f);
            float dx=point.x-target.x,dz=point.z-target.z;
            if(dx*dx+dz*dz>reach*reach) return false;
            heading=host.Pose.Heading;
            return true;
        }

        public float Advance(DuelView view, ValleyScene valley, float frameDelta, float lintelStride, bool sampleTick)
        {
            // A visible ferry must renew each transfer from this report.
            passengers.Clear();
            NewSession = latest == null || !RidgeSelection.SameSession(latest,view);
            float prior = clock;
            if (NewSession)
            {
                Clear();
                clock = view.Tick - 2;
            }
            // Capture the mounted socket and its effect at the same tick. Splitting
            // a turn over wall-time frames changes heading and foot placement even
            // after the clock settles. Same-tick replacements still refresh sights.
            if (sampleTick || view.Paused || view.Winner >= 0) clock = view.Tick;
            else if (!NewSession && view.Tick > 0)
            {
                // Let late packets consume the cushion without extrapolating.
                float gap = view.Tick - clock;
                float rate = gap > 3.5f ? 1.10f : gap < 1.5f ? .90f : 1;
                clock = Mathf.Clamp(clock + frameDelta * Rate * rate, view.Tick - 4, view.Tick);
            }
            if (view != latest) Observe(view,valley);
            float dt = NewSession ? 0 : Mathf.Clamp((clock - prior) / Rate,0,.1f);
            if (dt <= 0) return Seal(view,0);
            foreach (var (unit,track) in movingActors)
            {
                bool reported = unit.WorldScale && RidgeDesigns.Added(unit.Kind);
                ref Pose pose = ref track.Pose;
                Vector3 p = track.Sample(clock,out float bearing,out pose.Interpolation,reported);
                Vector3 delta = p - pose.Position;
                delta.y = 0;
                bool moving = delta.sqrMagnitude > 1e-12f;
                float previous = pose.Heading;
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
                // A convoy can back through a narrow passage or turn in
                // place. Interpolate its observed hull with its position,
                // independently of the weapon target and signed travel.
                if (reported) pose.Heading = pose.Facing = bearing;
                else
                {
                    Vector3 facing = delta;
                    int target = unit.FiringAt > 0 ? unit.FiringAt : unit.AttackId;
                    bool cutting=unit.Kind==Hull.Worker && unit.State==Work.Fell &&
                        unit.AimSite>=0 && unit.WorkTicks>0 && !moving;
                    // Extraction and transfers have an observed bearing at rest.
                    // The other seat need not know the seam or transfer partner.
                    bool working = !moving && RidgeDesigns.Industrial(unit.Kind);
                    if ((unit.Kind==Hull.Heavy || cutting || working) && (unit.FaceX!=0 || unit.FaceY!=0))
                        facing=new Vector3(unit.FaceX,0,-unit.FaceY);
                    else if (!moving && target > 0 && live.TryGetValue(target,out var opponent))
                        facing = opponent.Sample(clock,out _,out _) - p;
                    if(BackingIn(view,unit,p,out float bow)) pose.Facing=bow;
                    else if (facing.sqrMagnitude > 1e-12f)
                        pose.Facing = Mathf.Atan2(facing.x,facing.z) * Mathf.Rad2Deg;
                    Turn(ref pose,dt);
                }

                // Stopped actors retain the sampled height. Advance the feet
                // along the physical incline, not its shorter plan projection.
                p.y = moving ? Surface(valley,p,unit.Kind) : pose.Position.y;
                if (moving && Walker(unit))
                {
                    pose.Incline = Incline(view.Layout,p,pose.Faction,unit.Kind);
                    if (pose.Incline.w!=0)
                    {
                        delta = Quaternion.Inverse(pose.Incline)*(p-pose.Position);
                        delta.y = 0;
                    }
                }
                AnimateWalker(ref pose,unit.Id,unit.WorldScale,delta,previous,moving,dt,lintelStride,view.Layout.Scale);
                pose.Position = p;
            }
            foreach(var pair in aboard)
            {
                var track=pair.Value;
                ref Pose pose=ref track.Pose;
                var p=track.Sample(clock,out _,out _);
                Vector3 delta=p-pose.Position;
                delta.y=0;
                float previous=pose.Heading;
                pose.Facing=0;
                Turn(ref pose,dt);
                AnimateWalker(ref pose,pair.Key,true,delta,previous,delta.sqrMagnitude>1e-12f,dt,lintelStride,view.Layout.Scale);
                pose.Position=p;
            }
            return Seal(view,dt);
        }
    }
}
