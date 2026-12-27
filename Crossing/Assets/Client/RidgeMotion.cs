#nullable enable
using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;

namespace Crossing
{
    internal static class RidgeArithmetic
    {
        // Some managed runtimes evaluate a float expression at double
        // precision until assignment. Probe one quarter of a float ULP
        // on the owner so strict Burst jobs can follow the same rule.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool HostWidens(float one,float fraction) => (one+fraction)-one!=0;
        internal static bool WideExpressions => HostWidens(1,1f/(1<<25));
    }

    // Presentation follows complete authorized snapshots, never a predicted
    // destination. Keep two ticks of interpolation slack at 30 Hz. Each track
    // belongs to one uninterrupted period of visibility for a single ID.
    internal sealed class RidgeMotion : IDisposable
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
            if(!Stroke.Prepare(contact,flight,swaps,delta,previous,current,id,rig,lintelStride,
                kind,side,worldScale,snapshot,default,out var step)) return;
            step.Orient();
            step.Solve();
            step.Apply(dt,ref contact,ref flight,ref swaps);
        }

        // The owner binds the authored fit and accepts only active strokes.
        // Orient runs under the same math runtime as the direct ferry path.
        // The recurrence alone uses Burst.
        private struct Stroke
        {
            internal int Row;
            internal byte Completed;
            // Pack the bounded subdivision count beside Completed so the
            // initial heading fits in the original native row. Zero means
            // the row has not passed through orientation this frame.
            private ushort steps;
            private int swaps;
            private Rig rig;
            private float sx,sz,radius,limit,length,diagonal,edge,lead,extent;
            private Vector2 shift,swing,move;
            private float tilt,elapsed,angle,step,c,s,lift,remaining,initial;
            internal readonly bool Oriented => steps!=0;

            internal static bool Prepare(Vector4 contact,Vector4 flight,int swaps,Vector3 delta,
                float previous,float current,int id,Rig rig,float lintelStride,Hull kind,Side side,
                bool worldScale,RidgeScaleSnapshot? snapshot,in RidgeWalkerFit ground,out Stroke stroke)
            {
                stroke=default;
                // The existing contact has fully settled. An idle row cannot
                // skip a turn, a final lowering stroke, or any displacement.
                if(previous==current && delta.x==0 && delta.y==0 && delta.z==0 && Mathf.Abs(contact.w)<=1)
                    return false;
                bool small=rig==Rig.Lintel;
                // Moving land walkers just resolved this exact fit for
                // their tread survey. Turns in place and riders did not.
                var frame=ground.Scaled ? ground : small || rig==Rig.Carrier
                    ? RidgeWalkerFit.For(small ? Side.FarShore : Side.Custodians,Hull.Lead,worldScale,snapshot)
                    : RidgeWalkerFit.For(side,worldScale ? kind : rig==Rig.Heavy ? Hull.Heavy : Hull.Worker,worldScale,snapshot);
                float yaw=Mathf.DeltaAngle(previous,current)*Mathf.Deg2Rad;
                float length=delta.magnitude+frame.PlantRadius*Mathf.Abs(yaw);
                if(length<.000001f && Mathf.Abs(contact.w)<=1) return false;
                stroke.rig=rig;
                stroke.swaps=swaps;
                stroke.radius=frame.PlantRadius;
                stroke.sx=frame.Body.x;
                stroke.sz=frame.Body.z;
                stroke.length=length;
                stroke.diagonal=contact.w==0 ? ((id&1)==0 ? 1 : -1) : Mathf.Sign(contact.w);
                stroke.lift=Mathf.Abs(contact.w);
                stroke.shift=new Vector2(contact.x*stroke.sx,contact.y*stroke.sz);
                stroke.swing=new Vector2(flight.x*stroke.sx,flight.y*stroke.sz);
                stroke.tilt=flight.z;
                stroke.elapsed=rig!=Rig.Heavy && length<=.00001f ? 0 : flight.w;
                float cycle=small ? lintelStride : rig==Rig.Heavy ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle;
                stroke.limit=cycle*frame.Stride*.25f;
                stroke.angle=contact.z;
                stroke.initial=previous*Mathf.Deg2Rad;
                stroke.step=yaw;
                stroke.move=new Vector2(delta.x,delta.z);
                return true;
            }

            // Convert the contact sines to angles and the world movement
            // and yaw to one body-local subdivision, in place, exactly once.
            internal void Orient()
            {
                bool small=rig==Rig.Lintel;
                tilt=Mathf.Asin(tilt);
                edge=limit-(small ? .0002f : .002f);
                lead=limit-(small ? .001f : .009f);
                angle=Mathf.Asin(angle);
                extent=Reach(shift,angle,small);
                // Subdivide only at a possible touchdown. Bound Lintel's
                // shorter outward reach by the same ellipse in every step.
                float bound=small ? length*1.3f : length;
                steps=checked((ushort)(bound+extent<edge ? 1 :
                    Mathf.Clamp(Mathf.CeilToInt(bound/(small ? .001f : .004f)),1,192)));
                step/=steps;
                c=Mathf.Cos(step);
                s=Mathf.Sin(step);
                float cosine=Mathf.Cos(initial),sine=Mathf.Sin(initial);
                move=new Vector2(cosine*move.x-sine*move.y,sine*move.x+cosine*move.y)/steps;
            }

            private readonly Vector2 Rotate(Vector2 v,bool wide) => wide
                ? new Vector2((float)((double)c*v.x-(double)s*v.y),(float)((double)s*v.x+(double)c*v.y))
                : new Vector2(c*v.x-s*v.y,s*v.x+c*v.y);

            private readonly float Reach(Vector2 v,float turn,bool small,bool wide=false)
            {
                if(small) v.x*=1.3f;
                if(!wide) return v.magnitude+radius*Mathf.Abs(turn);
                float magnitude=(float)Math.Sqrt((double)v.x*v.x+(double)v.y*v.y);
                return (float)(magnitude+(double)radius*Mathf.Abs(turn));
            }

            internal void Solve(bool wide=false)
            {
                bool small=rig==Rig.Lintel;
                remaining=edge;
                float distance=length/steps;
                float stride=!small && length>.00001f ? lead/distance : 0;
                for(int i=0;i<steps;i++)
                {
                    move=Rotate(move,wide);
                    Vector2 next=Rotate(shift,wide)-move;
                    float turn=angle+step;
                    float size=Reach(next,turn,small,wide);
                    remaining=edge+(size<extent ? size : -size);
                    // A new direction must retarget the airborne sole.
                    if(length>.00001f)
                    {
                        float h=small ? Reach(move,step,true,wide) : distance;
                        float gain=small ? lead/h : stride;
                        float left=edge+(size<extent ? extent : -extent);
                        float blend=Mathf.Clamp01(h/Mathf.Max(left,.000001f));
                        swing+=(move*gain-swing)*blend;
                        // Keep the division inside the tilt expression. A
                        // stored gain would round it early on wider hosts.
                        if(wide) tilt=(float)(tilt+(-(double)step*((double)lead/h)-tilt)*blend);
                        else tilt+=(-step*(lead/h)-tilt)*blend;
                        elapsed+=h;
                    }
                    if(size>=edge)
                    {
                        diagonal=-diagonal;
                        swaps++;
                        float cap=Mathf.Min(1,limit/size);
                        next*=cap;
                        turn*=cap;
                        (next,swing)=(swing,next);
                        (turn,tilt)=(tilt,turn);
                        size=Reach(next,turn,small,wide);
                        elapsed=0;
                    }
                    shift=next;
                    angle=turn;
                    extent=size;
                }
            }

            // Complete the speed-sensitive descent on the owner with
            // Unity's own smoothing and trigonometry for this runtime.
            internal void Apply(float dt,ref Vector4 contact,ref Vector4 flight,ref int transfers)
            {
                float phase=Mathf.Clamp01(2*Mathf.Min(elapsed,remaining)/(lead+edge));
                float arc=phase*(2-phase);
                // Limit descent by the lift at entry, even across a touchdown.
                float lower=Mathf.Max(0,lift-1-dt*12);
                lift=length<=.00001f ? lower : arc*arc;
                if(rig!=Rig.Heavy && dt>0)
                {
                    float height=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.003f,.24f,length/dt));
                    lift=Mathf.Min(lift,Mathf.Max(lower,height));
                    if(height==0) elapsed=0;
                }
                flight=new Vector4(swing.x/sx,swing.y/sz,Mathf.Sin(tilt),elapsed);
                contact=new Vector4(shift.x/sx,shift.y/sz,Mathf.Sin(angle),diagonal*(1+lift));
                transfers=swaps;
            }
        }

        // The field owns the native scratch until Clear or Dispose. A
        // trajectory has one synchronous writer. No job sees a report,
        // camera, scene, fitting or pose reference, even during cancellation.
        internal static RidgeMotion ForField() => new() { fieldJobs=true };
        private bool fieldJobs,disposed;
        // Unity's safety handle covers a whole allocation. Give the worker
        // and the owner disjoint arrays, never two slices of a live writer.
        private struct StrokePage
        {
            internal NativeArray<Stroke> Work;
            internal JobHandle Reader;
            internal bool Scheduled;
#if UNITY_EDITOR
            internal int Oriented;
#endif

            internal void Join()
            {
                if(!Scheduled) return;
                Reader.Complete();
                Scheduled=false;
                Reader=default;
            }

            internal void Release()
            {
                Join();
                if(Work.IsCreated) Work.Dispose();
            }
        }

        private StrokePage first,second;
        private int queued,split,reserved;
        // Match the projection work partition. A single batch cannot run
        // in parallel, so small scenes retain the same direct solver.
        internal const int StrokeBatch=128;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal int ScheduledStrokes { get; private set; }
        internal int BurstStrokes { get; private set; }
        internal bool HasStrokes => first.Work.IsCreated || second.Work.IsCreated;
        internal bool Working => first.Scheduled || second.Scheduled;
