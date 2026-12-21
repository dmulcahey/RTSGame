#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The report describes one committed position. Filtering must retain
        // contact order, including ties. Never refetch sightings in response
        // to an order. Both Watch seats plan from the same tick.
        private sealed partial class RidgeOpponent
        {
            internal sealed class Decision : IDisposable
            {
                internal readonly DuelView View;
                internal readonly Contact[] Team, Seen, Workers, Scouts, Army, Guns, Producers;
                internal readonly Contact? Base, Depot, Unfinished;
                internal readonly int Works;
                internal readonly bool Dock;
                private readonly HashSet<int>? boarding, harvesting;
                internal RidgeRecruitment Roster;
                internal int Alloy, Rare;
                private readonly Func<int,Directive,bool> submit;
                private bool[]? defended;
                private int nearby;
                private FireSearch search;
                private readonly int gunLeft,gunTop,gunRight,gunBottom;
                private ILookup<int,Hull>? occupants;
                private int quotedAlloy, quotedRare, quotedLab;
                internal bool Priced { get; private set; }

                [Flags]
                private enum Group : byte
                {
                    Team=1, Worker=2, Scout=4, Army=8, Gun=16, Producer=32
                }

                private static Contact[] Slots(int n) => n==0 ? Array.Empty<Contact>() : new Contact[n];

                internal Decision(DuelView view,Func<int,Directive,bool> submit)
                {
                    View=view;
                    this.submit=submit;
                    int rival=RidgeSeats.Rival(view.Seat);
                    int team=0,workers=0,scouts=0,army=0,guns=0,producers=0;
                    var contacts=view.Units;
                    using var membership = new RidgeCapacity.Scratch<Group>(contacts.Length);
                    var groups = membership.Items;
                    for(int i=0;i<contacts.Length;i++)
                    {
                        var c=contacts[i];
                        if(c.Seat==rival)
                        {
                            bool gun=Armed(view,c);
                            groups[i]=gun ? Group.Gun : 0;
                            if(gun) guns++;
                            continue;
                        }
                        if(c.Seat!=view.Seat) throw new ArgumentException("Invalid seat in an opponent report.");
                        team++;
                        Group group=Group.Team;
                        if(RidgeStanding.Producer(c.Kind))
                        {
                            group|=Group.Producer;
                            producers++;
                            if(c.BuildTicks==0) Works++;
                        }
                        if(c.Kind==Hull.Dock && c.BuildTicks==0) Dock=true;
                        if(c.BoardingId>0) (boarding??=new HashSet<int>()).Add(c.BoardingId);
                        if(c.Kind==Hull.Skimmer && c.NodeId>=0) (harvesting??=new HashSet<int>()).Add(c.NodeId);
                        if(c.Kind==Hull.Base) Base??=c;
                        if(c.Kind==Hull.Depot) Depot??=c;
                        if(c.BuildTicks>0 && !RidgeStats.Mobile(c.Kind)) Unfinished??=c;
                        if(c.BoardingId==0 && c.State!=Work.Board)
                        {
                            if(c.Kind==Hull.Worker && c.Detail.Mode==FieldOp.None &&
                                c.State!=Work.Engineer && c.State!=Work.Commission && c.State!=Work.Fell &&
                                !(c.Placement && c.PlannedKind==Hull.Dock) &&
                                !(view.Layout.Frontier && c.RouteHeld && c.NodeId>=0))
                            { group|=Group.Worker; workers++; }
                            if(c.Kind==Hull.Scout) { group|=Group.Scout; scouts++; }
                            if(RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind) && view.Config.Damage(c.Kind)>0)
                            { group|=Group.Army; army++; }
                        }
                        groups[i]=group;
                    }
                    Team=Slots(team); Producers=Slots(producers);
                    int seen=contacts.Length-team;
                    Seen=Slots(seen);
                    Workers=Slots(workers); Scouts=Slots(scouts); Army=Slots(army); Guns=Slots(guns);
                    gunLeft=gunTop=int.MaxValue;
                    gunRight=gunBottom=int.MinValue;
                    for(int i=contacts.Length-1;i>=0;i--)
                    {
                        var c=contacts[i];
                        var group=groups[i];
                        if((group&Group.Team)!=0) Team[--team]=c;
                        else Seen[--seen]=c;
                        if((group&Group.Gun)!=0)
                        {
                            Guns[--guns]=c;
                            if(Guns.Length>=CandidateGrid.MinRoster)
                            {
                                int r=view.Config.Reach(c.Kind)+(c.WorldScale ? RidgeBody.Bound(c.Kind,c.Scale) : 0);
                                gunLeft=Math.Min(gunLeft,c.X-r); gunTop=Math.Min(gunTop,c.Y-r);
                                gunRight=Math.Max(gunRight,c.X+r); gunBottom=Math.Max(gunBottom,c.Y+r);
                            }
                        }
                        if((group&Group.Producer)!=0) Producers[--producers]=c;
                        if((group&Group.Worker)!=0) Workers[--workers]=c;
                        if((group&Group.Scout)!=0) Scouts[--scouts]=c;
                        if((group&Group.Army)!=0) Army[--army]=c;
                    }
                    Roster=RidgeRecruitment.From(view);
                    Alloy=view.Stock;
                    Rare=view.Rare;
                }

                internal Contact? Own(int id) =>
                    View.ReportedContact(id) is Contact c && c.Seat==View.Seat ? c : null;

                internal bool Boarding(int host) => boarding?.Contains(host)==true;
                internal bool Harvesting(int node) => harvesting?.Contains(node)==true;

                // These lookups live only for this decision. A second report on
                // the same tick can change visibility, cargo or passengers.
                internal ILookup<int,Hull> Occupants =>
                    occupants??=View.Residents.ToLookup(r=>r.Host,r=>r.Kind);

                internal static bool Armed(DuelView v,Contact c) => c.BuildTicks==0 && v.Config.Damage(c.Kind)>0;

                private bool[] Defended()
                {
                    if(defended!=null) return defended;
                    defended=new bool[Seen.Length];
                    for(int i=0;i<Seen.Length;i++)
                    {
                        ClassifiedTarget();
                        var enemy=Seen[i];
                        bool close=HomeBank(View.Seat,enemy.X);
                        if(!close && View.Layout.FreePlacement)
                            foreach(var c in Producers)
                                if(CombatGap(c,enemy)<=Squared(AlertRange)) { close=true; break; }
                        if(!close) continue;
                        defended[i]=true;
                        nearby++;
                    }
                    return defended;
                }

                internal Contact? Target(Contact unit,bool defend)
                {
                    var allowed=defend ? Defended() : null;
                    if(defend && nearby==0) return null;
                    return search.Target(unit,Seen,defend,View,allowed);
                }

                public void Dispose() => search.Dispose();

                internal bool UnderFire(int x,int y,int buffer=0)
                {
                    if(Guns.Length>=CandidateGrid.MinRoster && buffer>=0)
                    {
                        if((long)x+buffer<gunLeft || (long)y+buffer<gunTop ||
                            (long)x-buffer>gunRight || (long)y-buffer>gunBottom) return false;
                        if(search.Prepare(View,Seen,false) is FireIndex tree) return tree.UnderFire(View,x,y,buffer);
                    }
                    for(int i=0;i<Guns.Length;i++)
                    {
                        var gun=Guns[i];
                        var shot=RidgeTargeting.PointLine(gun,x,y);
                        if(shot.Square<=Squared(View.Config.Reach(gun.Kind)+buffer) &&
                            (buffer>0 || View.Layout.FireLine(shot.X,shot.Y,x,y)))
                        { search.Probed(i+1); return true; }
                    }
                    search.Probed(Guns.Length);
                    return false;
                }

                internal void Spend(Hull kind)
                {
                    Alloy-=View.Config.Price(kind);
                    Rare-=View.Config.RareCost(kind);
                }

                // Reservations and earmarks can change at a single tick.
                // A rejection changes nothing. Never carry this quote, the
                // command delegate or contact references into another plan.
                internal RidgeRecruitment Quote(int lab)
                {
                    if(!Priced || quotedAlloy!=Alloy || quotedRare!=Rare || quotedLab!=lab)
                    {
                        Roster.Plan(Alloy,Rare,lab);
                        quotedAlloy=Alloy;
                        quotedRare=Rare;
                        quotedLab=lab;
                        Priced=true;
                    }
                    return Roster;
                }

                internal bool Issue(int seat,Directive order)
                {
                    if(seat!=View.Seat || !submit(seat,order)) return false;
                    Priced=false;
                    if(order.Action==Maneuver.Train && order.Y==0)
                    {
                        var kind=(Hull)order.X;
                        Spend(kind);
                        Roster.AddJob(kind);
                    }
                    return true;
                }
            }
        }
    }
}
