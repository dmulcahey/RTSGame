#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Crossing
{
    public sealed partial class Duel
    {
        // ScoutOrders is the sole planner that prepares a run of marches.
        // Army, worker and seat-issued orders remain individual submissions.
        private static bool PlansScoutMarch(Hull kind) => kind==Hull.Scout;

        internal bool ScoutProposal(MatchInput row)
        {
            if(row.Origin!=InputOrigin.Controller || row.Order.Action!=Maneuver.March ||
               row.Order.Flags!=OrderFlags.None || Config.ReactionTicks!=0 && !Config.PlanDue(Tick)) return false;
            var unit=Find(row.Order.Unit);
            return unit!=null && unit.Seat==row.Seat && PlansScoutMarch(unit.Kind);
        }

        // The report describes one committed position. Filtering must retain
        // contact order, including ties. Never refetch sightings in response
        // to an order. All Watch seats plan from the same tick.
        private sealed partial class RidgeOpponent
        {
            private static bool InArea(ReadOnlySpan<uint> mask,int row) =>
                (mask[row>>5]&(1u<<(row&31)))!=0;

            // Role consumers use array lengths as exact counts. Retain at
            // most one exact-sized buffer per role and per planning seat.
            internal enum Role { Team,Producers,Seen,Workers,Scouts,Army,Guns,Damaged,Facilities,Count }
            internal sealed partial class RoleArena
            {
                private readonly Contact[]?[] rows=new Contact[(int)Role.Count][];
                private bool active;

                internal void Begin()
                {
                    if(active) throw new InvalidOperationException("Overlapping decision roles.");
                    active=true;
                }
                internal Contact[] Slots(Role role,int count)
                {
                    ref var buffer=ref rows[(int)role];
                    if(buffer==null || buffer.Length!=count)
                        buffer=count==0 ? Array.Empty<Contact>() : new Contact[count];
                    return buffer;
                }
                internal void End()
                {
                    if(!active) return;
                    foreach(var buffer in rows)
                        if(buffer!=null && buffer.Length!=0) Array.Clear(buffer,0,buffer.Length);
                    active=false;
                }
            }

            internal sealed class Decision : IDisposable
            {
                internal readonly DuelView View;
                internal readonly Contact[] Team, Seen, Workers, Scouts, Army, Guns, Producers, Damaged, Facilities;
                internal readonly Contact? Base, Depot, Unfinished;
                internal readonly int Works,Strength,Shift,Opening,Fronts,Pressure,Depleted;
                internal readonly bool Dock,CanPowerTower;
                private readonly bool patrolWait,indexedSight;
                private readonly HashSet<int>? harvesting;
                private readonly Dictionary<int,int>? boarding;
                internal RidgeRecruitment Roster;
                internal int Alloy, Rare;
                private Func<int,Directive,bool>? submit;
                private bool? raid,tower;
                private Wreck[]? salvage;
                private int prepared,cursor;
#if CROSSING_CHECKS
                internal int PreparedPicks => prepared;
#endif
                private readonly Columns? scratch;
                private uint[]? localAreas;
                private bool defended;
                private int nearby;
                private FireSearch search;
                private ILookup<int,Hull>? occupants;
                private int quotedAlloy, quotedRare, quotedLab;
                internal bool Priced { get; private set; }

                [Flags]
                private enum Group : byte
                {
                    Facility=1, Worker=2, Scout=4, Army=8, Gun=16, Producer=32, Enemy=64, Damaged=128
                }

                private Contact[] Slots(Role role,int count) => scratch?.Roles.Slots(role,count) ??
                    (count==0 ? Array.Empty<Contact>() : new Contact[count]);

                internal Decision(DuelView view,Func<int,Directive,bool>? submit,Columns? scratch=null)
                {
                    View=view;
                    this.submit=submit;
                    this.scratch=scratch;
                    scratch?.Roles.Begin();
                    search.Scratch=scratch;
                    int team=0,seen=0,workers=0,scouts=0,army=0,guns=0,producers=0,damaged=0,facilities=0;
                    bool siege=false;
                    var contacts=view.Units;
                    Span<Group> groups=scratch==null ? new Group[contacts.Length] :
                        MemoryMarshal.Cast<byte,Group>(scratch.Tags.Span.Slice(0,contacts.Length));
                    for(int i=0;i<contacts.Length;i++)
                    {
                        var c=contacts[i];
                        if(c.Seat!=view.Seat)
                        {
                            if(!view.IsParticipantSeat(c.Seat)) throw new ArgumentException("Invalid seat in an opponent report.");
                            // Teammates and neutral contacts can block a lane, but
                            // neither supply this seat's economy nor threaten it.
                            if(!view.Hostile(c.Seat)) { groups[i]=0; continue; }
                            seen++;
                            bool gun=Armed(view,c);
                            groups[i]=gun ? Group.Enemy|Group.Gun : Group.Enemy;
                            if(gun) guns++;
                            continue;
                        }
                        team++;
                        // Construction and repairs need sites. Recruitment also
                        // needs every trainer, including specialist facilities
                        // outside the worker-producing subset.
                        Group group=0;
                        bool mobile=RidgeStats.Mobile(c.Kind);
                        if(!mobile || RidgeEconomy.Trainer(c.Kind)) { group|=Group.Facility; facilities++; }
                        if(RidgeActions.NeedsService(c)) { group|=Group.Damaged; damaged++; }
                        if(RidgeStanding.Producer(c.Kind))
                        {
                            group|=Group.Producer;
                            producers++;
                            if(c.BuildTicks==0) Works++;
                        }
                        if(c.Kind==Hull.Dock && c.BuildTicks==0) Dock=true;
                        if(c.BoardingId>0)
                        {
                            boarding??=new Dictionary<int,int>();
                            boarding[c.BoardingId]=Boarders(c.BoardingId)+1;
                        }
                        if(c.Kind==Hull.Skimmer && c.NodeId>=0) (harvesting??=new HashSet<int>()).Add(c.NodeId);
                        if(c.Kind==Hull.Base) Base??=c;
                        if(c.Kind==Hull.Depot) Depot??=c;
                        if(c.BuildTicks>0 && !mobile) Unfinished??=c;
                        if(c.BoardingId==0 && c.State!=Work.Board)
                        {
                            // Count every crew in the roster and in pickup occupancy.
                            // A direct or queued march is already a job. Do not bid that
                            // crew on a new build or haul until its route finishes.
                            if(c.Kind==Hull.Worker && c.Detail.Mode==FieldOp.None &&
                                !(RidgeActions.WorkerMarch(c.State,c.RouteHeld) &&
                                    (RidgeActions.ReservedMarch(c.Flags) || c.OrderInputs.Length!=0)) &&
                                c.State!=Work.Engineer && c.State!=Work.Commission && c.State!=Work.Fell &&
                                !(c.Placement && c.PlannedKind==Hull.Dock) &&
                                !(c.RouteHeld && c.NodeId>=0))
                            { group|=Group.Worker; workers++; }
                            if(PlansScoutMarch(c.Kind)) { group|=Group.Scout; scouts++; }
                            if(mobile && !RidgeStats.Marine(c.Kind) && view.Config.Damage(c.Kind)>0)
                            { group|=Group.Army; army++; }
                        }
                        groups[i]=group;
                    }
                    Team=Slots(Role.Team,team); Producers=Slots(Role.Producers,producers);
                    Facilities=Slots(Role.Facilities,facilities);
                    Seen=Slots(Role.Seen,seen);
                    Damaged=Slots(Role.Damaged,damaged);
                    Workers=Slots(Role.Workers,workers); Scouts=Slots(Role.Scouts,scouts);
                    Army=Slots(Role.Army,army); Guns=Slots(Role.Guns,guns);
                    for(int i=contacts.Length-1;i>=0;i--)
                    {
                        var c=contacts[i];
                        var group=groups[i];
                        if((group&Group.Enemy)!=0)
                        {
                            Seen[--seen]=c;
                            if(c.Kind==Hull.Heavy) heavy=true;
                            int size=Seen.Length>=CandidateGrid.MinRoster ? RidgeBody.Bound(c.Kind,c.Scale) : 0;
                            if(Seen.Length>=CandidateGrid.MinRoster) enemies.Include(c,size);
                            if((group&Group.Gun)!=0)
                            {
                                Guns[--guns]=c;
                                if(Guns.Length>=CandidateGrid.MinRoster)
                                    weapons.Include(c,(long)view.Config.Reach(c.Kind)+size);
                            }
                            continue;
                        }
                        // A seat can own a contact with no specialised role.
                        if(c.Seat!=view.Seat) continue;
                        Team[--team]=c;
                        if((group&Group.Facility)!=0) Facilities[--facilities]=c;
                        if((group&Group.Damaged)!=0) Damaged[--damaged]=c;
                        if((group&Group.Producer)!=0) Producers[--producers]=c;
                        if((group&Group.Worker)!=0) Workers[--workers]=c;
                        if((group&Group.Scout)!=0) Scouts[--scouts]=c;
                        if((group&Group.Army)!=0)
                        {
                            Army[--army]=c;
                            siege|=c.Kind==Hull.Heavy;
                            // Count only our own reported crew losses and
                            // damaged hulls. A boarded or refitting guard is
                            // already absent from the deployable column.
                            if(c.Health*2<=c.Maximum || c.Crew.Lineage!=0 &&
                                c.Crew.Members<CrewInfo.Complement(c.Kind)) Depleted++;
                        }
                    }
                    // The preset controls the opening raid. Later waves
                    // account for observed firepower, damaged crews and
                    // the routes the seat can still use. Preserve a small
                    // game's first sortie when the roster cannot grow.
                    int style=view.Config.AIStyle;
                    Shift=style==1 ? -2 : style==2 ? 2 : 0;
                    Opening=Math.Max(1,view.Config.AttackStrength+(siege ? 0 : 2)+Shift);
                    foreach(var gun in Guns)
                        if(!RidgeStats.Marine(gun.Kind) && view.Layout.InHomeland(view.HomePad,gun.X,gun.Y)) Pressure++;
                    for(int i=0;i<view.Layout.SpanCount;i++)
                        if(view.Layout.Open(i) && view.Passages[i].Warning==0) Fronts++;
                    Fronts=Math.Max(1,Fronts);
                    int active=Math.Min(Fronts,Math.Max(1,Works));
                    int muster=Math.Max(Opening,Guns.Length+active-1);
                    Roster=RidgeRecruitment.From(view);
                    Strength=Math.Min(muster,Math.Max(Opening,Roster.MobileLimit-Workers.Length));
                    CanPowerTower=view.PowerSupply>=view.Config.TowerPower;
                    patrolWait=view.Config.ReactionTicks!=0 && !view.Config.PatrolDue(view.Tick);
                    indexedSight=scratch?.Sight.Prepare(view)==true;
                    Alloy=view.Stock;
                    Rare=view.Rare;
                }

                // A worker has no command callback and no controller memory.
                // Precompute one likely role per actor from the seat's actual homeland.
                // Formation, escorts, boarding and accepted purchases still
                // determine the actual assignment on the writer.
                internal void Prepare()
                {
                    if(submit!=null || scratch==null) throw new InvalidOperationException("Unexpected live decision.");
                    raid=Raid();
                    if(CanPowerTower) tower=TowerContact();
                    if(Seen.Length==0) return;
                    var picks=scratch.Picks.Span;
                    bool Plans(Contact unit) => unit.Detail.Mode!=FieldOp.Sweep && !WaitForPatrol(unit);
                    bool Defends(Contact unit) => Army.Length<Strength && View.Layout.InHomeland(View.HomePad,unit.X,unit.Y);

                    // A group with enough confirmed searches already pays for
                    // the tree. Use it from the first pick. A defender without
                    // a local threat can skip targeting, so count attackers only.
                    if(Army.Length>FireSearch.TargetPasses && search.CanIndex(Seen))
                    {
                        int requests=0;
                        foreach(var unit in Army)
                        {
                            if(!Plans(unit) || Defends(unit)) continue;
                            if(++requests<=FireSearch.TargetPasses) continue;
                            search.Build(View,Seen);
                            break;
                        }
                    }
                    foreach(var unit in Army)
                    {
                        if(!Plans(unit)) continue;
                        bool defend=Defends(unit);
                        var foe=Target(unit,defend);
                        picks[prepared++]=new Pick(unit.Id,foe?.Id ?? 0,defend);
                    }
                }

                internal bool WaitForPatrol(Contact unit) => patrolWait && HomePatrol(View,unit);

                internal void Bind(Func<int,Directive,bool> apply)
                {
                    if(submit!=null) throw new InvalidOperationException("Controller already committed.");
                    submit=apply;
                }

                internal Contact? SettledTarget(Contact unit,bool defend)
                {
                    // Army filters preserve order. Skip removed units, and
                    // never borrow a pick after its actor or role changed.
                    if(cursor<prepared)
                    {
                        var picks=scratch!.Picks.Span;
                        while(cursor<prepared)
                        {
                            var pick=picks[cursor++];
                            if(pick.Unit!=unit.Id) continue;
                            if(pick.Defend!=defend) break;
                            if(pick.Foe==0) return null;
                            return View.ReportedContact(pick.Foe) ??
                                throw new InvalidOperationException("Target absent from controller input.");
                        }
                    }
                    return Target(unit,defend);
                }

                internal Contact? Own(int id) =>
                    View.ReportedContact(id) is Contact c && c.Seat==View.Seat ? c : null;

                private int Boarders(int host) =>
                    boarding!=null && boarding.TryGetValue(host,out int count) ? count : 0;

                internal bool Boarding(int host) => Boarders(host)>0;

                internal bool Harvesting(int node) => harvesting?.Contains(node)==true;

                // Empty wrecks still occupy ground. Filter only recovery offers,
                // once for this report. Keep each crew's distance order and the
                // original report order for ties and refused claims.
                internal IEnumerable<Wreck> Salvage(Contact worker)
                {
                    var sites=salvage??=View.Wrecks.FindAll(w=>w.Amount>0);
                    if(sites.Length==0) return sites;
                    return Nearest(sites,worker);

                    static IEnumerable<Wreck> Nearest(Wreck[] rows,Contact crew) =>
                        rows.OrderBy(w=>Distance(crew,w.X,w.Y));
                }

                private enum Shelter : byte { Unknown, Closed, Open }

                // Reservations, host safety and doors are fixed for this report.
                // Rejections try the next worker, still in contact order. No
                // command may redirect a worker to a second choice mid-plan.
                internal Contact? ShelterWorker(Func<Contact,int,bool> doorsSafe,Func<int,Directive,bool> apply)
                {
                    if(Producers.Length==0 || Workers.Length==0) return null;
                    // Contact grouping is finished. The same byte per actor can
                    // now hold one shelter decision per producer.
                    Span<Shelter> ready=scratch==null ? new Shelter[Producers.Length] :
                        MemoryMarshal.Cast<byte,Shelter>(scratch.Tags.Span.Slice(0,Producers.Length));
                    ready.Clear();
                    long sight=Squared(RidgeAdvance.Sight(View,Hull.Worker));
                    foreach(var worker in Workers)
                    {
                        if(worker.Cargo!=0 || worker.State is Work.Build or Work.Repair or Work.Salvage) continue;
                        long best=long.MaxValue;
                        Contact? choice=null;
                        for(int i=0;i<Producers.Length;i++)
                        {
                            if(ready[i]==Shelter.Closed) continue;
                            var c=Producers[i];
                            long d=Distance(worker,c.X,c.Y);
                            if(d>sight || d>=best) continue;
                            if(ready[i]==Shelter.Unknown)
                            {
                                // The controller avoids manned defence posts even
                                // when the host would accept a manual order.
                                bool open=!c.HoldPost && !c.Evacuating && !c.BlockedExit &&
                                    RidgeShelter.Available(View,c,View.Residents.Length==0 ? 0 : Occupants[c.Id].Count(),
                                        Boarders(c.Id))>0 &&
                                    !UnderFire(c.X,c.Y) && doorsSafe(c,0);
                                ready[i]=open ? Shelter.Open : Shelter.Closed;
                                if(!open) continue;
                            }
                            best=d;
                            choice=c;
                        }
                        if(choice!=null && UnderFire(worker.X,worker.Y) &&
                            apply(View.Seat,new Directive(Maneuver.Shelter,worker.Id,choice.Id))) return worker;
                    }
                    return null;
                }

                // These lookups live only for this decision. A second report on
                // the same tick can change visibility, cargo or passengers.
                internal ILookup<int,Hull> Occupants =>
                    occupants??=View.Residents.ToLookup(r=>r.Host,r=>r.Kind);

                internal static bool Armed(DuelView v,Contact c) => c.BuildTicks==0 && v.Config.Damage(c.Kind)>0;

                // The same report supplies raid memory, immediate danger,
                // defensive targeting and tower arcs. A distant group can be
                // rejected even if the first shot has not built a search tree.
                private readonly Envelope enemies,weapons;
                private readonly bool heavy;
                private Zone[]? zones;
                private bool inRange;

                // Bounds reject distant reports. They never authorize a shot.
                private struct Envelope
                {
                    private long left,top,right,bottom;
                    private bool initialized;

                    internal void Include(Contact c,long radius)
                    {
                        left=initialized ? Math.Min(left,c.X-radius) : c.X-radius;
                        top=initialized ? Math.Min(top,c.Y-radius) : c.Y-radius;
                        right=initialized ? Math.Max(right,c.X+radius) : c.X+radius;
                        bottom=initialized ? Math.Max(bottom,c.Y+radius) : c.Y+radius;
                        initialized=true;
                    }

                    internal bool Distant(int x,int y,long radius) => initialized &&
                        (x+radius<left || x-radius>right || y+radius<top || y-radius>bottom);
                }

                private ReadOnlySpan<Zone> Alerts
                {
                    get
                    {
                        if(zones==null && Producers.Length!=0 && Seen.Length!=0)
                        {
                            zones=ArrayPool<Zone>.Shared.Rent(Producers.Length);
                            for(int i=0;i<Producers.Length;i++)
                            {
                                zones[i]=new Zone(Producers[i],AlertRange,enemies);
                                if(!zones[i].Distant) inRange=true;
                            }
                        }
                        return inRange ? zones.AsSpan(0,Producers.Length) : default;
                    }
                }

                // Every zone keeps the same exact oriented surface for
                // reports entering the alert area and outgoing defence.
                private readonly struct Zone
                {
                    private readonly Contact site;
                    private readonly RidgeBody body;
                    private readonly long reach;
                    internal readonly bool Distant;

                    internal Zone(Contact site,int range,in Envelope bounds)
                    {
                        this.site=site;
                        reach=(long)range+RidgeBody.Bound(site.Kind,site.Scale);
                        Distant=bounds.Distant(site.X,site.Y,reach);
                        body=!Distant ? RidgeBody.From(site) : default;
                    }

                    private bool Outside(Contact c,long size)
                    {
                        long radius=reach+size;
                        return radius<=int.MaxValue && Distance(c,site.X,site.Y)>Squared(radius);
                    }

                    internal bool Near(Contact c) =>
                        !Outside(c,RidgeBody.Bound(c.Kind,c.Scale)) && Close(c,true);

                    internal bool Covers(Contact c,int size) => !Distant && !Outside(c,size) && Close(c,false);

                    private bool Close(Contact c,bool incoming)
                    {
                        AlertSurface();
                        var other=RidgeBody.From(c);
                        var shot=incoming ? other.To(body) : body.To(other);
                        return shot.Square<=Squared(AlertRange);
                    }

                    internal bool Intruder(Contact c) =>
                        c.Health>0 && RidgeStanding.Armed(c.Kind) && RidgeStats.Mobile(c.Kind) && Near(c);

                    internal bool Hits(DuelView view,Contact c,RidgeFireRange gun)
                    {
                        if(Outside(c,RidgeBody.Bound(c.Kind,c.Scale))) return false;
                        var shot=view.Layout.FreePlacement ? body.To(RidgeBody.From(c)) :
                            new RidgeShotLine(site.X,site.Y,c.X,c.Y);
                        return gun.Within(view.Config,view.Layout,site.X,site.Y,shot);
                    }
                }

                internal bool Observe(int producer,ref Watch watch)
                {
                    var areas=Alerts;
                    if(areas.IsEmpty || areas[producer].Distant) return false;
                    ref readonly var zone=ref areas[producer];
                    // The sequential fold keeps the first intruder and the
                    // last different intruder. Only heavy presence remains.
                    for(int i=0;i<Seen.Length;i++)
                    {
                        var c=Seen[i];
                        if(!zone.Intruder(c)) continue;
                        if(watch.First==0) watch.First=c.Id;
                        else if(watch.First!=c.Id) watch.Second=c.Id;
                        if(c.Kind==Hull.Heavy) watch.Heavy=true;
                        bool other=false;
                        for(int j=Seen.Length-1;j>i;j--)
                        {
                            if(other && (watch.Heavy || !heavy)) break;
                            c=Seen[j];
                            if((other && c.Kind!=Hull.Heavy) || !zone.Intruder(c)) continue;
                            if(!other && c.Id!=watch.First) { watch.Second=c.Id; other=true; }
                            if(c.Kind==Hull.Heavy) watch.Heavy=true;
                        }
                        watch.Last=View.Tick;
                        return true;
                    }
                    return false;
                }

                internal bool Raid()
                {
                    if(raid.HasValue) return raid.Value;
                    foreach(var c in Guns)
                        if(View.Layout.InHomeland(View.HomePad,c.X,c.Y) && !RidgeStats.Marine(c.Kind)) return true;
                    if(View.Layout.FreePlacement && Guns.Length>0)
                        foreach(ref readonly var zone in Alerts)
                        {
                            if(zone.Distant) continue;
                            foreach(var gun in Guns)
                                if(zone.Near(gun)) return true;
                        }
                    return false;
                }

                internal bool TowerContact()
                {
                    if(tower.HasValue) return tower.Value;
                    foreach(var site in Team)
                    {
                        if(site.Kind!=Hull.Tower || site.BuildTicks!=0 || Seen.Length==0) continue;
                        var gun=RidgeTargeting.GunRange(View,site);
                        var zone=new Zone(site,gun.Limit,enemies);
                        if(zone.Distant) continue;
                        foreach(var c in Seen)
                            if(zone.Hits(View,c,gun)) return true;
                    }
                    return false;
                }

                internal ReadOnlySpan<uint> Defended()
                {
                    int words=CandidateWords(Seen.Length);
                    Span<uint> mask=scratch!=null ? scratch.Areas.Span.Slice(0,words) :
                        (localAreas??=new uint[words]);
                    if(defended) return mask;
                    defended=true;
                    mask.Clear();
                    for(int i=0;i<Seen.Length;i++)
                    {
                        ClassifiedTarget();
                        if(!View.Layout.InHomeland(View.HomePad,Seen[i].X,Seen[i].Y)) continue;
                        mask[i>>5]|=1u<<(i&31);
                        nearby++;
                    }
                    if(!View.Layout.FreePlacement || nearby==Seen.Length) return mask;
                    var areas=Alerts;
                    if(areas.IsEmpty) return mask;
                    for(int i=0;i<Seen.Length;i++)
                    {
                        if(InArea(mask,i)) continue;
                        var c=Seen[i];
                        int size=RidgeBody.Bound(c.Kind,c.Scale);
                        foreach(ref readonly var area in areas)
                            if(area.Covers(c,size))
                            {
                                mask[i>>5]|=1u<<(i&31);
                                nearby++;
                                break;
                            }
                    }
                    return mask;
                }

                internal Contact? Target(Contact unit,bool defend)
                {
                    var allowed=defend ? Defended() : default;
                    if(defend && nearby==0) return null;
                    return search.Target(unit,Seen,defend,View,allowed);
                }

                public void Dispose()
                {
                    search.Dispose();
                    scratch?.Roles.End();
                    if(zones!=null) ArrayPool<Zone>.Shared.Return(zones,clearArray:true);
                }

                internal bool UnderFire(int x,int y,int buffer=0)
                {
                    if(Guns.Length>=CandidateGrid.MinRoster && buffer>=0)
                    {
                        if(weapons.Distant(x,y,buffer)) return false;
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

                internal bool Current(int x,int y) =>
                    indexedSight ? scratch!.Sight.Current(View,x,y) : RidgeVision.Current(View,x,y);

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
                    if(submit==null) throw new InvalidOperationException("Controller has not joined.");
                    if(seat!=View.Seat || !submit(seat,order)) return false;
                    Priced=false;
                    if(order.Action==Maneuver.Train && order.Y==0)
                    {
                        var kind=(Hull)order.X;
                        Spend(kind);
                        Roster.AddJob(kind);
                    }
                    else if(RidgeSiting.IsPlacement(order.Action) &&
                        View.ReportedContact(order.Unit) is not { Placement:true, FoundationId:0 })
                        Roster.ReserveSite();
                    return true;
                }
            }
        }
    }
}
