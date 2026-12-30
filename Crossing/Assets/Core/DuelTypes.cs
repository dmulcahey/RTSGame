#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

// The standalone host builds the decoder with Core. Unity splits it
// into Link. Keep ownership transfer internal to these two producers.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Crossing.Link")]

namespace Crossing
{
    public enum Side : byte { Custodians, FarShore }
    // Stable map discriminator in Ridge checkpoints and replay fingerprints.
    public enum Arena : byte { Ridge = 2 }
    public enum Maneuver : byte { Commit, Train, March, Concede, Gather, Build, Attack, Rally, Stop, Tune, Pause, Step, Repair, Research, CancelResearch, Stance, Duty, Maintain, Reserve, RallyNode, Shelter, Evacuate, HoldPost, Grid, Recover, CancelJob, Breach, Engineer, Escort, TuneActor, TuneFuture, Face, Signal, Resupply, ClearSite, Found, SiteBridge, PlaceBase, PlaceDepot, PlaceTower, ResumeSite, SiteWorks, FoundHome, PlaceDock, Land,
        PlaceHall, PlaceClinic, PlaceSubstation, PlaceRadiator, PlaceWorkshop, PlaceCrane, Operate }
    public enum Hull : byte { Base, Patrol, Heavy, Lead, Worker, Depot, Tower, Scout, Dock, Skimmer, Cutter, Ferry,
        Hall, Clinic, Substation, Radiator, Workshop, Crane, Sluice, Cradle, Ward, Bailiff,
        Thimble, Sifter, Parasol, Shuttle, Eccentric, Procession, Mover }
    public enum Work : byte { Idle, Move, Gather, Return, Build, Attack, Train, Blocked, Repair, Board, Salvage, Breach, Engineer, Resupply, Commission, Fell, Land }

    [System.Flags]
    public enum OrderFlags : byte
    {
        None = 0, Append = 1, Direct = 2, Exact = 4, Cautious = 8, AttackMove = 16, Reset = 32, Via = 64
    }

    // DirectiveCodec.RidgeFrame interprets the payload by action and flags.
    // March and Rally use signed survey millimetres. Gather, Attack and
    // Repair carry an ID in X. Unit identifies an actor only for actor orders.
    // The server alone decides which seat acts.
    public readonly struct Directive
    {
        public readonly Maneuver Action;
        public readonly int Unit, X, Y;
        // Bearings use clockwise tenths of a degree around world up.
        // Exact ClearSite encodes full lane width here in millimetres.
        // Read it through RidgeFelling.Width. The link alone also packs a
        // second actor ID here and unpacks it before command admission.
        public readonly int Heading, X2, Y2;
        public readonly OrderFlags Flags;

        // Compare every encoded field. Struct padding is not a game value.
        internal bool Same(in Directive other) =>
            Action==other.Action && Unit==other.Unit && X==other.X && Y==other.Y &&
            Heading==other.Heading && Flags==other.Flags && X2==other.X2 && Y2==other.Y2;

        public Directive(Maneuver action, int unit = 0, int x = 0, int y = 0,
            int heading = 0, OrderFlags flags = OrderFlags.None, int x2 = 0, int y2 = 0)
        {
            Action = action; Unit = unit; X = x; Y = y;
            Heading = heading; Flags = flags; X2 = x2; Y2 = y2;
        }
    }

    // A wreck retains the fallen actor's ID and position. Sight filters salvage reports.
    public struct Wreck
    {
        public int Id, X, Y, Amount;
        public Hull Kind;
        public bool Reusable;
    }

    // A private production ticket has a seat-local ID. A refit donor keeps its actor ID.
    public struct Job
    {
        public int Id, Duration, Alloy, Rare, DeployTicks, DonorId;
        public Hull Kind;
        public bool Returning;
    }

    // The host carries this off-map actor. Only its seat and full observers see the row.
    public struct Resident
    {
        public CrewInfo Crew;
        public int Id, Host, Health, Maximum, Veteran;
        public Hull Kind;
        public bool Leaving;
        // Ferry berth (one-based) and distance from that berth in mm.
        // Both fields are zero for guests in a building.
        public int DeckSlot, Ramp;
    }
    // A producer fills a detached report by index. Publication closes writes
    // permanently. Consumers never receive a backing array, even for a page
    // directory or a one-element queue. Normal foreach uses a value iterator.
    // Page payloads never own a generation or a reader. Each directory holds
    // one lease per installed block, including unchanged blocks shared across
    // generations. Only the last directory may recycle a block. A slow reader
    // can retain its snapshot, but cannot grow the idle cache past one cut.
    internal sealed class ReportPages<T>
    {
        private sealed class Block
        {
            internal readonly T[] Rows;
            internal int Readers;
            internal Block? Next;
            internal Block(int length) => Rows=new T[length];
        }

        private sealed class Pool
        {
            internal Block? Free;
            internal int Count;
        }

        private readonly Pool pool;
        private readonly Block[] slots;
        private int released;
        internal int Length => slots.Length;
        internal int Created { get; private set; }
        internal int Reused { get; private set; }
        internal int Shared { get; private set; }
        internal int Idle { get { lock(pool) return pool.Count; } }

        internal ReportPages(int length,ReportPages<T>? prior)
        {
            slots=new Block[length];
            pool=prior?.pool??new Pool();
        }

        private void Vacant(int index)
        {
            if(released!=0 || slots[index]!=null)
                throw new InvalidOperationException("Publication page already assigned or retired.");
        }

        // An incomplete last block has a distinct extent. Do not pad it or
        // let an actor from the previous generation leak into its tail.
        internal T[] Write(int index,int length)
        {
            Vacant(index);
            if(length<=0)
                throw new InvalidOperationException("Incorrect publication page size.");
            Block? page=null;
            if(length==Duel.PublicationWidth)
                lock(pool)
                {
                    page=pool.Free;
                    if(page!=null)
                    {
                        pool.Free=page.Next;
                        pool.Count--;
                        page.Next=null;
                        Reused++;
                    }
                }
            if(page==null) { page=new Block(length); Created++; }
            page.Readers=1;
            slots[index]=page;
            return page.Rows;
        }

        // Changes arrive in rank order. Transfer the untouched gaps once,
        // leaving no copied row to overwrite. Until the first change an
        // equal-sized page can still be shared in its entirety.
        internal ref struct Patch
        {
            private readonly ReportPages<T> next;
            private readonly ReportPages<T>? prior;
            private readonly int index,size;
            internal readonly T[]? Before;
            internal readonly bool SameSize;
            private T[]? rows;
            private int cursor,writes;
            internal bool Rebuilt => rows!=null;

            internal Patch(ReportPages<T> next,ReportPages<T>? prior,int index,int size)
            {
                this.next=next;
                this.prior=prior;
                this.index=index;
                this.size=size;
                Before=prior!=null && index<prior.Length ? prior[index] : null;
                SameSize=Before!=null && Before.Length==size;
                rows=SameSize ? null : next.Write(index,size);
                cursor=writes=0;
            }

            private void Keep(int end)
            {
                int count=end-cursor;
                if(count==1) rows![cursor]=Before![cursor];
                else Before!.AsSpan(cursor,count).CopyTo(rows!.AsSpan(cursor));
                writes+=count;
            }

            internal void Put(int slot,in T value)
            {
                if(slot<cursor || slot>=size) throw new InvalidOperationException("Unordered publication page edit.");
                rows??=next.Write(index,size);
                if(SameSize && slot!=cursor) Keep(slot);
                rows[slot]=value;
                cursor=slot+1;
                writes++;
            }

            internal int Finish()
            {
                if(cursor>size) throw new InvalidOperationException("Completed publication page.");
                if(rows==null) next.Share(index,prior!);
                else if(SameSize && cursor!=size) Keep(size);
                cursor=size+1;
                GC.KeepAlive(prior);
                return writes;
            }
        }

        internal void Share(int index,ReportPages<T> prior)
        {
            Vacant(index);
            if(prior.pool!=pool || prior.released!=0 || prior.slots[index]==null)
                throw new InvalidOperationException("Foreign or expired publication page.");
            var page=prior.slots[index];
            Interlocked.Increment(ref page.Readers);
            slots[index]=page;
            Shared++;
            GC.KeepAlive(prior);
        }

        // Writers borrow arrays only within construction or a View call.
        // Escaping selections return a single value and pin through the read.
        internal T[] this[int page] => released==0 && slots[page]!=null ? slots[page].Rows :
            throw new InvalidOperationException("Unassigned or retired publication page.");
        internal T At(int page,int row)
        {
            var value=this[page][row];
            GC.KeepAlive(this);
            return value;
        }

        // Only an exclusive owner with no outstanding readers may retire
        // early. A selection can escape into arbitrary client code. For it,
        // reachability of the whole directory is the last-reader fence.
        internal void Retire()
        {
            Release();
            GC.SuppressFinalize(this);
        }

        ~ReportPages() => Release();

        private void Release()
        {
            if(Interlocked.Exchange(ref released,1)!=0 || slots==null || pool==null) return;
            for(int i=0;i<slots.Length;i++)
            {
                var page=slots[i];
                if(page==null || Interlocked.Decrement(ref page.Readers)!=0 ||
                    page.Rows.Length!=Duel.PublicationWidth) continue;
                Array.Clear(page.Rows,0,page.Rows.Length);
                lock(pool)
                {
                    if(pool.Count>=slots.Length) continue;
                    page.Next=pool.Free;
                    pool.Free=page;
                    pool.Count++;
                }
            }
        }
    }

    public class ReportRows<T> : IReadOnlyList<T>
    {
        private T[]? data;
        private bool closed;
        public int Length { get; }
        int IReadOnlyCollection<T>.Count => Length;
        internal ReportRows(int length) => Length=length;
        private ReportRows(T[] source) { data=source; Length=source.Length; }
        private static readonly ReportRows<T> empty=new ReportRows<T>(Array.Empty<T>());
        public static implicit operator ReportRows<T>(T[] rows) =>
            rows.Length==0 ? empty : new ReportRows<T>(rows);

        internal virtual T At(int i) => data![i];
        internal virtual void Set(int i,T value)
        {
            if(closed || data==null) throw new InvalidOperationException("Published rows are read-only.");
            data[i]=value;
        }
        internal bool Closed => closed;
#if CROSSING_CHECKS
        [ThreadStatic] internal static long CopiedRows;
#endif
        // Projection and receive writers may transfer their own fresh storage.
        // Detached callers can retain their source arrays, so copy on close.
        internal void Close(bool owned)
        {
            if(closed) return;
            if(!owned && data!=null && Length!=0)
            {
#if CROSSING_CHECKS
                CopiedRows+=Length;
#endif
                data=(T[])data.Clone();
            }
            closed=true;
        }
        internal ReadOnlySpan<T> Values => data ?? throw new InvalidOperationException("Not a flat report.");
        public T this[int i] { get => At(i); set => Set(i,value); }

        internal static ReportRows<T> Snapshot(Queue<T> queue)
        {
#if CROSSING_CHECKS
            CopiedRows+=queue.Count;
#endif
            ReportRows<T> rows=queue.ToArray();
            rows.Close(true);
            return rows;
        }

        public T[] ToArray()
        {
            if(Length==0) return Array.Empty<T>();
#if CROSSING_CHECKS
            CopiedRows+=Length;
#endif
            var copy=new T[Length];
            for(int i=0;i<Length;i++) copy[i]=At(i);
            return copy;
        }

        public int FindIndex(Predicate<T> match)
        {
            for(int i=0;i<Length;i++) if(match(At(i))) return i;
            return -1;
        }

        public bool Exists(Predicate<T> match) => FindIndex(match)>=0;
        public T? Find(Predicate<T> match)
        {
            int i=FindIndex(match);
            return i<0 ? default : At(i);
        }
        public T[] FindAll(Predicate<T> match)
        {
            List<T>? results=null;
            for(int i=0;i<Length;i++)
            {
                var value=At(i);
                if(match(value)) (results??=new List<T>()).Add(value);
            }
            return results?.ToArray() ?? Array.Empty<T>();
        }

        public Enumerator GetEnumerator() => new Enumerator(this);
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public struct Enumerator : IEnumerator<T>
        {
            private readonly ReportRows<T> rows;
            private int position;
            internal Enumerator(ReportRows<T> rows) { this.rows=rows; position=-1; }
            public bool MoveNext() => ++position<rows.Length;
            public T Current => rows[position];
            object? System.Collections.IEnumerator.Current => Current;
            public void Reset() => position=-1;
            public void Dispose() { }
        }
    }

    public sealed class Contact
    {
        // Exactly the values visible to everyone who saw this actor.
        // No target ID, owner projection, sighting or pointer to a roster.
        internal struct Appearance
        {
            internal int Id, Seat, Health, Maximum, Heading, BuildTicks;
            internal DepotState FieldStage;
            internal Hull Kind;
            internal Side? Faction;
            internal bool Same(in Appearance other) =>
                Id==other.Id && Seat==other.Seat && Health==other.Health && Maximum==other.Maximum &&
                Heading==other.Heading && BuildTicks==other.BuildTicks && FieldStage==other.FieldStage &&
                Kind==other.Kind && Faction==other.Faction;
        }

