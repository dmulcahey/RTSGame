#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A basin assigns a public geological district. More than one legal
    // physical start can be in the same district on a free-placement map.
    internal readonly struct RidgeStart
    {
        public readonly int Bank, Basin, X, Y, Heading;
        public RidgeStart(int bank,int basin,int x,int y,int heading=0)
        {
            Bank=bank; Basin=basin; X=x; Y=y; Heading=heading;
        }
    }

    // A simultaneous deployment is a host-only input. Survey all bodies
    // before constructing a Duel or exposing even one participant's orders.
    public sealed partial class RidgeDeployment
    {
        public RidgeRoster Roster { get; }
        public RidgeMap Map { get; }
        public RidgeConfig Config { get; }
        private readonly RidgeStart[] starts;
        private readonly RidgeHomestead[] homes;
        internal RidgeStart this[int seat] => starts[Roster[seat].Id];
        internal RidgeHomestead Home(int seat) => homes[seat];

        // Only an entire validated assignment can escape the constructor.
        // Author live scenarios by roster and terrain. A saved game must
        // instead validate its exact recorded sites without relocating one.
        public RidgeDeployment(RidgeRoster roster,RidgeMap map,RidgeConfig config)
            : this(roster,map,config,null) { }

        internal static RidgeDeployment Restore(RidgeRoster roster,RidgeMap map,RidgeConfig config,RidgeStart[] starts) =>
            new RidgeDeployment(roster,map,config,starts ?? throw new ArgumentNullException(nameof(starts)));

        static partial void DeferOverlap(ref bool early);

        private RidgeDeployment(RidgeRoster roster,RidgeMap map,RidgeConfig config,RidgeStart[]? recorded)
        {
            Roster=roster ?? throw new ArgumentNullException(nameof(roster));
            Config=config ?? throw new ArgumentNullException(nameof(config));
            var survey=(map ?? throw new ArgumentNullException(nameof(map))).Survey;
            if(recorded==null) survey=survey.ForRoster(roster);
            else if(!survey.AcceptsRoster(RidgeMap.LargestBank(roster),roster.Paired))
                throw new ArgumentException("The recorded districts do not match this roster.",nameof(map));
            Map=survey.ForDeployment();
            if(roster.Paired)
                throw new ArgumentException("This deployment needs an explicit roster.");
            if(recorded!=null && recorded.Length!=roster.Count)
                throw new ArgumentException("Each participant needs an assigned site.",nameof(recorded));
            if(!RidgeCapacity.Admits(roster.Count,config,Map.Scale.Profile))
                throw new ArgumentException("Combined rosters exceed the installed match profile.");
            starts=new RidgeStart[roster.Count];
            homes=new RidgeHomestead[roster.Count];
            if(recorded!=null)
            {
                for(int i=0;i<recorded.Length;++i)
                {
                    int bank=Roster[i].Bank;
                    var site=recorded[i];
                    if(site.Bank!=bank || (uint)site.Basin>=Map.Slots(bank) ||
                       !Map.InHomeland(bank,Candidate(bank,site.Basin),site.X,site.Y))
                        throw new ArgumentException("Invalid starting district or basin.");
                    var home=RidgeHomestead.Survey(Map,i,Candidate(bank,site.Basin),Config,site.X,site.Y,
                        site.Heading,RidgeHomestead.InitialHQ(i,false),bank);
                    if(!home.Allowed) throw new ArgumentException($"Start {i}. {home.Reason}");
                    var conflict=Conflict(i,home);
                    if(conflict!=null) throw new ArgumentException(conflict);
                    homes[i]=home;
                    starts[i]=site;
                }
                if(!Working()) throw new ArgumentException("A starting delivery is blocked by the deployment.");
                return;
            }

            bool early=true;
            DeferOverlap(ref early);
            if(!Assign(0,early,true) && !Assign(0,early,false))
                throw new InvalidOperationException("No joint deployment with usable, separated headquarters sites.");
        }

        // Rank public basins first. Once a founder is assigned, its actual
        // position replaces the suggestion in every remaining comparison.
        // Unused deposits precede shared ones. Among those, maximize the
        // distance to the nearest hostile. The first seat considers each
        // future opponent's farthest opportunity, including on its own bank.
        private (int Used,long NegDistance,int Basin)[] Choices(int seat)
        {
            int bank=Roster[seat].Bank;
            var choices=new (int,long,int)[Map.Slots(bank)];
            for(int basin=0;basin<choices.Length;++basin)
            {
                int used=0;
                var p=Map.Pad(Candidate(bank,basin));
                long Distance(int x,int y)
                {
                    long dx=(long)x-p.X,dy=(long)y-p.Y;
                    return dx*dx+dy*dy;
                }
                long nearest=long.MaxValue;
                for(int i=0;i<homes.Length;++i)
                {
                    int other=Roster[i].Bank;
                    if(i<seat && other==bank && starts[i].Basin==basin) ++used;
                    if((Roster.HostileMask(seat)&(1<<i))==0) continue;
                    if(i<seat)
                    {
                        nearest=Math.Min(nearest,Distance(starts[i].X,starts[i].Y));
                        continue;
                    }
                    long farthest=0;
                    for(int j=0;j<Map.Slots(other);++j)
                    {
                        var q=Map.Pad(Candidate(other,j));
                        farthest=Math.Max(farthest,Distance(q.X,q.Y));
                    }
                    nearest=Math.Min(nearest,farthest);
                }
                choices[basin]=(used,-nearest,basin);
            }
            Array.Sort(choices);
            return choices;
        }

        private long NearestOpponent(int seat,int x,int y)
        {
            int hostiles=Roster.HostileMask(seat);
            long nearest=long.MaxValue;
            for(int i=0;i<seat;++i)
            {
                if((hostiles&(1<<i))==0) continue;
                long u=(long)x-starts[i].X,v=(long)y-starts[i].Y;
                nearest=Math.Min(nearest,u*u+v*v);
            }
            return nearest;
        }

        // Compare the ends of the working row for sharing founders. A
        // lateral HQ rotates its actual receiving face toward the stone.
        // Retain wider approaches for an armed opponent or a blocked end.
        private (int X,int Y,int Heading)[] Approaches(int seat,int pad,bool contested)
        {
            var ore=Map.Site(HomeNode(pad));
            var centre=Map.Pad(pad);
            const int step=RidgeHomestead.Radius;
            var ranked=new List<(int Ring,long Cost,int X,int Y,int Heading)>();
            if(!contested)
            {
                int bank=Roster[seat].Bank;
                int door=Map.Scale.Site(Hull.Base).HalfY+Map.Scale.Service(Hull.Worker);
                for(int slot=0;slot<SlotCount;slot+=SlotCount-1)
                {
                    var edge=Map.OpeningPickup(HomeNode(pad),slot);
                    int flank=Math.Sign(edge.X-ore.X);
                    // A shared row has several receivers on each rotated
                    // HQ. Fit each door to the open end. The nearest corner
                    // can already be occupied by the first founder's crew.
                    for(int turn=-1;turn<=1;turn+=2)
                    for(int receiver=0;receiver<SlotCount;receiver++)
                    {
                        int lane=RidgeMap.Lane(bank,receiver,flank*turn<0);
                        int bearing=turn<0 ? RidgeHeading.Turn-RidgeHeading.QuarterTurn : RidgeHeading.QuarterTurn;
                        for(int gap=2*Clearance;gap<=4*Clearance;gap+=2*Clearance)
                        {
                            int x=edge.X+flank*(door+gap),y=edge.Y-turn*lane;
                            if(Math.Abs(x-centre.X)+Math.Abs(y-centre.Y)<=RidgeHomestead.SearchReach)
                                ranked.Add((gap,-NearestOpponent(seat,x,y),x,y,bearing));
                        }
                    }
                }
            }
            for(int ring=contested ? 2*step : step;ring<=RidgeHomestead.SearchReach;ring+=step)
            for(int dx=0;dx<ring;dx+=step)
            {
                int dy=ring-dx;
                Add(dx,dy); Add(dy,-dx); Add(-dx,-dy); Add(-dy,dx);
                void Add(int sx,int sy)
                {
                    int x=ore.X+sx,y=ore.Y+sy;
                    if(Math.Abs(x-centre.X)+Math.Abs(y-centre.Y)>RidgeHomestead.SearchReach) return;
                    ranked.Add((ring,-NearestOpponent(seat,x,y),x,y,0));
                }
            }
            ranked.Sort();
            return ranked.ConvertAll(p=>(p.X,p.Y,p.Heading)).ToArray();
        }

        // Compare the slowest first haul at a shared deposit. Include
        // every occupied HQ, each actual muster and its private starting
        // seam. No live claims, AI reports or manual orders are changed.
        private int SharedTrip(int seat,int basin,RidgeHomestead option)
        {
            var sites=new RidgeSite[seat+1];
            for(int i=0;i<seat;i++) sites[i]=homes[i].Site;
            sites[seat]=option.Site;
            var field=Map.WithSites(sites,Map.Supports);
            int bank=Roster[seat].Bank,node=HomeNode(Candidate(bank,basin)),worst=0;
            for(int i=0;i<=seat;i++)
            {
                if(i!=seat && (starts[i].Bank!=bank || starts[i].Basin!=basin)) continue;
                var home=i==seat ? option : homes[i];
                double route=RidgeHomestead.FirstTrip(field,home.Site,node,Config,home.Crew,out _,out _);
                if(double.IsInfinity(route)) return int.MaxValue;
                int speed=Config.Speed(Hull.Worker,Roster[i].Faction);
                int ticks=Config.GatherTicks+checked((int)Math.Ceiling(route*Duel.Rate/speed));
                worst=Math.Max(worst,ticks);
            }
            return worst;
        }

        // With more hostile founders than private deposits, an early
        // defender can close every pickup to a later participant. Leave
        // room for a viable approach at the speed of the exposed crew.
        private int SharedSpeed(int seat)
        {
            int bank=Roster[seat].Bank, rivals=0, speed=0;
            for(int i=0;i<Roster.Count;i++)
            {
                if(Roster[i].Bank!=bank || (Roster.HostileMask(seat)&(1<<i))==0) continue;
                rivals++;
                speed=Math.Max(speed,Config.Speed(Hull.Worker,Roster[i].Faction));
            }
            return !Map.AutomaticDistricts && rivals>=Map.Slots(bank) ? speed : 0;
        }

        // Automatic proposals only. Use the host's opening geometry, not
        // observations or an AI policy. Do not reveal rival positions or
        // forbid a deliberately exposed manual order.
        private bool CoversLoad(RidgeHomestead home,int node,int speed)
        {
            for(int i=-1;i<home.Crew.Length;i++)
            {
                if(i>=0 && !RidgeHomestead.Included(Config,i)) continue;
                var gun=i<0 ? Hull.Base : RidgeHomestead.Role(i);
                if(Config.Damage(gun)<=0) continue;
                int reach=Config.Range(gun)+speed*FrontierCampus.ReactionSeconds;
                var body=FoundingBody(home,i,gun);
                for(int slot=0;slot<SlotCount;slot++)
                {
                    var p=Map.OpeningPickup(node,slot);
                    if(body.To(RidgeBody.Point(p.X,p.Y)).Within(Map,reach)) return true;
                }
            }
            return false;
        }

        // A later seat may need a basin which also supports an earlier
        // founder. Backtrack over the public choices, with each private
        // site and muster rehearsed against just the current prefix.
        private bool Assign(int seat,bool early,bool shortlist)
        {
            if(seat==homes.Length) return true;
            int bank=Roster[seat].Bank;
            bool Occupied(RidgeSite site)
            {
                for(int j=0;j<seat;j++)
                    if(site.Overlaps(homes[j].Site) || HostileDistrict(seat,site,j)) return true;
                return false;
            }
            // Share a seam only after exhausting unused districts.
            // Compare the viable positions themselves before committing
            // to a shared district. Its pad can already be occupied.
            int reserve=SharedSpeed(seat);
            var shared=new List<((int Used,int Ticks,long Distance,int Basin) Key,RidgeHomestead Home)>();
            foreach(var choice in Choices(seat))
            {
                int basin=choice.Basin;
                int pad=Candidate(bank,basin), node=HomeNode(pad);
                bool denied=false;
                int prior=0, speed=Config.Speed(Hull.Worker,Roster[seat].Faction);
                for(int i=0;i<seat;i++)
                {
                    if(starts[i].Bank!=bank || starts[i].Basin!=basin || (Roster.HostileMask(seat)&(1<<i))==0)
                        continue;
                    prior=Math.Max(prior,Config.Speed(Hull.Worker,Roster[i].Faction));
                    if(CoversLoad(homes[i],node,speed)) { denied=true; break; }
                }
                if(denied || choice.Used>0 && Map.AutomaticDistricts) continue;
                bool Available(RidgeHomestead candidate)
                {
                    if(Conflict(seat,candidate,early)!=null) return false;
                    int other=Math.Max(prior,reserve);
                    if(other>0 && CoversLoad(candidate,node,other)) return false;
                    homes[seat]=candidate;
                    var site=candidate.Site;
                    starts[seat]=new RidgeStart(bank,basin,site.X,site.Y,site.Heading);
                    return seat+1<homes.Length || Working();
                }
                bool contested=prior>0 || reserve>0;
                var options=choice.Used>0 || reserve>0 ? Approaches(seat,pad,contested) : null;
                int Trip(RidgeHomestead option)=>SharedTrip(seat,basin,option);
                var home=RidgeHomestead.TryAssign(Map,seat,pad,Config,Available,early ? Occupied : null,
                    options,preferredOnly:shortlist && options!=null,worstDeliveryTicks:choice.Used>0 && !contested ? Trip : null);
                if(home==null) continue;
                if(choice.Used==0)
                {
                    if(Assign(seat+1,early,shortlist)) return true;
                }
                else
                {
                    int trip=contested ? int.MaxValue : Trip(home);
                    if(contested || trip!=int.MaxValue)
                        shared.Add(((choice.Used,trip,-NearestOpponent(seat,home.Site.X,home.Site.Y),basin),home));
                }
            }
            shared.Sort((a,b)=>a.Key.CompareTo(b.Key));
            foreach(var proposal in shared)
            {
                var site=proposal.Home.Site;
                homes[seat]=proposal.Home;
                starts[seat]=new RidgeStart(bank,proposal.Key.Basin,site.X,site.Y,site.Heading);
                if(Assign(seat+1,early,shortlist)) return true;
            }
            return false;
        }

        private bool HostileDistrict(int seat,RidgeSite site,int prior) =>
            (Roster.HostileMask(seat)&(1<<prior))!=0 &&
            !Separated(Map,Config,site.X,site.Y,homes[prior].Site.X,homes[prior].Site.Y);

        private string? Conflict(int seat,RidgeHomestead candidate,bool checkedSites=false)
        {
            for(int j=0;j<seat;++j)
            {
                if((!checkedSites && candidate.Site.Overlaps(homes[j].Site)) ||
                    CrewConflict(candidate,Roster[seat].Faction,homes[j],Roster[j].Faction,Config))
                    return "The starting footprints overlap.";
                if((!checkedSites && HostileDistrict(seat,candidate.Site,j)) ||
                    (Roster.HostileMask(seat)&(1<<j))!=0 && InOpeningRange(candidate,homes[j]))
                    return "Hostile starting forces are too close.";
            }
            return null;
        }

        // A proposal can pass in isolation while another HQ blocks the
        // actual delivery face. Only the host sees the whole assignment.
        private bool Working()
        {
            var field=Map.WithSites(Array.ConvertAll(homes,h=>h.Site),Map.Supports);
            for(int i=0;i<homes.Length;++i)
            {
                var start=starts[i];
                int node=HomeNode(Candidate(start.Bank,start.Basin));
                if(!RidgeHomestead.WorkingLane(field,homes[i].Site,node,Config,homes[i].Crew,out _,out _))
                    return false;
            }
            return true;
        }

        // Each hostile HQ needs room for its founding work area and
        // ordinary observation envelope, in map millimetres. The host
        // ranks the viable districts separately by actual distance.
        internal static bool Separated(RidgeMap map,RidgeConfig rules,int ax,int ay,int bx,int by)
        {
            long radius=Math.Max(RidgeHomestead.Radius,Math.Max(map.Scale.Sweep(Hull.Base),rules.Sight(Hull.Base)));
            long dx=(long)ax-bx,dy=(long)ay-by;
            return dx*dx+dy*dy>4*radius*radius;
        }

        // A private rehearsal cannot consult rival positions. Apply this
        // symmetric check at simultaneous commitment, assignment and restore.
        internal static bool InOpeningRange(RidgeConfig rules,Hull a,RidgeBody first,Hull b,RidgeBody second)
        {
            long range=Math.Max(rules.Damage(a)>0 ? rules.Range(a) : 0,rules.Damage(b)>0 ? rules.Range(b) : 0);
            return range>0 && first.To(second).Square<=range*range;
        }

        // The occupied surfaces, not HQ centres,
        // determine whether any armed founder could already fire. Do not
        // rely on fog or a temporary screen to separate hostile starts.
        private RidgeBody FoundingBody(RidgeHomestead home,int index,Hull kind)
        {
            var site=home.Site;
            var point=index<0 ? (site.X,site.Y) : home.Crew[index];
            return RidgeBody.From(kind,point.X,point.Y,index<0 ? site.Heading : 0,0,0,Roster[site.Seat].Faction,Map.Scale);
        }

        private bool InOpeningRange(RidgeHomestead a,RidgeHomestead b)
        {
            for(int i=-1;i<a.Crew.Length;i++)
            {
                if(i>=0 && !RidgeHomestead.Included(Config,i)) continue;
                var gun=i<0 ? Hull.Base : RidgeHomestead.Role(i);
                var x=FoundingBody(a,i,gun);
                for(int j=-1;j<b.Crew.Length;j++)
                {
                    if(j>=0 && !RidgeHomestead.Included(Config,j)) continue;
                    var other=j<0 ? Hull.Base : RidgeHomestead.Role(j);
                    var y=FoundingBody(b,j,other);
                    if(InOpeningRange(Config,gun,x,other,y)) return true;
                }
            }
            return false;
        }

        // A headquarters can miss a crew member's solid body and still
        // trap its movement envelope. Rehearsal checked only its own HQ.
        // Resolve the other sites here, before the first order, using the
        // same oriented zero-length sweep as an actual ground march.
        internal static bool BlocksStart(RidgeSite site,Side side,Hull kind,int x,int y,int heading)
        {
            if(Duel.IndustryOverlap(site,side,kind,x,y,heading)) return true;
            int wall=site.Scale.Wall(kind);
            return site.IntersectsPath(x,y,x,y,wall,wall,false);
        }

        private static bool CrewConflict(RidgeHomestead a,Side sa,RidgeHomestead b,Side sb,RidgeConfig rules)
        {
            for(int i=0;i<a.Crew.Length;i++)
            {
                if(!RidgeHomestead.Included(rules,i)) continue;
                var p=a.Crew[i]; var q=b.Crew[i];
                if(BlocksStart(b.Site,sa,RidgeHomestead.Role(i),p.X,p.Y,0) ||
                   BlocksStart(a.Site,sb,RidgeHomestead.Role(i),q.X,q.Y,0)) return true;
                for(int j=0;j<b.Crew.Length;j++)
                {
                    if(!RidgeHomestead.Included(rules,j)) continue;
                    var r=b.Crew[j];
                    long dx=(long)p.X-r.X,dy=(long)p.Y-r.Y,gap=a.Site.Scale.Gap(RidgeHomestead.Role(i),RidgeHomestead.Role(j));
                    if(dx*dx+dy*dy<gap*gap) return true;
                }
            }
            return false;
        }
    }
}
