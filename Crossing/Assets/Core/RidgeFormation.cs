#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;

namespace Crossing
{
    // Route and destination planning. The caller supplies eligible members, known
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
        internal struct RingCursor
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

        public enum RouteChoice : byte { Fastest, Covered, ScoutsAhead }

        // Everything here is a prediction from one seat's current report.
        // A scout request leaves every other selected member's intent alone.
        public readonly struct MarchReport
        {
            public readonly bool Available,Narrowed;
            public readonly int Eligible,Moving,Scouts,ExposedMm;
            public bool CanScout=>Scouts>0 && Scouts<Eligible;
            public bool Exposed=>ExposedMm>0;
            private readonly (int X,int Y) via;
            public bool Guided=>via!=default;
            private readonly IReadOnlyList<(int X,int Y)>? path;
            private readonly IReadOnlyList<((int X,int Y) From,(int X,int Y) To)>? gaps;
            private readonly string? hint;
            public string Hint=>hint??"Choose a land crew and a reachable destination.";
            public IReadOnlyList<(int X,int Y)> Path=>path??Array.Empty<(int,int)>();
            public IReadOnlyList<((int X,int Y) From,(int X,int Y) To)> Gaps=>
                gaps??Array.Empty<((int,int),(int,int))>();

            internal MarchReport(int eligible,int scouts,string reason)
            {
                this=default;
                Eligible=eligible; Scouts=scouts; hint=reason;
            }

            internal MarchReport(int eligible,int moving,int scouts,Course course,RouteChoice choice)
            {
                Available=true; Narrowed=course.Narrowed;
                Eligible=eligible; Moving=moving; Scouts=scouts; ExposedMm=course.Open;
                path=course.Path; gaps=course.Gaps; via=course.Via;
                string label=choice==RouteChoice.ScoutsAhead ? "Scouts only" :
                    choice==RouteChoice.Covered ? "Cover preferred" : "Fastest known";
                hint=label+(Narrowed ? " · Narrow then reform" : "")+
                    (ExposedMm>0 ? $" · {(ExposedMm+999)/1000} m exposed" : " · No open crossing seen");
            }

            // One fixed-size command per member even across a constriction.
            // The turn is consumed en route. Each member still has its own slot.
            public Directive Guide(Directive d)
            {
                if(!Guided || d.Action!=Maneuver.March || (d.Flags&(OrderFlags.Append|OrderFlags.Exact))!=0 ||
                    (d.X,d.Y)==via) return d;
                return new Directive(d.Action,d.Unit,d.X,d.Y,d.Heading,d.Flags|OrderFlags.Via,via.X,via.Y);
            }
        }

        internal sealed class Course
        {
            internal (int X,int Y) Via;
            internal bool Narrowed;
            internal long Length;
            internal int Open,Patchy;
            internal readonly List<(int X,int Y)> Path=new();
            internal readonly List<((int X,int Y) From,(int X,int Y) To)> Gaps=new();
        }

        public static MarchReport Chart(DuelView view,IReadOnlyList<Contact> pending,
            int x,int y,RouteChoice choice,OrderFlags flags=OrderFlags.None)
        {
            if(view.IsAllSeatsObserver || view.Map!=Arena.Ridge || !view.InPlay(view.Seat) ||
                pending.Count==0 || pending.Count>RidgeCapacity.Walkers || pending.Count>view.Contacts.Length) return default;
            using var scratch=new RidgeCapacity.Scratch<Member>(pending.Count);
            var members=scratch.Items.Slice(0,pending.Count);
            var chosen=new HashSet<int>();
            for(int i=0;i<members.Length;i++)
            {
                var c=pending[i];
                if(c==null || !ReferenceEquals(c,view.ReportedContact(c.Id)) || !chosen.Add(c.Id) ||
                    !view.Controls(c.Seat) || c.Health<=0 || RidgeStats.Marine(c.Kind) ||
                    RidgeActions.MarchNeed(view,c).Length!=0) return default;
                members[i]=new Member(c.Id,c.Kind,c.X,c.Y);
            }
            return PlanRoute(view.Layout,members,x,y,choice,flags);
        }