        internal struct Motion
        {
            internal int X,Y,FaceX,FaceY;
            internal bool Same(in Motion other) =>
                X==other.X && Y==other.Y && FaceX==other.FaceX && FaceY==other.FaceY;
        }

        internal struct Presentation
        {
            internal Appearance Shape;
            internal Motion Pose;
        }

        private sealed class Body
        {
            internal RidgeScaleSnapshot Scale;
            internal Appearance Data;
            internal bool Frozen;
            internal readonly object? Origin;
            internal Body(RidgeScaleSnapshot scale,PoseVersion? cut=null)
            { Scale=scale; Origin=cut?.Origin; }
        }

        // A moving row needs one word for both its pose and writer state.
        // Stable bodies share the origin. They never retain the issuing
        // stream, the publisher, or any other cut.
        private const uint Published=1u<<31,Projected=1u<<30,Borrowed=1u<<29;
        internal sealed class PoseVersion
        {
            internal const uint Last=Borrowed-1;
            internal readonly object Origin;
            internal readonly uint Stamp;
            private PoseVersion(object origin,uint stamp) { Origin=origin; Stamp=stamp; }

            // A separate stream per publishing lineage. Even competing
            // continuations of the same cut get distinct reservations.
            // Zero belongs to the birth pose of a new body. On rollover
            // only moved rows need a fresh body, even on a held tick.
            internal sealed class Stream
            {
                private object origin=new object();
                private uint last;
#if CROSSING_CHECKS
                internal Stream(uint issued=0)
                {
                    if(issued>Last) throw new ArgumentOutOfRangeException(nameof(issued));
                    last=issued;
                }
#endif
                internal PoseVersion Next()
                {
                    lock(this)
                    {
                        if(last==Last) { origin=new object(); last=0; }
                        return new PoseVersion(origin,++last);
                    }
                }
            }
        }

        private struct Picture
        {
            internal Body Body;
            internal Motion Pose;
            internal uint State;
            internal int Firing;
            internal uint Stamp => State&PoseVersion.Last;

            internal Picture(RidgeScaleSnapshot scale,in Presentation value,Contact? prior,PoseVersion? cut)
            {
                if(prior!=null && prior.Scale==scale && prior.picture.Body.Data.Same(value.Shape) &&
                    prior.picture.TryPose(value.Pose,cut,out var next))
                {
                    this=next;
                    return;
                }
                Pose=value.Pose;
                Body=new Body(scale,cut) { Data=value.Shape,Frozen=true };
                State=0;
                Firing=0;
            }

            // Preserve the exact identity only for a held pose. A move
            // and return on another cut has its own identity. Within the
            // same cut a second move must instead get an independent body.
            internal bool TryPose(in Motion pose,PoseVersion? cut,out Picture next)
            {
                next=this;
                if(Pose.Same(pose)) return true;
                if(cut==null || cut.Origin!=Body.Origin || cut.Stamp==Stamp) return false;
                next.Pose=pose;
                next.State=cut.Stamp;
                return true;
            }

            internal bool Shares(in Picture other) =>
                Body==other.Body && Stamp==other.Stamp && Pose.Same(other.Pose);
            internal bool Same(in Picture other) => Shares(other) ||
                Pose.Same(other.Pose) && Body.Data.Same(other.Body.Data);

            internal void Detach()
            {
                if(!Body.Frozen) return;
                Body=new Body(Body.Scale) { Data=Body.Data };
                State&=~PoseVersion.Last;
            }
        }

        // Direct edits (including packet decoding) own a writable body.
        // Joined projections share only frozen bodies, even across Fork.
        private bool published
        {
            get => (picture.State&Published)!=0;
            set => picture.State=value ? picture.State|Published : picture.State&~Published;
        }
        private bool projected => (picture.State&Projected)!=0;
        private bool borrowed
        {
            get => (picture.State&Borrowed)!=0;
            set => picture.State=value ? picture.State|Borrowed : picture.State&~Borrowed;
        }
        private void RequireWriter()
        {
            if(published) throw new InvalidOperationException("A published contact is read-only.");
        }

        internal void Close(bool ownsInspection=false)
        {
            if(published) return;
            if(annotation!=null)
            {
                annotation.Jobs.Close(projected || ownsInspection);
                if(!annotation.Frozen) annotation.Frozen=true;
            }
            storedOrders.Close(projected || ownsInspection);
            picture.Body.Frozen=true;
            published=true;
        }

        private static readonly Body Blank=new Body(RidgeScale.Default) { Frozen=true };
        private Picture picture;
        private ref Appearance Write
        {
            get
            {
                RequireWriter();
                picture.Detach();
                return ref picture.Body.Data;
            }
        }
        private ref Motion Move
        {
            get
            {
                RequireWriter();
                // A public mark implies the observed position as its
                // target. An editor changing pose must first pin that pair.
                if(projected && assignment==null) EditAssignment();
                picture.Detach();
                return ref picture.Pose;
            }
        }

        // The attachment, rules and private inputs are unchanged. Builder
        // clocks use general writes and network-dependent rows take the full
        // path. Reuse the sealed shape and update its public columns only.
        internal Contact WithPose(in Motion pose,int heading,int health,int maximum,int firing,PoseVersion cut)
        {
            // Ordinary motion needs neither an appearance copy nor a
            // comparison of attachment, scale and construction fields.
            ref readonly var basis=ref picture.Body.Data;
            if(basis.Heading==heading && basis.Health==health && basis.Maximum==maximum &&
                published && facts!=null && picture.TryPose(pose,cut,out var next))
                return Present(next,firing);
            var shape=basis;
            shape.Heading=heading;
            shape.Health=health;
            shape.Maximum=maximum;
            return WithPresentation(new Presentation { Shape=shape,Pose=pose },firing,cut);
        }

        // The publisher proved that only public presentation can differ.
        // Preserve the sealed, unredacted private input and its inspection pins.
        // Redaction still runs independently on each authorized selection.
        internal Contact WithPresentation(in Presentation current,int firing,PoseVersion cut)
        {
            if(!published || facts==null || current.Shape.Id!=Id || current.Shape.Seat!=Seat || current.Shape.Kind!=Kind)
                throw new InvalidOperationException("Invalid owner presentation basis.");
            return Present(new Picture(Scale,current,this,cut),firing);
        }

        private Contact Present(in Picture update,int firing)
        {
            // TryPose already compared every motion coordinate. A change
            // has a new stamp or a new body, including a same-cut reversal.
            if(update.Body==picture.Body && update.Stamp==picture.Stamp && firing==FiringAt) return this;
            return new Contact(update,firing,Published|(picture.State&Projected)) { payload=this.payload };
        }

        // A different stamp on the same frozen body proves a new pose,
        // unchanged identity and readiness. The assignment carries the
        // remaining target IDs, private facts and inspection pins.
        internal bool MovedOnly(Contact? prior) =>
            prior!=null && picture.Body==prior.picture.Body && picture.Stamp!=prior.picture.Stamp &&
            picture.Firing==prior.picture.Firing && payload==prior.payload;

        internal bool SharesPresentation(Contact other) => picture.Shares(other.picture);
#if CROSSING_CHECKS
        internal bool SharesBody(Contact other) => picture.Body==other.picture.Body;
#endif
        public int Id { get => picture.Body.Data.Id; set => Write.Id=value; }
        public int Seat { get => picture.Body.Data.Seat; set => Write.Seat=value; }
        public int X { get => picture.Pose.X; set => Move.X=value; }
        public int Y { get => picture.Pose.Y; set => Move.Y=value; }
        public int Health { get => picture.Body.Data.Health; set => Write.Health=value; }
        public int Maximum { get => picture.Body.Data.Maximum; set => Write.Maximum=value; }
        public int Heading { get => picture.Body.Data.Heading; set => Write.Heading=value; }
        public int FaceX { get => picture.Pose.FaceX; set => Move.FaceX=value; }
        public int FaceY { get => picture.Pose.FaceY; set => Move.FaceY=value; }
        public int BuildTicks { get => picture.Body.Data.BuildTicks; set => Write.BuildTicks=value; }
        public DepotState FieldStage { get => picture.Body.Data.FieldStage; set => Write.FieldStage=value; }
        public Hull Kind { get => picture.Body.Data.Kind; set => Write.Kind=value; }

        // Derived from the public seat assignment, never a separate wire value.
        public Side? Faction { get => picture.Body.Data.Faction; set => Write.Faction=value; }

        internal struct Exposure
        {
            internal FieldDetail Detail;
            internal int TargetX,TargetY,Pad,PlannedX,PlannedY,PlannedHeading;
            internal byte Bay,Fabricated;
        }

        // Most contacts have no field operation. A pose replacement and a
        // writable fork can share this value without retaining a prior row.
        private sealed class FieldSnapshot
        {
            internal readonly FieldDetail Value;
            private FieldSnapshot(in FieldDetail value) => Value=value;
            internal static FieldSnapshot? Capture(in FieldDetail value,FieldSnapshot? prior)
            {
                if(prior!=null && SameDetail(value,prior.Value)) return prior;
                return SameDetail(value,default) ? null : new FieldSnapshot(value);
            }
        }

        // A pose-only replacement needs none of the per-view sighting,
        // plan, field or training data copied into its shell. Unmarked rows
        // use null. A shared annotation never owns a contact or a generation.
        private class Annotation : Payload
        {
            internal bool Frozen;
            internal FieldSnapshot? Detail;
            internal InspectionRows<Job> Jobs;
            internal long Sighting;
            internal int SeenFrom;
            internal long SeenAfter;

            internal Annotation Detach()
            {
                var result=(Annotation)MemberwiseClone();
                result.Frozen=false;
                return result;
            }

            // Only the previous row of this audience can supply a mark.
            // Neither identity nor a matching pose authorizes a private job.
            internal static Annotation? Capture(in Exposure value,Annotation? prior,
                InspectionRows<Job> jobs=default,long serial=0,int since=0,long after=0)
            {
                var detail=FieldSnapshot.Capture(value.Detail,prior?.Detail);
                bool site=value.Pad!=-1 || value.Bay!=0 || value.Fabricated!=0 ||
                    value.PlannedX!=0 || value.PlannedY!=0 || value.PlannedHeading!=0;
                if(!site && detail==null && serial==0 && since==0 && after==0 && jobs.Length==0) return null;
                if(prior!=null && prior.Frozen && prior.Detail==detail && prior.Sighting==serial &&
                    prior.SeenFrom==since && prior.SeenAfter==after && prior.Jobs.Shares(jobs) &&
                    (prior is Construction plan ? site && plan.Matches(value) : !site)) return prior;
                var result=site ? new Construction
                {
                    Bay=value.Bay, Fabricated=value.Fabricated, PlannedX=value.PlannedX,
                    PlannedY=value.PlannedY, PlannedHeading=value.PlannedHeading, Pad=value.Pad
                } : new Annotation();
                result.Detail=detail;
                result.Jobs=jobs;
                result.Sighting=serial;
                result.SeenFrom=since;
                result.SeenAfter=after;
                return result;
            }
        }

        // A sighting alone needs no build data. Keep the rare plan in
        // the same allocation as its mark, and detach both as one value.
        private sealed class Construction : Annotation
        {
            internal int PlannedX,PlannedY,PlannedHeading,Pad=-1;
            internal byte Bay,Fabricated;
            internal bool Matches(in Exposure value) => Pad==value.Pad && Bay==value.Bay &&
                Fabricated==value.Fabricated && PlannedX==value.PlannedX &&
                PlannedY==value.PlannedY && PlannedHeading==value.PlannedHeading;
        }

        // A moving owner retains one immutable assignment. A public
        // observation keeps only its own mark and implies a target at the
        // observed pose. Neither payload points to a contact or a world.
        private abstract class Payload { }
        private sealed class Assignment : Payload
        {
            internal int X,Y;
            internal Annotation? Mark;
            internal OwnerFacts? Facts;
            internal InspectionRows<Directive> Orders;

            internal Assignment Detach()
            {
                var copy=(Assignment)MemberwiseClone();
                copy.Facts=Facts?.Fork();
                return copy;
            }
        }

        private Payload? payload;
        private Assignment? assignment => payload as Assignment;
        private Assignment EditAssignment()
        {
            RequireWriter();
            var value=assignment;
            if(value==null)
                value=new Assignment { X=TargetX,Y=TargetY, Mark=payload as Annotation };
            else if(borrowed) value=value.Detach();
            else return value;
            borrowed=false;
            payload=value;
            return value;
        }

        private Annotation? annotation
        {
            get => payload is Assignment value ? value.Mark : payload as Annotation;
            set
            {
                if(payload is Assignment) EditAssignment().Mark=value;
                else payload=value;
            }
        }
        private Annotation EditAnnotation()
        {
            // Callers check write authority even for an unchanged/default value.
            if(annotation==null) annotation=new Annotation();
            else if(annotation.Frozen) annotation=annotation.Detach();
            return annotation;
        }

        private Construction? site => annotation as Construction;
        private Construction EditSite()
        {
            if(annotation is Construction) return (Construction)EditAnnotation();
            var next=new Construction
            {
                Detail=storedDetail, Jobs=storedJobs, Sighting=Sighting, SeenFrom=SeenFrom, SeenAfter=SeenAfter
            };
            annotation=next;
            return next;
        }