#endif
#if UNITY_EDITOR
        internal bool WithoutWorkers;
        internal Action? AfterOrientSchedule,AfterSchedule;
        internal int SubmittedStrokes { get; private set; }
        internal int TravelDirections { get; private set; }
        internal int LeadOriented => first.Oriented;
        internal int TailOriented => second.Oriented;
#endif

        // Keep the ferry's runtime for transcendental functions. Schedule
        // the independent calculations as a prerequisite on the same page
        // without a copy, a second owner or a mid-page join.
        private struct OrientStrokes : IJobParallelFor
        {
            public NativeArray<Stroke> Rows;
            public void Execute(int i)
            {
                var row=Rows[i];
                row.Orient();
                Rows[i]=row;
            }
        }

        [BurstCompile(CompileSynchronously=true,FloatMode=FloatMode.Strict)]
        private struct SolveStrokes : IJobParallelFor
        {
            public NativeArray<Stroke> Work;
            public bool Wide;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            [BurstDiscard] private static void Managed(ref byte completed) => completed=1;
#endif
            public void Execute(int i)
            {
                var input=Work[i];
                if(!input.Oriented) return;
                input.Solve(Wide);
                input.Completed=2;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                Managed(ref input.Completed);
#endif
                Work[i]=input;
            }
        }

        private bool UseWorkers()
        {
            if(!fieldJobs || movingActors.Count+count-fieldCount<2*StrokeBatch) return false;
#if UNITY_EDITOR
            if(WithoutWorkers) return false;
#endif
            return JobsUtility.JobWorkerCount>0;
        }

        private void Schedule(ref StrokePage page,int length)
        {
            // If the second schedule fails the first handle still belongs
            // to the page. Clear joins it before releasing either array.
            page.Reader=new OrientStrokes { Rows=page.Work }.Schedule(length,StrokeBatch);
            page.Scheduled=true;
#if UNITY_EDITOR
            AfterOrientSchedule?.Invoke();
#endif
            page.Reader=new SolveStrokes { Work=page.Work,Wide=RidgeArithmetic.WideExpressions }.Schedule(length,StrokeBatch,page.Reader);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            ScheduledStrokes+=length;
#endif
#if UNITY_EDITOR
            AfterSchedule?.Invoke();
#endif
        }

        private void Queue(in Stroke stroke)
        {
            if(queued==0 && reserved<rows.Length)
            {
                first.Release();
                second.Release();
                // Keep the same total capacity as the motion rows. Split
                // only when each half can feed at least two worker batches.
                reserved=rows.Length;
                split=reserved/(2*StrokeBatch)*StrokeBatch;
                if(split<2*StrokeBatch) split=reserved;
                first.Work=new NativeArray<Stroke>(split,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            }
            if(queued<split) first.Work[queued]=stroke;
            else
            {
                if(queued==split)
                {
                    // The first half has no further owner writes. Launch it
                    // now, while the remaining poses still need preparation.
                    Schedule(ref first,split);
                    JobHandle.ScheduleBatchedJobs();
                    if(!second.Work.IsCreated)
                        second.Work=new NativeArray<Stroke>(reserved-split,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                }
                second.Work[queued-split]=stroke;
            }
            queued++;
        }

        private void FinishStrokes(float dt)
        {
            if(queued==0) return;
            int head=Math.Min(queued,split),tail=queued-head;
            if(tail==0)
            {
                if(head>=2*StrokeBatch) Schedule(ref first,head);
            }
            else if(tail>=2*StrokeBatch)
            {
                Schedule(ref second,tail);
                JobHandle.ScheduleBatchedJobs();
            }
            Publish(ref first,head,dt);
            if(tail!=0) Publish(ref second,tail,dt);
            queued=0;
        }

        private void Publish(ref StrokePage page,int length,float dt)
        {
            bool parallel=page.Scheduled;
            page.Join();
            // Publish each complete stance to its original row in input
            // order. The second page can finish while the first commits.
            for(int i=0;i<length;i++)
            {
                var stroke=page.Work[i];
                if(!parallel)
                {
                    stroke.Orient();
                    stroke.Solve();
                }
                else if(stroke.Completed==0) throw new InvalidOperationException("Unfinished motion stroke.");
#if UNITY_EDITOR
                if(parallel && stroke.Oriented) page.Oriented++;
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(stroke.Completed==2) BurstStrokes++;
#endif
                ref var pose=ref rows[stroke.Row].Pose;
                stroke.Apply(dt,ref pose.ContactPlane,ref pose.Flight,ref pose.Transfers);
            }
        }

        public void Dispose()
        {
            if(disposed) return;
            Clear();
            disposed=true;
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

        // A row and its six observations have no references into a report.
        // Only the current ordered ranges below hold authorized contacts.
        private struct Observation
        {
            internal int tick,heading;
            internal Vector3 position;
        }

        // Face is part of the disclosed pose, including foreign sightings.
        // A Transit Guard's fitted armor uses this axis even at rest and in
        // reverse. Its turret, order and travel displacement are independent.
        private static bool TransitGuard(DuelView view,Contact unit) =>
            unit.Kind==Hull.Patrol && unit.WorldScale && view.CombatRules==RidgeCombatRules.Transit;

        private struct Track
        {
            public Pose Pose;
            public RidgeActorKey Key;
            public int CompanyIndex;
            public bool First { get; private set; }
            internal const int History=6;
            public ulong Seen;
            public int Order;
            private int count, head;

            // A lifted workshop can return in a new place with its original
            // identity even if no intermediate report reached this observer.
            public readonly bool Relocated(Contact unit,Vector3 point,int tick,ReadOnlySpan<Observation> samples)
            {
                // An in-place correction can replace a paused report. No
                // elapsed time means the integrator cannot consume this move.
                if(tick==samples[head].tick)
                {
                    var prior=samples[head].position;
                    if(point.x!=prior.x || point.z!=prior.z) return true;
                }
                if (!RidgeDesigns.Building(unit.Kind) || !unit.WorldScale && !RidgeDesigns.Added(unit.Kind)) return false;
                // An in-place turn may put a different corner on the high
                // side of a grade. Recompute the footing from this report.
                if (unit.WorldScale && unit.Heading != samples[head].heading) return true;
                return point.x != Pose.Position.x || point.z != Pose.Position.z;
            }

            public void Start(DuelView view,Contact unit,ValleyScene valley,in RidgeActorKey key,Vector3 point,int? guardBearing)
            {
                Key=key;
                count = head = 0;
                float facing = view.BankOf(unit.Seat) == 0 ? 90 : -90;
                if (guardBearing.HasValue) facing=guardBearing.Value*.1f;
                else if (unit.WorldScale && (RidgeDesigns.Added(unit.Kind) || !RidgeStats.Mobile(unit.Kind)))
                    facing = unit.Heading * .1f;
                else if (RidgeDesigns.Added(unit.Kind)) facing = RidgeSpecialistView.Heading(view,unit);
                // A seek has no previous sample. CommitTravel publishes the
                // last actual step, even when the march bends away from its goal.
                else if (view.Tick>0 && Walker(unit) && view.Reports(unit) && unit.State==Work.Move &&
                    (unit.FaceX!=0 || unit.FaceY!=0))
                    facing = Mathf.Atan2(unit.FaceX,-unit.FaceY) * Mathf.Rad2Deg;
                if (RidgeFleetView.Afloat(unit.Kind))
                {
                    point = RidgeFleetView.Centre(view.Layout,unit);
                    facing = RidgeFleetView.Heading(view.Layout,unit,facing);
                }
                else
                {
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
                if (Walker(unit)) Pose.Incline = Incline(view.Layout,point,
                    RidgeWalkerFit.For(Pose.Faction,unit.Kind,true,view.Layout.Scale).PlantRadius);
            }

            public void Push(int tick,Contact unit,Vector3 point,bool held,Span<Observation> samples,int? guardBearing)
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
                }
                int heading=guardBearing ?? unit.Heading;
                if (held && unit.WorldScale && (guardBearing.HasValue || RidgeDesigns.Added(unit.Kind)) &&
                    count > 0 && tick == samples[head].tick)
                    Pose.Heading = Pose.Facing = heading * .1f;
                Push(tick,point,heading,samples);
            }

            private void Push(int tick,Vector3 point,int heading,Span<Observation> samples)
            {
                First=count==0;
                if (count == 0) count = 1;
                else if (tick > samples[head].tick)
                {
                    head = (head + 1) % samples.Length;
                    count = Mathf.Min(count + 1,samples.Length);
                }
                samples[head] = new Observation { tick=tick,position=point,heading=heading };
            }

            // Arrival and release happen on a stationary gate. Change
            // coordinates for the whole interpolation window, including
            // the last dry step. Stance and swing are already body-local.
            private void Reframe(in Pose ship,bool boarding,Span<Observation> samples,int? deckBearing=null)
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
                    // Deck observations store local zero. On release sample
                    // from the last visible ramp bearing, not world north.
                    if (deckBearing.HasValue) sample.heading=deckBearing.Value;
                    samples[index]=sample;
                }
                Pose.Position=Transform(Pose.Position);
                Pose.Interpolation=default;
                Pose.Heading+=yaw;
                Pose.Facing=Pose.Heading;
                Pose.Incline=default;
            }

            public void Board(in Pose ship,in Resident rider,in RidgeActorKey key,int tick,bool fresh,RidgeScaleSnapshot scale,Span<Observation> samples)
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
                else if(Key.Host==0) Reframe(ship,true,samples);
                Key=key;
                Pose.Damage=RidgeCondition.Loss(rider.Health,rider.Maximum);
                Push(tick,at,0,samples);
            }

            public void Land(in Pose ship,DuelView view,Contact unit,in RidgeActorKey key,Span<Observation> samples)
            {
                Reframe(ship,false,samples,TransitGuard(view,unit) ? Mathf.RoundToInt(ship.Heading*10) : (int?)null);
                Key=key;
                Pose.Height=RidgeField.Height(view,unit);
                Pose.Radius=RidgeField.Radius(view,unit);
            }

            public readonly Vector3 Sample(ReadOnlySpan<Observation> samples,float clock,out float heading,out Interval interval,bool orient=false)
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

        // One motion writer. Readers borrow a pose only until the next
        // Advance or Clear. Storage grows before binding rows, never while
        // sampling. Neither an actor serial nor a private world slot is an
        // array offset. A resident and a field actor cannot share an ID.
        private const int Capacity = RidgeCapacity.Render.Contacts;
        private readonly Dictionary<int,int> slots = new(Capacity);
        private Track[] rows=Array.Empty<Track>();
        private Observation[] observations=Array.Empty<Observation>();
        private int[] order=Array.Empty<int>();
        private int count,fieldCount;
        private readonly List<(Contact Unit,int Order)> movingActors=new();
        private readonly List<(Contact Unit,int Order)> boarding=new();

        private Span<Observation> History(int row) => observations.AsSpan(row*Track.History,Track.History);
        private bool Field(int id,out int row) => slots.TryGetValue(id,out row) && rows[row].Key.Host==0;

        // A stored crew is visible only to its disclosed ferry, never to
        // field picking. The ID lookup also serves transitions between them.
        internal bool Rider(int host,int id,out Pose pose)
        {
            if(host!=0 && slots.TryGetValue(id,out int row) && rows[row].Key.Host==host)
            {
                pose=rows[row].Pose;
                return true;
            }
            pose=default;
            return false;
        }

        // All renderers consume the same authorized report in publication
        // order. A classification is independent of camera, detail and pose.
        internal sealed class ReportGroups
        {
            internal RidgePresentationFrame Frame;
            internal readonly RidgeEffects.WorkSet Effects=new();
            internal readonly List<Contact> Company=new(),Fleet=new(),Industry=new(),Specialists=new();
            internal bool HasFerry { get; private set; }
            private readonly Dictionary<int,(Contact Mover,bool Crane)> lifts=new();

            private readonly HashSet<int> restrained=new();
            internal bool Restrained(int id) => restrained.Contains(id);

            internal void Clear()
            {
                Frame=default;
                Company.Clear();
                Effects.Clear();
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
                Effects.Add(view,unit,mobile);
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
                if(!Field(id,out int row)) throw new KeyNotFoundException();
                return ref rows[row].Pose;
            }
        }
        public bool Visible(int id) => Field(id,out _);
        // Input may already have a replacement report before presentation
        // samples it. The old pose cannot supply a pick for a new sighting.
        internal bool Visible(Contact unit) => latest!=null && Visible(latest,unit);
        internal bool Visible(DuelView view,Contact unit) => Visible(view,unit,out _);
        private bool Visible(DuelView view,Contact unit,out int row)
        {
            row=-1;
            return latest!=null && unit.Health>0 && Field(unit.Id,out row) &&
                ReferenceEquals(view.ReportedContact(unit.Id),unit) && RidgeSelection.CanReadPose(latest,view,unit) &&
                rows[row].Key.Equals(new RidgeActorKey(view,unit));
        }
        internal bool Presented(DuelView view,Contact unit,RidgeCompany company)
        {
            if(!ReferenceEquals(latest,view) || !Visible(view,unit,out int row)) return false;
            ref readonly var track=ref rows[row];
            return track.CompanyIndex<0 || company.PrimaryColor(Frame,track.CompanyIndex,track.Key);
        }
        internal RidgeActorKey? Actor(int id) => slots.TryGetValue(id,out int row) ? rows[row].Key : null;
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
            slots.Clear();
            count=fieldCount=0;
            queued=0;
            latest = null;
            session++;
            clock = 0;
            try { first.Release(); }
            finally { second.Release(); }
            reserved=split=0;
            Array.Clear(leads,0,leads.Length);
        }