        // The centreline uses the actual turning, grade and root clearances.
        // Share it by hull, independently of the number of selected actors.
        internal static MarchReport PlanRoute(RidgeMap map,ReadOnlySpan<Member> group,
            int x,int y,RouteChoice choice,OrderFlags flags)
        {
            int count=group.Length,scouts=0,moving=0,wall=0,pitch=0;
            long sx=0,sy=0;
            var kinds=new List<Hull>();
            bool scoutOnly=choice==RouteChoice.ScoutsAhead;
            foreach(var u in group)
            {
                if(u.Kind==Hull.Scout) scouts++;
                else if(scoutOnly) continue;
                moving++;
                sx+=u.X; sy+=u.Y;
                if(kinds.Contains(u.Kind)) continue;
                kinds.Add(u.Kind);
                wall=Math.Max(wall,map.Scale.Wall(u.Kind));
                pitch=Math.Max(pitch,map.Scale.Gap(u.Kind,u.Kind));
            }
            MarchReport Refuse(string reason)=>new MarchReport(count,scouts,reason);
            if((uint)choice>(uint)RouteChoice.ScoutsAhead || !DirectiveCodec.KnownFlags(flags) ||
                (flags&(OrderFlags.Exact|OrderFlags.Append|OrderFlags.Via|OrderFlags.Reset))!=0)
                return Refuse("Use an immediate formation move for a route preview.");
            if(moving==0) return Refuse(scoutOnly ? "Select a scout first." : "Select a land crew.");
            if(!map.Contains(x,y) || map.Blocked(x,y)) return Refuse("Choose a clear land destination.");
            kinds.Sort((a,b)=>
            {
                int side=map.Scale.Wall(b).CompareTo(map.Scale.Wall(a));
                if(side==0) side=map.TurnGrade(a).CompareTo(map.TurnGrade(b));
                return side==0 ? a.CompareTo(b) : side;
            });
            // An actual support near the centroid avoids anchoring a
            // scattered selection in a lake, tree or unobserved structure.
            Member lead=default;
            long nearest=long.MaxValue;
            foreach(var u in group)
            {
                if(u.Kind!=kinds[0]) continue;
                long dx=u.X-sx/moving,dy=u.Y-sy/moving,d=dx*dx+dy*dy;
                if(d<nearest || d==nearest && u.Id<lead.Id) { lead=u; nearest=d; }
            }
            (int X,int Y) start=(lead.X,lead.Y),aim=(x,y);
            // Use the width of one actual formation region. Distant
            // reservations must not turn a nearby tree into a bottleneck.
            int radius=wall+(Math.Min(Side,(int)Math.Ceiling(Math.Sqrt(moving)))-1)*pitch/2;
            var best=Trace(map,kinds,start,aim,default,radius,moving);
            if(best==null)
                return Refuse(scouts>0 && scouts<count ? "No common route. Try sending scouts ahead." :
                    "No known route for the whole group.");
            if(choice==RouteChoice.Covered && best.Open+best.Patchy>0)
            {
                // Sample the two edges of the largest break in overhead
                // cover. Search in terrain cells, no scan of the forest.
                var a=start; var b=aim;
                long longest=0;
                foreach(var gap in best.Gaps)
                {
                    long dx=gap.To.X-gap.From.X,dy=gap.To.Y-gap.From.Y,d=dx*dx+dy*dy;
                    if(d>longest) { longest=d; a=gap.From; b=gap.To; }
                }
                double len=Math.Sqrt((double)(b.X-a.X)*(b.X-a.X)+(double)(b.Y-a.Y)*(b.Y-a.Y));
                for(int sign=-1;len>0 && sign<=1;sign+=2)
                {
                    (int X,int Y) candidate=default;
                    var roof=RidgeMap.Canopy.Open;
                    for(int offset=RidgeMap.ReliefPitch;offset<=Math.Min(len,map.CanopyHeight);offset+=RidgeMap.ReliefPitch)
                    {
                        int tx=(a.X+b.X)/2+(int)Math.Round((a.Y-b.Y)*sign*offset/len);
                        int ty=(a.Y+b.Y)/2+(int)Math.Round((b.X-a.X)*sign*offset/len);
                        if(!map.Contains(tx,ty) || (tx,ty)==default || (tx,ty)==aim || (tx,ty)==start) continue;
                        var cover=map.Overhead(tx,ty);
                        if(cover<=roof || !TurnFits(map,kinds,tx,ty)) continue;
                        candidate=(tx,ty); roof=cover;
                        if(cover==RidgeMap.Canopy.Continuous) break;
                    }
                    if(candidate==default) continue;
                    var trial=Trace(map,kinds,start,aim,candidate,radius,moving);
                    if(trial!=null && (trial.Open,trial.Patchy,trial.Length).CompareTo(
                        (best.Open,best.Patchy,best.Length))<0) best=trial;
                }
            }
            // A shared centreline is insufficient for detached members
            // beyond a known obstruction. Prove each approach on the same
            // seat map, sharing local reachability inside a terrain tile.
            if(moving>1 && !CanJoin(map,group,scoutOnly,best.Via==default ? aim : best.Via))
                return Refuse("A crew cannot join the route. Regroup or select scouts.");
            return new MarchReport(count,moving,scouts,best,choice);
        }

