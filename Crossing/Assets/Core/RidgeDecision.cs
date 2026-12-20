#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The report describes one committed position. Filtering must retain
        // contact order, including ties. Never refetch sightings in response
        // to an order. Both Watch seats plan from the same tick.
        private sealed partial class RidgeOpponent
        {
            internal sealed class Decision
            {
                internal readonly DuelView View;
                internal readonly Contact[] Team, Seen, Workers, Scouts, Army, Guns;
                internal readonly Contact? Base, Depot, Unfinished;
                internal readonly int Works;
                internal RidgeRecruitment Roster;
                internal int Alloy, Rare;
                private readonly Func<int,Directive,bool> submit;
                private Dictionary<int,Contact>? actors;
                private int quotedAlloy, quotedRare, quotedLab;
                internal bool Priced { get; private set; }

                [Flags]
                private enum Group : byte
                {
                    Team=1, Worker=2, Scout=4, Army=8, Gun=16
                }

                private static Contact[] Slots(int n) => n==0 ? Array.Empty<Contact>() : new Contact[n];

                internal Decision(DuelView view,Func<int,Directive,bool> submit)
                {
                    View=view;
                    this.submit=submit;
                    int rival=RidgeSeats.Rival(view.Seat);
                    int team=0,workers=0,scouts=0,army=0,guns=0;
                    var contacts=view.Units;
                    using var membership = new RidgeCapacity.Scratch<Group>(contacts.Length);
                    var groups = membership.Items;
                    for(int i=0;i<contacts.Length;i++)
                    {
                        var c=contacts[i];
                        if(c.Seat==rival)
                        {
                            bool gun=c.BuildTicks==0 && view.Config.Damage(c.Kind)>0;
                            groups[i]=gun ? Group.Gun : 0;
                            if(gun) guns++;
                            continue;
                        }
                        if(c.Seat!=view.Seat) throw new ArgumentException("Invalid seat in an opponent report.");
                        team++;
                        Group group=Group.Team;
                        if(c.BuildTicks==0 && RidgeStanding.Producer(c.Kind)) Works++;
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
                    Team=Slots(team);
                    int seen=contacts.Length-team;
                    Seen=Slots(seen);
                    Workers=Slots(workers); Scouts=Slots(scouts); Army=Slots(army); Guns=Slots(guns);
                    for(int i=contacts.Length-1;i>=0;i--)
                    {
                        var c=contacts[i];
                        var group=groups[i];
                        if((group&Group.Team)!=0) Team[--team]=c;
                        else Seen[--seen]=c;
                        if((group&Group.Gun)!=0) Guns[--guns]=c;
                        if((group&Group.Worker)!=0) Workers[--workers]=c;
                        if((group&Group.Scout)!=0) Scouts[--scouts]=c;
                        if((group&Group.Army)!=0) Army[--army]=c;
                    }
                    Roster=RidgeRecruitment.From(view);
                    Alloy=view.Stock;
                    Rare=view.Rare;
                }

                internal Contact? Own(int id)
                {
                    if(Team.Length<ActorRoster.IndexFrom)
                    {
                        foreach(var c in Team) if(c.Id==id) return c;
                        return null;
                    }
                    if(actors==null)
                    {
                        actors=new Dictionary<int,Contact>(Team.Length);
                        foreach(var c in Team) actors.Add(c.Id,c);
                    }
                    return actors.TryGetValue(id,out var result) ? result : null;
                }

                internal bool UnderFire(int x,int y,int buffer=0)
                {
                    foreach(var gun in Guns)
                    {
                        var shot=RidgeTargeting.PointLine(gun,x,y);
                        if(shot.Square<=Squared(View.Config.Reach(gun.Kind)+buffer) &&
                            (buffer>0 || View.Layout.FireLine(shot.X,shot.Y,x,y))) return true;
                    }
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
