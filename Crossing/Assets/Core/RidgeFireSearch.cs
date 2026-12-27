#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class RidgeOpponent
        {
            // Combat and AI share the exact firing surfaces. The search
            // changes the order in which we can reject impossible shots.
            static partial void IndexedQuery(bool guns);
            static partial void IndexedSurface(bool gun);

            private static int Rank(Hull gun,Contact enemy,DuelView view,ref HashSet<int>? jammers)
            {
                bool building=!RidgeStats.Mobile(enemy.Kind);
                int priority = building && gun == Hull.Heavy || gun == Hull.Patrol && enemy.Kind == Hull.Heavy ? 0 :
                    view.Config.Damage(enemy.Kind) > 0 && !building ? 1 : building ? 2 : 3;
                // Only a currently identified jammer may outrank a decoy.
                if(gun==Hull.Patrol && enemy.Kind==Hull.Scout &&
                    (jammers??=Jammers(view)).Contains(enemy.Id)) return 2;
                return PriorityTarget(gun,enemy,priority);
            }

            internal struct Aim
            {
                internal readonly Contact Unit;
                internal readonly Contact[] Seen;
                private readonly DuelView view;
                private readonly long range,chase;
                private const int FiringBonus=4;
                internal long Range => range;
                private int best,priority;
                private long nearest;
                private bool firing;
                internal Contact? Winner => best<0 ? null : Seen[best];

                internal Aim(Contact unit,Contact[] seen,bool defend,DuelView view)
                {
                    Unit=unit; Seen=seen; this.view=view;
                    range=Squared(unit.Reach);
                    chase=defend ? Squared(RidgeAdvance.Sight(view,unit.Kind)+ChaseSeconds*unit.Speed) : long.MaxValue;
                    best=-1; priority=int.MaxValue; nearest=long.MaxValue; firing=false;
                }

                internal int Potential(int rank,long gap) =>
                    gap<=range && Unit.Reach>0 ? rank-FiringBonus : rank;

                internal bool MayWin(int rank,long gap,int minId=int.MinValue)
                {
                    if(gap>chase) return false;
                    rank=Potential(rank,gap);
                    return rank<priority || rank==priority &&
                        (gap<nearest || gap==nearest && (best<0 || minId<=Seen[best].Id));
                }

                internal RidgeShotLine Prepared(int row,in RidgeBody gun,in RidgeBody target) =>
                    RidgeTargeting.FireLine(view,Unit,Seen[row],gun,target);

                internal void Consider(int row,int rank,in RidgeShotLine shot,List<(int Row,bool Fires)>? ties)
                {
                    long distance=shot.Square;
                    if(!MayWin(rank,distance)) return;
                    var enemy=Seen[row];
                    if(!view.Hostile(enemy.Seat)) return;
                    bool marine=RidgeStats.Marine(enemy.Kind) || enemy.Kind==Hull.Dock;
                    if((marine || enemy.Kind==Hull.Scout) && distance>range) return;
                    bool canFire=shot.Within(view.Layout,Unit.Reach);
                    if(marine)
                    {
                        // Compact maps check the centre line for eligibility.
                        // A zero-reach observer may still identify a contact.
                        bool clear=view.Layout.WorldScale
                            ? (Unit.Reach>0 ? canFire : view.Layout.FireLine(shot.X,shot.Y,shot.TX,shot.TY))
                            : view.Layout.FireLine(Unit.X,Unit.Y,enemy.X,enemy.Y);
                        if(!clear) return;
                    }
                    if(canFire) rank-=FiringBonus;
                    if(rank>priority || rank==priority && distance>nearest) return;
                    if(rank==priority && distance==nearest && best>=0)
                    {
                        if(ties!=null)
                        {
                            if(ties.Count==0) ties.Add((best,firing));
                            ties.Add((row,canFire));
                            return;
                        }
                        if(!WinsTargetTie(enemy,Seen[best],canFire)) return;
                    }
                    ties?.Clear();
                    best=row; priority=rank; nearest=distance; firing=canFire;
                }
            }

            private struct FireSearch : IDisposable
            {
                // These are cost crossovers, never limits on the search.
                // On small or short plans sorting costs more than walking
                // the rows. A gun-to-point test is cheaper than a hull pair.
                internal const int TargetPasses=2;
                private const int GunPasses=6;
                internal Columns? Scratch;
                private int scans;
                private long gunWork;
                private FireIndex? index;
                private HashSet<int>? jammers;

                // Charge only actual gun tests. Close combat can answer
                // hundreds of exposure queries from the first few rows.
                internal void Probed(int rows) => gunWork+=rows;

                internal bool CanIndex(DuelView view,Contact[] seen) =>
                    index==null && scans>=0 && seen.Length>=CandidateGrid.MinRoster && view.Layout.WorldScale;

                internal void Build(DuelView view,Contact[] seen)
                {
                    if(Array.TrueForAll(seen,c=>c.WorldScale)) index=new FireIndex(view,seen,ref jammers,Scratch);
                    else scans=-1;
                }

                internal FireIndex? Prepare(DuelView view,Contact[] seen,bool targeting)
                {
                    if(CanIndex(view,seen) && (targeting ? ++scans>TargetPasses : gunWork>=(long)GunPasses*seen.Length))
                        Build(view,seen);
                    return index;
                }

                internal Contact? Target(Contact unit,Contact[] seen,bool defend,DuelView view,ReadOnlySpan<uint> allowed=default)
                {
                    if(seen.Length==0) return null;
                    var aim=new Aim(unit,seen,defend,view);
                    if(unit.WorldScale && Prepare(view,seen,true) is FireIndex tree) return tree.Select(ref aim,allowed);
                    for(int i=0;i<seen.Length;i++)
                    {
                        if(!allowed.IsEmpty && !InArea(allowed,i)) continue;
                        var enemy=seen[i];
                        aim.Consider(i,Rank(unit.Kind,enemy,view,ref jammers),RidgeTargeting.FireLine(view,unit,enemy),null);
                    }
                    return aim.Winner;
                }

                public void Dispose() => index?.Dispose();
            }

            // Every contact comes from this seat's committed report. The
            // tree is disposable broad phase only. Never give an AI access to
            // the simulation's live rows, or persist it across a report cut.
            internal sealed class FireIndex : IDisposable
            {
                internal readonly struct Box
                {
                    private readonly int left,top,right,bottom;

                    internal Box(int x,int y,int dx=0,int dy=0)
                    { left=x-dx; top=y-dy; right=x+dx; bottom=y+dy; }

                    internal Box(in Box a,in Box b)
                    {
                        left=Math.Min(a.left,b.left); top=Math.Min(a.top,b.top);
                        right=Math.Max(a.right,b.right); bottom=Math.Max(a.bottom,b.bottom);
                    }

                    internal static Box Of(in RidgeBody body)
                    {
                        static Box Surface(in RidgeBody b) =>
                            new Box(b.X,b.Y,b.Core.HalfX+b.Radius,b.Core.HalfY+b.Radius);
                        if(body.Parts==1) return Surface(body);
                        var box=Surface(body.Part(0));
                        for(int i=1;i<body.Parts;i++) box=new Box(box,Surface(body.Part(i)));
                        return box;
                    }

                    internal long Gap(in Box other)
                    {
                        // Large overlapping sites can put the opposite
                        // faces farther apart than a signed millimetre delta.
                        long x=Math.Max(0L,Math.Max((long)left-other.right,(long)other.left-right));
                        long y=Math.Max(0L,Math.Max((long)top-other.bottom,(long)other.top-bottom));
                        return x*x+y*y;
                    }
                }

                internal struct Branch
                {
                    internal readonly Box Bounds;
                    internal readonly int Reach,MinId;
                    internal readonly bool Limited;
                    internal bool Defended;
                    internal int Row;
                    private readonly int heavy,patrol,ordinary;

                    internal Branch(in RidgeBody body,DuelView view,Contact c,ref HashSet<int>? jammers)
                    {
                        Defended=false; Row=-1;
                        Bounds=Box.Of(body);
                        MinId=c.Id;
                        Limited=RidgeStats.Marine(c.Kind) || c.Kind is Hull.Dock or Hull.Scout;
                        Reach=view.Hostile(c.Seat) && Decision.Armed(view,c) ? view.Config.Reach(c.Kind) : -1;
                        heavy=Rank(Hull.Heavy,c,view,ref jammers);
                        patrol=Rank(Hull.Patrol,c,view,ref jammers);
                        ordinary=Rank(Hull.Lead,c,view,ref jammers);
                    }

                    internal Branch(in Branch a,in Branch b)
                    {
                        Defended=false; Row=-1;
                        Bounds=new Box(a.Bounds,b.Bounds);
                        Reach=Math.Max(a.Reach,b.Reach);
                        MinId=Math.Min(a.MinId,b.MinId);
                        Limited=a.Limited && b.Limited;
                        heavy=Math.Min(a.heavy,b.heavy);
                        patrol=Math.Min(a.patrol,b.patrol);
                        ordinary=Math.Min(a.ordinary,b.ordinary);
                    }

                    internal int Priority(Hull kind) =>
                        kind==Hull.Heavy ? heavy : kind==Hull.Patrol ? patrol : ordinary;
                }

                // Interleave quantized coordinates only to put neighbours in
                // the same branch. No game distance or tie uses the sort key.
                private static uint Spread(long offset,int span)
                {
                    uint x=(uint)Math.Clamp(offset*ushort.MaxValue/Math.Max(1,span),0,ushort.MaxValue);
                    x=(x | (x<<8)) & 0x00ff00ffu;
                    x=(x | (x<<4)) & 0x0f0f0f0fu;
                    x=(x | (x<<2)) & 0x33333333u;
                    return (x | (x<<1)) & 0x55555555u;
                }

                private readonly int count;
                private bool defense;
                private readonly Columns? scratch;
                private readonly Branch[]? localNodes;
                private Span<Branch> Nodes => scratch!=null
                    ? scratch.Branches.Span.Slice(0,2*count) : localNodes.AsSpan(0,2*count);
                private readonly RidgeBody[] bodies;
                private List<(int Row,bool Fires)>? ties;

                internal FireIndex(DuelView view,Contact[] seen,ref HashSet<int>? jammers,Columns? scratch)
                {
                    count=seen.Length;
                    this.scratch=scratch;
                    bodies=ArrayPool<RidgeBody>.Shared.Rent(count);
                    if(scratch==null) localNodes=ArrayPool<Branch>.Shared.Rent(checked(2*count));
                    // Array.Sort takes a managed array in the Unity profile.
                    // Retain only the ordered leaf index during search.
                    var keys=ArrayPool<ulong>.Shared.Rent(count);
                    try { Build(view,seen,ref jammers,keys); }
                    catch { Dispose(); throw; }
                    finally { ArrayPool<ulong>.Shared.Return(keys,clearArray:true); }
                }

                private void Build(DuelView view,Contact[] seen,ref HashSet<int>? jammers,ulong[] keys)
                {
                    var map=view.Layout;
                    var nodes=Nodes;
                    for(int i=0;i<count;i++)
                    {
                        var c=seen[i];
                        if(c.Bay!=0 && RidgeFabrication.Product(c.Kind)!=default) ties??=new();
                        // Keep like shapes together so a distant pier or
                        // tower cannot inflate nearby point weapon bounds.
                        uint x=Spread((long)c.X-RidgeLayout.OriginX+map.Margin,2*map.Margin);
                        uint y=Spread((long)c.Y-map.Top,map.Bottom-map.Top);
                        uint spatial=x|(y<<1);
                        keys[i]=((ulong)(byte)c.Kind<<56)|((ulong)(spatial>>8)<<32)|(uint)i;
                    }
                    Array.Sort(keys,0,count);
                    for(int i=0;i<count;i++)
                    {
                        int row=unchecked((int)keys[i]);
                        var c=seen[row];
                        bodies[i]=RidgeBody.From(c);
                        nodes[count+i]=new Branch(bodies[i],view,c,ref jammers){Row=row};
                    }
                    for(int i=count-1;i>0;i--)
                        nodes[i]=new Branch(nodes[2*i],nodes[2*i+1]);
                }

                public void Dispose()
                {
                    ArrayPool<RidgeBody>.Shared.Return(bodies,clearArray:true);
                    if(localNodes!=null) ArrayPool<Branch>.Shared.Return(localNodes,clearArray:true);
                }

                internal bool UnderFire(DuelView view,int x,int y,int buffer)
                {
                    IndexedQuery(true);
                    var point=new Box(x,y);
                    return Hits(view,1,point,x,y,buffer,Nodes);
                }

                private bool Hits(DuelView view,int i,in Box point,int x,int y,int buffer,ReadOnlySpan<Branch> nodes)
                {
                    ref readonly var node=ref nodes[i];
                    if(node.Reach<0 || node.Bounds.Gap(point)>Squared(node.Reach+buffer)) return false;
                    if(i<count) return Hits(view,2*i,point,x,y,buffer,nodes) || Hits(view,2*i+1,point,x,y,buffer,nodes);
                    IndexedSurface(true);
                    var shot=bodies[i-count].To(RidgeBody.Point(x,y));
                    return shot.Square<=Squared(node.Reach+buffer) && (buffer>0 || view.Layout.FireLine(shot.X,shot.Y,x,y));
                }

                internal Contact? Select(ref Aim aim,ReadOnlySpan<uint> allowed)
                {
                    IndexedQuery(false);
                    var nodes=Nodes;
                    var body=RidgeBody.From(aim.Unit);
                    var box=Box.Of(body);
                    ties?.Clear();
                    // The protected set is fixed by this report, even if
                    // offence and defence are interleaved. Exclude a whole
                    // branch only if every contact is outside that set.
                    if(!allowed.IsEmpty && !defense)
                    {
                        defense=true;
                        for(int i=count;i<2*count;i++) nodes[i].Defended=InArea(allowed,nodes[i].Row);
                        for(int i=count-1;i>0;i--) nodes[i].Defended=nodes[2*i].Defended || nodes[2*i+1].Defended;
                    }
                    Visit(1,body,box,ref aim,!allowed.IsEmpty,nodes[1].Bounds.Gap(box),nodes);
                    // An active fabrication bay breaks some same-kind ties.
                    // Apply the policy in original report order even when it
                    // is not a transitive comparison across different kinds.
                    if(ties!=null && ties.Count>0)
                    {
                        ties.Sort();
                        int best=ties[0].Row;
                        for(int i=1;i<ties.Count;i++)
                        {
                            var (row,fires)=ties[i];
                            if(WinsTargetTie(aim.Seen[row],aim.Seen[best],fires)) best=row;
                        }
                        return aim.Seen[best];
                    }
                    return aim.Winner;
                }

                private void Visit(int i,in RidgeBody body,in Box box,ref Aim aim,bool defend,long gap,ReadOnlySpan<Branch> nodes)
                {
                    if((defend && !nodes[i].Defended) || (gap>aim.Range && nodes[i].Limited)) return;
                    int rank=nodes[i].Priority(aim.Unit.Kind);
                    if(!aim.MayWin(rank,gap,ties==null ? nodes[i].MinId : int.MinValue)) return;
                    if(i>=count)
                    {
                        int leaf=i-count,row=nodes[i].Row;
                        IndexedSurface(false);
                        aim.Consider(row,rank,aim.Prepared(row,body,bodies[leaf]),ties);
                        return;
                    }
                    int a=2*i,b=a+1;
                    long da=box.Gap(nodes[a].Bounds),db=box.Gap(nodes[b].Bounds);
                    int ra=aim.Potential(nodes[a].Priority(aim.Unit.Kind),da);
                    int rb=aim.Potential(nodes[b].Priority(aim.Unit.Kind),db);
                    if(rb<ra || rb==ra && (db<da || db==da && nodes[b].MinId<nodes[a].MinId))
                    { (a,b)=(b,a); (da,db)=(db,da); }
                    Visit(a,body,box,ref aim,defend,da,nodes);
                    Visit(b,body,box,ref aim,defend,db,nodes);
                }
            }
        }
    }
}