        private static bool TurnFits(RidgeMap map,List<Hull> kinds,int x,int y)
        {
            foreach(var kind in kinds) if(!RidgeConvoy.Fits(map,kind,x,y)) return false;
            return true;
        }

        private static bool CanJoin(RidgeMap map,ReadOnlySpan<Member> group,bool scouts,(int X,int Y) turn)
        {
            var joined=new Dictionary<(Hull,int,int),Member>();
            foreach(var u in group)
            {
                if(scouts && u.Kind!=Hull.Scout) continue;
                var tile=(u.Kind,u.X>>RidgeTileRanges.Shift,u.Y>>RidgeTileRanges.Shift);
                if(joined.TryGetValue(tile,out var neighbour) &&
                    RidgeConvoy.Clear(map,u.Kind,u.X,u.Y,neighbour.X,neighbour.Y)) continue;
                if(!RidgeConvoy.Clear(map,u.Kind,u.X,u.Y,turn.X,turn.Y) &&
                    Duel.FieldRoute(u.X,u.Y,turn.X,turn.Y,map,u.Kind)==null) return false;
                joined[tile]=u;
            }
            return true;
        }

        private static Course? Trace(RidgeMap map,List<Hull> kinds,(int X,int Y) start,(int X,int Y) aim,
            (int X,int Y) turn,int radius,int moving)
        {
            // A wider turning envelope and a steeper permissible grade
            // are different constraints. Test the complete mixed sweep.
            Course? best=null;
            foreach(var kind in kinds)
            {
                var path=turn==default ? Duel.FieldRoute(start.X,start.Y,aim.X,aim.Y,map,kind) :
                    Duel.FieldRoute(turn.X,turn.Y,aim.X,aim.Y,map,kind);
                if(path==null) continue;
                if(turn!=default)
                {
                    var first=Duel.FieldRoute(start.X,start.Y,turn.X,turn.Y,map,kind);
                    if(first==null) continue;
                    Battlefield.Prepend(null,path,first);
                }
                var trial=new Course { Via=turn };
                trial.Path.Add(start);
                bool legal=true;
                foreach(var point in path)
                {
                    var p=trial.Path[trial.Path.Count-1];
                    if(p==point) continue;
                    foreach(var hull in kinds)
                        if(!RidgeConvoy.Clear(map,hull,p.X,p.Y,point.X,point.Y)) { legal=false; break; }
                    if(!legal) break;
                    trial.Path.Add(point);
                    Inspect(map,trial,p,point,radius,moving>1,aim,kinds);
                }
                if(!legal || trial.Path[trial.Path.Count-1]!=aim) continue;
                if(best==null || trial.Length<best.Length) best=trial;
                if(trial.Path.Count<=2 || turn!=default && trial.Path.Count==3) break;
            }
            return best;
        }