        private FieldSnapshot? storedDetail => annotation?.Detail;
        public FieldDetail Detail
        {
            get => storedDetail==null ? default : storedDetail.Value;
            set
            {
                RequireWriter();
                var captured=FieldSnapshot.Capture(value,storedDetail);
                if(captured!=storedDetail) EditAnnotation().Detail=captured;
            }
        }
#if CROSSING_CHECKS
        internal bool HasAnnotation => annotation!=null;
        internal bool HasSite => site!=null;
        internal bool SharesAnnotation(Contact other) => ReferenceEquals(annotation,other.annotation);
        internal bool SharesDetail(Contact other) => ReferenceEquals(storedDetail,other.storedDetail);
#endif
        public int TargetX { get => assignment?.X ?? (projected ? X : 0); set => EditAssignment().X=value; }
        public int TargetY { get => assignment?.Y ?? (projected ? Y : 0); set => EditAssignment().Y=value; }
        public int FiringAt { get => picture.Firing; set { RequireWriter(); picture.Firing=value; } }
        // These identify a continuous observation in one viewing session.
        // Owners and a local all-seats observer keep identity across ticks.
        public long Sighting
        {
            get => annotation?.Sighting ?? 0;
            set { RequireWriter(); if(value!=Sighting) EditAnnotation().Sighting=value; }
        }
        public int SeenFrom
        {
            get => annotation?.SeenFrom ?? 0;
            set { RequireWriter(); if(value!=SeenFrom) EditAnnotation().SeenFrom=value; }
        }
        public long SeenAfter
        {
            get => annotation?.SeenAfter ?? 0;
            set { RequireWriter(); if(value!=SeenAfter) EditAnnotation().SeenAfter=value; }
        }
        // A combat tick may be followed by a pause, loss and reacquisition
        // before delivery. The viewer's serial distinguishes that earlier hit.
        public bool InSighting(in BattleEvent shot) =>
            Sighting == 0 || shot.Tick >= SeenFrom && shot.Serial > SeenAfter;
        public bool SameSighting(Contact? other) => other != null && Id == other.Id &&
            Seat == other.Seat && Kind == other.Kind && Sighting == other.Sighting &&
            SeenFrom == other.SeenFrom && SeenAfter == other.SeenAfter;
        // Detached reports retain the immutable dimensions used to create them.
        public RidgeScaleSnapshot Scale
        {
            get => picture.Body.Scale;
            internal set
            {
                RequireWriter();
                if(value==Scale) return;
                picture.Detach();
                picture.Body.Scale=value;
            }
        }
        public Contact() => picture.Body=Blank;
        public Contact(RidgeScaleSnapshot scale)
        {
            if(scale==null) throw new ArgumentNullException(nameof(scale));
            picture.Body=scale==Blank.Scale ? Blank : new Body(scale);
        }
        private Contact(in Picture shared,int firing,uint flags=Projected)
        {
            // Never inherit another viewer's writer flags or target.
            picture=shared;
            picture.State=shared.Stamp|flags;
            picture.Firing=firing;
        }
        public int Pad
        {
            get => site?.Pad ?? -1;
            set { RequireWriter(); if(value!=Pad) EditSite().Pad=value; }
        }
        // A visible assembly has a bay and a coarse construction stage.
        // Plans for an uncommitted foundation are private.
        public int PlannedX
        {
            get => site?.PlannedX ?? 0;
            set { RequireWriter(); if(value!=PlannedX) EditSite().PlannedX=value; }
        }
        public int PlannedY
        {
            get => site?.PlannedY ?? 0;
            set { RequireWriter(); if(value!=PlannedY) EditSite().PlannedY=value; }
        }
        public int PlannedHeading
        {
            get => site?.PlannedHeading ?? 0;
            set { RequireWriter(); if(value!=PlannedHeading) EditSite().PlannedHeading=value; }
        }
        public byte Bay
        {
            get => site?.Bay ?? 0;
            set { RequireWriter(); if(value!=Bay) EditSite().Bay=value; }
        }
        public byte Fabricated
        {
            get => site?.Fabricated ?? 0;
            set { RequireWriter(); if(value!=Fabricated) EditSite().Fabricated=value; }
        }
        // Each inspection pins immutable input. A single row fits by value.
        // Longer orders can share a bounded suffix after the actor consumes
        // a leg. No pin retains the Unit, queue, ticket or previous contact.
        // Direct writers keep their normal copy fence.
        internal struct InspectionRows<T> where T:unmanaged
        {
            // A single pinned input never needs its own array, including
            // after a reader opens the report. Multi-row arrays transfer
            // directly into ReportRows. No writer can change either source.
            private sealed class Single : ReportRows<T>
            {
                private readonly T item;
                internal Single(T item) : base(1) => this.item=item;
                internal override T At(int index) => index==0 ? item : throw new IndexOutOfRangeException();
            }
            // Only the actor's queue can supply the current identity.
            // A new append or clear ends it, including an equal-size edit.
            internal sealed class Sequence { }
            private readonly struct Window
            {
                internal readonly Sequence Key;
                internal readonly T[] Data;
                internal readonly int Count;
                internal Window(Sequence key,T[] data,int count) { Key=key; Data=data; Count=count; }
                internal T At(int index) => Data.AsSpan(Data.Length-Count)[index];
            }

            private sealed class SegmentRows : ReportRows<T>
            {
                internal readonly Window Input;
                internal SegmentRows(in Window input) : base(input.Count) => Input=input;
                internal override T At(int index) => Input.At(index);
            }

            // A new clock, pose or private edit may replace the containing
            // contact while keeping this queue. The lock and publication
            // slot must therefore travel together, including across forks.
            // Store a lone value or window on that same pin. Neither needs
            // a box or a second holder. Opening copies the value into the
            // sealed rows, which retain no pin, lock or earlier publication.
            private sealed class SinglePin : Pin
            {
                internal readonly T Input;
                internal SinglePin(T value) : base(null) => Input=value;
            }
            private sealed class Segment : Pin
            {
                internal readonly Window Input;
                internal Segment(Sequence key,T[] data,int count) : base(null) => Input=new Window(key,data,count);
            }
            private class Pin
            {
                internal volatile object? Value;
                internal Pin(T[]? input) => Value=input;
                internal ReportRows<T> Open()
                {
                    if(Value is ReportRows<T> ready) return ready;
                    lock(this)
                    {
                        if(Value is ReportRows<T> opened) return opened;
                        ReportRows<T> rows=Value is T[] values ? (ReportRows<T>)values :
                            this is Segment segment ? new SegmentRows(segment.Input) : new Single(((SinglePin)this).Input);
                        rows.Close(true);
#if CROSSING_CHECKS
                        Materialized+=rows.Length;
#endif
                        Value=rows;
                        return rows;
                    }
                }
            }

            // Cold contacts share the Pin. Once read, each can point straight
            // to its sealed rows. Empty queues need no pin or private array.
            private volatile object? storage;
            private object? Current => storage is Pin pin ? pin.Value??pin : storage;
            internal InspectionRows(T item)
            {
                storage=new SinglePin(item);
#if CROSSING_CHECKS
                Pinned++;
#endif
            }
            internal InspectionRows(T[] owned)
            {
                storage=new Pin(owned);
#if CROSSING_CHECKS
                Pinned+=owned.Length;
#endif
            }
            internal InspectionRows(T[] owned,Sequence key)
            {
                storage=new Segment(key,owned,owned.Length);
#if CROSSING_CHECKS
                Pinned+=owned.Length;
#endif
            }
            private Window Range => Current switch
            {
                Segment segment=>segment.Input, SegmentRows ready=>ready.Input, _=>default
            };

            internal bool TrySuffix(Sequence? key,int count,out InspectionRows<T> suffix)
            {
                suffix=default;
                if(key==null || count<=1) return false;
                var input=Range;
                if(input.Key!=key || count>input.Count) return false;
                if(count==input.Count) { suffix=this; return true; }
                // Compact once the consumed prefix would exceed the live
                // tail. An old reader can retain at most one such prefix
                // and never a chain of earlier pins.
                if(input.Data.Length-count>count) return false;
                suffix.storage=new Segment(key,input.Data,count);
#if CROSSING_CHECKS
                SharedSuffix+=count;
#endif
                return true;
            }
            internal InspectionRows(ReportRows<T> rows) => storage=rows;
            internal int Length => Current switch
            {
                null=>0, T[] values=>values.Length, ReportRows<T> rows=>rows.Length,
                Segment segment=>segment.Input.Count, _=>1
            };
            internal T this[int index] => Current switch
            {
                T[] values=>values[index], ReportRows<T> rows=>rows[index],
                Segment segment=>segment.Input.At(index),
                SinglePin item when index==0=>item.Input, _=>throw new ArgumentOutOfRangeException(nameof(index))
            };
            internal bool Shares(InspectionRows<T> other) => ReferenceEquals(Current,other.Current);
            internal void Close(bool owned) => (Current as ReportRows<T>)?.Close(owned);
            internal ReportRows<T> Read()
            {
                var input=storage;
                if(input==null) return Array.Empty<T>();
                if(input is ReportRows<T> ready) return ready;
                var rows=((Pin)input).Open();
                storage=rows;
                return rows;
            }
#if CROSSING_CHECKS
            [ThreadStatic] internal static int Pinned,Materialized,SharedSuffix;
            internal int RetainedLength => Range.Data?.Length??Length;
            internal bool Pending => storage is Pin pin && !(pin.Value is ReportRows<T>);
#endif
        }

        private InspectionRows<Job> storedJobs => annotation?.Jobs ?? default;
        internal InspectionRows<Job> JobInputs => storedJobs;
        // Advancing a route replaces the inspection pin independently of
        // all other owner values. Only ForOwner and private writers install
        // one. An observation starts empty even if its source had a route.
        private InspectionRows<Directive> storedOrders => assignment?.Orders ?? default;
        internal InspectionRows<Directive> OrderInputs => storedOrders;
        public ReportRows<Job> Jobs
        {
            get => annotation==null ? (ReportRows<Job>)Array.Empty<Job>() : annotation.Jobs.Read();
            set
            {
                RequireWriter();
                if(annotation!=null || value!=(ReportRows<Job>)Array.Empty<Job>())
                    EditAnnotation().Jobs=new InspectionRows<Job>(value);
            }
        }

        // Enemy and allied sight never carry the private payload. Only the
        // owner and a privileged local observer may share it. Fork before a
        // per-view edit so target and grid redaction cannot change another
        // recipient. Captured orders and jobs are never edited in place.
        internal struct OwnerValues
        {
            internal OrderFlags Flags;
            internal byte GridMode, GridHeld;
            internal int NodeId, AttackId, RepairId, RallyNode, Span, AimSite;
            internal int Cargo, CargoKind, QueueTicks, Queued, RallyX, RallyY, WorkTicks;
            internal int DeployTicks, Veteran, QueueTotal, BuildTotal, PaidAlloy, PaidRare, FoundationId;
            internal int Maintain, EscortId, Speed, Reach, Damage, Period, BoardingId;
            internal int WreckId, Scrap, Rounds, AmmoPack, ResupplyId, JammerId;
            internal bool Placement, HasRally, RouteHeld, Capturing, Concealed, Jamming, HoldPost;
            internal bool BlockedExit, Evacuating, InitialCrew, QuotedJob;
            internal Hull PlannedKind, Next, Product;
            internal Work State;
            internal Duty Duty;
            internal CrewInfo Crew;
            internal RidgeStudy Lab;
            internal FirePolicy Fire;
            internal Standby Standby;

            internal static OwnerValues Empty => new OwnerValues
            {
                NodeId=-1,AttackId=-1,RepairId=-1,RallyNode=-1,Span=-1,AimSite=-1
            };

            internal void Quote(in Job job)
            {
                QuotedJob=false;
                Next=job.Kind;
                QueueTotal=job.Duration;
                PaidAlloy=job.Alloy;
                PaidRare=job.Rare;
            }

            internal bool Same(in OwnerValues other) =>
                Flags==other.Flags && GridMode==other.GridMode && GridHeld==other.GridHeld && NodeId==other.NodeId &&
                AttackId==other.AttackId && RepairId==other.RepairId && RallyNode==other.RallyNode && Span==other.Span &&
                AimSite==other.AimSite && Cargo==other.Cargo && CargoKind==other.CargoKind &&
                QueueTicks==other.QueueTicks && Queued==other.Queued && RallyX==other.RallyX && RallyY==other.RallyY &&
                WorkTicks==other.WorkTicks && DeployTicks==other.DeployTicks && Veteran==other.Veteran &&
                QueueTotal==other.QueueTotal && BuildTotal==other.BuildTotal && PaidAlloy==other.PaidAlloy &&
                PaidRare==other.PaidRare && FoundationId==other.FoundationId && Maintain==other.Maintain &&
                EscortId==other.EscortId && Speed==other.Speed && Reach==other.Reach && Damage==other.Damage &&
                Period==other.Period && BoardingId==other.BoardingId && WreckId==other.WreckId && Scrap==other.Scrap &&
                Rounds==other.Rounds && AmmoPack==other.AmmoPack && ResupplyId==other.ResupplyId &&
                JammerId==other.JammerId && Placement==other.Placement && HasRally==other.HasRally &&
                RouteHeld==other.RouteHeld && Capturing==other.Capturing && Concealed==other.Concealed &&
                Jamming==other.Jamming && HoldPost==other.HoldPost && BlockedExit==other.BlockedExit &&
                Evacuating==other.Evacuating && PlannedKind==other.PlannedKind && Next==other.Next &&
                Product==other.Product && State==other.State && Duty==other.Duty &&
                InitialCrew==other.InitialCrew && QuotedJob==other.QuotedJob && Crew.Lineage==other.Crew.Lineage &&
                Crew.Members==other.Crew.Members && Crew.Originals==other.Crew.Originals &&
                Crew.Replacements==other.Crew.Replacements && Crew.Credits==other.Crew.Credits &&
                Crew.Honours==other.Crew.Honours && Crew.Rank==other.Crew.Rank && Lab.Id==other.Lab.Id &&
                Lab.Left==other.Lab.Left && Lab.Total==other.Lab.Total && Lab.Paid==other.Lab.Paid &&
                Lab.PaidRare==other.Lab.PaidRare && Fire==other.Fire && Standby==other.Standby;
        }

