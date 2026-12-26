#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;

namespace Crossing
{
    // Destination planning only. The caller supplies eligible members, known
    // reservations and a terrain test from the issuing seat's own report.
    public static class RidgeFormation
    {
        // One local search covers a square of pitch-spaced positions. The
        // existing small-group diamond retains its own lead and tie rules.
        private const int Side = 12;
        private const int LocalCapacity = Side * Side;
        public const int RegionalMinimum = 64, DiamondRings = 24, DefaultPitch = 1800;

        // One row-major lattice, independent of pitch, seat and world geometry.
        // Keep columns and rows uncentred to preserve checked arithmetic order.
        private static readonly (int column,int row)[] LocalSlots=BuildLocalSlots();

        private static (int,int)[] BuildLocalSlots()
        {
            var slots=new (int,int)[LocalCapacity];
            for(int i=0;i<slots.Length;i++) slots[i]=(i%Side,i/Side);
            return slots;
        }

        // Each kind resumes at its last productive region. Visit the centre
        // once, then interleave the four rotations at each step along an edge.
        private struct RingCursor
        {
            internal int Ring;
            private int offset;

            internal (int x,int y) Current()
            {
                int k=offset/4-Ring;
                return (offset%4) switch
                {
                    0=>(Ring,k), 1=>(-k,Ring), 2=>(-Ring,-k), _=>(k,-Ring)
                };
            }

            internal void Advance()
            {
                if(++offset<8*Ring) return;
                offset=0;
                Ring++;
            }
        }

        // A slot refusal and a send interruption are distinct. These are
        // local facts only, never an acknowledgement from the authority.
        public readonly struct Preview
        {
            public readonly int Eligible, Sent;
            public readonly bool Regional;
            public readonly IReadOnlyList<int> Unassigned, Unsent, Displaced;

            public Preview(int eligible,int sent,bool regional,IReadOnlyList<int> unassigned,
                IReadOnlyList<int> unsent,IReadOnlyList<int> displaced)
            {
                if ((uint)eligible>RidgeCapacity.Mobile || (uint)sent>eligible ||
                    unassigned.Count+unsent.Count!=eligible-sent || displaced.Count>eligible-unassigned.Count)
                    throw new ArgumentOutOfRangeException(nameof(eligible));
                Eligible=eligible; Sent=sent; Regional=regional;
                Unassigned=unassigned; Unsent=unsent; Displaced=displaced;
            }
        }

        public readonly struct Member
        {
            public readonly int Id, X, Y;
            public readonly Hull Kind;
            public Member(int id,Hull kind,int x,int y) { Id=id; Kind=kind; X=x; Y=y; }
        }

        public sealed class Result
        {
            public readonly List<Member> Assigned = new();
            public readonly List<int> Displaced = new(), Unassigned = new();
            public long Probes { get; internal set; }
            public long Comparisons { get; internal set; }
            public int RepairRegions { get; internal set; }
        }

        // The desk has already filtered and sorted this exact move.
        // Reuse clearance locally. No proof travels with a directive.
        public static int WriteExact(RidgeMap map,List<Contact> pending,int x,int y,bool water,
            Func<Directive,bool> send)
        {
            if(!map.WorldScale) throw new ArgumentException("Exact group movement requires world scale.");
            var endpoint=new RidgeConvoy.Endpoint();
            int sent=0;
            foreach(var actor in pending)
            {
                if(!water && !RidgeConvoy.Large(actor.Kind) && !endpoint.Fits(map,actor.Kind,x,y,out _)) continue;
                if(!send(new Directive(Maneuver.March,actor.Id,x,y))) break;
                sent++;
            }
            return sent;
        }

