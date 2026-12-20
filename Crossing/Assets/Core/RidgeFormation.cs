#nullable enable
using System;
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

        // Re-read membership from the authorized report. A Contact from a
        // stale, rival or all-seats view must never supply a point or radius.
        public static Result Prepare(DuelView view,IReadOnlyList<Contact> eligible,
            int x,int y,int minimumPitch,int quarterTurns=0,int searchRings=DiamondRings)
        {
            if (searchRings<1) throw new ArgumentOutOfRangeException(nameof(searchRings));
            if (view.PublicAudience || !RidgeSeats.Player(view.Seat) || view.Map!=Arena.Ridge ||
                !view.Layout.WorldScale || eligible.Count==0)
                throw new ArgumentException("Expected a player land formation.");
            var selected=new HashSet<Contact>(eligible);
            var members=new List<Member>(eligible.Count);
            var occupied=new List<Member>();
            long sx=0,sy=0;
            foreach (var u in view.Units)
            {
                if (u.Seat!=view.Seat || u.Health<=0 || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind))
                    continue;
                if (selected.Contains(u) && u.BuildTicks==0 && RidgeActions.MarchNeed(view,u).Length==0)
                {
                    members.Add(new Member(u.Id,u.Kind,u.X,u.Y));
                    sx+=u.X;
                    sy+=u.Y;
                }
                else occupied.Add(new Member(u.Id,u.Kind,u.TargetX,u.TargetY));
            }
            if (members.Count!=eligible.Count)
                throw new ArgumentException("Ineligible, repeated or stale formation member.",nameof(eligible));
            // A scattered selection must still converge on the clicked area.
            // Use the issuing desk's search envelope as a floor. Large
            // formations still need enough room for all their members.
            long reach=(long)Math.Max(searchRings,2*(int)Math.Ceiling(Math.Sqrt(members.Count)))*minimumPitch;
            return Assign(view.Layout.Scale,minimumPitch,members,occupied,
                (kind,tx,ty)=>Math.Abs((long)tx-x)+Math.Abs((long)ty-y)<=reach &&
                    !view.Layout.Blocked(tx,ty) && RidgeConvoy.Fits(view.Layout,kind,tx,ty),
                (int)(sx/members.Count),(int)(sy/members.Count),x,y,quarterTurns);
        }

        // The reference point can stay fixed when members join. A caller can
        // also pass previous destinations to repair a plan after ground changes.
        // Quarter turns rotate positions, independent of actor facing or travel.
        public static Result Assign(RidgeScaleSnapshot scale,int pitch,
            IReadOnlyList<Member> members,IReadOnlyList<Member> reserved,
            Func<Hull,int,int,bool> fits,int originX,int originY,int aimX,int aimY,int quarterTurns=0)
        {
            if (pitch<=0 || (uint)quarterTurns>3) throw new ArgumentOutOfRangeException();
            var result=new Result();
            if (members.Count==0) return result;
            var ordered=new Member[members.Count];
            var kinds=new HashSet<Hull>();
            for (int i=0;i<ordered.Length;i++)
            {
                ordered[i]=members[i];
                kinds.Add(ordered[i].Kind);
            }
            Array.Sort(ordered,(a,b)=>a.Id.CompareTo(b.Id));
            foreach (var site in reserved) kinds.Add(site.Kind);

            // The widest actual pair, including mixed pairs, bounds the
            // neighbourhood. Test the precise gap for every nearby body.
            int width=pitch;
            foreach (var a in kinds)
            foreach (var b in kinds) width=Math.Max(width,scale.Gap(a,b));
            var taken=new Dictionary<(int,int),List<Member>>();
            static int Floor(long coordinate,int span) =>
                checked((int)(coordinate>=0 ? coordinate/span : -1-((-1-coordinate)/span)));
            void Reserve(Member m)
            {
                var key=(Floor(m.X,width),Floor(m.Y,width));
                if (!taken.TryGetValue(key,out var bucket)) taken.Add(key,bucket=new List<Member>());
                bucket.Add(m);
            }
            foreach (var site in reserved) Reserve(site);
            var slots=new Member?[ordered.Length];
            bool Place(int index,int x,int y)
            {
                var m=ordered[index];
                result.Probes++;
                if (!fits(m.Kind,x,y)) return false;
                int cx=Floor(x,width),cy=Floor(y,width);
                for (int j=-1;j<=1;j++)
                for (int i=-1;i<=1;i++)
                {
                    if (!taken.TryGetValue((cx+i,cy+j),out var bucket)) continue;
                    foreach (var other in bucket)
                    {
                        result.Comparisons++;
                        long gap=Math.Max(pitch,scale.Gap(m.Kind,other.Kind));
                        long dx=(long)x-other.X,dy=(long)y-other.Y;
                        if (Math.Abs(dx)<gap && Math.Abs(dy)<gap && dx*dx+dy*dy<gap*gap) return false;
                    }
                }
                var slot=new Member(m.Id,m.Kind,x,y);
                slots[index]=slot;
                Reserve(slot);
                return true;
            }

            // Protect the intact footprint first. A replacement must never
            // claim a later member's valid translated or rotated position.
            int span=checked(Side*pitch);
            var repair=new List<(int index,int rx,int ry)>();
            for (int i=0;i<ordered.Length;i++)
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
                repair.Add((i,Floor(x+span/2,span),Floor(y+span/2,span)));
            }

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
                    int x=checked(aimX+(rx*Side+next%Side-Side/2)*pitch);
                    int y=checked(aimY+(ry*Side+next/Side-Side/2)*pitch);
                    next++;
                    if (!Place(index,x,y)) continue;
                    cursor[key]=next;
                    return true;
                }
                cursor[key]=next;
                return false;
            }
            foreach (var (index,rx,ry) in repair) Region(index,rx,ry);

            // Allocate overflow regions from the aim outward. The search
            // footprint grows with population. Exhaustion is reported, never
            // interpreted as proof that the rest of the map is impassable.
            int radius=(int)Math.Ceiling(Math.Sqrt(ordered.Length)/Side);
            IEnumerable<(int,int)> Regions()
            {
                yield return (0,0);
                for (int r=1;r<=radius;r++)
                for (int k=-r;k<r;k++)
                {
                    yield return (r,k);
                    yield return (-k,r);
                    yield return (-r,-k);
                    yield return (k,-r);
                }
            }
            var regions=new List<(int x,int y)>(Regions());
            var overflow=new Dictionary<Hull,int>();
            foreach (var (index,_,_) in repair)
            {
                if (!slots[index].HasValue)
                {
                    var kind=ordered[index].Kind;
                    overflow.TryGetValue(kind,out int r);
                    while (r<regions.Count && !Region(index,regions[r].x,regions[r].y)) r++;
                    overflow[kind]=r;
                }
                if (slots[index].HasValue) result.Displaced.Add(ordered[index].Id);
                else result.Unassigned.Add(ordered[index].Id);
            }
            for (int i=0;i<slots.Length;i++)
                if (slots[i] is Member slot) result.Assigned.Add(slot);
            return result;
        }
    }
}