        private static void Inspect(RidgeMap map,Course trial,(int X,int Y) a,(int X,int Y) b,
            int radius,bool group,(int X,int Y) aim,List<Hull> kinds)
        {
            long dx=b.X-a.X,dy=b.Y-a.Y;
            int length=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));
            trial.Length+=length;
            int n=(length+RidgeMap.ReliefPitch-1)/RidgeMap.ReliefPitch;
            var previous=a;
            bool open=false;
            for(int i=1;i<=n;i++)
            {
                var p=(X:a.X+(int)(dx*i/n),Y:a.Y+(int)(dy*i/n));
                var mid=(X:(previous.X+p.X)/2,Y:(previous.Y+p.Y)/2);
                int distance=(int)((long)length*i/n-(long)length*(i-1)/n);
                var sky=map.Overhead(mid.X,mid.Y);
                if(sky==RidgeMap.Canopy.Open)
                {
                    trial.Open+=distance;
                    if(open) trial.Gaps[trial.Gaps.Count-1]=(trial.Gaps[trial.Gaps.Count-1].From,p);
                    else trial.Gaps.Add((previous,p));
                }
                if(sky==RidgeMap.Canopy.Patchy) trial.Patchy+=distance;
                open=sky==RidgeMap.Canopy.Open;
                if(group && (!trial.Narrowed || trial.Via==default) && !map.WoodlandClear(previous.X,previous.Y,p.X,p.Y,radius,radius))
                {
                    // Enter single file on the shared approach. Orders
                    // keep their individual exit slots for reformation.
                    if(trial.Via==default && mid!=default && mid!=aim && mid!=trial.Path[0] &&
                        TurnFits(map,kinds,mid.X,mid.Y)) trial.Via=mid;
                    trial.Narrowed=trial.Via!=default;
                }
                previous=p;
            }
        }

        // A slot refusal and a send interruption are distinct. These are
        // local facts only, never an acknowledgement from the authority.
        public readonly struct Preview
        {
            public readonly int Eligible, Sent;
            public readonly bool Regional;
            public readonly MarchReport Route;
            public readonly IReadOnlyList<int> Unassigned, Unsent, Displaced;

            public Preview(int eligible,int sent,bool regional,IReadOnlyList<int> unassigned,
                IReadOnlyList<int> unsent,IReadOnlyList<int> displaced,MarchReport route=default)
            {
                if ((uint)eligible>RidgeCapacity.Walkers || (uint)sent>eligible ||
                    unassigned.Count+unsent.Count!=eligible-sent || displaced.Count>eligible-unassigned.Count)
                    throw new ArgumentOutOfRangeException(nameof(eligible));
                Eligible=eligible; Sent=sent; Regional=regional; Route=route;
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
            public MarchReport Route { get; internal set; }
            public long Probes { get; internal set; }
            public long Comparisons { get; internal set; }
            public int RepairRegions { get; internal set; }
        }

        // The desk has already filtered and sorted this exact move.
        // Reuse clearance locally. No proof travels with a directive.
        public static int WriteExact(RidgeMap map,List<Contact> pending,int x,int y,bool water,
            Func<Directive,bool> send)
        {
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
            if (view.IsAllSeatsObserver || !view.InPlay(view.Seat) || view.Map!=Arena.Ridge || eligible.Count==0)
                throw new ArgumentException("Expected a player land formation.");
            var contacts=view.Contacts;
            int count=eligible.Count;
            if(count>RidgeCapacity.Walkers || count>contacts.Length) throw InvalidMember();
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
        internal readonly struct Reservations : IDisposable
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

            internal bool Clear(Member member,RidgeScaleSnapshot scale,int pitch,Result? result,bool exceptSelf=false)
            {
                int cx=Floor(member.X,width),cy=Floor(member.Y,width);
                for(int j=-1;j<=1;j++)
                for(int i=-1;i<=1;i++)
                for(int p=Bucket(cx+i,cy+j).First;p!=0;p=rows[p-1].Next)
                {
                    ref var other=ref rows[p-1].Slot;
                    if(result!=null) result.Comparisons++;
                    if(exceptSelf && member.Id==other.Id) continue;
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
        // A route hint never grants admission. Check both legs on the
        // current seat map before replacing any prior intent. Keeping a
        // single ordinary path preserves the assigned slot across retries.
        private bool MarchRoute(Unit actor,Directive order,ref OrderDecision decision)
        {
            // A bounded miss says nothing about the requested destination.
            // Preserve the current intent and keep the refusal local to this order.
            if((order.Flags&OrderFlags.Via)==0)
            {
                bool accepted=RidgeRoute(actor,order.X,order.Y,out bool incomplete);
                return incomplete ? decision.Refuse(RidgeReason.SearchIncomplete) : accepted;
            }
            if(actor.Speed<=0 || RidgeStats.Marine(actor.Kind)) return false;
            var map=PassagePlan(actor,actor.X,actor.Y);
            int x=order.X2,y=order.Y2;
            if(!RidgeConvoy.Fits(map,actor.Kind,x,y) || !map.Contains(order.X,order.Y))
                return RouteResult(actor,RidgeRouteSignal.DestinationInvalid,false);
            bool large=RidgeConvoy.Large(actor.Kind);
            var first=RidgeConvoy.PlanLeg(this,map,actor.Kind,actor.X,actor.Y,x,y,
                heading:large ? TravelHeading(actor) : -1);
            var approach=first.AsStack();
            if(approach==null) return MarchFailure(actor,first.Resolution,ref decision);
            var last=RidgeConvoy.PlanLeg(this,map,actor.Kind,x,y,order.X,order.Y);
            var departure=last.AsStack();
            if(departure==null) return MarchFailure(actor,last.Resolution,ref decision);
            if(!large && UsesTrafficLanes(map))
            {
                approach=TrafficLanes(approach,actor.X,actor.Y,map,actor.Kind);
                departure=TrafficLanes(departure,x,y,map,actor.Kind);
            }
            Battlefield.Prepend(this,departure,approach);
            actor.SetPath(departure);
            actor.TargetX=order.X;
            actor.TargetY=order.Y;
            actor.Retry=actor.Stalled=actor.AvoidId=actor.Turn=0;
            return RouteResult(actor,RidgeRouteSignal.Planned,true);
        }

        private bool MarchFailure(Unit actor,Battlefield.RouteResolution result,ref OrderDecision decision)
        {
            if(result!=Battlefield.RouteResolution.Incomplete)
                return RouteResult(actor,RidgeRouteSignal.Failed,false);
            decision.Refuse(RidgeReason.SearchIncomplete);
            return RouteResult(actor,RidgeRouteSignal.SearchIncomplete,false);
        }

        // Only selected, owned land crews need private readiness. All other
        // owner reservations contribute just their reported destination.
        internal RidgeFormation.Result ArmyPlan(int seat,RidgeArmyGesture command,int[] group)
        {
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
            bool opening=layout.FreePlacement && !AllActiveSeatsReady;
            int next=count;
            foreach(var u in roster)
            {
                if(u.Health<=0 || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind) || chosen.Contains(u.Id))
                    continue;
                var claim=ReportedDestination(u,opening);
                items[next++]=new RidgeFormation.Member(u.Id,u.Kind,claim.X,claim.Y);
            }
            var plan=RidgeFormation.Prepare(map,members,items.Slice(count,next-count),sx,sy,
                command.X,command.Y,command.Spacing,command.Turns);
            if((command.Flags&OrderFlags.Append)==0)
                foreach(var u in members)
                {
                    if(u.Kind==members[0].Kind) continue;
                    plan.Route=RidgeFormation.PlanRoute(map,members,command.X,command.Y,
                        RidgeFormation.RouteChoice.Fastest,command.Flags);
                    if(!plan.Route.Available || plan.Unassigned.Count!=0)
                    {
                        foreach(var slot in plan.Assigned) plan.Unassigned.Add(slot.Id);
                        plan.Unassigned.Sort(); plan.Assigned.Clear(); plan.Displaced.Clear();
                    }
                    break;
                }
            return plan;
        }
    }
}