        private sealed class OwnerFacts
        {
            internal OwnerValues Values=OwnerValues.Empty;
            internal RidgeConfig? ActorStats;

            internal bool Same(in OwnerValues values,RidgeConfig? stats) =>
                ActorStats==stats && Values.Same(values);
            internal OwnerFacts Fork() => (OwnerFacts)MemberwiseClone();
        }

        private OwnerFacts? facts => assignment?.Facts;
        private OwnerFacts Owner => EditAssignment().Facts ??= new OwnerFacts();
        internal bool HasOwnerFacts => facts!=null;
        internal bool UsesInitialCrew => facts?.Values.InitialCrew==true;
        internal Contact Fork()
        {
            if(!picture.Body.Frozen) picture.Body.Frozen=true;
            if(annotation!=null && !annotation.Frozen) annotation.Frozen=true;
            var copy=(Contact)MemberwiseClone();
            copy.published=false;
            copy.borrowed=false;
            if(assignment!=null) copy.payload=assignment.Detach();
            // Detach the snapshot before an editor can change ID, hull or rank.
            if(UsesInitialCrew) copy.Crew=Crew;
            if(copy.facts?.Values.QuotedJob==true) copy.facts.Values.Quote(storedJobs[0]);
            return copy;
        }

        // Only logical queue changes invalidate a private view. Padding
        // can vary across producers, storage backends and repeated reads.
        private static bool Equal(InspectionRows<Directive> left,InspectionRows<Directive> right)
        {
            if(left.Shares(right)) return true;
            if(left.Length!=right.Length) return false;
            for(int i=0;i<left.Length;i++)
                if(!left[i].Same(right[i])) return false;
            return true;
        }

        private static bool Equal(InspectionRows<Job> left,InspectionRows<Job> right)
        {
            if(left.Shares(right)) return true;
            if(left.Length!=right.Length) return false;
            for(int i=0;i<left.Length;i++)
            {
                var x=left[i];
                var y=right[i];
                if(x.Id!=y.Id || x.Duration!=y.Duration || x.Alloy!=y.Alloy || x.Rare!=y.Rare ||
                   x.DeployTicks!=y.DeployTicks || x.DonorId!=y.DonorId || x.Kind!=y.Kind ||
                   x.Returning!=y.Returning) return false;
            }
            return true;
        }

        private static bool SameDetail(in FieldDetail Detail,in FieldDetail other) =>
            Detail.Mode==other.Mode && Detail.Target==other.Target && Detail.Left==other.Left &&
            Detail.Total==other.Total && Detail.Charge==other.Charge &&
            Detail.Partner==other.Partner && Detail.Load==other.Load &&
            Detail.OriginX==other.OriginX && Detail.OriginY==other.OriginY &&
            Detail.Destination==other.Destination && Detail.Health==other.Health &&
            Detail.Maximum==other.Maximum && Detail.Payload==other.Payload &&
            Detail.DamagedBraces==other.DamagedBraces &&
            Detail.Deployed==other.Deployed && Detail.Fitted==other.Fitted &&
            Detail.Offline==other.Offline && Detail.Returning==other.Returning &&
            Detail.SurveyX==other.SurveyX && Detail.SurveyY==other.SurveyY;

        private bool Matches(in Exposure value) =>
            TargetX==value.TargetX && TargetY==value.TargetY && Pad==value.Pad &&
            PlannedX==value.PlannedX && PlannedY==value.PlannedY && PlannedHeading==value.PlannedHeading &&
            Bay==value.Bay && Fabricated==value.Fabricated && SameDetail(Detail,value.Detail);

        internal bool SameExposure(Contact other) =>
            TargetX==other.TargetX && TargetY==other.TargetY && Pad==other.Pad &&
            PlannedX==other.PlannedX && PlannedY==other.PlannedY && PlannedHeading==other.PlannedHeading &&
            Bay==other.Bay && Fabricated==other.Fabricated && SameDetail(Detail,other.Detail) &&
            FiringAt==other.FiringAt;

        private Contact Expose(in Exposure value,Contact? prior=null,long serial=0,int since=0,long after=0)
        {
            var row=new Contact(picture,FiringAt)
            {
                payload=Annotation.Capture(value,prior?.annotation,serial:serial,since:since,after:after)
            };
            if(value.TargetX!=X || value.TargetY!=Y)
            {
                row.TargetX=value.TargetX;
                row.TargetY=value.TargetY;
            }
            return row;
        }

        // The template is writer-private. A target must still pass the
        // receiving selection's membership test before this row can escape.
        internal static Contact Observe(RidgeScaleSnapshot scale,in Presentation common,
            int pad,int firing,in FieldDetail posture,Contact? prior,bool owner,PoseVersion? cut)
        {
            var update=new Picture(scale,common,prior,cut);
            bool reuse=prior!=null && update.Shares(prior.picture);
            if(reuse && prior!.FiringAt==firing && prior.HasOwnerFacts==owner &&
                (owner || prior.Pad==pad && SameDetail(prior.Detail,posture)))
                return prior;
            return new Contact(update,firing)
            {
                // ForOwner installs the exact private value. A public row
                // may reuse only a previously observed posture.
                payload=owner ? null : Annotation.Capture(new Exposure { Detail=posture, Pad=pad },
                    prior?.facts==null ? prior?.annotation : null)
            };
        }

        // FieldDetail.Observed is intentionally lossy. Apply it exactly
        // once, whether the retained source has an owner or is public only.
        internal Exposure Visible => new Exposure
        {
            Detail=HasOwnerFacts ? Detail.Observed(Kind) : Detail,
            Pad=RidgeStats.Mobile(Kind) ? -1 : Pad,TargetX=X,TargetY=Y
        };
        internal bool SamePublic(Contact other)
        {
            if(!SharesPresentation(other) || FiringAt!=other.FiringAt) return false;
            var a=Visible;
            var b=other.Visible;
            return a.Pad==b.Pad && SameDetail(a.Detail,b.Detail);
        }
        internal Contact Assembly(in Exposure value) => !HasOwnerFacts && Matches(value) ? this : Expose(value);

        // The only source shared across audiences is the public picture.
        // Never put an owner's contact or a fork of it in a foreign slot.
        internal Contact Foreign(in Exposure value,Contact? prior,long serial,int since,long after)
        {
            if(prior!=null && !prior.HasOwnerFacts && prior.Sighting==serial &&
                prior.SeenFrom==since && prior.SeenAfter==after && SharesPresentation(prior) &&
                prior.FiringAt==FiringAt && prior.Matches(value)) return prior;
            return Expose(value,prior?.HasOwnerFacts==false ? prior : null,
                serial:serial,since:since,after:after);
        }
        internal bool SharesOwnerValues(Contact other) => ReferenceEquals(facts,other.facts);
#if CROSSING_CHECKS
        internal bool HasAssignment => assignment!=null;
        internal bool SharesAssignment(Contact other) => assignment!=null && payload==other.payload;
        internal bool SharesPrivate(Contact other) =>
            SharesOwnerValues(other) && Equal(storedOrders,other.storedOrders);
#endif
        internal Contact ForOwner(in Exposure value,in OwnerValues input,RidgeConfig? stats,
            InspectionRows<Directive> orders,InspectionRows<Job> jobs,Contact? prior,Contact? template)
        {
            var previous=prior?.facts;
            bool same=previous!=null && previous.Same(input,stats);
            if(same && SharesPresentation(prior!) && prior!.FiringAt==FiringAt &&
                prior.Matches(value) && Equal(orders,prior.storedOrders) && Equal(jobs,prior.storedJobs)) return prior;
            // Only this writer's new observation may be completed in place.
            var row=projected && !published && facts==null ? this :
                new Contact(picture,FiringAt);
            var mark=Annotation.Capture(value,prior?.annotation,jobs);
            if(same && prior!.published && prior.Id==Id && prior.Seat==Seat && prior.Kind==Kind &&
                prior.assignment is Assignment held && held.X==value.TargetX && held.Y==value.TargetY &&
                held.Mark==mark && held.Orders.Shares(orders))
            {
                row.payload=held;
                row.borrowed=true;
                return row;
            }
            // A template can supply only identical sealed owner values.
            // Never transfer another attachment's route, jobs or exposure.
            var shared=same ? previous : null;
            if(shared==null && input.InitialCrew && template!=null && template.published &&
                template.Seat==Seat && template.Kind==Kind && template.facts?.Same(input,stats)==true)
                shared=template.facts;
            row.payload=new Assignment
            {
                X=value.TargetX, Y=value.TargetY, Mark=mark, Orders=orders,
                Facts=shared ?? new OwnerFacts { Values=input, ActorStats=stats }
            };
            row.borrowed=shared!=null;
            return row;
        }

        // The writer transfers ownership of a new projection. No committed
        // row will ever be used as writable scratch in the next generation.
        internal Contact Seal(Contact? previous)
        {
            if(ReferenceEquals(this,previous)) return this;
            bool same=previous!=null && (facts==null ? previous.facts==null :
                previous.facts!=null && previous.facts.Same(facts.Values,facts.ActorStats) &&
                Equal(storedOrders,previous.storedOrders));
            if(same && Scale==previous!.Scale && picture.Same(previous.picture) &&
                SameExposure(previous) && Sighting==previous.Sighting && SeenFrom==previous.SeenFrom &&
                SeenAfter==previous.SeenAfter && Equal(storedJobs,previous.storedJobs)) return previous;
            if(projected) return this;
            return Fork();
        }