        // Re-read membership from the authorized report. A Contact from a
        // stale, rival or all-seats view must never supply a point or radius.
        public static Result Prepare(DuelView view,IReadOnlyList<Contact> eligible,
            int x,int y,int minimumPitch,int quarterTurns=0,int searchRings=DiamondRings)
        {
            if (searchRings<1) throw new ArgumentOutOfRangeException(nameof(searchRings));
            if (view.PublicAudience || !view.InPlay(view.Seat) || view.Map!=Arena.Ridge ||
                !view.Layout.WorldScale || eligible.Count==0)
                throw new ArgumentException("Expected a player land formation.");
            var contacts=view.Contacts;
            int count=eligible.Count;
            if(count>contacts.Length) throw InvalidMember();
            using var rows=new RidgeCapacity.Scratch<Member>(contacts.Length);
            var members=rows.Items.Slice(0,count);
            var occupied=rows.Items.Slice(count);
            int held=0;
            long sx=0,sy=0;
            // Keep the index and its selected bits local to this authorized
            // report. A reused ID on another cut does not authorize its row.
            using(var selected=new RidgeCapacity.Scratch<bool>(contacts.Length))
            {
                var flags=selected.Items;
                flags.Clear();
                for(int i=0;i<count;i++)
                {
                    var c=eligible[i];
                    int row=c==null ? -1 : view.ReportedPosition(c.Id);
                    if(row<0 || flags[row] || !ReferenceEquals(c,contacts[row])) throw InvalidMember();
                    flags[row]=true;
                }
                int next=0;
                for(int i=0;i<contacts.Length;i++)
                {
                    var u=contacts[i];
                    if (!view.Controls(u.Seat) || u.Health<=0 || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind))
                    {
                        if(flags[i]) throw InvalidMember();
                        continue;
                    }
                    if(flags[i])
                    {
                        if(u.BuildTicks!=0 || RidgeActions.MarchNeed(view,u).Length!=0) throw InvalidMember();
                        members[next++]=new Member(u.Id,u.Kind,u.X,u.Y);
                        sx+=u.X;
                        sy+=u.Y;
                    }
                    else if(u.Seat==view.Seat) occupied[held++]=new Member(u.Id,u.Kind,u.TargetX,u.TargetY);
                }
            }
            return Prepare(view.Layout,members,occupied.Slice(0,held),sx,sy,x,y,minimumPitch,quarterTurns,searchRings);

            static ArgumentException InvalidMember() =>
                new ArgumentException("Ineligible, repeated or stale formation member.",nameof(eligible));
        }

        internal static Result Prepare(RidgeMap layout,ReadOnlySpan<Member> members,ReadOnlySpan<Member> occupied,
            long sx,long sy,int x,int y,int minimumPitch,int quarterTurns,int searchRings=DiamondRings)
        {
            int count=members.Length;
            // A scattered selection must still converge on the clicked area.
            // Use the issuing desk's search envelope as a floor. Large
            // formations still need enough room for all their members.
            long reach=(long)Math.Max(searchRings,2*(int)Math.Ceiling(Math.Sqrt(count)))*minimumPitch;
            return Assign(layout.Scale,minimumPitch,members,occupied,
                (kind,tx,ty)=>Math.Abs((long)tx-x)+Math.Abs((long)ty-y)<=reach &&
                    !layout.Blocked(tx,ty) && RidgeConvoy.Fits(layout,kind,tx,ty),
                (int)(sx/count),(int)(sy/count),x,y,quarterTurns);
        }

        private static int Floor(long coordinate,int span) =>
            checked((int)(coordinate>=0 ? coordinate/span : -1-((-1-coordinate)/span)));

        // One fixed row per eligible or reserved member. The cell table has
        // at least two buckets per row, so every unsuccessful search reaches
        // an empty bucket. A collision never replaces a different coordinate.
        // Links are one-based and preserve insertion order within a cell.
        private readonly struct Reservations : IDisposable
        {
            private struct Cell
            {
                internal int X,Y,First,Last;
            }
            private struct Row
            {
                internal Member Slot;
                internal int Next;
            }

            private readonly Cell[] cells;
            private readonly Row[] rows;
            private readonly int width, length;

            internal Reservations(int count,int width)
            {
                this.width=width;
                length=checked(2*count);
                cells=ArrayPool<Cell>.Shared.Rent(length);
                rows=ArrayPool<Row>.Shared.Rent(count);
                Array.Clear(cells,0,length);
                Array.Clear(rows,0,count);
            }
            public void Dispose()
            {
                ArrayPool<Row>.Shared.Return(rows,clearArray:true);
                ArrayPool<Cell>.Shared.Return(cells,clearArray:true);
            }

            internal Member this[int index] => rows[index].Slot;

            private ref Cell Bucket(int x,int y)
            {
                uint hash=unchecked((uint)x*73856093u ^ (uint)y*19349663u);
                int i=(int)(hash%(uint)length);
                while(cells[i].First!=0 && (cells[i].X!=x || cells[i].Y!=y))
                    if(++i==length) i=0;
                return ref cells[i];
            }

            internal void Reserve(int index,Member member)
            {
                int x=Floor(member.X,width),y=Floor(member.Y,width);
                ref var cell=ref Bucket(x,y);
                if(cell.First==0)
                {
                    cell.X=x; cell.Y=y;
                    cell.First=index+1;
                }
                else rows[cell.Last-1].Next=index+1;
                cell.Last=index+1;
                rows[index].Slot=member;
            }

            internal bool Clear(Member member,RidgeScaleSnapshot scale,int pitch,Result result)
            {
                int cx=Floor(member.X,width),cy=Floor(member.Y,width);
                for(int j=-1;j<=1;j++)
                for(int i=-1;i<=1;i++)
                for(int p=Bucket(cx+i,cy+j).First;p!=0;p=rows[p-1].Next)
                {
                    ref var other=ref rows[p-1].Slot;
                    result.Comparisons++;
                    long gap=Math.Max(pitch,scale.Gap(member.Kind,other.Kind));
                    long dx=(long)member.X-other.X,dy=(long)member.Y-other.Y;
                    if(Math.Abs(dx)<gap && Math.Abs(dy)<gap && dx*dx+dy*dy<gap*gap) return false;
                }
                return true;
            }
        }