#if UNITY_EDITOR
        internal (int Live,int Reserved,int Indexed) Storage => (count,rows.Length,slots.Count);
#endif

        private void Reserve(int needed)
        {
            if(needed<=rows.Length) return;
            int size=Math.Min(Capacity,Math.Max(needed,checked(rows.Length*2)));
            Array.Resize(ref observations,checked(size*Track.History));
            Array.Resize(ref order,size);
            Array.Resize(ref rows,size);
        }

        // At full occupancy a replacement may arrive before its predecessor
        // disappears from the walk. Protect all remaining continuations once
        // before recycling holes. Negative order means reserved, not sampled.
        private void Protect(int id,ulong sample)
        {
            if(!slots.TryGetValue(id,out int row) || rows[row].Seen==sample) return;
            rows[row].Seen=sample;
            rows[row].Order=-1;
        }

        private int Claim(int id,int rank,int prior,DuelView view,ref int victim,out bool fresh)
        {
            if(rank>=Capacity || id<=0) throw new InvalidOperationException("Invalid motion roster.");
            ulong sample=sequence+1;
            fresh=false;
            int row=rank<prior ? order[rank] : -1;
            if((row<0 || rows[row].Key.Id!=id) && !slots.TryGetValue(id,out row))
            {
                fresh=true;
                if(count<rows.Length) row=count++;
                else
                {
                    if(victim<0)
                    {
                        foreach(var c in view.Contacts) if(c.Health>0) Protect(c.Id,sample);
                        foreach(var r in view.Residents) if(r.Health>0) Protect(r.Id,sample);
                        victim=prior;
                    }
                    do
                    {
                        if(victim==0) throw new InvalidOperationException("Motion rows exhausted.");
                        row=--victim;
                    }
                    while(rows[row].Seen==sample);
                    slots.Remove(rows[row].Key.Id);
                }
                slots.Add(id,row);
            }
            ref var track=ref rows[row];
            if(!fresh && track.Seen==sample && track.Order>=0)
                throw new InvalidOperationException("Repeated motion occupant.");
            track.Seen=sample;
            track.Order=rank;
            order[rank]=row;
            return row;
        }

        // Retire absent IDs only on membership loss. Fill front holes from
        // the surviving tail once, updating both directions of each move.
        private void Retire(int used)
        {
            if(used==count) return;
            bool Current(int i) => rows[i].Seen==sequence+1 && rows[i].Order>=0;
            int hole=0;
            while(count>used)
            {
                int tail=--count;
                if(!Current(tail))
                {
                    slots.Remove(rows[tail].Key.Id);
                    continue;
                }
                while(Current(hole)) hole++;
                slots.Remove(rows[hole].Key.Id);
                rows[hole]=rows[tail];
                Array.Copy(observations,tail*Track.History,observations,hole*Track.History,Track.History);
                slots[rows[hole].Key.Id]=hole;
                order[rows[hole].Order]=hole;
                hole++;
            }
        }

        private void Observe(DuelView view,ValleyScene valley)
        {
            ClearGroups();
            Array.Clear(leads,0,leads.Length);
            if(leads.Length!=view.SeatCount) leads=new int[view.SeatCount];
            bool continuous=view.Layout.WorldScale && latest!=null && view.Tick-latest.Tick<=Track.History;
            Reserve(checked(view.Contacts.Length+view.Residents.Length));
            int prior=count,rank=0,victim=-1;
            foreach (var unit in view.Contacts)
            {
                // A casualty can still be in the report for event resolution.
                // It cannot supply a pick or a track for a later use of its ID.
                if(unit.Health<=0) continue;
                int row=Claim(unit.Id,rank,prior,view,ref victim,out bool fresh);
                ref var track=ref rows[row];
                var samples=History(row);
                var key=new RidgeActorKey(view,unit);
                var point=RidgeField.World(unit.X,unit.Y,view.Layout.Station);
                int? guardBearing=TransitGuard(view,unit) ? Duel.FlightBearing(unit.FaceX,unit.FaceY) : (int?)null;
                if(!fresh && track.Key.Host!=0 && continuous && view.Reports(unit) &&
                    track.Key.CanTransfer(key,view) && Field(track.Key.Host,out int ship))
                    track.Land(rows[ship].Pose,view,unit,key,samples);
                else if(fresh || view.Tick==0 && view.Layout.FreePlacement || !track.Key.Equals(key) ||
                    track.Relocated(unit,point,view.Tick,samples))
                    // Forget heading, terrain, stride and every sample on reveal.
                    track.Start(view,unit,valley,key,point,guardBearing);
                bool held=view.Paused || view.Winner>=0 || (guardBearing.HasValue && clock==view.Tick);
                track.Push(view.Tick,unit,point,held,samples,guardBearing);
                bool mobile=RidgeStats.Mobile(unit.Kind);
                int index=Groups.Company.Count;
                Groups.Add(view,unit,mobile);
                track.CompanyIndex=Groups.Company.Count>index ? index : -1;
                if(mobile) movingActors.Add((unit,rank));
                if(track.First && !guardBearing.HasValue && view.Layout.WorldScale && unit.State==Work.Board) boarding.Add((unit,rank));
                if(unit.Kind==Hull.Lead) leads[unit.Seat]=unit.Id;
                rank++;
            }
            fieldCount=rank;
            if(view.Layout.WorldScale)
                foreach(var rider in view.Residents)
                {
                    if(rider.Health<=0 || (uint)(rider.DeckSlot-1)>=RidgeGangway.Stations ||
                        !Field(rider.Host,out int hostRow) || rows[hostRow].Seen!=sequence+1 || rows[hostRow].Order<0 ||
                        rows[hostRow].Pose.Kind!=Hull.Ferry ||
                        view.ReportedContact(rider.Host) is not { Health:>0 } host || !view.Reports(host)) continue;
                    ref readonly var ship=ref rows[hostRow];
                    var key=RidgeActorKey.Passenger(ship.Key,rider);
                    int row=Claim(rider.Id,rank++,prior,view,ref victim,out bool fresh);
                    ref var track=ref rows[row];
                    fresh=fresh || !continuous || !(track.Key.Host==0
                        ? key.CanTransfer(track.Key,latest!) : track.Key.Equals(key));
                    track.Board(ship.Pose,rider,key,view.Tick,fresh,view.Layout.Scale,History(row));
                }
            Retire(rank);
            foreach(var (unit,index) in boarding)
            {
                ref var pose=ref rows[order[index]].Pose;
                if(BackingIn(view,unit,pose.Position,out float heading))
                    pose.Heading=pose.Facing=heading;
            }
            latest=view;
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
            int centre=map.Grade(x,y);
            if (Mathf.Abs(point.y-.001f*centre)>.03f) return Vector3.up;
            int right=map.Grade(x+span,y),left=map.Grade(x-span,y);
            int forward=map.Grade(x,y-span),back=map.Grade(x,y+span);
            // On relief surveys the eased, continuous apron can descend
            // more steeply than the historical slope guard. Only a tread
            // crossing the actual waterline should reject that incline.
            bool relief=map.Relief;
            if (relief && (centre==RidgeCoast.Water || right==RidgeCoast.Water ||
                left==RidgeCoast.Water || forward==RidgeCoast.Water || back==RidgeCoast.Water)) return Vector3.up;
            float east=(right-left)/(2f*span),north=(forward-back)/(2f*span);
            if (!relief && east*east+north*north>.10f) return Vector3.up;
            return new Vector3(-east,1,-north);
        }

        private static Quaternion Incline(RidgeMap map,Vector3 point,float reach)
        {
            Vector3 normal = Grade(map,point,reach);
            return normal.x==0 && normal.z==0 ? default : Quaternion.FromToRotation(Vector3.up,normal);
        }

        private static void Turn(ref Pose pose,float dt) =>
            pose.Heading=Mathf.SmoothDampAngle(pose.Heading,pose.Facing,ref pose.TurnRate,
                .085f,RidgeDesigns.Landmark(pose.Kind) ? 64f : 390f,dt);

        // Adjacent walkers in a formation can share the exact midpoint
        // rotation. Keep only the last pair of heading bits on the frame
        // stack. Displacement and signed distance still belong to each pose.
        private readonly struct TravelAxis
        {
            private readonly bool known;
            private readonly int from,to;
            internal readonly Vector3 Forward;

            internal TravelAxis(int from,int to,Vector3 forward)
            {
                known=true;
                this.from=from;
                this.to=to;
                Forward=forward;
            }

            internal bool Matches(int previous,int current) =>
                known && from==previous && to==current;
        }

        // Drive ground and deck feet with one integrator. Only movement
        // relative to the current surface contributes to signed travel.
        private void AnimateWalker(ref TravelAxis axis,bool workers,int row,ref Pose pose,int id,bool worldScale,Vector3 delta,
            float previous,bool moving,float dt,float lintelStride,RidgeScaleSnapshot scale,in RidgeWalkerFit ground)
        {
            if (moving)
            {
                // WalkerPose and Lintel both plant along local +Z. Back
                // through the first part of a reversal, then advance as
                // the hull turns. A stop never resets the stride.
                int from=BitConverter.SingleToInt32Bits(previous);
                int to=BitConverter.SingleToInt32Bits(pose.Heading);
                if(!axis.Matches(from,to))
                {
                    float yaw=Mathf.LerpAngle(previous,pose.Heading,.5f);
                    axis=new TravelAxis(from,to,Quaternion.Euler(0,yaw,0)*Vector3.forward);
#if UNITY_EDITOR
                    TravelDirections++;
#endif
                }
                pose.Travel += Vector3.Dot(delta,axis.Forward);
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
                if(!Stroke.Prepare(pose.ContactPlane,pose.Flight,pose.Transfers,delta,previous,pose.Heading,
                    id,rig,lintelStride,pose.Kind,pose.Faction,worldScale,scale,ground,out var step)) return;
#if UNITY_EDITOR
                SubmittedStrokes++;
#endif
                if(workers)
                {
                    step.Row=row;
                    Queue(step);
                }
                else
                {
                    step.Orient();
                    step.Solve();
                    step.Apply(dt,ref pose.ContactPlane,ref pose.Flight,ref pose.Transfers);
                }
            }
        }

        // Back up the last step while on dry, unobstructed ground. In a
        // cold view on the approach adopt the observable bow alignment.
        private bool BackingIn(DuelView view,Contact unit,Vector3 point,out float heading)
        {
            heading=0;
            if(!unit.WorldScale || unit.State!=Work.Board || unit.BoardingId<=0 || !view.Reports(unit) ||
               !Field(unit.BoardingId,out int host) || rows[host].Pose.Kind!=Hull.Ferry ||
               rows[host].Pose.Seat!=unit.Seat) return false;
            var target=RidgeField.World(unit.TargetX,unit.TargetY,view.Layout.Station);
            float reach=Mathf.Max(1.2f,unit.Speed*.001f);
            float dx=point.x-target.x,dz=point.z-target.z;
            if(dx*dx+dz*dz>reach*reach) return false;
            heading=rows[host].Pose.Heading;
            return true;
        }

        public float Advance(DuelView view, ValleyScene valley, float frameDelta, float lintelStride, bool sampleTick)
        {
            if(disposed) throw new ObjectDisposedException(nameof(RidgeMotion));
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            ScheduledStrokes=BurstStrokes=0;
#endif
#if UNITY_EDITOR
            TravelDirections=SubmittedStrokes=first.Oriented=second.Oriented=0;
#endif
            try { return AdvanceFrame(view,valley,frameDelta,lintelStride,sampleTick); }
            catch
            {
                // Observation and interpolation publish together. Even a
                // held report can fail before the next sample is sealed.
                Clear();
                throw;
            }
        }

        private float AdvanceFrame(DuelView view,ValleyScene valley,float frameDelta,float lintelStride,bool sampleTick)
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
            bool workers=UseWorkers();
            var axis=default(TravelAxis);
            foreach (var (unit,rank) in movingActors)
            {
                int row=order[rank];
                ref var track=ref rows[row];
                var kind=unit.Kind;
                bool worldScale=unit.WorldScale;
                bool reported = (worldScale && RidgeDesigns.Added(kind)) || TransitGuard(view,unit);
                ref Pose pose = ref track.Pose;
                Vector3 p = track.Sample(History(row),clock,out float bearing,out pose.Interpolation,reported);
                Vector3 delta = p - pose.Position;
                delta.y = 0;
                bool moving = delta.sqrMagnitude > 1e-12f;
                float previous = pose.Heading;
                if (RidgeStats.Marine(kind))
                {
                    // A vessel backs out of a slip without swinging its stern
                    // through a pier. Gun aim is independent of hull bearing.
                    p.y = RidgeFleetView.Water;
                    pose.Position = p;
                    float heading=RidgeFleetView.Heading(view.Layout,unit,previous);
                    if(kind==Hull.Ferry) Ferry(view,unit,ref pose,heading,dt,false);
                    else pose.Heading=heading;
                    pose.Facing = pose.Heading;
                    pose.Weight = moving ? 1 : 0;
                    pose.Travel += delta.magnitude;
                    continue;
                }
                // A convoy or Guard can back up or turn in place.
                // Interpolate its observed hull with its position,
                // independently of the weapon target and signed travel.
                if (reported) pose.Heading = pose.Facing = bearing;
                else
                {
                    Vector3 facing = delta;
                    bool cutting=!moving && kind==Hull.Worker && unit.State==Work.Fell &&
                        unit.AimSite>=0 && unit.WorkTicks>0;
                    // Extraction and transfers have an observed bearing at rest.
                    // The other seat need not know the seam or transfer partner.
                    bool working = !moving && RidgeDesigns.Industrial(kind);
                    if ((kind==Hull.Heavy || cutting || working) && (unit.FaceX!=0 || unit.FaceY!=0))
                        facing=new Vector3(unit.FaceX,0,-unit.FaceY);
                    else if (!moving)
                    {
                        int target=unit.FiringAt;
                        if(target<=0) target=unit.AttackId;
                        if(target>0 && Field(target,out int opponent))
                            facing = rows[opponent].Sample(History(opponent),clock,out _,out _) - p;
                    }
                    if(BackingIn(view,unit,p,out float bow)) pose.Facing=bow;
                    else if (facing.sqrMagnitude > 1e-12f)
                        pose.Facing = Mathf.Atan2(facing.x,facing.z) * Mathf.Rad2Deg;
                    Turn(ref pose,dt);
                }

                // Stopped actors retain the sampled height. Advance the feet
                // along the physical incline, not its shorter plan projection.
                p.y = moving ? Surface(valley,p,kind) : pose.Position.y;
                var ground=default(RidgeWalkerFit);
                if (moving && Walker(unit))
                {
                    ground=RidgeWalkerFit.For(pose.Faction,kind,true,view.Layout.Scale);
                    pose.Incline = Incline(view.Layout,p,ground.PlantRadius);
                    if (pose.Incline.w!=0)
                    {
                        delta = Quaternion.Inverse(pose.Incline)*(p-pose.Position);
                        delta.y = 0;
                    }
                }
                AnimateWalker(ref axis,workers,row,ref pose,track.Key.Id,worldScale,delta,previous,moving,dt,lintelStride,view.Layout.Scale,ground);
                pose.Position = p;
            }
            for(int i=fieldCount;i<count;i++)
            {
                int row=order[i];
                ref var track=ref rows[row];
                ref Pose pose=ref track.Pose;
                var p=track.Sample(History(row),clock,out _,out _);
                Vector3 delta=p-pose.Position;
                delta.y=0;
                float previous=pose.Heading;
                pose.Facing=0;
                Turn(ref pose,dt);
                AnimateWalker(ref axis,workers,row,ref pose,track.Key.Id,true,delta,previous,delta.sqrMagnitude>1e-12f,dt,lintelStride,view.Layout.Scale,default);
                pose.Position=p;
            }
            FinishStrokes(dt);
            return Seal(view,dt);
        }
    }
}