        public OrderFlags Flags { get => facts?.Values.Flags ?? default; set => Owner.Values.Flags=value; }
        public byte GridMode { get => facts?.Values.GridMode ?? 0; set => Owner.Values.GridMode=value; }
        public byte GridHeld { get => facts?.Values.GridHeld ?? 0; set => Owner.Values.GridHeld=value; }
        public int NodeId { get => facts?.Values.NodeId ?? -1; set => Owner.Values.NodeId=value; }
        public int AttackId { get => facts?.Values.AttackId ?? -1; set => Owner.Values.AttackId=value; }
        public int RepairId { get => facts?.Values.RepairId ?? -1; set => Owner.Values.RepairId=value; }
        public int RallyNode { get => facts?.Values.RallyNode ?? -1; set => Owner.Values.RallyNode=value; }
        public int Span { get => facts?.Values.Span ?? -1; set => Owner.Values.Span=value; }
        public int AimSite { get => facts?.Values.AimSite ?? -1; set => Owner.Values.AimSite=value; }
        public int Cargo { get => facts?.Values.Cargo ?? 0; set => Owner.Values.Cargo=value; }
        public int CargoKind { get => facts?.Values.CargoKind ?? 0; set => Owner.Values.CargoKind=value; }
        public int QueueTicks { get => facts?.Values.QueueTicks ?? 0; set => Owner.Values.QueueTicks=value; }
        public int Queued { get => facts?.Values.Queued ?? 0; set => Owner.Values.Queued=value; }
        public int RallyX { get => facts?.Values.RallyX ?? 0; set => Owner.Values.RallyX=value; }
        public int RallyY { get => facts?.Values.RallyY ?? 0; set => Owner.Values.RallyY=value; }
        public int WorkTicks { get => facts?.Values.WorkTicks ?? 0; set => Owner.Values.WorkTicks=value; }
        public int DeployTicks { get => facts?.Values.DeployTicks ?? 0; set => Owner.Values.DeployTicks=value; }
        public int Veteran { get => facts?.Values.Veteran ?? 0; set => Owner.Values.Veteran=value; }
        public int QueueTotal
        {
            get => facts?.Values.QuotedJob==true ? storedJobs[0].Duration : facts?.Values.QueueTotal ?? 0;
            set => Owner.Values.QueueTotal=value;
        }
        public int BuildTotal { get => facts?.Values.BuildTotal ?? 0; set => Owner.Values.BuildTotal=value; }
        public int PaidAlloy
        {
            get => facts?.Values.QuotedJob==true ? storedJobs[0].Alloy : facts?.Values.PaidAlloy ?? 0;
            set => Owner.Values.PaidAlloy=value;
        }
        public int PaidRare
        {
            get => facts?.Values.QuotedJob==true ? storedJobs[0].Rare : facts?.Values.PaidRare ?? 0;
            set => Owner.Values.PaidRare=value;
        }
        public int FoundationId { get => facts?.Values.FoundationId ?? 0; set => Owner.Values.FoundationId=value; }
        public int Maintain { get => facts?.Values.Maintain ?? 0; set => Owner.Values.Maintain=value; }
        public int EscortId { get => facts?.Values.EscortId ?? 0; set => Owner.Values.EscortId=value; }
        public int Speed { get => facts?.Values.Speed ?? 0; set => Owner.Values.Speed=value; }
        public int Reach { get => facts?.Values.Reach ?? 0; set => Owner.Values.Reach=value; }
        public int Damage { get => facts?.Values.Damage ?? 0; set => Owner.Values.Damage=value; }
        public int Period { get => facts?.Values.Period ?? 0; set => Owner.Values.Period=value; }
        public int BoardingId { get => facts?.Values.BoardingId ?? 0; set => Owner.Values.BoardingId=value; }
        public int WreckId { get => facts?.Values.WreckId ?? 0; set => Owner.Values.WreckId=value; }
        public int Scrap { get => facts?.Values.Scrap ?? 0; set => Owner.Values.Scrap=value; }
        public int Rounds { get => facts?.Values.Rounds ?? 0; set => Owner.Values.Rounds=value; }
        public int AmmoPack { get => facts?.Values.AmmoPack ?? 0; set => Owner.Values.AmmoPack=value; }
        public int ResupplyId { get => facts?.Values.ResupplyId ?? 0; set => Owner.Values.ResupplyId=value; }
        public int JammerId { get => facts?.Values.JammerId ?? 0; set => Owner.Values.JammerId=value; }
        public bool Placement { get => facts?.Values.Placement ?? false; set => Owner.Values.Placement=value; }
        public bool HasRally { get => facts?.Values.HasRally ?? false; set => Owner.Values.HasRally=value; }
        public bool RouteHeld { get => facts?.Values.RouteHeld ?? false; set => Owner.Values.RouteHeld=value; }
        public bool Capturing { get => facts?.Values.Capturing ?? false; set => Owner.Values.Capturing=value; }
        public bool Concealed { get => facts?.Values.Concealed ?? false; set => Owner.Values.Concealed=value; }
        public bool Jamming { get => facts?.Values.Jamming ?? false; set => Owner.Values.Jamming=value; }
        public bool HoldPost { get => facts?.Values.HoldPost ?? false; set => Owner.Values.HoldPost=value; }
        public bool BlockedExit { get => facts?.Values.BlockedExit ?? false; set => Owner.Values.BlockedExit=value; }
        public bool Evacuating { get => facts?.Values.Evacuating ?? false; set => Owner.Values.Evacuating=value; }
        public Hull PlannedKind { get => facts?.Values.PlannedKind ?? default; set => Owner.Values.PlannedKind=value; }
        public Hull Next
        {
            get => facts?.Values.QuotedJob==true ? storedJobs[0].Kind : facts?.Values.Next ?? default;
            set => Owner.Values.Next=value;
        }
        public Hull Product { get => facts?.Values.Product ?? default; set => Owner.Values.Product=value; }
        public Work State { get => facts?.Values.State ?? default; set => Owner.Values.State=value; }
        public Duty Duty { get => facts?.Values.Duty ?? default; set => Owner.Values.Duty=value; }
#if CROSSING_CHECKS
        [ThreadStatic] internal static int InitialCrewReads;
#endif
        public CrewInfo Crew
        {
            get
            {
                if(facts==null) return default;
                if(!facts.Values.InitialCrew) return facts.Values.Crew;
                // No live crew record exists at this cut. Derive the private
                // summary by value only on inspection or wire serialization.
#if CROSSING_CHECKS
                InitialCrewReads++;
#endif
                return CrewInfo.Initial(Id,CrewInfo.Complement(Kind),facts.Values.Veteran);
            }
            set
            {
                var owner=Owner;
                owner.Values.InitialCrew=false;
                owner.Values.Crew=value;
            }
        }
        public RidgeStudy Lab { get => facts?.Values.Lab ?? default; set => Owner.Values.Lab=value; }
        public FirePolicy Fire { get => facts?.Values.Fire ?? default; set => Owner.Values.Fire=value; }
        public Standby Standby { get => facts?.Values.Standby ?? default; set => Owner.Values.Standby=value; }
        public RidgeConfig? ActorStats { get => facts?.ActorStats; set => Owner.ActorStats=value; }
        public ReportRows<Directive> Orders
        {
            get => assignment is Assignment value ? value.Orders.Read() : Array.Empty<Directive>();
            set
            {
                var valueOwner=EditAssignment();
                valueOwner.Facts??=new OwnerFacts();
                valueOwner.Orders=new InspectionRows<Directive>(value);
            }
        }
    }

    // A brace belongs to the vehicle. Port and starboard are its own
    // sides, independent of either seat, heading on screen or camera.
    [Flags] public enum GuardBrace : byte { None=0, Port=1, Starboard=2, Both=Port|Starboard }

    public static class RidgeCombatProfile
    {
        public static bool BraceService(Hull kind) => kind is Hull.Worker or Hull.Cradle or Hull.Workshop;
        public static bool ValidBraces(Hull kind,GuardBrace value) =>
            value==GuardBrace.None || kind==Hull.Patrol &&
            (value&~GuardBrace.Both)==0;
    }

    public enum RidgeEventPhase : byte { Instant, Launch, Segment, Impact, Expire }

    // Serial is local to one seat. A hidden shooter is represented by Source = -1
    // and both endpoints at the visible impact, even if visibility changes later.
    // Repairs carry the actual health restored and identify the service actor.
    public struct BattleEvent
    {
        // Reserve for a simultaneous volley from every mobile and structure.
        // Local previews retain a short history. Transport uses a separate bound.
        public const int Limit = RidgeCapacity.Contacts, RetentionTicks = 60;
        // Independent deadlines in simulation ticks. The archived tail,
        // network delivery and local effects currently agree on duration.
        public const int NetworkTicks = 60;
        public const int PresentationTicks = 60;
        // Reserve one simultaneous volley across the entire installed wire
        // roster. The scale verifier requires room for every active contact.
        public const int Backlog = RidgeCapacity.Wire.Contacts > RidgeCapacity.ObserverFloor
            ? RidgeCapacity.Wire.Contacts : RidgeCapacity.ObserverFloor;
        // A missing prefix is legal only when the complete seat state
        // explicitly retires every omitted cue. Never accept overlap.
        public static bool Follows(long previous, long through, int count, long retired)
        {
            if(previous<0 || count<0 || through<count || retired<0 || retired>through) return false;
            long start = through - count;
            return start == previous || (start > previous && start <= retired);
        }
        // A single publication may hold an instant/launch and a repair per
        // actor plus one segment and one terminal per earlier round. Reserve
        // against the installed roster, never the concealed current count.
        private static int Reserve(int actors) => checked(2*actors+2*Duel.FlightLimit);
        public static int HistoryLimit => Reserve(Limit);
        public static int NetworkLimit => Reserve(Backlog);

        // The recent tail participates in checkpoint fingerprints. A bigger
        // installation must not change a replay of the same match rules.
        // Preserve the paired opening allowance. Extended deployments reserve
        // every participant's admitted mobile and site slots, including allies.
        internal static int SeatWindow(RidgeConfig rules, RidgeRoster roster)
        {
            int mobile = roster.Paired ? Math.Max(RidgeCapacity.PairedMobileFloor, rules.Capacity) : rules.Capacity;
            int sites = roster.Paired ? Math.Max(RidgeCapacity.PairedSiteFloor, rules.SiteLimit) : rules.SiteLimit;
            return roster.Count * (mobile + sites);
        }
        internal static int ObserverWindow(RidgeConfig rules, RidgeRoster roster) =>
            Math.Max(RidgeCapacity.ObserverFloor, SeatWindow(rules, roster));

        internal static void Expire(BattleHistory events, int tick)
        {
            while (events.Count != 0 && tick - events.Peek().Tick >= RetentionTicks) events.Dequeue();
        }

        // Lower admission can shorten the historical tail, but a host reads
        // once per tick. Do not drop the start of an unsent volley or size
        // this viewer's history from an opponent's hidden population.
        internal static void Retain(BattleHistory events, BattleEvent item, int window, int reserve)
        {
            while (events.Count >= window && events.Peek().Tick < item.Tick) events.Dequeue();
            if (events.Count >= reserve)
                throw new InvalidOperationException("One tick exceeded the installed event reserve.");
            events.Enqueue(item,reserve);
        }

        // One pass per contiguous audience history or delivery batch. Only
        // rows this viewer received can establish a launch or close a link.
        // Call after ValidPayload. Overwrite each rented slot before use.
        internal ref struct FlightLinks
        {
            private readonly Span<byte> open;
            private HashSet<long>? closedOlderFlights;
            internal FlightLinks(Span<byte> slots)
            {
                open=slots;
                closedOlderFlights=null;
            }

            internal bool Accept(int index,in BattleEvent item)
            {
                bool launch=item.Phase==RidgeEventPhase.Launch;
                open[index]=launch ? (byte)1 : (byte)0;
                if(launch || item.LaunchSerial==0) return true;
                bool terminal=item.Phase is RidgeEventPhase.Impact or RidgeEventPhase.Expire;
                long distance=item.Serial-item.LaunchSerial;
                if(distance<=index)
                {
                    int origin=index-(int)distance;
                    if(open[origin]==0) return false;
                    if(terminal) open[origin]=0;
                    return true;
                }
                // The launch preceded this window. Only a terminal retained
                // here rules out another observation of that same flight.
                if(!terminal || index==open.Length-1)
                    return closedOlderFlights?.Contains(item.LaunchSerial)!=true;
                return (closedOlderFlights??=new HashSet<long>()).Add(item.LaunchSerial);
            }
        }

        public long Serial, LaunchSerial;
        // A visible launch can orient its articulated port. This is a
        // direction, in east/south/up order, never an aim point or range.
        public short BoreX, BoreY, BoreZ;

        internal void PointBore(int dx,int dy,int dz)
        {
            double length=Math.Sqrt((double)dx*dx+(double)dy*dy+(double)dz*dz);
            if(length<=0) throw new ArgumentException("Empty launch bearing.");
            double scale=short.MaxValue/length;
            BoreX=checked((short)Math.Round(dx*scale,MidpointRounding.AwayFromZero));
            BoreY=checked((short)Math.Round(dy*scale,MidpointRounding.AwayFromZero));
            BoreZ=checked((short)Math.Round(dz*scale,MidpointRounding.AwayFromZero));
        }

        private readonly bool ValidBore()
        {
            if(Phase!=RidgeEventPhase.Launch) return BoreX==0 && BoreY==0 && BoreZ==0;
            // Rounding quantizes each component to a box of half-width
            // 0.5. Its nearest and furthest corners must straddle the unit
            // sphere. Double all lengths to keep the check integral.
            static long Edge(short component,int offset)
            {
                long n=Math.Max(0,2*Math.Abs((int)component)+offset);
                return n*n;
            }
            const long unit=4L*short.MaxValue*short.MaxValue;
            return Edge(BoreX,-1)+Edge(BoreY,-1)+Edge(BoreZ,-1)<=unit &&
                   Edge(BoreX,1)+Edge(BoreY,1)+Edge(BoreZ,1)>=unit;
        }
        public int Tick, Source, Target, X, Y, Z, TX, TY, TZ, Damage, Repaired;
        public RidgeEventPhase Phase;
        public RidgeImpactOutcome Outcome;
        public GuardBrace Brace;
        public readonly bool IsRepair => Repaired>0 || Outcome==RidgeImpactOutcome.BraceRepair;