        // The reference point can stay fixed when members join. A caller can
        // also pass previous destinations to repair a plan after ground changes.
        // Quarter turns rotate positions, independent of actor facing or travel.
        public static Result Assign(RidgeScaleSnapshot scale,int pitch,
            ReadOnlySpan<Member> members,ReadOnlySpan<Member> reserved,
            Func<Hull,int,int,bool> fits,int originX,int originY,int aimX,int aimY,int quarterTurns=0)
        {
            if (pitch<=0 || (uint)quarterTurns>3) throw new ArgumentOutOfRangeException();
            var result=new Result();
            if (members.Length==0) return result;
            // The result owns this ordered snapshot. Compact it in place
            // after placement so neither sorting nor a callback edits input.
            var ordered=result.Assigned;
            ordered.Capacity=members.Length;
            bool sorted=true;
            var kinds=new HashSet<Hull>();
            for (int i=0;i<members.Length;i++)
            {
                var member=members[i];
                if(i>0 && ordered[i-1].Id>member.Id) sorted=false;
                ordered.Add(member);
                kinds.Add(member.Kind);
            }
            if(!sorted) ordered.Sort((a,b)=>a.Id.CompareTo(b.Id));
            foreach (var site in reserved) kinds.Add(site.Kind);

            // The widest actual pair, including mixed pairs, bounds the
            // neighbourhood. Test the precise gap for every nearby body.
            int width=pitch;
            foreach (var a in kinds)
            foreach (var b in kinds) width=Math.Max(width,scale.Gap(a,b));
            using var taken=new Reservations(checked(ordered.Count+reserved.Length),width);
            for(int i=0;i<reserved.Length;i++) taken.Reserve(ordered.Count+i,reserved[i]);
            bool Place(int index,int x,int y)
            {
                var m=ordered[index];
                result.Probes++;
                if (!fits(m.Kind,x,y)) return false;
                var slot=new Member(m.Id,m.Kind,x,y);
                if(!taken.Clear(slot,scale,pitch,result)) return false;
                taken.Reserve(index,slot);
                return true;
            }

            // Protect the intact footprint first. A replacement must never
            // claim a later member's valid translated or rotated position.
            int span=checked(Side*pitch);
            using var pending=new RidgeCapacity.Scratch<(int index,int rx,int ry)>(ordered.Count);
            int failures=0;
            for (int i=0;i<ordered.Count;i++)
            {
                var m=ordered[i];
                if (m.Id<=0 || i>0 && m.Id==ordered[i-1].Id)
                    throw new ArgumentException("Formation needs unique positive actor IDs.",nameof(members));
                long dx=(long)m.X-originX,dy=(long)m.Y-originY;
                (long x,long y)=quarterTurns switch
                {
                    0=>(dx,dy), 1=>(-dy,dx), 2=>(-dx,-dy), _=>(dy,-dx)
                };
                if (Place(i,checked((int)(aimX+x)),checked((int)(aimY+y)))) continue;
                pending.Items[failures++]=(i,Floor(x+span/2,span),Floor(y+span/2,span));
            }

            if(failures!=0) Repair(pending.Items.Slice(0,failures));
            int assigned=0;
            for (int i=0;i<ordered.Count;i++)
                if (taken[i].Id>0) ordered[assigned++]=taken[i];
            ordered.RemoveRange(assigned,ordered.Count-assigned);
            return result;

            void Repair(ReadOnlySpan<(int index,int rx,int ry)> repair)
            {
                // A region's local slots are shared by all displaced members of
                // each kind. Occupancy only grows, so a rejected slot cannot
                // become legal for another member of that kind during this plan.
                var cursor=new Dictionary<(int,int,Hull),int>();
                bool Region(int index,int rx,int ry)
                {
                    var key=(rx,ry,ordered[index].Kind);
                    if (!cursor.TryGetValue(key,out int next)) result.RepairRegions++;
                    while (next<LocalCapacity)
                    {
                        var (column,row)=LocalSlots[next++];
                        int x=checked(aimX+(rx*Side+column-Side/2)*pitch);
                        int y=checked(aimY+(ry*Side+row-Side/2)*pitch);
                        if (!Place(index,x,y)) continue;
                        cursor[key]=next;
                        return true;
                    }
                    cursor[key]=next;
                    return false;
                }
                foreach (var (index,rx,ry) in repair) Region(index,rx,ry);

                // Visit overflow regions from the aim outward. The search
                // footprint grows with population. Exhaustion is reported, never
                // interpreted as proof that the rest of the map is impassable.
                int radius=(int)Math.Ceiling(Math.Sqrt(ordered.Count)/Side);
                Dictionary<Hull,RingCursor>? overflow=null;
                foreach (var (index,_,_) in repair)
                {
                    if (taken[index].Id==0)
                    {
                        var kind=ordered[index].Kind;
                        overflow??=new Dictionary<Hull,RingCursor>();
                        overflow.TryGetValue(kind,out var scan);
                        while (scan.Ring<=radius)
                        {
                            var (x,y)=scan.Current();
                            if (Region(index,x,y)) break;
                            scan.Advance();
                        }
                        overflow[kind]=scan;
                    }
                    if (taken[index].Id>0) result.Displaced.Add(ordered[index].Id);
                    else result.Unassigned.Add(ordered[index].Id);
                }
            }
        }
    }

    public sealed partial class Duel
    {
        // Only selected, owned land crews need private readiness. All other
        // owner reservations contribute just their reported destination.
        internal RidgeFormation.Result? ArmyPlan(int seat,RidgeArmyGesture command,int[] group)
        {
            if(!layout.WorldScale) return null;
            if(!InPlay(seat)) return new RidgeFormation.Result();
            var query=new RuleQuery(this,seat);
            var roster=units.ForSeat(seat).Actors;
            using var rows=new RidgeCapacity.Scratch<RidgeFormation.Member>(roster.Count);
            var items=rows.Items;
            var chosen=new HashSet<int>();
            long sx=0,sy=0;
            foreach(int id in group)
            {
                var actor=Find(id);
                if(actor==null || actor.Seat!=seat || actor.Health<=0 || actor.BuildTicks!=0 ||
                    !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind)) continue;
                var c=query.Contact(id);
                if(c==null || RidgeActions.MarchReadiness(c).Length!=0 || !chosen.Add(id)) continue;
                items[chosen.Count-1]=new RidgeFormation.Member(id,c.Kind,c.X,c.Y);
                sx+=c.X;
                sy+=c.Y;
            }
            int count=chosen.Count;
            if(count==0) return new RidgeFormation.Result();
            var members=items.Slice(0,count);
            var map=query.Layout;
            if(map.Blocked(command.X,command.Y))
            {
                var blocked=new RidgeFormation.Result();
                foreach(var c in members) blocked.Unassigned.Add(c.Id);
                blocked.Unassigned.Sort();
                return blocked;
            }
            bool opening=layout.FreePlacement && !BothReady;
            int next=count;
            foreach(var u in roster)
            {
                if(u.Health<=0 || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind) || chosen.Contains(u.Id))
                    continue;
                var claim=ReportedDestination(u,opening);
                items[next++]=new RidgeFormation.Member(u.Id,u.Kind,claim.X,claim.Y);
            }
            return RidgeFormation.Prepare(map,members,items.Slice(count,next-count),sx,sy,
                command.X,command.Y,command.Spacing,command.Turns);
        }
    }
}
