#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The instrumented expiry comparison counts individual grid links.
        // Keep its non-atomic counters on the owner in both comparison arms.
        partial void SerialEngagements(ref bool serial)
        {
            if(candidates?.AimStats!=null) serial=true;
            else if(engagements?.AfterWrite!=null) serial=false;
        }

        private sealed partial class Engagements
        {
            internal Action<int>? AfterWrite;
            internal bool Retired => count==0 && terrain==null && grid==null &&
                work.Count==0 && surfaces.Count==0 && Directed==null;

            // A negative raw hit marks a fully prepared, impossible old pick.
            // Leave it in every unowned slot to catch both stale consumption
            // and a return to clearing the whole roster on each pass.
            private static Pick Poison => new(int.MaxValue,default,true,-1);
            internal int TrackedGun=-1;
            internal int? SampledSight;
            partial void GatheredSight(int slot,int? sight)
            {
                if(slot==TrackedGun) SampledSight=sight;
            }
            internal int Gathered=-1;
            partial void GatheredPose() { if(Gathered>=0) ++Gathered; }
            internal void PoisonPicks()
            {
                Gathered=0;
                picks.Span.Fill(Poison);
                poses.Span.Fill(new Pose(-1,-1,default,false));
            }
            internal bool UnwrittenPose(int slot) => poses[slot].Surface<0;
            internal bool Poisoned(int slot) => picks[slot].Raw==Poison.Raw;
            internal int Interruptions;
            partial void BeginningPick(int index)
            {
                if(index!=1 || Interruptions==0) return;
                int slot=work.Rows[0].Slot;
                if(Selection(slot,out _) || Poisoned(slot))
                    throw new Exception("A partial result escaped or the first pick was never written.");
                if(--Interruptions==0) return;
                picks[slot]=Poison;
                throw new InvalidOperationException("Injected failure inside a pick block.");
            }

            partial void PreparedBlock(int block) => AfterWrite?.Invoke(block);

            internal static void CheckFaces(Unit actor,RidgeBody body)
            {
                Span<Surface> pieces=stackalloc Surface[body.Parts];
                for(int i=0;i<pieces.Length;i++)
                    pieces[i]=new Surface(body.Part(i),body.X,body.Y);
                var pose=new[]{new Pose(0,pieces.Length,default,false)};
                foreach(int dx in new[]{-actor.Range,0,actor.Range})
                foreach(int dy in new[]{-actor.Range,0,actor.Range})
                {
                    int x=body.X+dx,y=body.Y+dy;
                    var expected=RidgeBody.Point(x,y).To(body);
                    var hit=Line(pieces,pose,null,0,AimClass.Live,x,y,body.X,body.Y);
                    if(hit.X!=x || hit.Y!=y || hit.TX!=expected.TX || hit.TY!=expected.TY)
                        throw new InvalidOperationException("Packed firing face changed the impact position");
                    for(int i=0;i<body.Parts;i++)
                    {
                        // Independent scalar projection, including oriented
                        // corner rounding and a rotated dock's local offset.
                        var part=body.Part(i).Core;
                        double angle=part.Heading*(Math.PI/1800);
                        double c=Math.Round(Math.Cos(angle),10),s=Math.Round(Math.Sin(angle),10);
                        double u=Math.Clamp(c*(x-part.X)+s*(y-part.Y),-part.LocalHalfX,part.LocalHalfX);
                        double v=Math.Clamp(c*(y-part.Y)-s*(x-part.X),-part.LocalHalfY,part.LocalHalfY);
                        if(part.Nearest(x,y)!=(part.X+(int)Math.Round(c*u-s*v),part.Y+(int)Math.Round(s*u+c*v)))
                            throw new InvalidOperationException("Rotated face drift");
                    }
                }
            }
        }

        private sealed partial class MarchBatch
        {
            internal Action<int>? AfterWrite;
            partial void PreparedBlock(int block) => AfterWrite?.Invoke(block);
            internal bool Retired => grid==null && map==null && legs.Count==0;

            internal int CheckLeg(Duel game)
            {
                if(legs.Count<=CandidateGrid.MinRoster) throw new Exception("Missing mixed march.");
                var job=legs.Rows[0];
                var actor=game.units[job.Slot];
                var goal=actor.Path!.Peek();
                var joined=new Joined(game,this);
                if(!joined.TryStep(game,job.Slot,actor,goal,(actor.X,actor.Y),actor.Speed,out var step,out var proof) ||
                    step.Distance>=.001 && proof.Clear!=game.Walkable(actor,step.X,step.Y) ||
                    joined.TryStep(game,job.Slot,actor,(goal.X+1,goal.Y),(actor.X,actor.Y),actor.Speed,out _,out _))
                    throw new Exception("Invalid proposal or missed replacement waypoint.");
                // A real route replacement arrives at the same slot before
                // this mover's turn. Neither the old step nor its proof applies.
                var prior=new System.Collections.Generic.Stack<(int X,int Y)>(actor.Path!.Reverse());
                var changed=new System.Collections.Generic.Stack<(int X,int Y)>();
                changed.Push((goal.X,goal.Y+1));
                actor.SetPath(changed);
                if(joined.TryStep(game,job.Slot,actor,actor.Path!.Peek(),(actor.X,actor.Y),actor.Speed,out _,out _))
                    throw new Exception("Used a superseded movement proof.");
                actor.SetPath(prior);
                if(!joined.TryStep(game,job.Slot,actor,goal,(actor.X,actor.Y),actor.Speed,out _,out _))
                    throw new Exception("Restored movement proposal was unavailable.");
                return legs.Count;
            }
        }

        private sealed partial class FocusLines
        {
            internal Action<int>? AfterWrite;
            partial void PreparedBlock(int block) => AfterWrite?.Invoke(block);
            internal bool Retired => owner==null && map==null && !origins.Bound && rays.Count==0;
            internal int CheckRay(Duel game)
            {
                if(rays.Count<=CandidateGrid.MinRoster) throw new Exception("Missing directed fire blocks.");
                int at=Array.FindIndex(rays.Rows.ToArray(),r=>r.Shot.HasValue);
                var (slot,rank,ray)=rays.Rows[at];
                var line=ray!.Value;
                var moved=new RidgeShotLine(line.X,line.Y,line.TX+1,line.TY);
                if(!CurrentProjection(game) || Known(at,slot,game.Tick,game.CurrentPassages,line)!=
                    game.CurrentPassages.FireLine(line.X,line.Y,line.TX,line.TY) ||
                    Known(at,slot+1,game.Tick,game.CurrentPassages,line)!=null ||
                    Known(-1,slot,game.Tick,game.CurrentPassages,line)!=null ||
                    Known(at,slot,game.Tick,game.CurrentPassages,moved)!=null ||
                    Known(at,slot,game.Tick+1,game.CurrentPassages,line)!=null)
                    throw new Exception("Invalid pursuit ray survived a slot, move or tick change.");
                var terrain=game.CurrentPassages;
                var changed=terrain.WithPassages(terrain.Open(0) ? terrain.OpenMask.Without(0) : terrain.OpenMask.With(0));
                if(changed==terrain || Known(at,slot,game.Tick,changed,line)!=null)
                    throw new Exception("Pursuit reused a ray from a different map.");
                var target=game.units[rank];
                double original=target.X;
                target.X+=1;
                bool stale=CurrentProjection(game);
                target.X=original;
                if(stale || CurrentProjection(game))
                    throw new Exception("Invalid pursuit ray survived same-tick movement and reversal.");
                return rays.Count;
            }
        }

        internal int InspectPreparedPursuit()
        {
            var lines=focusLines??=new FocusLines();
            EnterPhase(RidgePhase.Pursuit);
            try
            {
                lines.Prepare(this);
                return lines.CheckRay(this);
            }
            finally
            {
                // CheckRay deliberately invalidates the projection. Never
                // lend that projection to a subsequent pursuit or volley.
                lines.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal int CheckOrderBatch(bool directed,Action<int> after,bool inspect=false)
        {
            var legs=marchBatch??=new MarchBatch();
            var lines=focusLines??=new FocusLines();
            bool carried=false;
            int candidates=0;
            try
            {
                if(directed)
                {
                    lines.AfterWrite=after;
                    EnterPhase(RidgePhase.Pursuit);
                    RidgePursuit();
                    carried=true;
                    if(inspect) candidates=lines.CheckRay(this);
                }
                else
                {
                    legs.AfterWrite=after;
                    EnterPhase(RidgePhase.Travel);
                    if(inspect)
                    {
                        var before=travelOrigins.Reserve(this,units.Count);
                        legs.Begin(this,travelOrigins);
                        int moving=units.PrepareTravel(before,legs);
                        PrepareCandidates(Phase,moving);
                        legs.Prepare(this);
                        candidates=legs.CheckLeg(this);
                        legs.Release();
                    }
                    else RidgeTravel();
                }
            }
            finally
            {
                legs.AfterWrite=lines.AfterWrite=null;
                EnterPhase(RidgePhase.Idle);
                // Only successful pursuit may lend its rows to the volley.
                bool leaked=!carried && !lines.Retired;
                lines.Release();
                if(!legs.Retired || leaked)
                    throw new Exception("Order preparation retained work after failure.");
            }
            return candidates;
        }

        // Observe the real handoff before combat and its release before the
        // next phase. The fixture never releases this lease itself.
        internal void CheckVolleyLease()
        {
            FocusLines? borrowed=null;
            bool retired=false;
            void Inspect(RidgePhase phase)
            {
                if(phase==RidgePhase.Combat)
                {
                    borrowed=focusLines?.ForCombat(this);
                    if(borrowed==null || borrowed.Orders.IsEmpty)
                        throw new Exception("Combat did not receive populated pursuit rows.");
                }
                if(phase==RidgePhase.Features) retired=borrowed?.Retired==true;
            }
            PhaseChanged+=Inspect;
            try { Step(); }
            finally { PhaseChanged-=Inspect; }
            if(!retired) throw new Exception("Combat retained its pursuit lease after the volley.");
        }

        private sealed class VolleyAllocator : IActorAllocator
        {
            internal readonly GridAllocator Storage=new();
            internal bool ShortPick,ShortImpactMask;
            internal int IssuedPicks,IssuedLists,IssuedIntegers;
            private bool impact;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged
            {
                IssuedLists++;
                return Storage.AllocateList<T>(capacity);
            }
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(int)) IssuedIntegers++;
                if(typeof(T)==typeof(Engagements.Pick))
                {
                    IssuedPicks++;
                    if(ShortPick) { ShortPick=false; length--; }
                }
                if(typeof(T)==typeof(Impact)) impact=true;
                else if(impact && bits)
                {
                    impact=false;
                    if(ShortImpactMask) { ShortImpactMask=false; length--; }
                }
                return Storage.Allocate<T>(length,bits);
            }
        }

        // Stage one word of returning actors on the recorded crossfire cut.
        // FocusLines reserves one ray per possible attacker. An exact-size
        // replacement on every return would allocate once per new peak.
        internal void CheckFocusGrowth(Action<Func<(byte[] Evidence,int Commands)>> compare)
        {
            var allocator=new VolleyAllocator();
            int initial=0, restored=0, allocations=0;
            using(var lease=OwnActorColumns(allocator))
                compare(Exercise);
            if(allocator.Storage.Live!=0) throw new Exception("Pursuit storage survived its lease.");
            Scenario.ObserveOutcome("pursuit-growth",new
            {
                InitialRows=initial, FinalRows=restored, Allocations=allocations, LiveStorage=allocator.Storage.Live
            });

            (byte[] Evidence,int Commands) Exercise()
            {
                using var bytes=new MemoryStream();
                using var evidence=new BinaryWriter(bytes);
                using var edit=new Scenario.Edit(this);
                int issued=allocator.IssuedLists;
                var returning=units.TakeLast(RidgeCandidateKernel.Width).ToArray();
                foreach(var actor in returning.Reverse())
                    if(!units.Remove(actor)) throw new Exception("Missing staged attacker.");
                initial=units.Count;
                var lines=new FocusLines();
                EnterPhase(RidgePhase.Pursuit);
                try
                {
                    for(int i=0;i<=returning.Length;i++)
                    {
                        if(i!=0) units.Add(returning[i-1]);
                        int columns=allocator.IssuedIntegers;
                        lines.Prepare(this);
                        if(allocator.IssuedIntegers!=columns)
                            throw new Exception("Pursuit rebuilt an inverse roster index.");
                        var orders=lines.Orders;
                        int at=0;
                        for(int slot=0;slot<units.Count;slot++)
                            if(units[slot].AttackId>0 && orders[at++].Slot!=slot)
                                throw new Exception("Returning actor changed pursuit order.");
                        if(at==0 || at!=orders.Length) throw new Exception("Stale pursuit prefix.");
                        evidence.Write(units.Count);
                        evidence.Write(orders.Length);
                        foreach(var order in orders)
                        {
                            evidence.Write(order.Slot);
                            evidence.Write(order.Target);
                            evidence.Write(order.Shot.HasValue);
                            if(order.Shot is RidgeShotLine ray)
                            {
                                evidence.Write(ray.X);
                                evidence.Write(ray.Y);
                                evidence.Write(ray.TX);
                                evidence.Write(ray.TY);
                            }
                        }
                        lines.Release();
                    }
                }
                finally { lines.Release(); EnterPhase(RidgePhase.Idle); }
                restored=units.Count;
                allocations=allocator.IssuedLists-issued;
                Console.WriteLine($"Staged focus growth rows={initial}..{units.Count} listAllocations={allocations}");
                if(allocations!=2) throw new Exception("Expected one initial list and one growth.");
                evidence.Write(allocations);
                evidence.Flush();
                return (bytes.ToArray(),0);
            }
        }

        private void CheckVolleyGrowth(Duel reference,BinaryWriter evidence)
        {
            StageEngagementComparison(false);
            reference.StageEngagementComparison(true);
            var allocator=new VolleyAllocator();
            using(var lease=OwnActorColumns(allocator))
            {
                // Warm all engagement columns without firing. Then grow the
                // field and fail the pick allocation after poses succeeded.
                EnterPhase(RidgePhase.Combat);
                try
                {
                    PrepareCandidates(Phase);
                    if(PrepareEngagements()==null) throw new InvalidOperationException("No engagement control");
                }
                finally { engagements?.Release(); EnterPhase(RidgePhase.Idle); }
                StageSensorReserve();
                reference.StageSensorReserve();
                var frozen=SaveState();
                void Reject()
                {
                    try { CheckedVolley(_=>{},false); }
                    catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.")
                    {
                        if(!SaveState().SequenceEqual(frozen))
                            throw new InvalidOperationException("Failed allocation spent or credited a shot");
                        return;
                    }
                    throw new InvalidOperationException("A short volley column was accepted");
                }
                allocator.ShortPick=true;
                Reject();
                if(allocator.ShortPick || allocator.IssuedPicks!=2)
                    throw new InvalidOperationException("Missed the pair-growth failure");
                allocator.ShortImpactMask=true;
                Reject();
                if(allocator.ShortImpactMask || allocator.IssuedPicks!=3)
                    throw new InvalidOperationException("Failed to recover picks or reach the impact mask");
                int issued=allocator.IssuedLists;
                using(Scenario.TimedGameplay(this,"volley-growth-indexed"))
                    CheckedVolley(_=>{},false);
                using(Scenario.TimedGameplay(reference,"volley-growth-scan"))
                    reference.CheckedVolley(_=>{},false);
                var state=SaveState();
                if(!state.SequenceEqual(reference.SaveState()) || allocator.IssuedPicks!=3 ||
                    allocator.IssuedLists!=issued || issued<2)
                    throw new InvalidOperationException("Retry changed shot order or replaced live storage");
                WriteEngagementOutcome(evidence);
                WriteEngagementAuthority(evidence,state);
            }
            if(allocator.Storage.Live!=0) throw new InvalidOperationException("Volley storage was not released");
        }

        internal (byte[] Evidence,int Commands) ObserveVolleyGrowth(Duel reference)
        {
            ObserveEngagementCase(writer=>CheckVolleyGrowth(reference,writer),out var evidence,out int commands);
            return (evidence,commands);
        }

        internal void CheckedVolley(Action<int> afterWrite,bool advance)
        {
            var batch=engagements??=new Engagements();
            batch.AfterWrite=afterWrite;
            try
            {
                if(advance) Step();
                else
                {
                    // Isolate preparation from clock, pursuit and travel.
                    EnterPhase(RidgePhase.Combat);
                    try { RidgeCombat(); }
                    finally { EnterPhase(RidgePhase.Idle); }
                }
            }
            finally
            {
                batch.AfterWrite=null;
                if(!batch.Retired) throw new InvalidOperationException("Failed volley retained its inputs");
            }
        }

        private sealed partial class ImpactBatch
        {
            internal int LiveSlots => count;

            // Compact ordinals stop at the last shooter even if the roster
            // and the backing allocation still have room for another slot.
            internal void CheckCompactBounds(int actors,int slots)
            {
                Begin(actors,actors);
                Release();
                Begin(actors,actors,slots);
                Put(slots-1,default);
                try
                {
                    Put(slots,default);
                    throw new Exception("Admitted an impact past the last shooter.");
                }
                catch(ArgumentOutOfRangeException) { }
                Release();
                try
                {
                    Begin(actors,actors,actors+1);
                    throw new Exception("Admitted more shooters than actors.");
                }
                catch(InvalidOperationException e) when(e.Message=="Invalid volley range.") { }
            }
        }

        // Both callbacks run on the ordered commit thread. Keep observations
        // outside the match and scoped to the requested instance and step.
        private sealed class VolleySample
        {
            internal readonly Duel Owner;
            internal readonly List<int> Shooters=new(), Damage=new();
            internal bool Prepared;
            internal int Slots;
            internal VolleySample(Duel owner) => Owner=owner;
        }
        [ThreadStatic] private static VolleySample? observingVolley;

        internal static bool PredictVolley(DuelView view,Contact gun,Contact target)
        {
            var aim=new RidgeOpponent.Aim(gun,new[]{target},false,view);
            aim.Consider(0,0,RidgeTargeting.FireLine(view,gun,target),null);
            return aim.Winner==target && aim.Fires;
        }

        internal bool StepMeasuredVolley() => ObserveVolley().Prepared;

        private VolleySample ObserveVolley()
        {
            var previous=observingVolley;
            var sample=new VolleySample(this);
            observingVolley=sample;
            try { Step(); }
            finally { observingVolley=previous; }
            return sample;
        }

        partial void VisitingVolley(int slot,bool prepared)
        {
            if(observingVolley is not { } sample || sample.Owner!=this) return;
            sample.Shooters.Add(slot);
            sample.Prepared=prepared;
            sample.Slots=impacts!.LiveSlots;
        }
        partial void ReviewingDamage(int slot)
        {
            if(observingVolley is { } sample && sample.Owner==this) sample.Damage.Add(slot);
        }

        // These controls require a death in the same volley as the shot.
        // Guard launches and later impacts are covered in SparseCombat.
        private int StageInstantGun(int seat,int offset,bool automatic=false) =>
            StageScaleActor(seat,Hull.Heavy,(RidgeLayout.OriginX+offset,layout.MainY),hold:!automatic);

        // Deliberately stage a mutual kill and overkill separated by a full
        // partition. Keep legal attack commands, the actual step, observers
        // and casualty resolution. A stale cue is also a mandatory visit.
        internal int CheckVolleyRanks(bool reference,bool indexed,bool prepared,int priorHit=0)
        {
            int gap=Math.Min(Config.Reach(Hull.Heavy),Config.Sight(Hull.Heavy))/3;
            int a=StageInstantGun(0,0),b=StageInstantGun(2,gap);
            StageSensorReserve();
            int c=StageInstantGun(0,-gap);
            var first=Find(a)!;
            var victim=Find(b)!;
            var stale=units.First(u=>u.Kind==Hull.Base);
            using(var edit=new Scenario.Edit(this))
            {
                first.Health=1;
                // The ordinary first shot cannot kill this variant unless the
                // volley also consumes one point carried in from the prior cut.
                victim.Health=priorHit+1;
                if(priorHit>0) victim.Pending=1;
                int reserve=0;
                foreach(var u in units)
                {
                    if(u.Id==a || u.Id==b || u.Id==c) continue;
                    if(u.Kind!=Hull.Patrol || !indexed || !prepared && reserve++>=RidgeCandidateKernel.Width)
                    {
                        // Founding guns can fire on the deployment tick.
                        // Stage exactly one retired cue below, independent
                        // of which headquarters opened in sight of a rival.
                        u.Damage=0;
                        u.FiringAt=-1;
                    }
                    else
                    {
                        // These weapons contribute to eligibility, but their
                        // cooldowns keep the expected three shots isolated.
                        u.Fire=prepared ? FirePolicy.Free : FirePolicy.Hold;
                        u.Cooldown=2;
                    }
                }
                stale.FiringAt=b;
            }
            UseCandidateScans(reference,reference);
            using var gameplay=Scenario.TimedGameplay(this,$"volley-{reference}-{indexed}-{prepared}-{priorHit}");
            foreach(var (source,target) in new[]{(a,b),(b,a),(c,b)})
                if(!EngagementApply(Find(source)!.Seat,new Directive(Maneuver.Attack,source,target)))
                    throw new Exception("Missing reciprocal attack.");
            var all=Enumerable.Range(0,units.Count).ToArray();
            bool compact=indexed && !reference;
            var expected=compact ? all.Where(i=>units[i].Damage>0 || units[i]==stale).ToArray() : all;
            var hurt=compact ? new[]{units.Hot.Rank(first.Row),units.Hot.Rank(victim.Row)} : all;
            var sample=ObserveVolley();
            if(!sample.Shooters.SequenceEqual(expected) || !sample.Damage.SequenceEqual(hurt) ||
                sample.Slots!=expected.Length || sample.Prepared!=(compact && prepared) || stale.FiringAt!=-1)
                throw new Exception($"Volley expected {expected.Length}/{hurt.Length}, got " +
                    $"{sample.Shooters.Count}/{sample.Damage.Count}, slots={sample.Slots}, prepared={sample.Prepared}.");
            var hits=View(0).Events.Where(e=>e.Tick==Tick).ToArray();
            if(hits.Any(e=>e.Phase!=RidgeEventPhase.Instant || e.Outcome!=RidgeImpactOutcome.Hull) ||
                !hits.Select(e=>(e.Source,e.Target,e.Lethal)).SequenceEqual(
                new[]{(a,b,true),(b,a,true),(c,b,false)}) || Find(a)!=null || Find(b)!=null ||
                hits[0].Damage<=0 || priorHit>0 && hits[0].Damage!=priorHit)
                throw new Exception($"Reciprocal fire {a}/{b}/{c} changed. " +
                    string.Join(", ",hits.Take(5).Select(e=>(e.Source,e.Target,e.Damage,e.Lethal))));
            if(compact && !prepared) new ImpactBatch(this).CheckCompactBounds(all.Length,sample.Slots);
            if(!reference) Console.WriteLine($"Staged volley actors={all.Length} prepared={sample.Prepared} " +
                $"shooters={sample.Shooters.Count} slots={sample.Slots} damageRows={sample.Damage.Count} prior={priorHit>0}");
            return hits[0].Damage;
        }

        // Keep the staged authority loss independent of fresh fire. Cooling
        // patrols activate indexed preparation on the same paid deployment.
        internal int StagePendingReserve(int passenger)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            foreach(var actor in units)
            {
                if(actor.Kind==Hull.Patrol) actor.Fire=FirePolicy.Free;
                if(actor.Damage>0) actor.Cooldown=2;
            }
            return quarters.Single(q=>q.Guests.Any(g=>g.Crew.Id==passenger)).Host.Id;
        }

        internal void CheckPendingVolley(int producer,int transport,int passenger,bool lethal,bool indexed)
        {
            var factory=Find(producer)!;
            var carrier=Find(transport)!;
            if(factory.Pending!=(lethal ? factory.Health : 0) || carrier.Pending!=(lethal ? carrier.Health : 0))
                throw new Exception("Pending damage did not survive the authority cut.");
            int Guards() => View(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Patrol);
            int paid=View(0).Stock,guards=Guards();
            bool drained=false;
            void Inspect(RidgePhase phase)
            {
                if(phase==RidgePhase.Features)
                    drained=factory.Pending==0 && carrier.Pending==0 &&
                        (factory.Health<=0)==lethal && (carrier.Health<=0)==lethal;
            }
            UseCandidateScans(!indexed,!indexed);
            VolleySample sample;
            PhaseChanged+=Inspect;
            try
            {
                using var gameplay=Scenario.TimedGameplay(this,$"pending-volley-{lethal}-{indexed}");
                sample=ObserveVolley();
            }
            finally { PhaseChanged-=Inspect; }
            var view=View(0);
            if(sample.Shooters.Count==0 || sample.Prepared!=indexed || view.Events.Any(e=>e.Tick==Tick))
                throw new Exception($"Invalid pending control indexed={indexed} prepared={sample.Prepared}.");
            if(!drained || (Find(producer)==null)!=lethal || (Find(transport)==null)!=lethal ||
                (Find(passenger)==null)!=lethal || view.Residents.Length!=0 || view.LostCrew!=(lethal ? 1 : 0) ||
                view.Stock!=paid || Guards()!=guards+(lethal ? 0 : 1) ||
                lethal && view.PowerSupply!=Config.DepotPower)
                throw new Exception($"Prior damage changed casualties or paid deployment indexed={indexed} " +
                    $"lethal={lethal} drained={drained} deployed={Guards()-guards} crewLost={view.LostCrew} power={view.PowerSupply}.");
        }

        internal void CheckEngagementPreparation()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int shooter=StageRosterGun(0,0,automatic:true);
            var gun=Find(shooter)!;
            int reach=LiveReach(gun);
            int old=StageRosterGun(3,reach);
            int entrant=StageRosterGun(2,reach/2);
            gun.FiringAt=old;
            var rival=Find(entrant)!;
            var idle=units.First(u=>u.Kind==Hull.Patrol && u.Seat==0 && u!=gun);
            var stale=units.First(u=>u.Kind==Hull.Patrol && u.Seat==0 && u!=gun && u!=idle);
            idle.Damage=stale.Damage=0;
            stale.FiringAt=stale.AttackId=old;
            foreach(var kind in new[]{Hull.Base,Hull.Tower,Hull.Cutter,Hull.Dock})
                Engagements.CheckFaces(gun,RidgeBody.From(kind,gun.MapX,gun.MapY,371,3,-2,
                    sides[gun.Seat],Scale));
            EnterPhase(RidgePhase.Pursuit);
            var lines=focusLines??=new FocusLines();
            var batch=new Engagements();
            try
            {
                lines.Prepare(this);
                EnterPhase(RidgePhase.Travel);
                EnterPhase(RidgePhase.Combat);
                PrepareCandidates(Phase);
                var index=candidates!;
                if(!batch.Prepare(this,index,false) || !batch.Current(this) || batch.Directed!=lines)
                    throw new InvalidOperationException("Live engagement cut rejected");
                var eyes=new MapSight(index,new uint[index.Words]);
                int prepared=0,firing=0,review=0;
                for(int i=0;i<units.Count;i++)
                {
                    var actor=units[i];
                    if(actor.FiringAt!=-1 || actor.Health>0 && actor.BuildTicks==0 && actor.Damage>0)
                        if(index.Volley[firing++]!=i) throw new InvalidOperationException("Lost volley order");
                    if(actor.AttackId>0 && lines.Orders[review++].Slot!=i)
                        throw new InvalidOperationException("Lost review order");
                    if(!batch.Selection(i,out _)) continue;
                    var exact=AimRows(actor,false,null);
                    if(RidgeAim(actor,index:i,eyes:eyes,prepared:batch)!=exact || actor==gun && exact!=rival)
                        throw new InvalidOperationException($"Geometric ranking missed actor {actor.Id}");
                    ++prepared;
                }
                if(prepared<=CandidateGrid.MinRoster)
                    throw new InvalidOperationException("The volley did not span multiple preparation blocks");
                if(firing!=index.Volley.Length || firing>=units.Count || review!=lines.Orders.Length ||
                    review==0 || review>=firing)
                    throw new InvalidOperationException("Ordered eligibility did not narrow the field");

                void Refresh()
                {
                    batch.Release();
                    PrepareCandidates(Phase);
                    if(!batch.Prepare(this,candidates!,true) || !batch.Current(this))
                        throw new InvalidOperationException("Fresh firing cut rejected");
                }
                void Reject(string change,Action mutate,Action reverse)
                {
                    mutate();
                    if(batch.Current(this)) throw new InvalidOperationException("Accepted stale " + change);
                    reverse();
                    if(batch.Current(this)) throw new InvalidOperationException("Reused reversed " + change);
                    Refresh();
                }
                void Winner(Unit expected)
                {
                    int slot=units.Hot.Rank(gun.Row);
                    var seen=new MapSight(candidates!,new uint[candidates!.Words]);
                    if(AimRows(gun,false,null)!=expected || RidgeAim(gun,index:slot,eyes:seen,prepared:batch)!=expected)
                        throw new InvalidOperationException("Missed same-tick priority change");
                }
                Reject("position",()=>rival.X++,()=>rival.X--);
                Reject("weapon reach",()=>gun.Range--,()=>gun.Range++);
                Reject("replacement attack",()=>gun.AttackId=old,()=>gun.AttackId=-1);
                Reject("damage contribution",()=>gun.Damage++,()=>gun.Damage--);
                Reject("cooldown",()=>gun.Cooldown++,()=>gun.Cooldown--);
                Reject("fire policy",()=>gun.Fire=FirePolicy.Hold,()=>gun.Fire=FirePolicy.Free);
                Reject("crew bonus",()=>gun.Veteran++,()=>gun.Veteran--);
                var body=units.First(u=>!RidgeBody.IsPoint(u.Kind));
                Reject("rotation",()=>body.Heading++,()=>body.Heading--);
                Reject("facing",()=>body.FaceX++,()=>body.FaceX--);
                var replacement=new Unit(rival.Id,gun.Seat,rival.Kind,rival.MapX,rival.MapY,sides[gun.Seat]);
                Reject("owner",()=>{ units.Remove(rival); units.Add(replacement); },
                    ()=>{ units.Remove(replacement); units.Add(rival); });
                if(batch.Directed!=null || lines.ForCombat(this)!=null)
                    throw new InvalidOperationException("A same-size roster change retained directed ranks.");
                int field=RidgeConfig.IndexOf("damagePercent");
                var before=Config;
                if(!before.TrySet(field,RidgeConfig.Setting(field).Min,out var lower) ||
                    before[field]==lower[field]) throw new InvalidOperationException("Missing live balance setting");
                Reject("rules",()=>{ Config=lower; ConfigRevision++; },()=>{ Config=before; ConfigRevision++; });
                rival.Health=0;
                if(batch.Current(this)) throw new InvalidOperationException("Accepted a casualty");
                var frozen=PhaseBytes();
                try
                {
                    ResolveVolley(batch);
                    throw new InvalidOperationException("Committed a stale volley");
                }
                catch(InvalidOperationException e) when(e.Message=="Stale volley inputs.") { }
                if(!PhaseBytes().SequenceEqual(frozen))
                    throw new InvalidOperationException("Stale volley changed state before rejection");
                try
                {
                    batch.Prepare(this,candidates!,true);
                    throw new InvalidOperationException("Reused stale grid during preparation");
                }
                catch(InvalidOperationException e) when(e.Message=="Stale combat grid.") { }
                Refresh();
                Winner(Find(old)!);
                rival.Health=rival.Maximum;
                Refresh();
                Winner(rival);
                InvalidateDerived();
                if(batch.Current(this)) throw new InvalidOperationException("Accepted stale revision");
                rival.Cooldown=2;
                stale.AttackId=int.MaxValue;
                RidgeCombat();
                if(stale.FiringAt!=-1 || stale.AttackId!=-1 || rival.Cooldown!=1 || gun.FiringAt!=entrant)
                    throw new InvalidOperationException("Sparse volley skipped a cue, focus, held weapon or winner");
            }
            finally
            {
                batch.Release();
                lines.Release();
                EnterPhase(RidgePhase.Idle);
            }
            if(batch.Selection(0,out _)) throw new InvalidOperationException("Released choice survived");
        }

        private int reusedRanks,resolvedRanks;
        partial void CountFocusRank(bool reused)
        {
            if(reused) ++reusedRanks; else ++resolvedRanks;
        }

        // Stage a clear shot across several cells. The third seat sees
        // the target alone, the fourth sees neither. Poison both selections
        // before each impact and compare with the independent ordered scan.
        internal void CheckImpactSight()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            // Use the known clear bank from the roster combat fixture.
            int step=Config.Reach(Hull.Patrol)/3;
            var gun=Find(StageRosterGun(0,0))!;
            var victim=Find(StageRosterGun(1,-2*step))!;
            var witness=Find(StageRosterGun(2,-FieldSight(gun)-step))!;
            var grid=candidates=new CandidateGrid(Scale.Gap(gun.Kind,gun.Kind));
            int selected=0,sources=0;
            grid.ReadSightRows=actor=>
            {
                if(actor==victim) ++selected;
                else if(actor==gun)
                {
                    // Overlapping search windows can disguise an alias.
                    // Read the source scratch itself after its first fill.
                    var scan=new CandidateRows(grid.Selection(),units.Count);
                    int rank=units.Hot.Rank(gun.Row);
                    int slot;
                    do { slot=scan.Next(); } while(slot>=0 && slot!=rank);
                    if(slot!=rank) throw new Exception("Impact source did not fill its independent rows.");
                    ++sources;
                }
                else throw new Exception("Unexpected observer endpoint.");
            };
            void Check(bool hint,bool masked)
            {
                grid.ForgetHints();
                if(hint) grid.Suggest(victim.Id,units.Hot.Rank(gun.Row));
                var rows=new uint[grid.Words];
                grid.Selection().Clear();
                var line=FiringLine(gun,victim);
                if(!line.Within(CurrentPassages,LiveReach(gun))) throw new Exception("Missing clear impact.");
                int visible=0,disclosed=0;
                for(int i=0;i<SeatCount;i++)
                {
                    if(!RidgeVisible(i,victim)) continue;
                    visible|=1<<i;
                    if(RidgeVisible(i,gun)) disclosed|=1<<i;
                }
                int both=(1<<gun.Seat)|(1<<victim.Seat);
                if(visible!=(masked ? both|(1<<witness.Seat) : both) || disclosed!=both)
                    throw new Exception($"Missing partial impact control targets={visible} sources={disclosed}.");
                selected=sources=0;
                var result=RidgeImpactResult.Resolve(gun.Damage,100,0);
                var hit=RidgeShot(gun,victim,result,false,new MapSight(grid,rows),line);
                if(hit.Targets!=visible || hit.Sources!=disclosed)
                    throw new Exception($"Stale impact sight hint={hint} masked={masked} " +
                        $"targets={hit.Targets}/{visible} sources={hit.Sources}/{disclosed}.");
                if(selected!=1 || sources!=1)
                    throw new Exception($"Impact broad searches hint={hint} target={selected} source={sources}.");
                var start=(long[])shotSerial.Clone();
                hit.Publish(this);
                for(int i=0;i<SeatCount;i++)
                {
                    var events=EventsSince(i,start[i]).Events;
                    bool knows=(disclosed&(1<<i))!=0;
                    if(events.Length!=((visible>>i)&1)) throw new Exception("Impact audience changed.");
                    if(events.Length==0) continue;
                    var fact=events[0];
                    if(fact.Target!=victim.Id || fact.Source!=(knows ? gun.Id : -1) ||
                        !knows && (fact.X!=victim.MapX || fact.Y!=victim.MapY || fact.TX!=fact.X || fact.TY!=fact.Y))
                        throw new Exception("Impact leaked a withheld shooter.");
                }
            }
            try
            {
                EnterPhase(RidgePhase.Combat);
                grid.Build(this,Phase);
                grid.VolleyOrigins(this);
                Check(false,true);
                Check(true,true);
                witness.Health=0;
                grid.Build(this,Phase);
                grid.VolleyOrigins(this);
                Check(false,false);
                Console.WriteLine("PASS staged impact sight, one search per endpoint, hint, withheld source, hidden seat and observer loss");
            }
            finally { grid.ReadSightRows=null; EnterPhase(RidgePhase.Idle); }
        }

        // A depot can change a different observer's sight without moving it.
        // Prime the live volley eyes before destroying one of a linked pair.
        internal void CheckReviewNetwork()
        {
            using var edit=new Scenario.Edit(this);
            StageEngagementComparison(false);
            int seat=Array.IndexOf(sides,Side.FarShore);
            var home=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            int separation=Scale.Gap(Hull.Depot,Hull.Depot);
            var first=RidgeAdd(seat,Hull.Depot,(home.MapX-separation,home.MapY));
            var second=RidgeAdd(seat,Hull.Depot,(home.MapX+separation,home.MapY));
            StageLink(first.Id,true);
            first.Pending=first.Health;
            try
            {
                EnterPhase(RidgePhase.Pursuit);
                RidgePursuit();
                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                EnterPhase(RidgePhase.Combat);
                PrepareCandidates(Phase);
                var batch=PrepareEngagements();
                var grid=candidates!;
                grid.VolleyOrigins(this);
                int slot=units.Hot.Rank(second.Row);
                var before=grid.Origin(this,slot).Sensor;
                if(!NetworkOn(seat) || before!=FieldSensor(second))
                    throw new Exception("Missing linked observer before combat.");
                ResolveVolley(batch);
                if(NetworkOn(seat) || before==FieldSensor(second) || grid.Origin(this,slot).Sensor!=FieldSensor(second))
                    throw new Exception("Review reused a surviving depot's obsolete linked sight.");
            }
            finally
            {
                impacts?.Release(); engagements?.Release(); focusLines?.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal void CheckDirectedReview()
        {
            using var edit=new Scenario.Edit(this);
            var pair=StageEngagementComparison(false);
            var gun=Find(pair.Gun)!;
            var target=Find(pair.Target)!;
            var stale=units.First(u=>u.Kind==Hull.Patrol && u.Seat==0 && u!=gun && u.AttackId<=0);
            var lines=focusLines??=new FocusLines();
            try
            {
                EnterPhase(RidgePhase.Pursuit);
                RidgePursuit();
                EnterPhase(RidgePhase.Idle);
                if(!EngagementApply(gun.Seat,new Directive(Maneuver.Attack,gun.Id,target.Id)))
                    throw new Exception("Missing same-tick replacement command.");
                EnterPhase(RidgePhase.Combat);
                if(lines.ForCombat(this)!=null) throw new Exception("Borrowed ranks across a command.");

                stale.AttackId=int.MaxValue;
                reusedRanks=resolvedRanks=0;
                EnterPhase(RidgePhase.Pursuit);
                RidgePursuit();
                if(reusedRanks!=lines.Orders.Length-1 || resolvedRanks!=1)
                    throw new Exception("Pursuit did not preserve valid ranks or retry a missing target.");
                if(stale.AttackId>0 || !lines.Orders.ToArray().Any(r=>r.Slot==units.Hot.Rank(stale.Row)))
                    throw new Exception("Missing pursuit cancellation control.");
                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                EnterPhase(RidgePhase.Combat);
                PrepareCandidates(Phase);
                reusedRanks=resolvedRanks=0;
                var batch=PrepareEngagements();
                if(batch==null || batch.Directed!=lines || gun.AttackId!=target.Id)
                    throw new Exception("A sparse live order was not carried through travel.");
                int active=units.Count(u=>u.AttackId>0);
                if(reusedRanks!=active || resolvedRanks!=0)
                    throw new Exception("Firing re-resolved an unchanged focus.");
                var other=units.First(u=>u.AttackId>0 && u!=gun);
                int id=other.AttackId;
                if(FocusTarget(id,units.Hot.Rank(target.Row),out bool reused)!=Find(id) || reused || resolvedRanks!=1)
                    throw new Exception("An old rank displaced the live focus ID.");
                resolvedRanks=0;
                var grid=candidates!;
                grid.Focus[(other.Seat,id)]=false;
                grid.VolleyOrigins(this);
                long rows=grid.OriginRows + focusOrigins!.OriginRows;
                reusedRanks=0;
                ResolveVolley(batch);
                if(reusedRanks!=active || resolvedRanks!=0 || rows!=grid.OriginRows+focusOrigins.OriginRows ||
                    other.AttackId!=id || !grid.Focus.TryGetValue((other.Seat,id),out bool seen) || !seen)
                    throw new Exception("Review rebuilt an unchanged index, re-resolved a rank or inherited stale sight.");
                Console.WriteLine($"PASS focused order ranks reused={active} per firing and review, new observer rows=0");
                if(target.Health>0 || gun.AttackId!=-1 || stale.AttackId!=-1)
                    throw new Exception("Review lost a death or restored a cancelled order.");
            }
            finally
            {
                impacts?.Release(); engagements?.Release(); lines.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        // Stage a rejected focus with a legal rival. The scalar scan and
        // explicit winner guard policy. The combat grid's existing work
        // counter catches reopening an arc that cannot supply a legal shot.
        private void CheckFocusFallback(Unit gun,Unit focus,Unit rival,string reason)
        {
            int slot=units.Hot.Rank(gun.Row);
            var original=(gun.AttackId,gun.Speed,gun.Flags,gun.Fire);
            var batch=new Engagements();
            gun.AttackId=focus.Id;
            try
            {
                foreach(var (flags,policy,speed,allow) in new[]{
                    (OrderFlags.None,FirePolicy.Free,original.Speed,true),
                    (OrderFlags.Direct,FirePolicy.Free,original.Speed,false),
                    (OrderFlags.None,FirePolicy.Hold,original.Speed,false),
                    (OrderFlags.None,FirePolicy.Free,0,false)})
                {
                    gun.Flags=flags; gun.Fire=policy; gun.Speed=speed;
                    PrepareCandidates(Phase);
                    var index=candidates!;
                    if(!batch.Prepare(this,index,true)) throw new Exception("Missing focused weapon.");
                    var expected=allow ? rival : null;
                    if(AimRows(gun,false,null)!=expected)
                        throw new Exception($"Invalid {reason} focus control for {flags}/{policy}/{speed}.");
                    foreach(var prepared in new Engagements?[]{batch,null})
                    {
                        var work=MeasureAims(false);
                        var picked=RidgeAim(gun,index:slot,prepared:prepared);
                        index.AimStats=null;
                        // Legal alternates were ranked before the join.
                        // The independent scalar path must still search.
                        if(picked!=expected || (work.Searches>0)!=(allow && prepared==null))
                            throw new Exception($"Incorrect {reason} fallback {flags}/{policy}/{speed}, " +
                                $"prepared={prepared!=null} cells={work.Cells} links={work.Links}.");
                        if(prepared!=null && (allow || flags==OrderFlags.Direct))
                            Console.WriteLine($"Staged {reason} {flags} fallback cells={work.Cells} links={work.Links}");
                    }
                    if(allow)
                    {
                        gun.Flags=OrderFlags.Direct;
                        if(RidgeAim(gun,index:slot,prepared:batch)!=null)
                            throw new Exception("A direct order inherited an alternate.");
                        gun.Flags=flags;
                        gun.Speed=0;
                        if(RidgeAim(gun,index:slot,prepared:batch)!=null)
                            throw new Exception("A stopped gun inherited an alternate.");
                    }
                    // Deliberately replace just the order under a stale
                    // rejected pick. Direct fire must see the live focus.
                    if(flags!=OrderFlags.Direct) continue;
                    gun.AttackId=rival.Id;
                    if(RidgeAim(gun,index:slot,prepared:batch)!=rival)
                        throw new Exception("A stale rejected focus suppressed a replacement shot.");
                    gun.AttackId=focus.Id;
                }
            }
            finally
            {
                batch.Release();
                (gun.AttackId,gun.Speed,gun.Flags,gun.Fire)=original;
            }
        }

        // A prior armed alternate is a bound, never the selected answer.
        // Reuse one batch across rank, life and policy changes. Check the
        // joined pick itself and the final decision against the ordered scan.
        internal void CheckAlternateRank()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol),edge=reach*3/4;
            var gun=Find(StageRosterGun(0,0,automatic:true))!;
            var entrant=Find(StageRosterGun(1,-reach*2))!;
            var prior=Find(StageRosterGun(2,edge))!;
            var near=Find(StageRosterGun(3,reach/3))!;
            var focus=Find(StageRosterGun(3,reach*2))!;
            near.Damage=0;
            gun.AttackId=focus.Id;
            gun.FiringAt=prior.Id;
            var batch=new Engagements();
            int slot=units.Hot.Rank(gun.Row);
            void Check(Unit? expected,string change)
            {
                PrepareCandidates(Phase);
                if(!batch.Prepare(this,candidates!,false) || !batch.Selection(slot,out var pick) ||
                    (pick.Target<0 ? null : units[pick.Target])!=expected ||
                    AimRows(gun,false,null)!=expected || RidgeAim(gun,index:slot,prepared:batch)!=expected)
                    throw new Exception($"Alternate rank after {change}.");
            }
            try
            {
                EnterPhase(RidgePhase.Combat);
                Check(prior,"nearer unarmed contact");
                entrant.X=gun.X-edge;
                Check(entrant,"exact tie with lower ID");
                entrant.X=gun.X-reach/2;
                Check(entrant,"closer armed entrant");
                entrant.Damage=0;
                Check(prior,"entrant disarmed");
                prior.Health=0;
                Check(near,"death of prior target");
                gun.Fire=FirePolicy.ArmedOnly;
                Check(null,"unarmed exclusion");
                focus.X=gun.X+reach;
                Check(focus,"focus entered range");
            }
            finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
        }

        // Stage one packed removal. The held gun owns the last physical row,
        // the worker with an obsolete cue owns the last rank, and an unarmed
        // depot already carries damage. No fresh shot or pick is needed.
        internal byte[] CheckFiringColumns()
        {
            using var edit=new Scenario.Edit(this);
            units.Clear();
            int count=CandidateGrid.MinRoster+1;
            int x=RidgeLayout.OriginX,y=layout.MainY;
            var spare=RidgeAdd(0,Hull.Worker,(x,y));
            while(units.Count<count-2) RidgeAdd(0,Hull.Worker,(x,y));
            var depot=RidgeAdd(1,Hull.Depot,(x,y));
            var gun=RidgeAdd(0,Hull.Patrol,(x,y));
            var stale=RidgeAdd(0,Hull.Worker,(x,y));
            if(!units.Remove(spare) || units.Count!=count || stale.Row!=0 || gun.Row!=count-1 ||
                units[count-1]!=stale || units[count-2]!=gun || units[count-3]!=depot)
                throw new Exception("Missing remapped combat rows.");
            gun.Fire=FirePolicy.Hold; gun.Cooldown=1;
            stale.FiringAt=depot.Id;
            depot.Pending=1;
            int health=depot.Health;
            var meter=new TravelMeter();
            using var evidence=new MemoryStream();
            using var writer=new BinaryWriter(evidence);
            using(var lease=OwnActorColumns(meter))
            {
                var hot=units.Hot;
                var damage=meter.Find(hot.Damage);
                var cue=meter.Find(hot.FiringAt);
                var pending=meter.Find(hot.Pending);
                var grid=candidates=new CandidateGrid();
                void Gather()
                {
                    damage.Reads=cue.Reads=pending.Reads=0;
                    grid.Build(this,Phase);
                    if(damage.Reads!=1 || cue.Reads!=1 || pending.Reads!=1)
                        throw new Exception($"Combat column reads {damage.Reads}/{cue.Reads}/{pending.Reads} for {count} actors.");
                }
                void CheckWord(ReadOnlySpan<uint> words,params Unit[] expected)
                {
                    var marks=new uint[CandidateWords(count)];
                    foreach(var actor in expected) marks[actor.Row>>5]|=1u<<(actor.Row&31);
                    if(!words.SequenceEqual(marks)) throw new Exception("Combat changed the wrong report rows.");
                }
                EnterPhase(RidgePhase.Combat);
                try
                {
                    hot.ClearReportDirty();
                    hot.ClearKnowledgeDirty();
                    // A general owner write must survive presentation changes.
                    stale.Damage++; stale.Damage--;
                    ulong report=hot.ReportVersion,vital=hot.VitalVersion,knowledge=hot.KnowledgeVersion;
                    Gather();
                    if(grid.PreparedGuns!=0 || !grid.Volley.SequenceEqual(new[]{count-2,count-1}) ||
                        (grid.Classification(count-2)&AimClass.Armed)==0 ||
                        (grid.Wounded[(count-3)>>5]&(1u<<((count-3)&31)))==0)
                        throw new Exception("Packed combat columns changed roster membership.");
                    foreach(var block in new[]{damage,cue,pending})
                    {
                        block.Short=count-1;
                        try { Gather(); throw new Exception("A short combat column was accepted."); }
                        catch(ArgumentOutOfRangeException) { }
                        finally { block.Short=0; }
                        if(grid.Ready(this,Phase)) throw new Exception("Failed gather exposed the previous volley.");
                        Gather();
                    }
                    if(PrepareEngagements()!=null || hot.ReportVersion!=report)
                        throw new Exception("Empty combat preparation published an effect.");
                    ResolveVolley(null);
                    if(stale.FiringAt!=-1 || gun.Cooldown!=0 || depot.Health!=health-1 || depot.Pending!=0 ||
                        hot.ReportVersion!=report+4 || hot.VitalVersion!=vital+1 || hot.KnowledgeVersion!=knowledge)
                        throw new Exception("Combat lost a previous cue, cooldown or prior hit.");
                    CheckWord(hot.OwnerWrites,stale);
                    CheckWord(hot.ReportDirty,stale,gun,depot);
                    CheckWord(hot.KnowledgeDirty);
                    gun.Damage=0;
                    hot.ClearReportDirty();
                    report=hot.ReportVersion;
                    Gather();
                    if(!grid.Volley.IsEmpty || grid.Wounded.ToArray().Any(word=>word!=0))
                        throw new Exception("Reused stale combat rows.");
                    ResolveVolley(null);
                    if(hot.ReportVersion!=report || hot.VitalVersion!=vital+1 || hot.KnowledgeVersion!=knowledge)
                        throw new Exception("An empty volley republished old damage.");
                    CheckWord(hot.OwnerWrites);
                    CheckWord(hot.ReportDirty);
                    Console.WriteLine($"PASS staged combat columns {count} actors, one borrow each, remap, short retry, dirty masks and empty volley");
                }
                finally { impacts?.Release(); engagements?.Release(); EnterPhase(RidgePhase.Idle); }
                WriteEngagementOutcome(writer,packedColumns:true);
            }
            if(meter.Host.Live!=0) throw new Exception("Combat column borrow outlived its owner.");
            writer.Flush();
            return evidence.ToArray();
        }

        // Keep the whole staged volley cooling. Only cooldowns and changed
        // firing cues may dirty actor reports during these combat cuts.
        internal void CheckVolleyCues(bool direct)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol);
            var gun=Find(StageRosterGun(0,0,automatic:true))!;
            var prior=Find(StageRosterGun(1,reach/2))!;
            var rival=Find(StageRosterGun(2,-reach))!;
            foreach(var u in units)
            {
                u.Cooldown=6;
                u.AttackId=u.FiringAt=-1;
                if(u.Kind!=Hull.Patrol) u.Damage=0;
            }
            UseCandidateScans(direct,direct);
            candidates!.Sensors=!direct;
            gun.FiringAt=prior.Id;

            void Cut(int expected)
            {
                var old=units.Select(u=>(u.FiringAt,u.Cooldown)).ToArray();
                EnterPhase(RidgePhase.Combat);
                ulong start=units.Hot.ReportVersion;
                try { RidgeCombat(); }
                finally { EnterPhase(RidgePhase.Idle); }
                if(gun.FiringAt!=expected || units.Count!=old.Length)
                    throw new Exception($"Volley cue expected {expected} got {gun.FiringAt}.");
                int changes=0;
                for(int i=0;i<old.Length;i++)
                {
                    if(units[i].Cooldown!=old[i].Cooldown) ++changes;
                    if(units[i].FiringAt!=old[i].FiringAt) ++changes;
                }
                ulong writes=units.Hot.ReportVersion-start;
                if(writes!=(ulong)changes)
                    throw new Exception($"Redundant firing cue writes={writes} changes={changes} direct={direct}.");
            }

            Cut(prior.Id);
            Cut(prior.Id);
            rival.X=gun.X-reach/3;
            Cut(rival.Id);
            gun.Fire=FirePolicy.Hold;
            Cut(-1);
            gun.FiringAt=prior.Id;
            gun.Damage=0;
            Cut(-1);
            Console.WriteLine($"PASS volley cues direct={direct} retained, challenged, held and disarmed");
        }

        internal void CheckPickReuse()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol);
            var gun=Find(StageRosterGun(0,0,automatic:true))!;
            var near=Find(StageRosterGun(2,reach/2))!;
            var empty=RidgeAdd(0,Hull.Heavy,(gun.MapX-reach,gun.MapY));
            empty.Rounds=0;
            var far=Find(StageRosterGun(3,reach+Scale.Gap(gun.Kind,near.Kind)))!;
            var batch=new Engagements();
            int slot=units.Hot.Rank(gun.Row);
            void Prepare()
            {
                PrepareCandidates(Phase);
                if(!batch.Prepare(this,candidates!,false)) throw new Exception("Missing producer control.");
                int owned=0;
                for(int i=0;i<units.Count;i++)
                {
                    bool producer=(candidates!.Classification(i)&AimClass.PreparedGun)!=0;
                    var actor=units[i];
                    bool surface=actor.Health>0 && !RidgeBody.IsPoint(actor.Kind);
                    if(surface || producer) ++owned;
                    if(batch.UnwrittenPose(i)==(surface || producer))
                        throw new Exception($"Incorrect firing pose ownership at rank {i}.");
                    if(batch.Poisoned(i)==producer || !producer && batch.Selection(i,out _))
                        throw new Exception($"Incorrect pick ownership at rank {i}.");
                }
                if(batch.Gathered!=owned || owned>=units.Count)
                    throw new Exception($"Unexpected pose writes {batch.Gathered}/{owned}/{units.Count}.");
            }
            EnterPhase(RidgePhase.Combat);
            try
            {
                PrepareCandidates(Phase);
                if(!batch.Prepare(this,candidates!,true) || !batch.Selection(slot,out var live) ||
                    units[live.Target]!=near) throw new Exception("Missing live pick before reuse.");
                gun.AttackId=far.Id;
                if(batch.SameOrder(slot,gun)) throw new Exception("A new focus retained a preselected shot.");
                units.Remove(far);
                batch.PoisonPicks();
                Prepare();
                if(batch.Selection(slot,out _) || batch.Selection(units.Count,out _))
                    throw new Exception("A missing target or retired rank exposed a pick.");
                units.Add(far);
                batch.PoisonPicks();
                Prepare();
                if(!batch.Selection(slot,out var miss) || !miss.InRangeAndClear || miss.Empty || miss.Raw<=0 ||
                    miss.Target<0 || units[miss.Target]!=near)
                    throw new Exception("A distant focus left the legal alternate for the ordered writer.");

                CheckFocusFallback(gun,far,near,"distant");
                gun.AttackId=near.Id;
                gun.Cooldown=2;
                batch.PoisonPicks();
                batch.Interruptions=2;
                Prepare();
                if(batch.Interruptions!=0 || !batch.Selection(slot,out var pick) || units[pick.Target]!=near ||
                    pick.Raw!=0 || batch.Selection(units.Hot.Rank(near.Row),out _) ||
                    batch.Selection(units.Hot.Rank(empty.Row),out _))
                    throw new Exception("Retry changed a cooling, held or empty weapon.");

                // A held point can still take a hit. Its stale pose has an
                // invalid surface and a building hull with a different multiplier.
                gun.Cooldown=0;
                batch.PoisonPicks();
                Prepare();
                int raw=VeteranBonus(gun,gun.Damage);
                int expected=Config.Shot(gun.Kind,near.Kind,raw);
                if(expected==Config.Shot(gun.Kind,Hull.Base,raw) ||
                    !batch.Selection(slot,out pick) || units[pick.Target]!=near || pick.Raw!=expected)
                    throw new Exception("A held target inherited a stale surface or damage class.");
            }
            finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
        }

        private sealed partial class CandidateGrid
        {
            internal void ClearObserverMasks() => BeginOwnerMasks(owner);
            internal Action<Unit>? ReadSightRows;
            partial void OpenedSightRows(Unit target) => ReadSightRows?.Invoke(target);
            internal void ForgetHints() => hints.Span.Clear();

            private List<int>? insertedPoints;
            partial void PointCell(int slot) => insertedPoints?.Add(slot);

            // Deliberately stage every hull on cell seams and outside the
            // clamped fringe. Include foundations and dead rows. The former
            // rectangular route is the oracle for every published rank.
            internal void CheckCombatCells(Duel game)
            {
                using var edit=new Scenario.Edit(game);
                game.units.Clear();
                int pitch=defaultPitch,x=RidgeLayout.OriginX-game.layout.Margin,y=game.layout.Top;
                int right=x+2*game.layout.Margin,bottom=game.layout.Bottom;
                void Add(Hull kind,int cx,int cy)
                {
                    int preferred=game.units.Count%game.SeatCount,seat=preferred;
                    while(!RidgeDesigns.Supports(game.sides[seat],kind))
                    {
                        seat=(seat+1)%game.SeatCount;
                        if(seat==preferred) throw new InvalidOperationException($"No combat cell test faction supports {kind}.");
                    }
                    game.units.Add(new Unit(game.AllocateId(seat),seat,kind,cx,cy,game.sides[seat]));
                }
                foreach(Hull kind in Enum.GetValues(typeof(Hull)))
                {
                    Add(kind,x+pitch-1,y+pitch);
                    Add(kind,x+pitch,y+pitch-1);
                    Add(kind,x-pitch,bottom+pitch);
                    Add(kind,right+pitch,y-pitch);
                }
                // Cross word and pool boundaries with distinct cells, then
                // merge another bit into the last partially occupied word.
                for(int i=0;i<=RidgeCandidateKernel.Width;i++)
                    Add(Hull.Patrol,x+i*pitch,y+i*pitch);
                Add(Hull.Worker,right+pitch,bottom+pitch);
                game.candidates=this;
                game.EnterPhase(RidgePhase.Combat);
                try
                {
                    insertedPoints=new List<int>();
                    for(int pass=0;pass<2;pass++)
                    {
                        int count=game.units.Count;
                        if(pass!=0)
                        {
                            for(int i=0;i<count;i+=4)
                            {
                                game.units[i].Health=0;
                                if(i+1<count) game.units[i+1].BuildTicks=1;
                            }
                            game.units.Remove(game.units[1]);
                            Add(Hull.Patrol,x-1,y-1);
                        }
                        insertedPoints.Clear();
                        Build(game,game.Phase);
                        var rectangle=new CandidateGrid(pitch);
                        rectangle.Reset(game,combat:true);
                        var expected=new List<int>();
                        for(int i=0;i<count;i++)
                        {
                            var u=game.units[i];
                            int r=RidgeBody.Bound(u.Kind,game.Scale);
                            if(r==0 && u.Health>0) expected.Add(i);
                            rectangle.Mark(i,Column(u.MapX-r),Row(u.MapY-r),Column(u.MapX+r),Row(u.MapY+r));
                        }
                        rectangle.SealRanges();
                        if(expected.Count==0 || !insertedPoints.SequenceEqual(expected))
                            throw new Exception($"Wrong direct combat cells {insertedPoints.Count}/{expected.Count}.");
                        for(int i=0;i<count;i++)
                        {
                            var probe=game.units[i];
                            var a=Selection();
                            var b=rectangle.Selection();
                            Targets(a,probe.MapX,probe.MapY,0);
                            rectangle.Targets(b,probe.MapX,probe.MapY,0);
                            var actual=new CandidateRows(a,count);
                            var prior=new CandidateRows(b,count);
                            bool own=false;
                            for(int slot=prior.Next();;slot=prior.Next())
                            {
                                if(actual.Next()!=slot) throw new Exception($"Changed combat cell order at {i}.");
                                if(slot<0) break;
                                if(slot==i) own=true;
                            }
                            if(!own) throw new Exception($"Missing combat centre {i}.");
                        }
                        Console.WriteLine($"PASS staged combat cells pitch={Pitch} round={pass} points={expected.Count}/{count} links={used}");
                    }
                }
                finally { insertedPoints=null; game.EnterPhase(RidgePhase.Idle); }
            }
        }

        internal void CheckCombatCells(bool fine)
        {
            var grid=fine ? new CandidateGrid(Scale.Gap(Hull.Worker,Hull.Worker)) : new CandidateGrid();
            grid.CheckCombatCells(this);
        }

        // Stage a previous volley and change only the stated input before
        // the next pursuit. The ordered scan is independent of both grids.
        internal void CheckPursuitOrigins()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            var eye=Find(StageRosterGun(0,0))!;
            var target=Find(StageRosterGun(3,Config.Reach(Hull.Patrol)))!;
            var scout=RidgeAdd(2,Hull.Scout,(eye.MapX-FieldSight(eye),eye.MapY));
            int seat=Array.IndexOf(sides,Side.FarShore);
            var home=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            int gap=Scale.Gap(Hull.Depot,Hull.Depot);
            var depot=RidgeAdd(seat,Hull.Depot,(home.MapX-gap,home.MapY));
            RidgeAdd(seat,Hull.Depot,(home.MapX+gap,home.MapY));
            var grid=candidates??=new CandidateGrid();
            void Cut(string change,Action mutate,bool borrow,bool expected,bool retain=false,
                bool final=true,Unit? changedSensor=null)
            {
                EnterPhase(RidgePhase.Combat);
                grid.Build(this,Phase);
                grid.VolleyOrigins(this);
                // These real observation readers expire firing authority
                // even when the same spatial rows remain in use.
                EnterPhase(RidgePhase.Engineering);
                ObservePassages();
                EnterPhase(RidgePhase.Observation);
                ObserveBuildings();
                if(final)
                {
                    EnterPhase(RidgePhase.FinalObservation);
                    ObserveBuildings();
                }
                if(!grid.CommandOrigins(this))
                    throw new Exception("Observation did not refresh shared eyes.");
                var prior=changedSensor==null ? null : FieldSensor(changedSensor);
                grid.Focus[(eye.Seat,target.Id)]=!expected;
                long rows=grid.OriginRows;
                int comparisons=grid.ShapeComparisons;
                EnterPhase(RidgePhase.Idle);
                Tick++;
                mutate();
                EnterPhase(RidgePhase.Pursuit);
                CandidateGrid? focus=null;
                if(changedSensor!=null && prior==FieldSensor(changedSensor))
                    throw new Exception($"Missing sensor change after {change}.");
                bool exact=RidgeVisible(eye.Seat,target);
                bool seen=FocusVisible(eye.Seat,target,ref focus);
                if(exact!=expected || seen!=exact || focus==null || (focus==grid)!=borrow)
                    throw new Exception($"Pursuit after {change}: expected={expected} ordered={exact} " +
                        $"indexed={seen} borrowed={focus==grid}.");
                if(!borrow) return;
                for(int i=0;i<units.Count;i++)
                {
                    var u=units[i];
                    bool live=u.Health>0 && u.BuildTicks==0 && InPlay(u.Seat);
                    if(grid.LiveObserver(this,u.Seat,i)!=live || live && grid.Origin(this,i).Sensor!=FieldSensor(u))
                        throw new Exception($"Pursuit kept a stale eye at rank {i} after {change}.");
                }
                if(grid.OriginRows-rows!=(retain ? 0 : units.Count) || grid.ShapeComparisons!=comparisons ||
                    !grid.CommandOrigins(this) || grid.PreparePursuitOrigins(this))
                    throw new Exception($"Pursuit origin work after {change}: retained={retain} rows={grid.OriginRows-rows}.");
            }
            try
            {
                Cut("final observation",()=>{},true,true,retain:true);
                // Order and concealment writes invalidate knowledge but do
                // not change a scout's own range. Deployment changes both.
                Cut("work order",()=>scout.State=Work.Move,true,true,retain:true);
                Cut("changed deployment",()=>scout.FieldDeployed=true,true,true,changedSensor:scout);
                Cut("replaced detail",()=>scout.Detail=default,true,true,changedSensor:scout);
                Cut("reversed deployment",()=>{ scout.FieldDeployed=true; scout.Detail=default; },true,true);
                Cut("study",()=>CompleteStudy(scout.Seat,RidgeAdvance.Optics),true,true,changedSensor:scout);
                Cut("depot network",()=>CompleteStudy(seat,RidgeAdvance.Network),true,true,changedSensor:depot);
                Cut("explicit invalidation",InvalidateDerived,true,true);
                Cut("partial observation",()=>{},true,true,final:false);
                Cut("skipped tick",()=>Tick++,true,true);
                Cut("nonlethal hit",()=>eye.Health--,true,true);
                Cut("foundation",()=>depot.BuildTicks=1,true,true);
                Cut("completed foundation",()=>depot.BuildTicks=0,true,true);
                var cold=scout.ArchiveReport();
                cold.Detail.Deployed=true;
                try { scout.RestoreReport(cold); throw new Exception("Cold repair rewrote a live scout."); }
                catch(InvalidOperationException) { }
                if(scout.FieldDeployed) throw new Exception("Failed repair changed live optics.");
                Cut("private audience",()=>grid.BuildSensors(this,eye.Seat),false,true);
                Cut("booked row",()=>grid.Book(this,units.Hot.Rank(eye.Row)),false,true);
                Cut("changed mask",grid.ClearObserverMasks,false,true);
                Cut("lost observer",()=>eye.Health=0,true,false);
                Cut("restored observer",()=>eye.Health=eye.Maximum,true,true);
                Cut("reversed move",()=>{ eye.X++; eye.X--; },false,true);
                Tick=2*Config.WeatherTicks-1;
                target.X=eye.X+FieldSight(eye);
                if(!RidgeVisible(eye.Seat,target)) throw new Exception("Missing pre-night observer.");
                Cut("changed light",()=>{},true,false,changedSensor:eye);
                Cut("replaced owner",()=>
                {
                    units.Remove(eye);
                    units.Add(new Unit(eye.Id,target.Seat,eye.Kind,eye.MapX,eye.MapY,sides[target.Seat]));
                },false,false);
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        // Stage a single order beyond close detection but inside the
        // gun's own ordinary sight. Stop a moving scout on the wooded lip
        // either before pursuit or before the post-travel volley. Keep the
        // ray clear in all cases. The full observer scan is the oracle.
        internal void CheckPointFocus(bool scout,bool hideEarly,Action<Duel,Duel,string,Action> observe)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int edge=Config.EdgeDepth,gap=(Config.CloseDetect+Config.Reach(Hull.Patrol))/2;
            // The generic woodland lane does not test this weapon offset.
            // Keep both actors on the same real flank with a clear shot.
            var kind=scout ? Hull.Scout : Hull.Patrol;
            int depth=edge;
            bool Clear(WoodlandFace face,int distance)
            {
                var tip=face.At(ScreenDistance(kind,distance));
                var eye=face.At(distance+gap);
                return (scout || CurrentPassages.Overhead(tip.X,tip.Y)==RidgeMap.Canopy.Open) &&
                    RidgeOpen(new Unit(0,1,kind,tip.X,tip.Y,sides[1]),tip.X,tip.Y) &&
                    RidgeOpen(new Unit(0,0,Hull.Patrol,eye.X,eye.Y,sides[0]),eye.X,eye.Y) &&
                    CurrentPassages.FireLine(eye.X,eye.Y,tip.X,tip.Y);
            }
            var lane=ScreenFace(0,face=>
            {
                if(scout) return Clear(face,edge);
                // Keep the ordinary point beyond the crown without changing
                // the separation. A wooded point requires the observer scan.
                const int stride=RidgeMap.ReliefPitch/8;
                for(int distance=edge;distance<=edge+2*RidgeMap.ReliefPitch;distance+=stride)
                    if(Clear(face,distance))
                    {
                        depth=distance;
                        return true;
                    }
                return false;
            });
            var target=Find(AtScreen(0,1,kind,depth,0,lane:lane))!;
            var gun=Find(AtScreen(0,0,Hull.Patrol,depth+gap,0,lane:lane))!;
            if(!scout && CurrentPassages.Overhead(target.MapX,target.MapY)!=RidgeMap.Canopy.Open)
                throw new Exception("Ordinary point disclosure control has overhead cover.");
            if(scout) target.State=Work.Move;
            if(!Config.Fog || gap<=Config.CloseDetect || !RidgeVisible(gun.Seat,target) ||
                !FiringLine(gun,target).Within(CurrentPassages,LiveReach(gun)) ||
                !EngagementApply(gun.Seat,new Directive(Maneuver.Attack,gun.Id,target.Id)))
                throw new Exception("Missing visible point order on clear ground.");
            var grid=candidates??=new CandidateGrid();
            if(scout)
            {
                var branch=CaptureCheckpoint().Restore();
                branch.RestoreKnowledge(CaptureKnowledge());
                branch.CheckWarmScout(gun.Id,target.Id,hideEarly,observe);
            }
            var key=(gun.Seat,target.Id);
            if(hideEarly) target.State=Work.Idle;
            try
            {
                EnterPhase(RidgePhase.Pursuit);
                bool visible=RidgeVisible(gun.Seat,target);
                RidgePursuit();
                if(visible==hideEarly || gun.AttackId!=(visible ? target.Id : -1))
                    throw new Exception("A clear pursuit ray overrode concealment.");
                if(!scout && (grid.Focus.ContainsKey(key) || focusOrigins?.Focus.ContainsKey(key)==true))
                    throw new Exception("Repeated point disclosure in pursuit.");
                if(hideEarly) return;

                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                if(scout) target.State=Work.Idle;
                EnterPhase(RidgePhase.Combat);
                visible=RidgeVisible(gun.Seat,target);
                PrepareCandidates(Phase);
                var batch=PrepareEngagements();
                if(visible==scout || batch==null || batch.Directed==null ||
                    !batch.Selection(units.Hot.Rank(gun.Row),out var pick) || !pick.InRangeAndClear ||
                    pick.Target!=units.Hot.Rank(target.Row))
                    throw new Exception("Missing clear, directed point pick.");
                grid.Focus[key]=!visible;
                ResolveVolley(batch);
                if(gun.AttackId!=(visible ? target.Id : -1) || gun.FiringAt!=(visible ? target.Id : -1))
                    throw new Exception("A clear volley ray overrode concealment.");
                if(!scout && (grid.Focus.ContainsKey(key) || focusOrigins?.Focus.ContainsKey(key)==true))
                    throw new Exception("Repeated point disclosure in review.");
            }
            finally
            {
                impacts?.Release(); engagements?.Release(); focusLines?.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        // Private staged witness. The exact same live attack is visible
        // at the prior observation, then hides before or after pursuit.
        private void CheckWarmScout(int id,int enemy,bool early,Action<Duel,Duel,string,Action> observe)
        {
            var gun=Find(id)!;
            var target=Find(enemy)!;
            var shared=candidates??=new CandidateGrid();
            try
            {
                EnterPhase(RidgePhase.FinalObservation);
                ObserveBuildings();
                if(!shared.CommandOrigins(this) || !RidgeVisible(gun.Seat,target) || gun.AttackId!=enemy)
                    throw new Exception("Missing prior visible scout and ordered attack.");
            }
            finally { EnterPhase(RidgePhase.Idle); }
            var state=CaptureCheckpoint();
            var history=CaptureKnowledge();
            var cold=state.Restore();
            var scan=state.Restore();
            var cut=state.Restore();
            cold.RestoreKnowledge(history);
            scan.RestoreKnowledge(history);
            cut.RestoreKnowledge(history);
            scan.UseCandidateScans(true,true);
            scan.candidates!.Sensors=false;
            DuelChecks.CompareScoutCuts(this,cold,scan,gun.Seat,enemy,true);
            var key=(gun.Seat,enemy);
            shared.Focus[key]=early; // stale opposite result on both paths
            long opened=shared.OriginRows;
            void Run(Duel game,string mode)
            {
                var observer=game.Find(id)!;
                var other=game.Find(enemy)!;
                int decisions=0;
                void Boundary(RidgePhase phase)
                {
                    if(phase==RidgePhase.Pursuit && early) other.State=Work.Idle;
                    if(phase==RidgePhase.Travel)
                    {
                        decisions++;
                        bool truth=game.RidgeVisible(observer.Seat,other);
                        if(truth==early || observer.AttackId!=(truth ? enemy : -1))
                            throw new Exception($"Scout pursuit leaked mode={mode} early={early} exact={truth} attack={observer.AttackId}.");
                        if(game==this && (shared.OriginRows!=opened || shared.Focus.ContainsKey(key) ||
                            !ReferenceEquals(game.candidates,shared)))
                            throw new Exception("Warm scout skipped disclosure or rescanned the roster.");
                        if(game==cold && (game.focusOrigins==null || game.focusOrigins.OriginRows<game.units.Count))
                            throw new Exception("Cold restore did not build independent pursuit eyes.");
                    }
                    if(phase==RidgePhase.Combat && !early) other.State=Work.Idle;
                }
                string name=$"point-scout-{(early ? "before-pursuit" : "before-volley")}-{mode}";
                observe(cut,game,name,()=>
                {
                    using var timing=Scenario.TimedGameplay(game,name);
                    game.PhaseChanged+=Boundary;
                    try { game.Step(); }
                    finally { game.PhaseChanged-=Boundary; }
                });
                if(decisions!=1 || observer.AttackId!=-1 || observer.FiringAt!=-1 ||
                    game.RidgeVisible(observer.Seat,other) || other.Health!=other.Maximum)
                    throw new Exception($"Unexpected scout review in {mode}.");
            }
            Run(this,"warm");
            Run(cold,"cold");
            Run(scan,"scan");
            DuelChecks.CompareScoutCuts(this,cold,scan,gun.Seat,enemy,false);
            Console.WriteLine($"PASS private scout early={early} prior=True pursuit={!early} final=False warmWalk=0 coldWalk={cold.focusOrigins!.OriginRows} seats={SeatCount}");
        }

        // Tune sight below weapon range. Stage the sole allied eye in
        // the next slot with its own clear pick on the same target. That
        // pick cannot authorize the heavy after the target moves out of sight.
        internal void CheckPointCap(bool early,bool lethal)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            var gun=RidgeAdd(0,Hull.Heavy,(RidgeLayout.OriginX,layout.MainY));
            int cap=FieldSight(gun);
            var eye=Find(StageRosterGun(1,cap/2))!;
            var target=Find(StageRosterGun(2,early ? cap+1 : cap))!;
            var grid=candidates??=new CandidateGrid();
            int slot=units.Hot.Rank(gun.Row),ally=units.Hot.Rank(eye.Row),rank=units.Hot.Rank(target.Row);
            bool Attack(Unit u) => EngagementApply(u.Seat,new Directive(Maneuver.Attack,u.Id,target.Id,flags:OrderFlags.Direct));
            if(!Config.Fog || cap>=gun.Range || ally!=slot+1 || !CanSeeThrough(gun.Seat,eye.Seat) ||
                !FiringLine(gun,target).Within(CurrentPassages,gun.Range) ||
                GroundSight(gun,target.MapX,target.MapY)==early || !GroundSight(eye,target.MapX,target.MapY) ||
                !RidgeVisible(gun.Seat,target) || !Attack(gun))
                throw new Exception("Missing allied point order at the sight boundary.");
            if(early) eye.Health=0;
            else
            {
                if(!Attack(eye) || !EngagementApply(target.Seat,new Directive(Maneuver.March,target.Id,
                    gun.MapX+gun.Range,gun.MapY,flags:OrderFlags.Direct)))
                    throw new Exception("Missing allied shot or departure order.");
                if(lethal) eye.Pending=eye.Health;
            }
            try
            {
                EnterPhase(RidgePhase.Pursuit);
                if(RidgeVisible(gun.Seat,target)==early) throw new Exception("Wrong pre-travel witness.");
                RidgePursuit();
                var old=focusLines!.Orders.ToArray().Single(o=>o.Slot==slot);
                if(old.Target!=rank || old.Shot is not RidgeShotLine ray || ray.TX!=target.MapX ||
                    gun.AttackId!=(early ? -1 : target.Id))
                    throw new Exception("Pursuit used weapon range beyond the sole observer.");
                if(early) return;

                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                if(target.MapX<=ray.TX || !FiringLine(gun,target).Within(CurrentPassages,gun.Range) ||
                    GroundSight(gun,target.MapX,target.MapY) || !GroundSight(eye,target.MapX,target.MapY) ||
                    !RidgeVisible(gun.Seat,target))
                    throw new Exception("Target did not march beyond personal sight into allied sight.");
                EnterPhase(RidgePhase.Combat);
                PrepareCandidates(Phase);
                var batch=PrepareEngagements();
                if(batch==null || batch.Directed==null || !batch.Selection(slot,out var pick) ||
                    pick.InRangeAndClear || pick.Alternate || pick.Target!=rank || pick.Shot.TX!=target.MapX ||
                    !batch.Selection(ally,out var other) || !other.InRangeAndClear || other.Target!=rank)
                    throw new Exception("Post-travel picks lost their own sight limits.");
                var key=(gun.Seat,target.Id);
                grid.VolleyOrigins(this);
                grid.Focus[key]=lethal;
                ResolveVolley(batch);
                if((eye.Health<=0)!=lethal || target.Health<=0 || gun.FiringAt!=-1 ||
                    RidgeVisible(gun.Seat,target)==lethal || gun.AttackId!=(lethal ? -1 : target.Id) ||
                    !grid.Focus.TryGetValue(key,out bool seen) || seen==lethal)
                    throw new Exception($"Review borrowed stale or allied point sight after travel, lethal={lethal}.");
                Console.WriteLine($"PASS staged point sight cap={cap} moved={target.MapX-gun.MapX} " +
                    $"weapon={gun.Range} allyLost={lethal} visible={seen}");
            }
            finally
            {
                impacts?.Release(); engagements?.Release(); focusLines?.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        // Put the last shooter into a packed hole while its target keeps
        // its roster rank. Stage a casualty and an unfinished tower to keep
        // both kinds of ineligible observer in the target classification.
        internal void CheckFiringSensors()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int x=RidgeLayout.OriginX,y=layout.MainY,cap=Config.Sight(Hull.Heavy);
            var scout=RidgeAdd(1,Hull.Scout,(x+cap/2,y));
            var tower=RidgeAdd(0,Hull.Tower,(x-2*cap,y));
            tower.BuildTicks=1;
            var dead=units.First(u=>u.Kind==Hull.Patrol);
            var target=Find(StageRosterGun(2,cap))!;
            var gun=RidgeAdd(0,Hull.Heavy,(x,y));
            if(!units.Remove(dead)) throw new Exception("Missing packed hole.");
            dead=units.First(u=>u.Kind==Hull.Patrol);
            dead.Health=0;
            int slot=units.Hot.Rank(gun.Row);
            if(slot==gun.Row || cap>=gun.Range || cap!=FieldSight(gun) ||
                !EngagementApply(0,new Directive(Maneuver.Attack,gun.Id,target.Id,flags:OrderFlags.Direct)))
                throw new Exception("Missing remapped gun at its personal sight boundary.");
            var grid=candidates??=new CandidateGrid();
            var plan=engagements??=new Engagements();
            plan.TrackedGun=slot;
            void Refresh(bool sensors,bool clear)
            {
                grid.Sensors=sensors;
                PrepareCandidates(Phase);
                var keys=grid.FiringSensors(this);
                if(keys.Length!=(sensors ? units.Count : 0) ||
                    grid.Classification(units.Hot.Rank(dead.Row))!=AimClass.Dead ||
                    grid.Classification(units.Hot.Rank(tower.Row))!=AimClass.Live)
                    throw new Exception("Combat confused dead, unfinished and eligible sensor rows.");
                for(int i=0;i<keys.Length;i++)
                {
                    var u=units[i];
                    int key=u.Health>0 && u.BuildTicks==0 && InPlay(u.Seat) ? FieldSensor(u).Key : -1;
                    if(keys[i]!=key) throw new Exception($"Stale combat optic at rank {i}.");
                }
                plan.SampledSight=-1;
                if(!plan.Prepare(this,grid,true) || plan.SampledSight!=(sensors ? FieldSight(gun) : (int?)null))
                    throw new Exception("Firing did not consume the certified radius or its exact fallback.");
                if(!plan.Selection(slot,out var pick) || pick.Target!=units.Hot.Rank(target.Row) ||
                    pick.InRangeAndClear!=clear || (AimRows(gun,false,null)==target)!=clear)
                    throw new Exception("Day, night or fallback changed the directed shot.");
            }
            void Expired(string change)
            {
                if(!grid.FiringSensors(this).IsEmpty || plan.Current(this))
                    throw new Exception("Firing retained stale sensors after "+change);
            }
            try
            {
                EnterPhase(RidgePhase.Pursuit);
                RidgePursuit();
                if(focusLines!.Orders.Length!=1 || focusLines.Orders[0].Slot!=slot)
                    throw new Exception("Packed storage displaced a directed order.");
                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                EnterPhase(RidgePhase.Combat);
                Refresh(true,true);
                gun.X++;
                Expired("movement");
                gun.X--;
                Expired("reversal");
                Refresh(true,true);
                Tick=2*Config.WeatherTicks;
                Expired("nightfall");
                if(FieldSight(gun)>=cap) throw new Exception("Night did not shorten sight.");
                Refresh(true,false);
                var before=FieldSensor(scout);
                EnterPhase(RidgePhase.Work);
                EnterPhase(RidgePhase.Research);
                CompleteStudy(scout.Seat,RidgeAdvance.Optics);
                EnterPhase(RidgePhase.FinalObservation);
                EnterPhase(RidgePhase.Combat);
                Expired("optics");
                if(before==FieldSensor(scout)) throw new Exception("Missing upgraded sensor.");
                Refresh(true,false);
                Refresh(false,false);
                Console.WriteLine($"PASS combat sensor reuse day={cap} night={FieldSight(gun)} " +
                    $"upgraded={FieldSight(scout)} and unindexed fallback");
            }
            finally
            {
                grid.Sensors=true; plan.TrackedGun=-1; plan.Release(); focusLines?.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal void CheckScoutFocus()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int edge=Config.EdgeDepth, gap=(Config.CloseDetect+Config.ScanRadius)/2;
            // Check the lateral jammer, scanner and its outward move on
            // the same wooded face before inserting any of the three.
            int lip=ScreenDistance(Hull.Scout,edge), scan=ScreenDistance(Hull.Scout,edge+gap);
            bool Open(int seat,(int X,int Y) p) =>
                RidgeOpen(new Unit(0,seat,Hull.Scout,p.X,p.Y,sides[seat]),p.X,p.Y);
            bool Clear(WoodlandFace face)
            {
                var tip=face.At(lip);
                var near=face.At(scan);
                var far=face.At(scan+Config.ScanRadius);
                return Open(1,tip) && Open(1,face.At(lip,Config.CloseDetect)) &&
                    Open(0,near) && Open(0,far) &&
                    CurrentPassages.FireLine(near.X,near.Y,tip.X,tip.Y) &&
                    RidgeConvoy.Clear(CurrentPassages,Hull.Scout,near.X,near.Y,far.X,far.Y);
            }
            var lane=ScreenFace(0,Clear);
            var target=Find(AtScreen(0,1,Hull.Scout,edge,0,lane:lane))!;
            var signal=Find(AtScreen(0,1,Hull.Scout,edge,Config.CloseDetect,lane:lane))!;
            var eye=Find(AtScreen(0,0,Hull.Scout,edge+gap,0,lane:lane))!;
            void MoveEye(bool away)
            {
                var p=lane.At(away ? scan+Config.ScanRadius : scan);
                eye.X=p.X;
                eye.Y=p.Y;
            }
            var counters=candidates??=new CandidateGrid();
            CandidateGrid? focus=null;
            void Check(bool expected,string change)
            {
                counters.Probes=0;
                bool exact=RidgeVisible(eye.Seat,target);
                int full=counters.Probes;
                counters.Probes=0;
#if CROSSING_SPATIAL_SHADOW
                long prior=referenceProbes;
#endif
                bool seen=FocusVisible(eye.Seat,target,ref focus);
                if(exact!=expected || seen!=exact || focus==null || focus.Focus.Count!=0)
                    throw new InvalidOperationException($"Scout focus after {change}: expected {expected}, " +
                        $"ordered {exact} in {full} probes, indexed {seen} in {counters.Probes}");
#if CROSSING_SPATIAL_SHADOW
                if(SightReference.Active || referenceProbes-prior<full)
                    throw new InvalidOperationException($"Missing independent focus scan after {change}");
#endif
                if(counters.Probes>=full)
                    throw new InvalidOperationException($"Full observer walk after {change} at {full} probes");
            }

            try
            {
                EnterPhase(RidgePhase.Pursuit);
                Check(true,"stationary scan");
                signal.SetJamming(units,true);
                Check(false,"interference");
                target.State=Work.Move;
                Check(true,"leaving cover");
                target.State=Work.Idle;
                Check(false,"stopping in cover");
                signal.SetJamming(units,false);
                Check(true,"signal lost");
                eye.State=Work.Move;
                Check(false,"scanner departure");
                eye.State=Work.Idle;
                Check(true,"scanner return");

                // The next pass must refresh the same slots after travel,
                // damage and even a same-position change of ownership.
                EnterPhase(RidgePhase.Combat);
                counters.Build(this,Phase);
                MoveEye(true);
                focus=counters.ReviewOrigins(this,false);
                if(focus!=null) throw new Exception("Review accepted a moved observer.");
                Check(false,"travel");
                MoveEye(false);
                if(counters.ReviewOrigins(this,false)!=null)
                    throw new Exception("A reversed move restored a stale review cut.");
                counters.Build(this,Phase);
                focus=counters.ReviewOrigins(this,false);
                if(focus!=counters) throw new Exception("Current review rows unavailable.");
                Check(true,"restored position");
                eye.Health=0;
                focus=counters.ReviewOrigins(this,false);
                if(focus!=counters) throw new Exception("Lost stable geometry on observer death.");
                Check(false,"observer death");
                eye.Health=eye.Maximum;
                units.Remove(eye);
                var replacement=new Unit(eye.Id,target.Seat,eye.Kind,eye.MapX,eye.MapY,sides[target.Seat]);
                units.Add(replacement);
                focus=counters.ReviewOrigins(this,false);
                if(focus!=null) throw new Exception("Review accepted a hostile replacement under the same ID.");
                Check(false,"hostile replacement");
                units.Remove(replacement);
                units.Add(eye);
                focus=null;
                Check(true,"friendly restoration");
                if(FocusVisible(target.Seat,target,ref focus))
                    throw new InvalidOperationException("Allowed friendly scout focus");
            }
            finally { counters.Probes=-1; EnterPhase(RidgePhase.Idle); }
            CheckAttackSight(target,eye,signal,MoveEye);
        }

        private void CheckAttackSight(Unit target,Unit eye,Unit signal,Action<bool> moveEye)
        {
            // Settle fixture edits before counting the first cold attack.
            PrepareKnowledge();
            var gun=units.First(u=>u.Seat==eye.Seat && u.Kind==Hull.Patrol);
            var order=new Directive(Maneuver.Attack,gun.Id,target.Id);
            bool Attack() => EngagementApply(gun.Seat,order);
            var grid=new CandidateGrid();
            candidates=grid;
            try
            {
                // The last seat report may belong to the enemy.
                grid.BuildSensors(this,target.Seat);
                grid.Probes=0;
                if(!Attack() || grid.CommandOrigins(this)) throw new InvalidOperationException("Cold attack used a private index");
                int full=grid.Probes;
                for(int i=1;i<CandidateGrid.MinRoster;++i)
                    if(!Attack()) throw new InvalidOperationException("Lost the ordered attack");
                grid.Probes=0;
                if(!Attack() || !grid.CommandOrigins(this)) throw new InvalidOperationException("No shared attack index");
                if(grid.Probes>=full) throw new InvalidOperationException("Repeated attack walked the roster");
                signal.SetJamming(units,true);
                if(Attack()) throw new InvalidOperationException("Kept sight through jamming");
                signal.SetJamming(units,false);
                if(!Attack() || !grid.CommandOrigins(this)) throw new InvalidOperationException("Lost stationary eyes");

                // Change an observer without advancing the clock.
                // A stale slot cannot disclose an actor or suppress a new eye.
                grid.BuildSensors(this,null);
                moveEye(true);
                if(Attack()) throw new InvalidOperationException("Moved eye retained command sight");
                moveEye(false);
                grid.BuildSensors(this,null);
                var rival=new Unit(eye.Id,target.Seat,eye.Kind,eye.MapX,eye.MapY,sides[target.Seat]);
                units.Remove(eye);
                units.Add(rival);
                if(Attack()) throw new InvalidOperationException("Borrowed hostile command sight");
                grid.BuildSensors(this,null);
                units.Remove(rival);
                units.Add(eye);
                if(!Attack()) throw new InvalidOperationException("Missed newly authorized eye");

                EnterPhase(RidgePhase.Intents);
                // The transfer reinserted the eye in roster order. Compare
                // both paths at this exact cut, after writer bookkeeping.
                grid.BuildSensors(this,null);
                grid.Probes=0;
                if(!RidgeVisible(gun.Seat,target)) throw new InvalidOperationException("Missing queued-leg oracle");
                int ordered=grid.Probes;
                grid.Probes=0;
                if(!grid.CommandOrigins(this) ||
                    !Disclosed(gun.Seat,target,new MapSight(grid,grid.Selection()),confirmMiss:true))
                    throw new InvalidOperationException("Missing indexed command control");
                if(grid.Probes>=ordered) throw new InvalidOperationException("Queued-leg controls were indistinguishable");
                grid.Probes=0;
                if(!Execute(gun,order) || grid.Probes!=ordered)
                    throw new InvalidOperationException($"Queued leg borrowed command origins {grid.Probes}/{ordered}");
            }
            finally { grid.Probes=-1; EnterPhase(RidgePhase.Idle); }
        }

        // The approach writer runs synchronously. Observe only this
        // staged pair, keeping counters outside saved match state.
        private sealed class SurfaceCheck
        {
            // Baseline trace in millimetres for the standard patrol on
            // the central span. Review when that fixture or its rules change.
            internal const int Spokes=16;
            internal static readonly int[] Rings={9000,8500,6250,4000,1750};
            internal readonly Unit Gun,Target;
            internal int Samples,Projections;
            internal SurfaceCheck(Unit gun,Unit target) { Gun=gun; Target=target; }
        }
        [ThreadStatic] private static SurfaceCheck? observingSurface;
        partial void ProjectedSurface(Unit gun)
        {
            if(observingSurface is { } check && check.Gun==gun) ++check.Projections;
        }
        partial void SampledSurface(Unit gun,int ring,int x,int y)
        {
            if(observingSurface is not { } check || check.Gun!=gun) return;
            // Point target due east. Derive each expected endpoint in
            // near, clockwise, counterclockwise order without the template.
            int pass=check.Samples/SurfaceCheck.Spokes;
            if(pass>=SurfaceCheck.Rings.Length || ring!=SurfaceCheck.Rings[pass])
                throw new InvalidOperationException($"Unexpected approach ring {pass} at {ring} mm.");
            int slot=check.Samples++%SurfaceCheck.Spokes;
            double angle=Math.PI+(slot%2==0 ? slot/2 : -(slot+1)/2)*Math.PI/(SurfaceCheck.Spokes/2);
            if(x!=check.Target.MapX+Round(ring*Math.Cos(angle)) ||
                y!=check.Target.MapY+Round(ring*Math.Sin(angle)))
                throw new InvalidOperationException("Changed ordered approach position.");
        }

        // Reuse dirty storage for a point, rotated hulls and several
        // bearings. The independent scalar trace recomputes every direction.
        internal void CheckSharedSurface()
        {
            var rays=new (int,int,double,double)[SurfaceCheck.Spokes];
            var reported=new (int,int,double,double)[SurfaceCheck.Spokes];
            int reach=Config.Reach(Hull.Patrol);
            int x=RidgeLayout.OriginX,y=layout.MainY;
            foreach(var kind in new[]{Hull.Heavy,Hull.Tower,Hull.Cutter,Hull.Dock})
            {
                var body=RidgeBody.From(kind,x,y,371,3,-2,sides[0],Scale);
                int sx=x+reach*2,sy=y-reach;
                var near=body.Nearest(sx,sy);
                double bearing=Math.Atan2(sy-near.Y,sx-near.X);
                int probe=RidgeBody.BearingProbe(kind,Scale),extent=probe+reach;
                var ordered=new RidgeSurfaceSearch(sx,sy,body,reach,0,Scale.Wall(Hull.Patrol),probe,rays);
                bool point=kind==Hull.Heavy;
                var known=point ? RidgeSurfaceSearch.Points(Hull.Patrol,sx,sy,x,y,reach,Scale,reported) : default;
                foreach(int ring in SurfaceCheck.Rings)
                for(int slot=0;slot<SurfaceCheck.Spokes;slot++)
                {
                    int step=slot%2==0 ? slot/2 : -(slot+1)/2;
                    double angle=bearing+step*Math.PI/(SurfaceCheck.Spokes/2);
                    double dx=Math.Cos(angle),dy=Math.Sin(angle);
                    var p=slot==0 ? near : body.Nearest(x+Round(extent*dx),y+Round(extent*dy));
                    if(!ordered.Next(out int tx,out int ty) || ordered.Ring!=ring || ordered.Slot!=slot ||
                        ordered.Projected!=(ring==reach) || tx!=p.X+Round(ring*dx) || ty!=p.Y+Round(ring*dy))
                        throw new InvalidOperationException($"Surface projection changed {kind} ring {ring} slot {slot}.");
                    if(point && (!known.Next(out int ax,out int ay) || ax!=tx || ay!=ty))
                        throw new InvalidOperationException("Reported approach diverged from host geometry.");
                }
                if(ordered.Next(out _,out _) || point && known.Next(out _,out _))
                    throw new InvalidOperationException("Extra approach point.");
            }
            try
            {
                RidgeSurfaceSearch.Points(Hull.Patrol,x,y,x,y,reach,Scale,rays.AsSpan(1));
                throw new InvalidOperationException("Short approach span accepted.");
            }
            catch(ArgumentException e) when(e.ParamName=="rays") { }
            try
            {
                RidgeSurfaceSearch.Points(Hull.Cutter,x,y,x,y,reach,Scale,rays);
                throw new InvalidOperationException("Keel treated as a point.");
            }
            catch(ArgumentException e) when(e.ParamName=="gun") { }
        }

        internal void CheckSurfaceSearch(bool scan)
        {
            using var edit=new Scenario.Edit(this);
            // Staged destination claims cover all rings. Their physical
            // owners stay on their own bank. Only the near claim is released.
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol),gap=Scale.Gap(Hull.Patrol,Hull.Patrol);
            var owners=units.Where(u=>u.Kind==Hull.Patrol && u.Seat==0).Take(2*SurfaceCheck.Spokes).ToArray();
            var gun=Find(StageRosterGun(0,-reach-gap))!;
            var target=Find(StageRosterGun(2,0))!;
            StageRosterGun(0,gap);
            for(int i=0;i<owners.Length;i++)
            {
                int radius=i<SurfaceCheck.Spokes ? reach : reach/2;
                double angle=Math.PI+2*Math.PI*(i%SurfaceCheck.Spokes)/SurfaceCheck.Spokes;
                owners[i].TargetX=target.MapX+Round(radius*Math.Cos(angle));
                owners[i].TargetY=target.MapY+Round(radius*Math.Sin(angle));
            }
            UseCandidateScans(scan,scan);
            candidates!.Sensors=!scan;
            if(!EngagementApply(0,new Directive(Maneuver.Attack,gun.Id,target.Id)))
                throw new InvalidOperationException("No legal focus for the approach control.");
            SurfaceCheck Try(bool shared=false)
            {
                var previous=observingSurface;
                var check=observingSurface=new SurfaceCheck(gun,target);
                try
                {
                    EnterPhase(RidgePhase.Pursuit);
                    RidgePursuit();
                    if(shared && !candidates!.CommandOrigins(this))
                        throw new InvalidOperationException("Bookings replaced active pursuit origins.");
                    return check;
                }
                finally { observingSurface=previous; focusLines?.Release(); EnterPhase(RidgePhase.Idle); }
            }
            // Force the first indexed approach to consume the previous
            // combat buckets while all destinations are contested.
            if(!scan)
            {
                EnterPhase(RidgePhase.Combat);
                candidates!.Build(this,Phase);
            }
            var full=Try(shared:!scan);
            if(gun.Path?.Count>0 || full.Samples!=SurfaceCheck.Spokes*SurfaceCheck.Rings.Length ||
                full.Projections!=SurfaceCheck.Spokes || gun.AttackId!=target.Id || gun.PursueAt<=Tick)
                throw new InvalidOperationException($"Contested approach samples={full.Samples} projections={full.Projections}.");
            RidgeStop(owners[0]);
            target.X-=gap/3;
            gun.PursueAt=Tick;
            var retry=Try();
            if(retry.Projections!=1 || retry.Samples!=1 || gun.Path?.Count is not >0 ||
                gun.TargetX!=target.MapX-reach || gun.TargetY!=target.MapY)
                throw new InvalidOperationException("Retry kept a stale destination, claim or target surface.");
            Console.WriteLine($"PASS staged approach scan={scan} samples={full.Samples} projections={full.Projections} retry={retry.Projections}");
        }

        internal void CheckBlockedEngagement()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            // A ray across a corner hits the wood. A farther point on the
            // firer's side stays clear, beyond the previous target's bound.
            int offset=RidgeLayout.Clearance+1, reach=Config.Reach(Hull.Patrol);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<layout.CoverCount;i++)
            for(int sx=-1;sx<=1;sx+=2)
            for(int sy=-1;sy<=1;sy+=2)
            {
                var edge=layout.Cover(bank,i);
                int cx=edge.X+sx*edge.Width, cy=edge.Y+sy*edge.Depth;
                int x=cx+sx*offset,y=cy-sy*2*offset;
                int ox=cx-sx*2*offset,oy=cy+sy*offset,clear=x+sx*reach;
                if(CurrentPassages.Blocked(x,y) || CurrentPassages.Blocked(ox,oy) ||
                    CurrentPassages.Blocked(clear,y) || CurrentPassages.FireLine(x,y,ox,oy) ||
                    !CurrentPassages.FireLine(x,y,clear,y) || RidgeSpan(x,y,ox,oy)>=SquaredReach(reach) ||
                    units.Any(u=>RidgeSpan(x,y,u.MapX,u.MapY)<=SquaredReach(2*reach))) continue;
                int slot=units.Count;
                var gun=RidgeAdd(0,Hull.Patrol,(x,y));
                var old=RidgeAdd(1,Hull.Patrol,(ox,oy));
                var other=RidgeAdd(2,Hull.Patrol,(clear,y));
                if(CoversFrom(gun,old,CombatBody(old),x,y,reach,CurrentPassages) ||
                    !CoversFrom(gun,other,CombatBody(other),x,y,reach,CurrentPassages))
                    throw new InvalidOperationException("Approach accepted a covered corner or rejected the clear lane.");
                gun.FiringAt=old.Id;
                EnterPhase(RidgePhase.Combat);
                var batch=new Engagements();
                try
                {
                    PrepareCandidates(Phase);
                    var index=candidates!;
                    if(!batch.Prepare(this,index,false) || !batch.Selection(slot,out var pick) ||
                        pick.Target<0 || units[pick.Target]!=old || AimRows(gun,false,null)!=other ||
                        RidgeAim(gun,index:slot,prepared:batch)!=other)
                        throw new InvalidOperationException("Blocked prior winner hid a legal shot");
                    CheckFocusFallback(gun,old,other,"blocked");
                    // A distant focus leaves the old blocked gun as the
                    // geometric winner. Reopen the entire arc for the clear
                    // rival at maximum range, outside that prior bound.
                    var far=RidgeAdd(3,Hull.Patrol,(x+sx*(reach+offset),y));
                    gun.AttackId=far.Id;
                    PrepareCandidates(Phase);
                    if(!batch.Prepare(this,candidates!,true) || !batch.Selection(slot,out pick) ||
                        pick.Target<0 || units[pick.Target]!=old || pick.InRangeAndClear ||
                        AimRows(gun,false,null)!=other || RidgeAim(gun,index:slot,prepared:batch)!=other)
                        throw new Exception("A blocked alternate hid a farther clear rival.");
                }
                finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
                CheckSparseBlocked(gun,old,other);
                return;
            }
            throw new InvalidOperationException("No covered corner for the firing control");
        }

        // A deliberately crowded cell contains an entire allied word,
        // a mixed word in the dense case and a hostile partial tail.
        // Check the published ranks before any geometric or policy test.
        internal void CheckHostileWords(bool dense)
        {
            using var edit=new Scenario.Edit(this);
            units.Clear();
            const int width=RidgeCandidateKernel.Width;
            int n=CandidateGrid.MinRoster+1;
            int x=RidgeLayout.OriginX,y=layout.MainY;
            for(int i=0;i<n;i++)
            {
                int seat=i==n-1 || dense && i>width ? 2 : i%2;
                RidgeAdd(seat,Hull.Patrol,(x,y)).Fire=FirePolicy.Free;
            }
            bool Ordered(int seat,ReadOnlySpan<uint> rows)
            {
                var scan=new CandidateRows(rows,n);
                for(int i=0;i<n;i++)
                    if(Hostile(seat,units[i].Seat) && scan.Next()!=i) return false;
                return scan.Next()==-1;
            }
            var grid=new CandidateGrid();
            candidates=grid;
            var batch=new Engagements();
            EnterPhase(RidgePhase.Combat);
            try
            {
                grid.Build(this,Phase);
                var rows=grid.Selection();
                grid.Targets(rows,x,y,0);
                if(Ordered(0,rows)) throw new InvalidOperationException("Accepted unfiltered combat words.");
                grid.Targets(rows,x,y,0,grid.ExcludeNonHostile(2));
                if(Ordered(0,rows)) throw new InvalidOperationException("Accepted another seat's hostile words.");
                int expected=0;
                var work=MeasureAims(false);
                if(!batch.Prepare(this,grid,true)) throw new InvalidOperationException("Missing prepared guns.");
                for(int i=0;i<n;i++)
                {
                    var gun=units[i];
                    int prior=-1;
                    for(int j=0;j<n;j++)
                        if(Hostile(gun.Seat,units[j].Seat) && j/width!=prior)
                        { prior=j/width; ++expected; }
                    var direct=AimRows(gun,false,null);
                    rows.Fill(uint.MaxValue);
                    if(direct==null || AimRows(gun,false,grid,i)!=direct || !Ordered(gun.Seat,rows) ||
                        RidgeAim(gun,index:i,prepared:batch)!=direct)
                        throw new InvalidOperationException($"Filtered combat order changed at {i}.");
                }
                // Every gun queried this single cell once on each path.
                if(work.Links!=2*n*CandidateWords(n) || work.Merged!=2*expected || work.Merged>=work.Links ||
                    (work.Mixed>0)!=dense)
                    throw new InvalidOperationException($"Combat word merges {work.Merged}/{work.Links}, expected {2*expected}.");
                Console.WriteLine($"PASS staged hostile words dense={dense} links={work.Links} merged={work.Merged}");
            }
            finally
            {
                grid.AimStats=null;
                batch.Release();
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal (int Gun,int Target) StageEngagementComparison(bool reference)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol),gap=Scale.Gap(Hull.Heavy,Hull.Patrol);
            int gun=StageInstantGun(0,0,automatic:true);
            int target=StageRosterGun(2,reach/2);
            int distant=StageRosterGun(3,reach+gap);
            int first=StageRosterGun(0,-gap);
            int second=StageRosterGun(0,-2*gap);
            Find(target)!.Health=1;
            Find(gun)!.FiringAt=target;
            UseCandidateScans(reference,reference);
            candidates!.Sensors=!reference;
            foreach(int id in new[]{first,second})
                if(!EngagementApply(0,new Directive(Maneuver.Attack,id,distant)))
                    throw new InvalidOperationException("Staged pursuit lacks a visible target");
            return (gun,target);
        }

        // Test observers belong to the current operation. Even a checkpoint
        // taken inside the callback must contain only simulation state.
        private sealed class EngagementWitness
        {
            internal readonly BinaryWriter Writer;
            internal int Commands;
            internal EngagementWitness(BinaryWriter writer) => Writer=writer;
        }

        private static readonly ConditionalWeakTable<Duel,EngagementWitness> engagementObservers=new();

        internal bool EngagementApply(int seat,Directive order)
        {
            int tick=Tick;
            bool accepted=Apply(seat,order);
            if(engagementObservers.TryGetValue(this,out var observer))
            {
                var writer=observer.Writer;
                writer.Write(tick);
                writer.Write(seat);
                DirectiveCodec.Write(writer,order);
                writer.Write(accepted);
                observer.Commands++;
            }
            return accepted;
        }

        internal void ObserveEngagementCase(Action run,out byte[] evidence,out int commands) =>
            ObserveEngagementCase(writer=>
            {
                run();
                WriteEngagementOutcome(writer);
            },out evidence,out commands);

        internal (byte[] Evidence,int Commands) ObserveEngagementFork(Action run)
        {
            ObserveEngagementCase(writer=>
            {
                run();
                WriteEngagementOutcome(writer);
                WriteEngagementAuthority(writer,SaveState());
                for(int seat=0;seat<SeatCount;seat++) DuelWire.WriteView(writer,View(seat));
            },out var evidence,out int commands);
            return (evidence,commands);
        }

        private void ObserveEngagementCase(Action<BinaryWriter> run,out byte[] evidence,out int commands)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            var observer=new EngagementWitness(writer);
            if(!engagementObservers.TryAdd(this,observer))
                throw new InvalidOperationException("An engagement observation is already open.");
            try { run(writer); }
            finally { engagementObservers.Remove(this); }
            commands=observer.Commands;
            writer.Flush();
            evidence=bytes.ToArray();
        }

        private void WriteEngagementOutcome(BinaryWriter writer,bool packedColumns=false)
        {
            writer.Write(Tick);
            writer.Write((int)Phase);
            writer.Write(Winner);
            writer.Write(units.Count);
            foreach(var unit in units)
            {
                writer.Write(unit.Id);
                writer.Write(unit.Row);
                writer.Write(unit.Seat);
                writer.Write((int)unit.Kind);
                writer.Write(unit.MapX);
                writer.Write(unit.MapY);
                writer.Write(unit.Health);
                writer.Write(unit.Pending);
                writer.Write((int)unit.State);
                writer.Write(unit.AttackId);
                writer.Write(unit.FiringAt);
                writer.Write(unit.TargetX);
                writer.Write(unit.TargetY);
                if(packedColumns)
                {
                    writer.Write(unit.Damage);
                    writer.Write(unit.Cooldown);
                    writer.Write(unit.Maximum);
                    writer.Write((int)unit.Fire);
                }
            }
            for(int seat=0;seat<SeatCount;seat++)
            {
                // The packed-column control deliberately replaces the founding
                // roster. Read the same per-seat events without rebuilding a
                // world report for that synthetic actor layout.
                var events=packedColumns ? RidgeEvents(seat) : View(seat).Events;
                writer.Write(events.Length);
                foreach(var item in events)
                {
                    writer.Write(item.Serial);
                    writer.Write(item.LaunchSerial);
                    writer.Write(item.Tick);
                    writer.Write(item.Source);
                    writer.Write(item.Target);
                    writer.Write(item.Damage);
                    writer.Write(item.Lethal);
                    writer.Write((int)item.Phase);
                    writer.Write((int)item.Outcome);
                }
            }
        }

        private void WriteEngagementAuthority(BinaryWriter writer,byte[] state)
        {
            writer.Write(state.Length);
            writer.Write(state);
            var mark=new MatchMark(Tick,0,Convert.FromHexString(ScenarioFiles.Hash(state)),null);
            var knowledge=MatchKnowledge.Window(this,mark);
            writer.Write(knowledge.WindowBytes);
            knowledge.WriteWindow(writer);
        }
    }

    internal static class EngagementChecks
    {
        internal static void Run() => Checks.RunFamilies("ENGAGEMENT");
        internal static IEnumerable<Checks.Family> Families() => DuelChecks.EngagementFamilies();
    }

    public static partial class DuelChecks
    {
        // Exercise the real parallel dispatch. A persistent failure belongs
        // to the serial caller. A fatal cause anywhere in the worker group
        // must propagate without starting another preparation.
        private static void RejectPreparation(Action<Action<int>> run,bool fatal)
        {
            int attempts=0, writer=Environment.CurrentManagedThreadId;
            var persistent=new InvalidOperationException("persistent preparation fault");
            var exhausted=new OutOfMemoryException("injected fatal preparation fault");
            bool propagated=false;
            try
            {
                run(i=>
                {
                    if(i!=0) return;
                    int attempt=Interlocked.Increment(ref attempts);
                    if(fatal) throw new AggregateException(persistent,new AggregateException(exhausted));
                    if(attempt==2 && Environment.CurrentManagedThreadId!=writer)
                        throw new Exception("Retry escaped the writer");
                    throw persistent;
                });
            }
            catch(AggregateException e) when(fatal && e.Flatten().InnerExceptions.Contains(exhausted))
            { propagated=true; }
            catch(InvalidOperationException e) when(!fatal && ReferenceEquals(e,persistent))
            { propagated=true; }
            Require(propagated && attempts==(fatal ? 1 : 2),$"Improper retry count {attempts}, fatal={fatal}");
        }

        private const string OrderBatchesRecipe="engagement-order-batches";
        private const string OrderBatchesPursuitRecipe="engagement-order-batches-pursuit";
        private const int OrderBatchSeats=RidgeCapacity.Participants;
        private const int OrderBatchMobiles=2*RidgeCandidateKernel.Width*OrderBatchSeats;
        internal sealed record OrderBatchesInputs(int Start,int End,int OpeningApplied,int Entries,
            ulong Survey,string FinalFingerprint);
        internal sealed record OrderBatchesPursuitInputs(int Seed,int Tick,int Applied,ulong Survey,
            string SourceSha256,string StateFingerprint,string KnowledgeSha256);

        internal static (Duel Game,OrderBatchesInputs Inputs) AuthorOrderBatches()
        {
            int capacity=RidgeWatchWorkload.RequiredCapacity(OrderBatchMobiles,OrderBatchSeats,shares:null);
            var rules=Preset((GridField("capacity"),capacity));
            const int seed=ScenarioRules.DefaultSeed;
            if(!RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var map))
                throw new InvalidOperationException("No integrated order-batch survey.");
            Require(map.SourceSeed is int accepted && map.SameSurvey(RidgeMap.Generate(accepted,false,rules.CoverCount)),
                $"Order-batch opening lost its generated survey {map.Code}.");
            var roster=new RidgeRoster(MatchFixtures.People(OrderBatchSeats,computers:true));
            var survey=Scenario.Situation.Proposals(map.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,rules));
            game.OpenAudience();
            game.WatchTick();
            long openingDamage=game.WatchDamage;
            game.StageWatchRoster(OrderBatchMobiles,crossfire:true);
            game.CheckWatchOpening(OrderBatchMobiles);
            var recording=Scenario.Record(game,watch:true);
            for(int i=0;i<CrossfireTicks && game.Winner<0;i++) game.WatchTick();
            var source=recording.Capture();
            Require(game.WatchDamage>openingDamage,"Order batch crossfire did not deal damage");
            VerifyOrderBatchesHistory(game,source);
            int applied=source.Position(source.StartTick);
            Console.WriteLine($"Order batch journal start={source.StartTick} end={source.EndTick} opening={applied} entries={source.InputCount}");
            return (game,new OrderBatchesInputs(source.StartTick,source.EndTick,applied,source.InputCount,
                game.CheckpointTerrain.SurveyStamp,source.FinalFingerprint));
        }

        internal static bool AtOrderBatchesCut(Duel game,OrderBatchesInputs inputs) =>
            game.StagedSource && game.CanWatch && game.SeatCount==OrderBatchSeats &&
            Enumerable.Range(0,game.SeatCount).All(i=>game.Participants[i].Controller==RidgeController.Computer) &&
            game.AllActiveSeatsReady && game.Tick==inputs.End && inputs.Start==1 &&
            inputs.End-inputs.Start==CrossfireTicks && inputs.OpeningApplied>0 && inputs.OpeningApplied<=inputs.Entries &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && game.WatchDamage>0 &&
            Convert.ToHexString(MatchRecording.Fingerprint(game))==inputs.FinalFingerprint;

        internal static void VerifyOrderBatchesHistory(Duel game,RecordedMatch source)
        {
            if(!game.CanWatch || !source.StagedAtStart || source.StartTick!=1 ||
                source.EndTick-source.StartTick!=CrossfireTicks || source.Position(source.StartTick,true)!=0 ||
                source.Position(source.StartTick)<=0 || !source.Inputs.All(i=>
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision))
                throw new InvalidDataException("Order batch journal lost the staged opening or controller-only crossfire.");
        }

        internal static (Duel Game,OrderBatchesPursuitInputs Inputs) AuthorOrderBatchesPursuit()
        {
            var (source,bytes,terrain)=Scenario.Situation.ReadHostInput(OrderBatchesRecipe);
            int tick=source.StartTick,applied=source.Position(tick);
            Require(source.Seed is int && tick==1 && applied>0 && applied==source.InputCount,
                "Pursuit requires the complete opening orders before the first live step");
            var cursor=source.Timeline.Open(source.Timeline.At(tick,applied),terrain.DepositGround());
            var game=cursor.VerifiedGame;
            Require(game.Tick==tick && cursor.Applied==applied,"Wrong pursuit pre-step cursor");
            var fingerprint=MatchRecording.Fingerprint(game);
            return (game,new OrderBatchesPursuitInputs(source.Seed!.Value,tick,applied,
                game.CheckpointTerrain.SurveyStamp,ScenarioFiles.Hash(bytes),Convert.ToHexString(fingerprint),
                OrderBatchKnowledge(game,fingerprint)));
        }

        private static string OrderBatchKnowledge(Duel game,byte[] fingerprint)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            var mark=new MatchMark(game.Tick,0,fingerprint,null);
            MatchKnowledge.Window(game,mark).WriteWindow(writer);
            writer.Flush();
            return ScenarioFiles.Hash(bytes.ToArray());
        }

        internal static bool AtOrderBatchesPursuitCut(Duel game,OrderBatchesPursuitInputs inputs)
        {
            if(game.Tick!=1 || game.Tick!=inputs.Tick || inputs.Applied<=0 || game.SourceSeed!=inputs.Seed ||
                !game.StagedSource || !game.CanWatch || !game.AllActiveSeatsReady ||
                game.SeatCount!=OrderBatchSeats || game.ActorMembership.Field!=OrderBatchMobiles+OrderBatchSeats ||
                game.CheckpointTerrain.SurveyStamp!=inputs.Survey) return false;
            string source=Path.Combine("Tests","Fixtures","Situations",OrderBatchesRecipe);
            if(ScenarioFiles.Hash(ScenarioFiles.Read(Path.Combine(source,"original.rcm")))!=inputs.SourceSha256) return false;
            var opening=JsonSerializer.Deserialize<OrderBatchesInputs>(
                ScenarioFiles.Read(Path.Combine(source,"inputs.json"),1<<20));
            if(opening==null || opening.Start!=inputs.Tick || opening.OpeningApplied!=inputs.Applied ||
                opening.Entries!=inputs.Applied || opening.Survey!=inputs.Survey) return false;
            var fingerprint=MatchRecording.Fingerprint(game);
            return Convert.ToHexString(fingerprint)==inputs.StateFingerprint &&
                OrderBatchKnowledge(game,fingerprint)==inputs.KnowledgeSha256;
        }

        private sealed class OrderBatchCut
        {
            internal readonly bool Directed;
            private readonly string recipe;
            private readonly object inputs;
            private readonly Duel.RecordingCheckpoint world;
            private readonly Duel.KnowledgeSnapshot knowledge;

            internal OrderBatchCut(bool directed)
            {
                Directed=directed;
                if(directed)
                {
                    recipe=OrderBatchesPursuitRecipe;
                    var (game,preStep)=Scenario.Situation.Load<OrderBatchesPursuitInputs>(recipe,
                        startGameplay:false,compareRecording:false);
                    // Bind both recordings to this case. The travel probe verifies the
                    // full journal. Here compare the private views and knowledge at its
                    // exact post-order cursor against the independently saved pre-step.
                    var journalInputs=JsonSerializer.Deserialize<OrderBatchesInputs>(ScenarioFiles.Read(
                        Path.Combine("Tests","Fixtures","Situations",OrderBatchesRecipe,"inputs.json"),1<<20))
                        ?? throw new InvalidDataException("Missing order-batch opening");
                    Scenario.Situation.CompareDirect(OrderBatchesRecipe,journalInputs,game,"post-order",()=>
                    {
                        Require(journalInputs.Start==game.Tick && journalInputs.Entries==preStep.Applied &&
                            journalInputs.OpeningApplied==preStep.Applied && journalInputs.Survey==game.CheckpointTerrain.SurveyStamp,
                            "Pursuit does not follow the verified order-batch opening");
                        return (Convert.FromHexString(preStep.SourceSha256),0);
                    },validEndReport:true);
                    inputs=preStep;
                    world=game.CaptureCheckpoint();
                    knowledge=game.CaptureKnowledge();
                    Console.WriteLine($"Order batches restored pursuit at tick {preStep.Tick} after {preStep.Applied} inputs");
                    return;
                }
                recipe=OrderBatchesRecipe;
                var (root,history)=Scenario.Situation.Load<OrderBatchesInputs>(recipe,
                    startGameplay:false,compareRecording:false);
                Console.WriteLine($"Order batches loaded verified journal at tick {root.Tick}");
                inputs=history;
                var source=root.Recording!.Capture();
                VerifyOrderBatchesHistory(root,source);
                Require(source.InputCount==history.Entries && source.Position(source.StartTick)==history.OpeningApplied &&
                    source.FinalFingerprint==history.FinalFingerprint,"Changed order-batch journal cursor");
                var ground=root.CheckpointTerrain.DepositGround();
                CheckCrossfire(source,ground);
                Console.WriteLine("Order batches verified the full crossfire");
                var opening=source.Timeline.Open(source.Timeline.At(history.Start,0),ground);
                Require(opening.Tick==history.Start && opening.Applied==0,"Wrong order-batch travel fork");
                world=opening.VerifiedGame.CaptureCheckpoint();
                knowledge=opening.VerifiedGame.CaptureKnowledge();
                Console.WriteLine($"Order batches restored travel at tick {history.Start} before any inputs");
            }

            internal Duel Fork()
            {
                var game=world.Restore();
                game.RestoreKnowledge(knowledge);
                return game;
            }

            internal void Compare(Duel game,string mode,Func<(byte[] Evidence,int Commands)> run) =>
                Scenario.Situation.CompareDirect(recipe,inputs,game,mode,run,validEndReport:true);

            internal void Observe(Duel game,string mode,Action run) =>
                Compare(game,mode,()=>
                {
                    // These probes call ordered phases directly. They issue no
                    // commands. Compare already checks the actual authority,
                    // legal knowledge and every private report at both ends.
                    run();
                    return (BitConverter.GetBytes(game.Tick),0);
                });
        }

        private static void OrderBatchesTravel()
        {
            var cut=new OrderBatchCut(false);
            CheckOrderBatchInspection(cut);
            Console.WriteLine("Order batches travel inspection verified");
            CheckOrderBatchRetry(cut);
            Console.WriteLine("Order batches travel rejection and retry verified");
            CheckOrderBatchStep(cut);
            Console.WriteLine("PASS Active march replacement, fault recovery, reversed blocks and private reports");
        }

        private static void OrderBatchesGrowth()
        {
            var cut=new OrderBatchCut(true);
            var growth=cut.Fork();
            growth.CheckFocusGrowth(run=>cut.Compare(growth,"pursuit-growth",run));
            Console.WriteLine("PASS Pursuit growth preserved ordered rays and released its storage");
        }

        private static void OrderBatchesPursuitInspection()
        {
            CheckOrderBatchInspection(new OrderBatchCut(true));
            Console.WriteLine("PASS Pursuit inspection rejected expired and displaced rays");
        }

        private static void OrderBatchesPursuitRetry()
        {
            CheckOrderBatchRetry(new OrderBatchCut(true));
            Console.WriteLine("PASS Pursuit faults preserved authority and the reversed retry matched the ordered scan");
        }

        private static void OrderBatchesPursuitStep()
        {
            CheckOrderBatchStep(new OrderBatchCut(true));
            Console.WriteLine("PASS Pursuit handoff, joined combat and all private seat reports");
        }

        private static void CheckOrderBatchInspection(OrderBatchCut cut)
        {
            var game=cut.Fork();
            cut.Observe(game,"inspect",()=>
            {
                int candidates=cut.Directed ? game.InspectPreparedPursuit() : game.CheckOrderBatch(false,_=>{},inspect:true);
                Scenario.ObserveOutcome("order-inspection",new
                {
                    Pursuit=cut.Directed, Candidates=candidates, Phase=game.Phase.ToString()
                });
            });
        }

        private static void CheckOrderBatchRetry(OrderBatchCut cut)
        {
            var game=cut.Fork();
            var reference=cut.Fork();
            reference.UseCandidateScans(true,true);
            cut.Observe(reference,"ordered-scan",()=>cut.Observe(game,"injected-faults",()=>
            {
                var snapshot=game.SaveState();
                int unchanged=0;
                foreach(bool fatal in new[]{false,true})
                {
                    RejectPreparation(fault=>game.CheckOrderBatch(cut.Directed,fault),fatal);
                    Require(snapshot.SequenceEqual(game.SaveState()),"Rejected proposal changed authority.");
                    unchanged++;
                }
                int writes=0;
                using(RidgePreparation.Control(Environment.ProcessorCount,reverse:true))
                    game.CheckOrderBatch(cut.Directed,block=>
                    {
                        if(block==0 && Interlocked.Increment(ref writes)==1)
                            throw new InvalidOperationException("Recover a partially written order block.");
                    },inspect:cut.Directed);
                reference.CheckOrderBatch(cut.Directed,_=>{});
                bool equal=game.SaveState().SequenceEqual(reference.SaveState());
                Require(writes==2 && equal,
                    "Retry changed rotating movement or pursuit.");
                Scenario.ObserveOutcome("order-retry",new
                {
                    Pursuit=cut.Directed, UnchangedFaults=unchanged, Writes=writes, MatchesScan=equal
                });
            }));
        }

        private static void CheckOrderBatchStep(OrderBatchCut cut)
        {
            var single=cut.Fork();
            var parallel=cut.Fork();
            var reference=cut.Fork();
            reference.UseCandidateScans(true,true);
            var storage=new Duel.GridAllocator();
            int openingTick=single.Tick, reports=0;
            using(var lease=parallel.OwnActorColumns(storage))
            {
                cut.Observe(single,"single-step",()=>
                {
                    using var timing=Scenario.TimedGameplay(single,"single-step");
                    using var preparation=RidgePreparation.Control(1);
                    if(cut.Directed) single.CheckVolleyLease();
                    else single.Step();
                });
                cut.Observe(parallel,"parallel-step",()=>
                {
                    using var timing=Scenario.TimedGameplay(parallel,"parallel-step");
                    using var preparation=RidgePreparation.Control(Environment.ProcessorCount,reverse:true);
                    parallel.Step();
                });
                cut.Observe(reference,"reference-step",()=>
                {
                    using var timing=Scenario.TimedGameplay(reference,"reference-step");
                    reference.Step();
                });
                var expected=reference.SaveState();
                bool singleMatches=single.SaveState().SequenceEqual(expected);
                bool parallelMatches=parallel.SaveState().SequenceEqual(expected);
                Require(singleMatches && parallelMatches,
                    "Joined movement, focus, damage or casualty order changed.");
                for(int seat=0;seat<OrderBatchSeats;seat++)
                {
                    Require(SeatPacket(parallel.View(seat)).SequenceEqual(SeatPacket(reference.View(seat))),
                        $"Ordered hit disclosure changed for {seat}");
                    reports++;
                }
            }
            Require(storage.Live==0,"Order preparation retained native columns.");
            Scenario.ObserveOutcome("order-step",new
            {
                Pursuit=cut.Directed, OpeningTick=openingTick, SingleTick=single.Tick, ParallelTick=parallel.Tick,
                ReferenceTick=reference.Tick, Reports=reports, LiveStorage=storage.Live
            });
        }

        private static void PendingVolleys()
        {
            var starts=new EngagementStarts();
            foreach(bool lethal in new[]{true,false})
            {
                var game=starts.Fork("pending");
                starts.Observe("pending",game,$"pending-indexed-{lethal}",()=>
                {
                    int producer=Own(game,0,Hull.Base).Id;
                    using(Scenario.TimedGameplay(game,$"pending-order-{lethal}"))
                        Require(game.EngagementApply(0,new Directive(Maneuver.Train,producer,(int)Hull.Patrol)),
                            "Missing paid pending volley");
                    int passenger=game.StageAuthorityLoss(producer,lethal);
                    int carrier=game.StagePendingReserve(passenger);
                    var direct=game.CaptureCheckpoint().Restore();
                    starts.Observe("pending",direct,$"pending-scan-{lethal}",
                        ()=>direct.CheckPendingVolley(producer,carrier,passenger,lethal,false),validEndReport:true);
                    game.CheckPendingVolley(producer,carrier,passenger,lethal,true);
                    Require(direct.SaveState().SequenceEqual(game.SaveState()),"Prior damage changed indexed authority.");
                    for(int seat=0;seat<game.SeatCount;seat++)
                        Require(SeatPacket(direct.View(seat)).SequenceEqual(SeatPacket(game.View(seat))),
                            $"Prior damage changed private observations for seat {seat}.");
                    Console.WriteLine($"PASS staged prior damage lethal={lethal} direct and indexed deployment, crew and power");
                },validEndReport:true);
            }
        }

        internal static void CompareScoutCuts(Duel warm,Duel cold,Duel scan,int viewer,int target,bool expected)
        {
            var state=scan.SaveState();
            Require(warm.SaveState().SequenceEqual(state) && cold.SaveState().SequenceEqual(state),"Scout authority changed.");
            for(int seat=0;seat<scan.SeatCount;seat++)
            {
                var truth=scan.View(seat);
                if(seat==viewer) Require(truth.Units.Any(u=>u.Id==target)==expected,"Direct scout exposure disagrees.");
                foreach(var game in new[]{warm,cold})
                {
                    var view=game.View(seat);
                    Require(SeatPacket(view).SequenceEqual(SeatPacket(truth)) &&
                        view.Exploration!.SameCoverage(truth.Exploration),$"Scout seat {seat} disclosure differs.");
                }
            }
        }

        // Staged positions, real attack, pursuit and volley. One visible wall
        // beyond ordinary sight used to leave automatic fire idle. An explicit
        // attack moved the gun before firing, hiding the same range error.
        private static void CheckElevatedVolley()
        {
            var starts=new EngagementStarts();
            var survey=starts.Fork("elevated-standard");
            int radius=survey.Config.Sight(Hull.Heavy),gap=radius+1;
            var map=survey.CheckpointTerrain;
            var lot=ElevatedWall();
            var wall=lot.ToWorld(-lot.LocalHalfX,0);
            var stand=lot.ToWorld(-lot.LocalHalfX-gap,0);
            var slope=Cliff();

            RidgeSite ElevatedWall()
            {
                const int step=RidgeMap.ReliefPitch;
                for(int x=RidgeLayout.OriginX+30000;x<=RidgeLayout.OriginX+map.LandMargin;x+=step)
                for(int y=RidgeLayout.MinY+12000;y<=RidgeLayout.MaxY-12000;y+=step)
                {
                    var basis=new RidgeSite(0,1,Hull.Base,x,y,scale:map.Scale);
                    var edge=basis.ToWorld(-basis.LocalHalfX,0);
                    var from=basis.ToWorld(-basis.LocalHalfX-gap,0);
                    var approach=basis.ToWorld(-basis.LocalHalfX-2000,0);
                    if(RidgeTactics.Elevated(survey.Config,map,from.X,from.Y,edge.X,edge.Y,radius)<gap ||
                        !map.Fits(basis) || !survey.OpenProjectStand(Hull.Heavy,from.X,from.Y) ||
                        !map.Clear(from.X,from.Y,approach.X,approach.Y) ||
                        !map.FireLine(from.X,from.Y,edge.X,edge.Y)) continue;
                    return basis;
                }
                throw new InvalidOperationException($"No legal raised Heavy stand and visible downhill base face on {map.Code}.");
            }
            ((int X,int Y) High,(int X,int Y) Low) Cliff()
            {
                // Find real stations on opposite sides of a traversal wall.
                // The shot must clear terrain, independent of the movement test.
                const int pitch=RidgeMap.ReliefPitch;
                foreach(var bank in map.CliffWalls)
                for(int x=bank.L+pitch/2;x<bank.R;x+=pitch)
                for(int axis=0;axis<2;axis++)
                {
                    bool vertical=axis!=0;
                    int y=bank.T+pitch/2;
                    (int X,int Y) high=vertical ? (x,y-gap/2) : (x-gap/2,y);
                    (int X,int Y) low=vertical ? (x,high.Y+gap) : (high.X+gap,y);
                    if(Math.Max(Math.Abs(high.X-RidgeLayout.OriginX),Math.Abs(low.X-RidgeLayout.OriginX))>=map.LandMargin ||
                        high.Y<=map.ShelfTop || low.Y>=map.Bottom) continue;
                    if(map.Grade(high.X,high.Y)<map.Grade(low.X,low.Y)) (high,low)=(low,high);
                    if(map.Grade(high.X,high.Y)-map.Grade(low.X,low.Y)<RidgeLayout.FirstRise ||
                        !RidgeConvoy.Fits(map,Hull.Heavy,high.X,high.Y) || !RidgeConvoy.Fits(map,Hull.Patrol,low.X,low.Y) ||
                        map.SupportsTravel(Hull.Heavy,high.X,high.Y,low.X,low.Y) ||
                        !map.FireLine(high.X,high.Y,low.X,low.Y)) continue;
                    return (high,low);
                }
                throw new Exception("No clear downhill shot across a traversal wall.");
            }

            void Fire(Duel game,bool cliff,bool directed,bool indexed,bool allowed)
            {
                var from=cliff ? slope.High : stand;
                var to=cliff ? slope.Low : wall;
                int target=game.StageScaleActor(1,cliff ? Hull.Patrol : Hull.Base,cliff ? to : (lot.X,lot.Y),hold:true);
                int gun=game.StageScaleActor(0,Hull.Heavy,from,hold:directed);
                game.StageSensorReserve();
                game.UseCandidateScans(!indexed,!indexed);
                Require(game.View(0).ReportedContact(target)!=null,
                    $"Downhill target #{target} undisclosed before volley cliff={cliff} ordered={directed}; " +
                    $"from {from}, aim {to}, sight {radius}/{RidgeTactics.Elevated(game.Config,map,from.X,from.Y,to.X,to.Y,radius)}");
                bool prepared;
                using(Scenario.TimedGameplay(game,$"elevated-{cliff}-{directed}-{indexed}-{allowed}"))
                {
                    if(directed)
                    {
                        game.Step();
                        Require(game.EngagementApply(0,new Directive(Maneuver.Attack,gun,target)),"Visible downhill order rejected");
                    }
                    prepared=game.StepMeasuredVolley();
                }
                var view=game.View(0);
                var source=Actor(game,0,gun);
                var enemy=view.ReportedContact(target) ?? throw new InvalidOperationException(
                    $"Downhill target #{target} undisclosed after volley cliff={cliff} ordered={directed}; from {from}, aim {to}");
                var line=RidgeTargeting.Shot(view,source,enemy);
                var hits=view.Events.Where(e=>e.Source==gun && e.Target==target && e.Tick==view.Tick).ToArray();
                int height=RidgeTactics.Elevated(view.Config,view.Layout,from.X,from.Y,to.X,to.Y,radius);
                Require(prepared==indexed && (source.X,source.Y)==from && (line.TX,line.TY)==to &&
                    source.Reach==radius && height>=gap && line.InReach==allowed &&
                    Duel.PredictVolley(view,source,enemy)==allowed &&
                    (view.Config.Range(Hull.Heavy)>=gap)==allowed && hits.Length==(allowed ? 1 : 0) &&
                    (!allowed || hits[0].Damage>0 && hits[0].Phase==RidgeEventPhase.Instant &&
                        source.FiringAt==target),"Wrong downhill position, prediction, reach or volley");
                Console.WriteLine($"PASS Perch cliff={cliff} ordered={directed} prepared={prepared} " +
                    $"range={view.Config.Range(Hull.Heavy)} sight={radius}/{height} gap={gap} hits={hits.Length}");
            }
            // A tower can see a scout's report beyond its own pivot. A
            // weapon on the rim still needs its personal downhill radius.
            void Tower(Duel game,bool bonus)
            {
                var site=TowerLot();
                var victim=site.ToWorld(-site.LocalHalfX-gap,0);
                var spotter=site.ToWorld(-site.LocalHalfX-gap/2,0);
                int unit=game.StageScaleActor(0,Hull.Tower,(site.X,site.Y),hold:true);
                game.StageScaleActor(0,Hull.Scout,spotter);
                int target=game.StageScaleActor(1,Hull.Patrol,victim,hold:true);
                var view=game.View(0);
                var source=view.Units.Single(c=>c.Id==unit);
                var enemy=view.Units.Single(c=>c.Id==target);
                Duel.CheckAlertReport(view);
                using(Scenario.TimedGameplay(game,$"tower-{bonus}"))
                {
                    Require(RidgeTargeting.Shot(view,source,enemy).InReach==bonus &&
                        RidgeTargeting.CanAttack(view,source,enemy)==bonus &&
                        game.EngagementApply(0,new Directive(Maneuver.Attack,unit,target))==bonus,
                        "Tower pursuit, prediction or acceptance borrowed the scout's sight");
                    game.Step();
                }
                Require(game.View(0).Events.Any(e=>e.Source==unit && e.Target==target && e.Damage>0)==bonus,
                    "Tower damage disagreed with its accepted shot");
                Console.WriteLine($"PASS Perch tower bonus={bonus} reach={source.Reach} gap={gap}");
            }
            RidgeSite TowerLot()
            {
                int step=RidgeMap.ReliefPitch;
                for(int x=RidgeLayout.OriginX+RidgeLayout.Bank;x<RidgeLayout.OriginX+map.LandMargin;x+=step)
                for(int y=map.ShelfTop+step;y<map.Bottom;y+=step)
                {
                    var site=new RidgeSite(0,0,Hull.Tower,x,y,scale:map.Scale);
                    int edge=x-site.LocalHalfX,tx=edge-gap;
                    if(map.Grade(x,y)<=map.Grade(tx,y) || !map.Fits(site) ||
                        !RidgeConvoy.Fits(map,Hull.Patrol,tx,y) || !map.FireLine(edge,y,tx,y) ||
                        !RidgeConvoy.Fits(map,Hull.Scout,edge-gap/2,y)) continue;
                    return site;
                }
                throw new Exception("No downhill tower with a disclosed patrol.");
            }
            starts.Run("elevated-standard","tower-raised",game=>Tower(game,true),validEndReport:true);
            starts.Run("elevated-flat","tower-flat",game=>Tower(game,false),validEndReport:true);
            starts.Observe("elevated-standard",survey,"wall-auto",()=>Fire(survey,false,false,false,true),validEndReport:true);
            starts.Run("elevated-standard","wall-directed",game=>Fire(game,false,true,true,true),validEndReport:true);
            starts.Run("elevated-standard","cliff-auto",game=>Fire(game,true,false,true,true),validEndReport:true);
            starts.Run("elevated-standard","cliff-directed",game=>Fire(game,true,true,false,true),validEndReport:true);
            starts.Run("elevated-short","short-weapon",game=>Fire(game,false,false,true,false),validEndReport:true);
        }

        internal sealed record EngagementStartInputs(string Kind,int Tick,int? Seed,string Rules,int Actors);

        private static RidgeConfig EngagementOpeningRules(string kind)
        {
            if(kind=="point")
            {
                int field=GridField("sightPercent");
                Require(MatchFixtures.Rules(4).TrySet(field,RidgeConfig.Setting(field).Min,out var tuned),
                    "Rejected point sight preset");
                return tuned;
            }
            if(kind=="scout") return CapacityRules(("fog",1));
            if(kind=="pending") return RidgeConfig.Standard;
            if(kind is "roster" or "allied") return MatchFixtures.Rules(4);
            var rules=Preset((GridField("sightPercent"),50));
            if(kind=="elevated-standard") return rules;
            if(kind=="elevated-short" && rules.TrySet(GridField("Heavy.rangeMm"),rules.Sight(Hull.Heavy),out var shortGun))
                return shortGun;
            if(kind=="elevated-flat" && rules.TrySet(GridField("highSight"),0,out var flat)) return flat;
            throw new ArgumentException($"Unknown or invalid engagement opening {kind}.",nameof(kind));
        }

        internal static (Duel Game,EngagementStartInputs Inputs) AuthorEngagementStart(string kind)
        {
            var rules=EngagementOpeningRules(kind);
            bool roster=kind is "roster" or "point" or "allied";
            bool elevated=kind.StartsWith("elevated-",StringComparison.Ordinal);
            var survey=Scenario.Situation.Proposals(kind=="scout" ? RidgeMap.Generate(68231) : RidgeMap.Reference);
            Duel game;
            if(roster)
            {
                bool allies=kind!="roster";
                var people=MatchFixtures.People(4,teamSize:allies ? 2 : 1,sight:allies);
                game=new Duel(new RidgeDeployment(new RidgeRoster(people),survey,rules));
                ReadyHumans(game);
                Require(game.AllActiveSeatsReady,"Simultaneous deployment conflict");
                // Hold existing Guards for readiness, then return their actual
                // policies. No fixture start may introduce a round in flight.
                var guards=Enumerable.Range(0,game.SeatCount).SelectMany(seat=>
                    game.View(seat).Units.Where(u=>u.Seat==seat && u.Kind==Hull.Patrol)).ToArray();
                foreach(var guard in guards) Order(game,guard.Seat,Maneuver.Stance,guard.Id,(int)FirePolicy.Hold);
                game.Step();
                Require(game.Tick==1 && game.Winner==RidgeOutcome.Playing && game.GuardRoundsForCheck()==0,
                    "Staged engagement requires a live opening without rounds in transit.");
                foreach(var guard in guards) Order(game,guard.Seat,Maneuver.Stance,guard.Id,(int)guard.Fire);
            }
            else
            {
                game=kind=="scout" ? CapacityGame(rules,solo:false,survey:survey) :
                    new Duel(Arena.Ridge,elevated ? Side.FarShore : Side.Custodians,
                        elevated ? Side.Custodians : Side.FarShore,rules,false,survey);
                ReadyHumans(game);
                Require(game.AllActiveSeatsReady,"Engagement readiness");
                if(kind=="scout") game.Step();
                if(kind=="scout" || elevated) game.StageScaleDuel();
            }
            return (game,new EngagementStartInputs(kind,game.Tick,game.SourceSeed,game.Config.Digest,
                game.ActorMembership.Field));
        }

        internal static bool AtEngagementStartCut(Duel game,EngagementStartInputs inputs,string kind)
        {
            bool roster=kind is "roster" or "point" or "allied";
            bool stripped=kind=="scout" || kind.StartsWith("elevated-",StringComparison.Ordinal);
            int tick=roster || kind=="scout" ? 1 : 0;
            return inputs.Kind==kind && game.Tick==tick && inputs.Tick==tick &&
                game.SourceSeed==(kind=="scout" ? 68231 : 0) && game.SourceSeed==inputs.Seed &&
                game.Config.Digest==inputs.Rules && game.Config.Equals(EngagementOpeningRules(kind)) &&
                game.Winner==RidgeOutcome.Playing && game.AllActiveSeatsReady && !game.Solo &&
                game.Participants.Paired!=roster && game.SeatCount==(roster ? 4 : 2) &&
                game.StagedSource==stripped && game.ActorMembership.Field==inputs.Actors &&
                (!stripped || inputs.Actors==game.SeatCount) && (!roster || game.GuardRoundsForCheck()==0) &&
                (kind is not ("point" or "allied") || game.CanSeeThrough(0,1) && !game.Hostile(0,1));
        }

        private sealed class EngagementStarts
        {
            private sealed record Opening(Duel.RecordingCheckpoint World,Duel.KnowledgeSnapshot Knowledge,
                EngagementStartInputs Inputs);
            private readonly Dictionary<string,Opening> openings=new();

            internal Duel Fork(string kind)
            {
                if(!openings.TryGetValue(kind,out var opening))
                {
                    var (source,inputs)=Scenario.Situation.Load<EngagementStartInputs>(
                        "engagement-ready-"+kind,startGameplay:false,compareRecording:false);
                    Require(AtEngagementStartCut(source,inputs,kind),"Changed engagement readiness");
                    openings.Add(kind,opening=new Opening(source.CaptureCheckpoint(),source.CaptureKnowledge(),inputs));
                }
                var game=opening.World.Restore();
                game.RestoreKnowledge(opening.Knowledge);
                Require(opening.World.State.SequenceEqual(game.SaveState()),"Engagement fork changed readiness");
                return game;
            }

            internal void Observe(string kind,Duel game,string mode,Action run,bool validEndReport=false)
            {
                Scenario.Situation.CompareDirect("engagement-ready-"+kind,openings[kind].Inputs,game,mode,()=>
                {
                    game.ObserveEngagementCase(run,out var evidence,out int commands);
                    return (evidence,commands);
                },validEndReport);
            }

            internal void Run(string kind,string mode,Action<Duel> run,bool validEndReport=false)
            {
                var game=Fork(kind);
                Observe(kind,game,mode,()=>run(game),validEndReport);
            }

            internal void ObservePointScout(Duel cut,Duel game,string mode,Action run) =>
                Scenario.Situation.CompareDirect("engagement-ready-scout",openings["scout"].Inputs,cut,mode,
                    ()=>game.ObserveEngagementFork(run),validEndReport:true);

            private void ObserveLeased(string mode,Func<Duel,(byte[] Evidence,int Commands)> exercise)
            {
                const string kind="roster";
                var game=Fork(kind);
                // Each probe owns its actor columns. Compare captured results
                // with the same source cut after the probe releases the lease.
                var probe=game.CaptureCheckpoint().Restore();
                probe.RestoreKnowledge(game.CaptureKnowledge());
                Scenario.Situation.CompareDirect("engagement-ready-"+kind,openings[kind].Inputs,game,mode,
                    ()=>exercise(probe),validEndReport:true);
            }

            internal void CheckPackedFiringColumns() =>
                ObserveLeased(nameof(Duel.CheckFiringColumns),probe=>(probe.CheckFiringColumns(),0));

            internal void CheckVolleyGrowth(Duel reference) =>
                ObserveLeased("volley-growth",probe=>probe.ObserveVolleyGrowth(reference));
        }

        internal static IEnumerable<Checks.Family> EngagementFamilies()
        {
            yield return new("PointCapacity",PointCapacity);
            yield return new("ElevatedVolley",CheckElevatedVolley);
            yield return new(nameof(OrderBatchesTravel),OrderBatchesTravel);
            yield return new(nameof(OrderBatchesGrowth),OrderBatchesGrowth);
            yield return new(nameof(OrderBatchesPursuitInspection),OrderBatchesPursuitInspection);
            yield return new(nameof(OrderBatchesPursuitRetry),OrderBatchesPursuitRetry);
            yield return new(nameof(OrderBatchesPursuitStep),OrderBatchesPursuitStep);
            yield return new("SparseCombat",SparseCombat);
            yield return new("PendingVolley",PendingVolleys);
            yield return new("VolleyRanks",VolleyRanks);
            yield return new("CombatReaders",CombatReaders);
            yield return new("PointDisclosure",PointDisclosure);
            yield return new("PreparedEngagement",PreparedEngagement);
        }

        private static void PointCapacity()
        {
            var starts=new EngagementStarts();
            starts.Run("point","firing-sensors",game=>game.CheckFiringSensors());
            foreach(var (early,lethal) in new[]{(true,true),(false,true),(false,false)})
                starts.Run("point",$"point-cap-{early}-{lethal}",game=>game.CheckPointCap(early,lethal));
        }

        private static void VolleyRanks()
        {
            var starts=new EngagementStarts();
            int CompareVolley(bool indexed,bool prepared,int priorHit=0)
            {
                var ordered=starts.Fork("roster");
                var compact=starts.Fork("roster");
                int hit=0;
                string branch=$"volley-{indexed}-{prepared}-{priorHit}";
                starts.Observe("roster",ordered,branch+"-ordered",
                    ()=>hit=ordered.CheckVolleyRanks(true,indexed,prepared,priorHit),validEndReport:true);
                starts.Observe("roster",compact,branch+"-compact",
                    ()=>compact.CheckVolleyRanks(false,indexed,prepared,priorHit),validEndReport:true);
                Require(ordered.SaveState().SequenceEqual(compact.SaveState()),"Compact volley changed credit or casualties.");
                for(int seat=0;seat<ordered.SeatCount;seat++)
                    Require(SeatPacket(ordered.View(seat)).SequenceEqual(SeatPacket(compact.View(seat))),
                        $"Compact volley changed private serials or disclosure for seat {seat}.");
                return hit;
            }
            CompareVolley(false,false);
            CompareVolley(true,false);
            int firstHit=CompareVolley(true,true);
            CompareVolley(true,true,firstHit);
        }

        private static void CombatReaders()
        {
            var starts=new EngagementStarts();
            void CheckReader(string mode,Action run)
            {
                try { run(); }
                catch(IndexOutOfRangeException error)
                {
                    Console.Error.WriteLine($"Combat reader {mode}: {error}");
                    throw;
                }
            }
            void Reader(string mode,Action<Duel> run) => CheckReader(mode,()=>starts.Run("roster",mode,run));
            foreach(bool dense in new[]{false,true})
                starts.Run("allied",$"hostile-words-{dense}",game=>game.CheckHostileWords(dense));
            starts.Run("roster","combat-cells",game=>game.CheckCombatCells(false));
            var chart=RidgeMap.Reference;
            var changed=chart.Scale.With(new RidgeScaleEdit("CU-Procession",width:2*chart.Scale.Get("CU-Procession").Width));
            var resized=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,survey:chart.WithScale(changed));
            var columns=new Duel.GridAllocator();
            using(resized.OwnActorColumns(columns)) resized.CheckCombatCells(true);
            Require(columns.Live==0,"Rebuilt combat cells retained attached storage.");
            Reader(nameof(Duel.CheckEngagementPreparation),game=>game.CheckEngagementPreparation());
            Reader(nameof(Duel.CheckDirectedReview),game=>game.CheckDirectedReview());
            Reader(nameof(Duel.CheckImpactSight),game=>game.CheckImpactSight());
            Reader(nameof(Duel.CheckPursuitOrigins),game=>game.CheckPursuitOrigins());
            Reader(nameof(Duel.CheckReviewNetwork),game=>game.CheckReviewNetwork());
            CheckReader(nameof(Duel.CheckFiringColumns),starts.CheckPackedFiringColumns);
            Reader("volley-cues-direct",game=>game.CheckVolleyCues(true));
            Reader("volley-cues-indexed",game=>game.CheckVolleyCues(false));
            Reader(nameof(Duel.CheckPickReuse),game=>game.CheckPickReuse());
            Reader(nameof(Duel.CheckAlternateRank),game=>game.CheckAlternateRank());
            var reference=starts.Fork("roster");
            starts.Observe("roster",reference,"volley-growth-reference",()=>
                CheckReader("volley-growth",()=>starts.CheckVolleyGrowth(reference)));
            Reader(nameof(Duel.CheckBlockedEngagement),game=>game.CheckBlockedEngagement());
            Reader(nameof(Duel.CheckBookingChanges),game=>game.CheckBookingChanges());
            var direct=starts.Fork("roster");
            var indexed=starts.Fork("roster");
            starts.Observe("roster",direct,"surface-scan",()=>
            {
                direct.CheckSharedSurface();
                direct.CheckSurfaceSearch(true);
            });
            starts.Observe("roster",indexed,"surface-indexed",()=>indexed.CheckSurfaceSearch(false));
            Require(direct.SaveState().SequenceEqual(indexed.SaveState()),"Indexed approach changed ordered state.");
        }

        private static void PointDisclosure()
        {
            var starts=new EngagementStarts();
            starts.Run("roster","focus-sight",sight=>
            {
                sight.StageSensorReserve();
                int eye=sight.StageRosterGun(0,0);
                int target=sight.StageRosterGun(3,sight.Config.Reach(Hull.Patrol));
                sight.CheckFocusSight(target,eye);
            });
            starts.Run("scout","scout-focus",game=>game.CheckScoutFocus());
            foreach(var (scout,early) in new[]{(false,false),(true,true),(true,false)})
                starts.Run("scout",$"point-focus-{scout}-{early}",game=>
                    game.CheckPointFocus(scout,early,starts.ObservePointScout));
            Console.WriteLine("PASS point disclosure on clear rays, concealed before pursuit and after travel");
        }

        private static void PreparedEngagement()
        {
            var starts=new EngagementStarts();
            var game=starts.Fork("roster");
            var baseline=starts.Fork("roster");
            var recovered=starts.Fork("roster");
            starts.Observe("roster",game,"prepared-indexed",()=>
                starts.Observe("roster",baseline,"prepared-scan",()=>
                    starts.Observe("roster",recovered,"prepared-retry",Exercise,validEndReport:true),
                    validEndReport:true),validEndReport:true);

            void Exercise()
            {
                var shot=game.StageEngagementComparison(false);
                baseline.StageEngagementComparison(true);
                recovered.StageEngagementComparison(false);
                var saved=recovered.SaveState();
                var packets=Enumerable.Range(0,recovered.SeatCount).Select(i=>SeatPacket(recovered.View(i))).ToArray();
                foreach(bool fatal in new[]{false,true})
                {
                    using(Scenario.TimedGameplay(recovered,$"prepared-rejected-{fatal}"))
                        RejectPreparation(fault=>recovered.CheckedVolley(fault,false),fatal);
                    Require(saved.SequenceEqual(recovered.SaveState()),"Rejected preparation committed a volley");
                    for(int seat=0;seat<recovered.SeatCount;seat++)
                        Require(packets[seat].SequenceEqual(SeatPacket(recovered.View(seat))),
                            $"Rejected preparation changed private seat {seat}");
                }
                int writes=0;
                for(int tick=0;tick<2;tick++)
                {
                    // As in playback, exploration travels separately from the
                    // authority bytes. Neither checkpoint inherits a live grid.
                    Duel? cold=null,bare=null;
                    if(tick!=0)
                    {
                        var checkpoint=game.CaptureCheckpoint();
                        bare=checkpoint.Restore();
                        cold=checkpoint.Restore();
                        cold.RestoreKnowledge(game.CaptureKnowledge());
                        starts.Observe("roster",bare,"prepared-bare",()=>
                        {
                            using var timing=Scenario.TimedGameplay(bare,"prepared-bare");
                            bare.Step();
                        },validEndReport:true);
                        starts.Observe("roster",cold,"prepared-restored",()=>
                        {
                            using var timing=Scenario.TimedGameplay(cold,"prepared-restored");
                            cold.Step();
                        },validEndReport:true);
                    }
                    using(Scenario.TimedGameplay(game,$"prepared-indexed-{tick}"))
                        game.Step();
                    using(Scenario.TimedGameplay(baseline,$"prepared-scan-{tick}"))
                        baseline.Step();
                    using(Scenario.TimedGameplay(recovered,$"prepared-retry-{tick}"))
                    {
                        if(tick==0)
                        {
                            recovered.CheckedVolley(block=>
                            {
                                if(block==0 && Interlocked.Increment(ref writes)==1)
                                    throw new InvalidOperationException("fault after writing first engagement block");
                            },true);
                            Require(writes==2,"Missing full engagement retry");
                        }
                        else recovered.Step();
                    }
                    var expected=baseline.SaveState();
                    Require(game.SaveState().SequenceEqual(expected) && recovered.SaveState().SequenceEqual(expected) &&
                        (cold==null || cold.SaveState().SequenceEqual(expected) && bare!.SaveState().SequenceEqual(expected)),
                        "Prepared, recovered or restored volley changed state or death order");
                    bool missingHistory=false;
                    for(int seat=0;seat<game.SeatCount;seat++)
                    {
                        var directView=baseline.View(seat);
                        var packet=SeatPacket(directView);
                        void CheckView(Duel match,string path)
                        {
                            var view=match.View(seat);
                            bool samePacket=SeatPacket(view).SequenceEqual(packet);
                            bool sameLand=directView.Exploration!.SameCoverage(view.Exploration);
                            Require(samePacket && sameLand,$"Volley {path} seat={seat} tick={game.Tick} " +
                                $"packet={samePacket} exploration={sameLand}");
                        }
                        CheckView(game,"indexed");
                        CheckView(recovered,"retry");
                        if(cold==null) continue;
                        CheckView(cold,"restored");
                        // Negative control. Restoring only authority must not
                        // silently pass this particular remembered-land check.
                        var incomplete=bare!.View(seat);
                        if(!directView.Exploration!.SameCoverage(incomplete.Exploration))
                        {
                            missingHistory=true;
                            Console.WriteLine($"Partial checkpoint seat={seat} tick={game.Tick} " +
                                $"packet={SeatPacket(incomplete).SequenceEqual(packet)} exploration=False");
                        }
                    }
                    Require(bare==null || missingHistory,"Missing exploration control for a partial checkpoint.");
                }
                Require(game.View(0).Events.Count(e=>e.Lethal && e.Source==shot.Gun && e.Target==shot.Target)==1,
                    "The prepared volley must credit exactly one lethal hit");
                Console.WriteLine("PASS Prepared engagement ranks, stale cuts, fatal and persistent release, single retry, scalar state and private impacts");
            }
        }
    }
}