        // Packet readers own time, map and serial validation. In particular,
        // zero health loss alone never establishes an intercepted shot.
        public readonly bool ValidPayload()
        {
            if(!ValidBore()) return false;
            // A non-hull consequence cannot masquerade as a stopped
            // impact, a health delta or a directed shot from a repairer.
            if(Brace!=GuardBrace.None || Outcome is RidgeImpactOutcome.BraceHit or RidgeImpactOutcome.BraceRepair)
            {
                // A persistent contact can lose both supports, but each
                // swept contact or paid cycle acts on just one side.
                if(Brace is GuardBrace.None or GuardBrace.Both || !RidgeCombatProfile.ValidBraces(Hull.Patrol,Brace) ||
                    Damage!=0 || Repaired!=0 || Lethal || Target<=0) return false;
                if(Outcome==RidgeImpactOutcome.BraceRepair)
                    return Phase==RidgeEventPhase.Instant && Source>0 && Source!=Target &&
                        Z==0 && TZ==0 && LaunchSerial==0;
                return Outcome==RidgeImpactOutcome.BraceHit && Phase==RidgeEventPhase.Impact &&
                    Source==-1 && Serial>0 && LaunchSerial>=0 && LaunchSerial<Serial &&
                    X==TX && Y==TY && Z==TZ;
            }
            if(Phase!=RidgeEventPhase.Instant)
            {
                if(Repaired!=0 || Serial<=0 ||
                    LaunchSerial<0 || LaunchSerial>Serial) return false;
                bool point=X==TX && Y==TY && Z==TZ;
                bool empty=Damage==0 && !Lethal && Outcome==RidgeImpactOutcome.None;
                if(Phase==RidgeEventPhase.Launch)
                    return Source>0 && Target==-1 && LaunchSerial==Serial && point && empty;
                // A viewer who missed the launch has no identifier for it.
                // A phase can never disclose a hidden source or future target.
                if(Source!=-1 || LaunchSerial==Serial) return false;
                if(Phase==RidgeEventPhase.Impact)
                    return Target>0 && point && (Damage>0 ? Outcome==RidgeImpactOutcome.Hull :
                        Damage==0 && !Lethal && Outcome==RidgeImpactOutcome.ZeroHull);
                return Target==-1 && empty && (Phase==RidgeEventPhase.Segment && !point ||
                    Phase==RidgeEventPhase.Expire && point);
            }
            if(Target<=0 || LaunchSerial!=0 || Z!=0 || TZ!=0) return false;
            // A Thimble can mend itself at a cold workshop. The actor may
            // already be gone when the event is read, so check its endpoints.
            if(Repaired!=0)
                return Repaired is >=1 and <=100 && Damage==0 && Source>0 &&
                    (Source!=Target || X==TX && Y==TY) && !Lethal && Outcome==RidgeImpactOutcome.None;
            if(Source<=0 && !(Source==-1 && X==TX && Y==TY)) return false;
            return Damage>0 ? Outcome==RidgeImpactOutcome.Hull :
                Damage==0 && !Lethal && Outcome==RidgeImpactOutcome.ZeroHull;
        }

        public bool Lethal;
    }

    // IDs are zero-based within one survey. A frozen report owns its words
    // by value. In particular, seam 64 must never inherit seam 0's knowledge.
    public readonly struct SeamMask : IEquatable<SeamMask>
    {
        internal const int WordBits=sizeof(ulong)*8;
        public const int Capacity=2*WordBits;
        internal readonly ulong Low,High;
        internal SeamMask(ulong low,ulong high) { Low=low; High=high; }

        public bool Contains(int id) => (uint)id<Capacity &&
            (id<WordBits ? (Low&(1UL<<id))!=0 : (High&(1UL<<(id-WordBits)))!=0);

        public SeamMask With(int id,bool seen=true)
        {
            if((uint)id>=Capacity) throw new ArgumentOutOfRangeException(nameof(id));
            if(id<WordBits)
            {
                ulong bit=1UL<<id;
                return new SeamMask(seen ? Low|bit : Low&~bit,High);
            }
            ulong upper=1UL<<(id-WordBits);
            return new SeamMask(Low,seen ? High|upper : High&~upper);
        }

        // The final partial word must have no unused bits set. Shift by
        // 0..63 even at exactly one or two full words.
        internal bool Fits(int count) => count>0 && count<=Capacity &&
            (count<=WordBits ? High==0 && Low<=ulong.MaxValue>>(WordBits-count)
                             : High<=ulong.MaxValue>>(Capacity-count));

        public bool Equals(SeamMask other) => Low==other.Low && High==other.High;
        public override bool Equals(object? obj) => obj is SeamMask other && Equals(other);
        public override int GetHashCode() => Low.GetHashCode() ^ High.GetHashCode();
        public static bool operator ==(SeamMask a,SeamMask b) => a.Equals(b);
        public static bool operator !=(SeamMask a,SeamMask b) => !a.Equals(b);
    }

    public sealed partial class DuelView
    {
        private int storedTick;
        public int Tick { get => storedTick; set { RequireWriter(); storedTick=value; } }
        private int storedSeat;
        public int Seat { get => storedSeat; set { RequireWriter(); storedSeat=value; } }
        private int storedWinner=-1;
        public int Winner { get => storedWinner; set { RequireWriter(); storedWinner=value; } }
        private int storedStock;
        public int Stock { get => storedStock; set { RequireWriter(); storedStock=value; } }
        private int storedPlan;
        public int Plan { get => storedPlan; set { RequireWriter(); storedPlan=value; } }
        private int storedRare;
        public int Rare { get => storedRare; set { RequireWriter(); storedRare=value; } }
        private int storedKeepAlloy;
        public int KeepAlloy { get => storedKeepAlloy; set { RequireWriter(); storedKeepAlloy=value; } }
        private int storedKeepRare;
        public int KeepRare { get => storedKeepRare; set { RequireWriter(); storedKeepRare=value; } }
        private RidgeConfig storedConfig=RidgeConfig.Standard;
        public RidgeConfig Config { get => storedConfig; set { RequireWriter(); storedConfig=value; } }
        private RidgeConfig storedFutureStats=RidgeConfig.Standard;
        public RidgeConfig FutureStats { get => storedFutureStats; set { RequireWriter(); storedFutureStats=value; } }
        private bool storedSolo;
        public bool Solo { get => storedSolo; set { RequireWriter(); storedSolo=value; } }
        private bool storedPaused;
        public bool Paused { get => storedPaused; set { RequireWriter(); storedPaused=value; } }
        private bool storedDeadPosition;
        public bool DeadPosition { get => storedDeadPosition; set { RequireWriter(); storedDeadPosition=value; } }
        private bool storedDeploymentConflict;
        public bool DeploymentConflict { get => storedDeploymentConflict; set { RequireWriter(); storedDeploymentConflict=value; } }
        // Local Watch and authorized playback may inspect every seat.
        // Participant channels cannot request or receive this projection.
        private bool storedAllSeatsObserver;
        public bool IsAllSeatsObserver { get => storedAllSeatsObserver; internal set { RequireWriter(); storedAllSeatsObserver=value; } }
        public bool Reports(Contact actor) => IsAllSeatsObserver || actor.Seat==Seat;
        internal int ActorIdLimit => RidgeCapacity.LastId(Paired ? RidgeCapacity.PairedSeats : 1);

        // A public mover carries a presence flag. Resolve the private ID
        // only for an owner row in this report's authorized contact set.
        public int PackedBuildingId(Contact? mover)
        {
            if(mover==null || mover.Kind!=Hull.Mover || !Reports(mover) || !mover.HasOwnerFacts ||
                !ReferenceEquals(ReportedContact(mover.Id),mover)) return 0;
            int id=mover.Detail.Load;
            return id>0 ? id : 0;
        }

        private ReportRows<Resident> storedResidents=Array.Empty<Resident>();
        public ReportRows<Resident> Residents { get => storedResidents; set { RequireWriter(); storedResidents=value; } }
        private ReportRows<CrewInfo> storedHonourRoll=Array.Empty<CrewInfo>();
        public ReportRows<CrewInfo> HonourRoll { get => storedHonourRoll; set { RequireWriter(); storedHonourRoll=value; } }
        private Job storedCancelled;
        public Job Cancelled { get => storedCancelled; set { RequireWriter(); storedCancelled=value; } }
        private ReportRows<RidgePassage> storedPassages=Array.Empty<RidgePassage>();
        public ReportRows<RidgePassage> Passages { get => storedPassages; set { RequireWriter(); storedPassages=value; } }
        private ReportRows<Wreck> storedWrecks=Array.Empty<Wreck>();
        public ReportRows<Wreck> Wrecks { get => storedWrecks; set { RequireWriter(); storedWrecks=value; } }
        private int storedEvacuated;
        public int Evacuated { get => storedEvacuated; set { RequireWriter(); storedEvacuated=value; } }
        private int storedLostCrew;
        public int LostCrew { get => storedLostCrew; set { RequireWriter(); storedLostCrew=value; } }
        private int storedPowerSupply;
        public int PowerSupply { get => storedPowerSupply; set { RequireWriter(); storedPowerSupply=value; } }
        private int storedPowerUsed;
        public int PowerUsed { get => storedPowerUsed; set { RequireWriter(); storedPowerUsed=value; } }
        private int storedPowerDemand;
        public int PowerDemand { get => storedPowerDemand; set { RequireWriter(); storedPowerDemand=value; } }
        private int storedComputeSupply;
        public int ComputeSupply { get => storedComputeSupply; set { RequireWriter(); storedComputeSupply=value; } }
        private int storedComputeUsed;
        public int ComputeUsed { get => storedComputeUsed; set { RequireWriter(); storedComputeUsed=value; } }
        private int storedComputeDemand;
        public int ComputeDemand { get => storedComputeDemand; set { RequireWriter(); storedComputeDemand=value; } }
        private int storedGridPriority;
        public int GridPriority { get => storedGridPriority; set { RequireWriter(); storedGridPriority=value; } }
        private int storedSalvaged;
        public int Salvaged { get => storedSalvaged; set { RequireWriter(); storedSalvaged=value; } }
        // Publishing and decoding assign the actual match survey. Creating
        // an empty report must not generate a second, unrelated landscape.
        private RidgeMap? storedLayout;
        public RidgeMap Layout { get => storedLayout ?? RidgeMap.Reference; set { RequireWriter(); storedLayout=value; } }
        private int storedAlloyFraction;
        public int AlloyFraction { get => storedAlloyFraction; set { RequireWriter(); storedAlloyFraction=value; } }
        private int storedRareFraction;
        public int RareFraction { get => storedRareFraction; set { RequireWriter(); storedRareFraction=value; } }
        private int storedHomePad;
        public int HomePad { get => storedHomePad; set { RequireWriter(); storedHomePad=value; } }
        private int storedDoctrine;
        public int Doctrine { get => storedDoctrine; set { RequireWriter(); storedDoctrine=value; } }
        private int storedResearch;
        public int Research { get => storedResearch; set { RequireWriter(); storedResearch=value; } }
        private int storedResearchSite=-1;
        public int ResearchSite { get => storedResearchSite; set { RequireWriter(); storedResearchSite=value; } }
        private int storedResearchTicks;
        public int ResearchTicks { get => storedResearchTicks; set { RequireWriter(); storedResearchTicks=value; } }
        private int storedResearchTotal;
        public int ResearchTotal { get => storedResearchTotal; set { RequireWriter(); storedResearchTotal=value; } }
        private int storedDelivered;
        public int Delivered { get => storedDelivered; set { RequireWriter(); storedDelivered=value; } }
        private int storedDeliveredRare;
        public int DeliveredRare { get => storedDeliveredRare; set { RequireWriter(); storedDeliveredRare=value; } }
        private bool storedSiege;
        public bool Siege { get => storedSiege; set { RequireWriter(); storedSiege=value; } }
        private bool storedNetworkReady;
        public bool NetworkReady { get => storedNetworkReady; set { RequireWriter(); storedNetworkReady=value; } }
        private bool storedNetworkBuilt;
        public bool NetworkBuilt { get => storedNetworkBuilt; set { RequireWriter(); storedNetworkBuilt=value; } }
        private bool storedNetworkActive;
        public bool NetworkActive { get => storedNetworkActive; set { RequireWriter(); storedNetworkActive=value; } }
        private int storedFit;
        public int Fit { get => storedFit; set { RequireWriter(); storedFit=value; } }
        private int storedStudyPaidAlloy;
        public int StudyPaidAlloy { get => storedStudyPaidAlloy; set { RequireWriter(); storedStudyPaidAlloy=value; } }
        private int storedStudyPaidRare;
        public int StudyPaidRare { get => storedStudyPaidRare; set { RequireWriter(); storedStudyPaidRare=value; } }
        private int storedConfigRevision;
        public int ConfigRevision { get => storedConfigRevision; set { RequireWriter(); storedConfigRevision=value; } }
        private Side storedOwn;
        public Side Own { get => storedOwn; set { RequireWriter(); storedOwn=value; } }
        private int storedGuardSpeed;
        public int GuardSpeedMmPerSecond { get => storedGuardSpeed; set { RequireWriter(); storedGuardSpeed=value; } }
        private Arena storedMap;
        public Arena Map { get => storedMap; set { RequireWriter(); storedMap=value; } }
        private RidgeExploration? exploration;
        public RidgeExploration? Exploration { get => exploration; internal set { RequireWriter(); exploration=value; } }
        private ContactRows contacts=ContactRows.Empty;
        public ContactList Contacts => new ContactList(contacts);
        public (int Deployed,int Workers,int Seen) WatchCounts => contacts.Counts(Seat,false).Owner.Total;
#if CROSSING_CHECKS
        internal (int Presentations,int Private,int Stamps) ProjectionWork;
#endif
        internal ContactRows Selection => contacts;
        // Only sealed reports can back a cache which survives a render frame.
        public bool IsPublished => published;
        private bool published;
        private void RequireWriter()
        {
            if(published) throw new InvalidOperationException("A published viewer report is read-only.");
        }

        internal void Select(ContactRows rows) { RequireWriter(); contacts=rows; }

#if UNITY_EDITOR
        // Exercise the same publication barrier for synthetic editor contacts.
        // No live report or private history can be granted a different viewer.
        public static DuelView EditorAudience(RidgeRoster roster,int seat,Contact[] actors)
        {
            var view=new DuelView { Seat=seat, IsAllSeatsObserver=true }.WithRoster(roster);
            view.Units=actors;
            return view.PublishDetached();
        }
#endif

        internal DuelView PublishDetached(bool ownsInspection=false)
        {
            foreach(var row in Contacts) row.Close(ownsInspection);
            Publish(contacts);
            return this;
        }

        // A decoded or local report contains only the seat's visible salvage.
        // Drop stale collision geometry when the observer loses sight.
        internal void BindWrecks()
        {
            if(Wrecks.Length!=0 || storedLayout?.HasWrecks==true) Layout=Layout.WithWrecks(Wrecks);
        }

        // A numbered handoff is local to its issuing match. Hold only the
        // opaque roster token, never a world, its actor storage or its writer.
        private object? reportIssuer;
        private long networkSource;
        internal bool MatchesSource(object? issuer,long source) =>
            source==networkSource && (source==0 || published && issuer!=null && issuer==reportIssuer);

        internal void Publish(ContactRows rows,object? issuer=null,long source=0)
        {
            Select(rows);
            rows.Close(true);
            Participants.Close(true);
            Campuses.Close(true);
            HomePads.Close(true);
            Residents.Close(true);
            HonourRoll.Close(true);
            Passages.Close(true);
            Wrecks.Close(true);
            BindWrecks();
            Remaining.Close(true);
            SurveyTicks.Close(true);
            Features.Close(true);
            Events.Close(true);
            reportIssuer=issuer;
            networkSource=source;
            published=true;
        }

        public ContactRows Units
        {
            get => contacts;
            set => Select(value);
        }

        // Each date labels the most informative lawful observation. With
        // no amount it records discovery, never an estimated stock reading.
        // A declared starter may have a budget but no survey date.
        private ReportRows<int> storedSurveyTicks=Array.Empty<int>();
        public ReportRows<int> SurveyTicks { get => storedSurveyTicks; set { RequireWriter(); storedSurveyTicks=value; } }
        public int SurveyTick(int id) => (uint)id>=Remaining.Length || Remaining[id]<0 ? -1 :
            Observed(id) ? Tick : (uint)id<SurveyTicks.Length ? SurveyTicks[id] : -1;

        // Close detection is measured from the edge of the scaled deposit.
        // Terrain, visibility and authorized observers still limit the reach.
        public int SeamSurveyRange(int id) => SeamSurveyRange(Layout,Config,id);
        internal static int SeamSurveyRange(RidgeMap map,RidgeConfig rules,int id)
        {
            var size=map.WetNode(id) ? map.Scale.WetOre : map.Scale.DryOre(map.DepositClass(id).Type);
            return checked(rules.CloseDetect+Math.Max(size.HalfX,size.HalfY));
        }

        public bool KnownSeam(int id) => KnownSeam(Layout,id);

        // A held approach alone says nothing about the cause. A player can
        // abandon a paid site deliberately. A controller may do so only for
        // a solid deposit its own report locates inside the unfounded lot.
        public bool DepositBlocksPlan(int workerId)
        {
            var worker=ReportedContact(workerId);
            if(worker==null || worker.Seat!=Seat || worker.Health<=0 || worker.Kind!=Hull.Worker ||
                !worker.Placement || !worker.RouteHeld || worker.FoundationId!=0 || worker.State!=Work.Build)
                return false;
            var lot=RidgeSiting.Site(Layout,0,Seat,worker.PlannedKind,worker.PlannedX,worker.PlannedY,
                worker.PlannedHeading);
            return DepositOverlaps(lot);
        }

        internal bool DepositOverlaps(RidgeSite lot)
        {
            for(int id=0;id<Layout.DrySites;id++)
            {
                if(!KnownSeam(id) || !Layout.TrySite(id,out var p)) continue;
                var body=Layout.Scale.DryOre(p.Type);
                if(lot.OverlapsBox(p.X-body.HalfX,p.Y-body.HalfY,p.X+body.HalfX,p.Y+body.HalfY))
                    return true;
            }
            return false;
        }

        private bool KnownSeam(RidgeMap terrain,int id)
        {
            if((uint)id>=terrain.SiteTotal || (uint)id>=Remaining.Length ||
                !terrain.Active(Config,id)) return false;
            // A first sighting identifies the place. Stock requires a close
            // survey. A surveyed zero remains known, even after sight ends.
            // Never infer a deposit from another player's starting choices.
            return ObservedSeams.Contains(id) || (uint)id<SurveyTicks.Length && SurveyTicks[id]>=0 ||
                HomePad>=0 && id==RidgeLayout.HomeNode(HomePad) && Remaining[id]>=0;
        }

        // The unprojected authority and the network reader derive the same
        // disclosure from the lawful report. Never ask the map for a hidden
        // coordinate while deciding whether it may be sent to this viewer.
        internal SeamMask DisclosedSeams() => DisclosedSeams(Layout);
        internal SeamMask DisclosedSeams(RidgeMap terrain)
        {
            SeamMask disclosed=default;
            for(int id=0;id<terrain.SiteTotal;id++)
                if(KnownSeam(terrain,id)) disclosed=disclosed.With(id);
            return disclosed;
        }

        // Public geological indications have the precision of one 16 by 16
        // exploration tile. Never condition an indication on current stock,
        // private occupancy or the selected home. It is a search area only.
        public const int ProspectHalfWidth=8*RidgeExploration.Cell;
        public bool TryProspect(int id,out (int X,int Y) area)
        {
            area=default;
            if((uint)id>=Layout.SiteTotal || !Layout.Active(Config,id)) return false;
            if(Layout.DepositClass(id).Type==0) return false;
            area=Layout.ProspectArea(id);
            return true;
        }

        // Use the same survey tile for any public search area. A centre
        // does not disclose presence, exact position, ownership or stock.
        internal (int X,int Y) ProspectArea(int x,int y) => Layout.ProspectArea(x,y);

        private SeamMask storedObservedSeams;
        public SeamMask ObservedSeams { get => storedObservedSeams; set { RequireWriter(); storedObservedSeams=value; } }
        public bool Observed(int id) => (uint)id<Layout.SiteTotal && ObservedSeams.Contains(id);
        private ReportRows<int> storedRemaining=Array.Empty<int>();
        public ReportRows<int> Remaining { get => storedRemaining; set { RequireWriter(); storedRemaining=value; } }
        private long storedEventSerial;
        public long EventSerial { get => storedEventSerial; set { RequireWriter(); storedEventSerial=value; } }
        // Suppress transient cues through this serial after sight narrows,
        // a replay cut, or expiration at either end of the live connection.
        private long storedEffectsThrough;
        public long EffectsThrough { get => storedEffectsThrough; set { RequireWriter(); storedEffectsThrough=value; } }
        private CampusReport storedHomeWorks;
        public CampusReport HomeWorks { get => storedHomeWorks; set { RequireWriter(); storedHomeWorks=value; } }
        private ReportRows<RidgeFeature> storedFeatures=Array.Empty<RidgeFeature>();
        public ReportRows<RidgeFeature> Features { get => storedFeatures; set { RequireWriter(); storedFeatures=value; } }
        private ReportRows<BattleEvent> storedEvents=Array.Empty<BattleEvent>();
        public ReportRows<BattleEvent> Events { get => storedEvents; set { RequireWriter(); storedEvents=value; } }

        // WithEvents shares these viewer-filtered rows and their lazy index,
        // even if the first lookup happens after cloning. Replacing the array
        // starts a new membership lifetime, including on a same-tick cut.
        // Only the selected rows are reachable. A copied handle retains
        // its immutable pages through a perspective change or a replay cut.
        public readonly struct ContactList
        {
            private readonly ContactRows? rows;
            private readonly Contact[]? local;
            internal ContactList(ContactRows rows) { this.rows=rows; local=null; }
            private ContactList(Contact[] source) { rows=null; local=source; }
            public static implicit operator ContactList(Contact[] rows) => new ContactList(rows);
            public static implicit operator ContactList(ContactRows rows) => new ContactList(rows);
            public int Length => rows?.Count ?? local?.Length ?? 0;
            public Contact this[int i] => rows!=null ? rows.At(i) : local![i];
            public Enumerator GetEnumerator() => new Enumerator(this);
            public struct Enumerator
            {
                private readonly ContactList list;
                private int position;
                internal Enumerator(ContactList list) { this.list=list; position=-1; }
                public bool MoveNext() => ++position<list.Length;
                public Contact Current => list[position];
            }
        }

        public sealed class ContactRows : ReportRows<Contact>
        {
            // Each page has one change word. A generation holds its actual
            // pages and a base token, never a link to an older generation.
            private const int Width=sizeof(ulong)*8;
            public static implicit operator ContactRows(Contact[] rows) =>
                rows.Length==0 ? Empty : new ContactRows(rows);
            internal static readonly ContactRows Empty=new(System.Array.Empty<Contact>());
            internal readonly int Count;
            private readonly ReportPages<Contact>? pages;
            private readonly ulong[]? changes;
            private readonly int changed;
            private Contact[]? array;
            private ContactIndex? index;
            private readonly object token=new object();
            private readonly object? basis;
            private readonly WatchTally counts;
            internal bool Materialized => array!=null;
            internal ContactRows(Contact[] rows,int? count=null) : base(count ?? rows.Length)
            {
                Count=count ?? rows.Length;
                array=rows;
            }

            internal readonly int RebuiltPages;
            internal int RentedPages => pages?.Reused??0;
            internal readonly long CopiedBytes;

            private static Contact Commit(Contact source,Contact? previous)
            {
                // A reused external ID cannot inherit another attachment's
                // row even when both have the same bytes and seat.
                var current=source.Seal(previous!=null && source.SharesPresentation(previous) ? previous : null);
                current.Close();
                return current;
            }

            private WatchTally FinishSelection(WatchTally tally,int seat,ContactRows? prior,bool sameIds,ContactIndex? prepared)
            {
                // Replacements were applied in viewer rank while sealing.
                // Only a removed suffix has no corresponding selected row.
                if(prior?.pages!=null)
                    for(int i=Count;i<prior.Count;i++) tally.Update(seat,prior.At(i),i,-1,seat==0);
                tally.Resolve(this,seat);
                index=sameIds && Count!=0 ? prior!.Lookup(prepared) : prepared;
                GC.KeepAlive(prior);
                return tally;
            }

            // Null is a projected selection. Empty means all Full rows
            // match their source. Only exceptions need a word per page.
            // An exception can outlive a same-page edit to a different row.
            private readonly ulong[]? adjusted;
            internal bool FromFullPages => adjusted!=null;
            internal readonly int CarriedRows,DirectMoves;
#if CROSSING_CHECKS
            internal readonly int BorrowedPages;
#endif
            internal ContactRows(ContactRows? prior,ReportPages<Contact> source,int count,
                bool sameMembership,ulong[]? masks,int updates,ulong[]? ownedMoves=null) : base(count)
            {
                Count=count;
                basis=prior?.token;
                bool sparse=updates!=count;
                if(source.Length!=(count+Width-1)/Width || sameMembership && prior?.Count!=count ||
                    ownedMoves!=null && (!sameMembership || prior?.adjusted==null || updates==0 ||
                        ownedMoves.Length!=source.Length || ownedMoves==masks) ||
                    sparse && (!sameMembership || prior?.adjusted==null || (uint)updates>(uint)count ||
                        updates!=0 && masks?.Length!=source.Length))
                    throw new InvalidOperationException("Invalid Full selection basis.");
                if(sparse && updates==0)
                {
                    pages=prior!.pages;
                    adjusted=prior.adjusted;
                    changes=System.Array.Empty<ulong>();
                    counts=prior.counts;
                    index=prior.Lookup();
                    return;
                }

                // Resolve target IDs against complete membership. Only the
                // ID index can survive this temporary directory reference.
                pages=source;
                var authorized=sameMembership ? prior! : this;
                var output=new ReportPages<Contact>(source.Length,source);
                var held=sparse ? prior!.adjusted! : System.Array.Empty<ulong>();
                adjusted=held;
                // The writer transferred exclusive ownership. Its proven
                // movements seed the final change mask, including when
                // every actor moved and the dirty set is implicit.
                changes=ownedMoves??new ulong[source.Length];
                bool sameIds=prior!=null && prior.Count==count;
                var tally=prior?.counts ?? default;
                int visits=0;
                for(int page=0;page<source.Length;page++)
                {
                    int start=page*Width,size=Math.Min(Width,count-start);
                    var raw=source[page];
                    ulong extent=ulong.MaxValue>>(Width-size);
                    ulong dirty=sparse ? masks![page] : extent;
                    if(raw.Length!=size || (dirty&~extent)!=0)
                        throw new InvalidOperationException("Invalid Full selection page.");
                    // The previous selection may have overridden a raw
                    // firing, attack or repair target. Even a pure pose
                    // change must reapply that edit, including target XY.
                    ulong direct=changes[page];
                    if(direct!=0)
                    {
                        if((direct&~dirty)!=0)
                            throw new InvalidOperationException("Movement outside the Full change set.");
                        var exceptions=prior!.adjusted!;
                        if(exceptions.Length!=0) direct&=~exceptions[page];
                        changes[page]=direct;
                        int moved=Duel.WorldGeneration.Rank(direct);
                        changed+=moved;
                        DirectMoves+=moved;
                    }
                    ulong priorMask=held.Length==0 ? 0 : held[page];
                    if(dirty==0 && priorMask!=0)
                    {
                        output.Share(page,prior!.pages!);
                        continue;
                    }
                    if(dirty==direct && priorMask==0)
                    {
                        output.Share(page,source);
#if CROSSING_CHECKS
                        BorrowedPages++;
#endif
                        continue;
                    }
                    ulong overrides=priorMask&~dirty;
                    var patch=new ReportPages<Contact>.Patch(output,source,page,size);
                    var before=prior?.pages!=null && page<prior.pages.Length ? prior.pages[page] : null;
                    for(ulong pending=(dirty&~direct)|overrides;pending!=0;)
                    {
                        int k=Duel.WorldGeneration.Take(ref pending);
                        ulong bit=1UL<<k;
                        var previous=before!=null && k<before.Length ? before[k] : null;
                        Contact current;
                        if((dirty&bit)==0)
                        {
                            current=previous!;
                            CarriedRows++;
                        }
                        else
                        {
                            visits++;
                            var row=raw[k];
                            if(NeedsRedaction(row,authorized,out bool firing,out bool attack,out bool repair))
                            {
                                row=row.Fork();
                                RedactContact(row,firing,attack,repair);
                            }
                            current=Commit(row,previous);
                            if(current!=previous)
                            {
                                changes[page]|=bit;
                                changed++;
                                tally.Replace(0,previous,current,start+k,true);
                                if(previous==null || previous.Id!=current.Id)
                                {
                                    if(sparse) throw new InvalidOperationException("Sparse membership changed.");
                                    sameIds=false;
                                }
                            }
                        }
                        if(current==raw[k]) continue;
                        patch.Put(k,current);
                        overrides|=bit;
                    }
                    if(overrides!=priorMask)
                    {
                        if(adjusted==held)
                            adjusted=held.Length==0 ? new ulong[source.Length] : (ulong[])held.Clone();
                        adjusted[page]=overrides;
                    }
                    CopiedBytes+=(long)patch.Finish()*IntPtr.Size;
                    if(patch.Rebuilt) RebuiltPages++;
#if CROSSING_CHECKS
                    else BorrowedPages++;
#endif
                }
                if(visits+DirectMoves!=updates) throw new InvalidOperationException("Inconsistent Full selection mask.");
                pages=output;
                counts=FinishSelection(tally,0,prior,sameIds,index);
                GC.KeepAlive(source);
            }

            // A sparse input is sorted by authorized position. Its producer
            // has proved identical membership and ID order for both cuts.
            internal ContactRows(ContactRows? prior,ContactRows selected,int count,int seat,
                int[]? positions=null,int updates=-1) : base(count)
            {
                Count=count;
                basis=prior?.token;
                if(positions==null && selected.Count!=count)
                    throw new InvalidOperationException("Incomplete selection.");
                if(positions!=null && (prior?.pages==null || prior.Count!=count ||
                    (uint)updates>(uint)count || updates>positions.Length || updates>selected.Length))
                    throw new InvalidOperationException("Invalid sparse basis.");
                if(positions!=null && updates==0)
                {
                    pages=prior!.pages;
                    changes=System.Array.Empty<ulong>();
                    counts=prior.counts;
                    if(count!=0) index=prior.Lookup();
                    return;
                }
                int cursor=0;
                pages=new ReportPages<Contact>((count+Width-1)/Width,prior?.pages);
                changes=new ulong[pages.Length];
                bool sameIds=prior!=null && count==prior.Count;
                var tally=prior?.counts ?? default;
                for(int page=0;page<pages.Length;page++)
                {
                    int start=page*Width, size=Math.Min(Width,count-start);
                    var patch=new ReportPages<Contact>.Patch(pages,prior?.pages,page,size);
                    var oldPage=patch.Before;
                    int end=start+size;
                    int begin=cursor;
                    if(positions==null) cursor=end;
                    else while(cursor<updates && positions[cursor]<end)
                    {
                        if(positions[cursor]<start || cursor>0 && positions[cursor-1]>=positions[cursor])
                            throw new InvalidOperationException("Unordered sparse change.");
                        cursor++;
                    }
                    for(int n=begin;n<cursor;n++)
                    {
                        int i=positions==null ? n : positions[n];
                        int k=i-start;
                        var previous=oldPage!=null && k<oldPage.Length ? oldPage[k] : null;
                        var source=selected.At(n);
                        var current=Commit(source,previous);
                        if(ReferenceEquals(previous,current))
                        {
                            if(!patch.SameSize) patch.Put(k,current);
                            continue;
                        }
                        patch.Put(k,current);
                        changes[page]|=1UL<<k;
                        changed++;
                        tally.Replace(seat,previous,current,i,seat==0);
                        if(previous==null || previous.Id!=current.Id)
                        {
                            if(positions!=null) throw new InvalidOperationException("Sparse membership changed.");
                            sameIds=false;
                        }
                    }
                    CopiedBytes+=(long)patch.Finish()*IntPtr.Size;
                    if(patch.Rebuilt) RebuiltPages++;
                }
                if(positions!=null && cursor!=updates) throw new InvalidOperationException("Change outside selection.");
                // Only dense writers may have prepared a complete ID index.
                var prepared=positions==null ? Volatile.Read(ref selected.index) : null;
                counts=FinishSelection(tally,seat,prior,sameIds,prepared);
            }

            internal WatchTally Counts(int seat,bool second)
            {
                if(pages!=null) return counts;
                WatchTally total=default;
                for(int i=0;i<Count;i++) total.Update(seat,At(i),i,1,second);
                return total;
            }

            // Ranges span both generations. Indices at or beyond the
            // current length are removals. Unrelated, skipped, or decoded
            // generations invalidate the entire previous selection.
            public Changes ChangesFrom(ContactRows? prior) => new Changes(this,prior);

            public struct Changes
            {
                private readonly ulong[]? mask;
                private readonly int count,limit;
                private int next;
                public (int Start,int End) Current { get; private set; }
                public bool Dense => mask==null;
                public int Affected { get; }

                internal Changes(ContactRows rows,ContactRows? prior)
                {
                    count=rows.Count;
                    limit=Math.Max(count,prior?.Count ?? 0);
                    bool linked=prior!=null && ReferenceEquals(rows.basis,prior.token);
                    mask=linked && rows.changed!=count ? rows.changes : null;
                    Affected=mask==null ? limit : rows.changed+limit-count;
                    Current=default;
                    next=Affected==0 ? limit : 0;
                }

                public Changes GetEnumerator() => this;
                public bool MoveNext()
                {
                    if(next>=limit) return false;
                    int start=mask==null ? next : Find(next,true);
                    if(start==limit) return false;
                    next=mask==null ? limit : Find(start,false);
                    Current=(start,next);
                    return true;
                }

                private int Find(int index,bool set)
                {
                    while(index<count)
                    {
                        int page=index/Width;
                        ulong word=mask![page];
                        word=(set ? word : ~word) & (ulong.MaxValue<<(index%Width));
                        if(word!=0)
                        {
                            uint half=unchecked((uint)word);
                            int offset=0;
                            if(half==0) { half=(uint)(word>>32); offset=32; }
                            int found=page*Width+offset+RidgeBits.TakeBit(ref half);
                            if(found<count) return found;
                        }
                        index=(page+1)*Width;
                    }
                    // A removed suffix is one continuous run, including
                    // any changed rows immediately before that suffix.
                    return set ? count : limit;
                }
            }

            internal bool ChangedSince(ContactRows baseline,int i) =>
                !ReferenceEquals(basis,baseline.token) || (uint)i>=(uint)Count ||
                changed!=0 && (changes![i/Width] & (1UL<<(i%Width)))!=0;

            internal override void Set(int i,Contact value)
            {
                if((uint)i>=(uint)Count) throw new IndexOutOfRangeException();
                Writer[i]=value;
                index=null;
            }

            internal override Contact At(int i)
            {
                if((uint)i>=(uint)Count) throw new IndexOutOfRangeException();
                return pages==null ? array![i] : pages.At(i/Width,i%Width);
            }

            internal void Stamp(int i,long serial,int since,long after)
            {
                var row=Writer[i];
                row.Sighting=serial;
                row.SeenFrom=since;
                row.SeenAfter=after;
            }

            internal Contact[] Writer => !Closed && pages==null ? array! :
                throw new InvalidOperationException("A sealed Watch selection cannot be edited.");

            // Adjacent sealed generations can be read for the first time
            // after either was published. Share their lazy initialization,
            // including when no reader has requested the index yet.
            private ContactIndex Lookup(ContactIndex? prepared=null)
            {
                var lookup=Volatile.Read(ref index);
                if(lookup!=null) return lookup;
                lookup=prepared??new ContactIndex();
                return Interlocked.CompareExchange(ref index,lookup,null)??lookup;
            }

            internal int Position(int id) =>
                id<=0 || Count==0 ? -1 : Lookup().Position(this,id);

#if CROSSING_CHECKS
            [ThreadStatic] internal static int MembershipBuilds;
            internal (int Builds,int Rows,bool Sparse) MembershipWork => index?.Work??default;
            internal bool SharesMembership(ContactRows prior) => index!=null && index==prior.index;
#endif
        }

        // No contacts, mutable roster or generation reference survives Build.
        // Only the first reader pays for construction, including parallel
        // consumers of old and current reports on the same membership.
        private sealed class ContactIndex
        {
            private int first;
            private int[]? slots;
            private Dictionary<int,int>? sparse;
            private volatile bool ready;
#if CROSSING_CHECKS
            private int builds,visits;
            internal (int,int,bool) Work => (builds,visits,sparse!=null);
#endif

            private int ReadId(ContactList units,int i)
            {
#if CROSSING_CHECKS
                visits++;
#endif
                return units[i].Id;
            }

            private void Build(ContactList units)
            {
                // Reports have unique positive IDs but no required sort order.
#if CROSSING_CHECKS
                builds++;
                ContactRows.MembershipBuilds++;
#endif
                int last=first=ReadId(units,0);
                for(int i=1;i<units.Length;i++)
                {
                    int id=ReadId(units,i);
                    if(id<first) first=id;
                    if(id>last) last=id;
                }
                // Use a direct table only when it fits in the space of one
                // (ID, position) pair per contact. Zero denotes a missing ID.
                int span=last-first+1;
                if (span<=2*units.Length)
                {
                    slots=new int[span];
                    for (int i=0;i<units.Length;i++) slots[ReadId(units,i)-first]=i+1;
                }
                else
                {
                    sparse=new Dictionary<int,int>(units.Length);
                    for (int i=0;i<units.Length;i++) sparse.Add(ReadId(units,i),i);
                }
            }

            internal int Position(ContactRows rows,int id)
            {
                if(!ready)
                {
                    lock(this)
                    {
                        if(!ready)
                        {
                            Build(new ContactList(rows));
                            ready=true;
                        }
                    }
                }
                if (slots==null) return sparse!.TryGetValue(id,out int i) ? i : -1;
                int offset=id-first;
                return (uint)offset<slots.Length ? slots[offset]-1 : -1;
            }
        }

        // Membership includes reported casualties until the casualty pass.
        // Presentation applies its own health policy after this lookup.
        internal int ReportedPosition(int id) => contacts.Position(id);
        public Contact? ReportedContact(int id)
        {
            int i=ReportedPosition(id);
            return i<0 ? null : contacts.At(i);
        }

        // Check only this report's authorized set, never the simulation roster.
        // A quiet report with no outgoing references needs no membership table.
        // Only while constructing a report. Never change a shared owner
        // row on behalf of one viewer. The ID index points to array slots.
        internal Contact EditContact(int index,bool shared)
        {
            var rows=contacts.Writer;
            if(shared) rows[index]=rows[index].Fork();
            return rows[index];
        }

        private static bool NeedsRedaction(Contact c,ContactRows authorized,out bool firing,out bool attack,out bool repair)
        {
            bool Missing(int id) => id>=0 && authorized.Position(id)<0;
            firing=Missing(c.FiringAt);
            attack=Missing(c.AttackId);
            repair=Missing(c.RepairId);
            return firing || attack || repair;
        }

        internal void RedactTargets(bool shared=false,ContactRows? membership=null)
        {
            var authorized=membership??contacts;
            for(int i=0;i<contacts.Count;i++)
            {
                var c=contacts.At(i);
                if(!NeedsRedaction(c,authorized,out bool firing,out bool attack,out bool repair)) continue;
                c=EditContact(i,shared);
                RedactContact(c,firing,attack,repair);
            }
        }

        internal static void RedactContact(Contact c,bool firing,bool attack,bool repair)
        {
            if(firing) c.FiringAt=-1;
            if(attack) c.AttackId=-1;
            if(!repair) return;
            c.RepairId=-1;
            c.BoardingId=0;
            c.State=Work.Idle;
            c.WorkTicks=0;
            c.TargetX=c.X;
            c.TargetY=c.Y;
        }

        // Published contact arrays are read-only snapshots. Attach a consumer's
        // unread batch without mutating the frame seen by other readers.
        public DuelView WithEvents(ReportRows<BattleEvent> events,long? effectsThrough=null)
        {
            var copy=(DuelView)MemberwiseClone();
            if(published && !events.Closed)
            {
                events=events.ToArray();
                events.Close(true);
            }
            copy.storedEvents=events;
            copy.storedEffectsThrough=effectsThrough ?? EffectsThrough;
            return copy;
        }
    }
}
