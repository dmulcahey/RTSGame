#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Pad is the surveyed district, not an owner. Several independent
    // founders may use different supported sites in an authored district.
    internal readonly struct RidgeStart
    {
        public readonly int Pad, X, Y, Heading;
        public RidgeStart(int pad,int x,int y,int heading=0)
        {
            Pad=pad; X=x; Y=y; Heading=heading;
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
        internal int RequestedDraw { get; }
        internal int AssignedDraw { get; private set; }=-1;
        internal string DrawChange { get; private set; }="";

        public RidgeDeployment(RidgeRoster roster,RidgeMap map,RidgeConfig config)
            : this(roster,map,config,null,-1) { }

        internal static RidgeDeployment Restore(RidgeRoster roster,RidgeMap map,RidgeConfig config,RidgeStart[] starts) =>
            new RidgeDeployment(roster,map,config,starts ?? throw new ArgumentNullException(nameof(starts)),-1);

        internal static RidgeDeployment CreatePair(RidgeRoster roster,RidgeMap map,RidgeConfig config,int draw)
        {
            if(roster==null) throw new ArgumentNullException(nameof(roster));
            if(map==null) throw new ArgumentNullException(nameof(map));
            if(!roster.Paired || (uint)draw>=map.PairedDrawCount)
                throw new ArgumentException("Invalid paired opening choice.");
            if(config==null) throw new ArgumentNullException(nameof(config));
            // Rehearse paired starts under the rules RidgeConfigure applies.
            if(map.Scale.Profile!=RidgeCapacity.Default) config=map.Scale.Profile.Settings(config);
            return new RidgeDeployment(roster,map,config,null,draw);
        }

        internal static int PairedDraw(RidgeMap map,int first,int second)
        {
            for(int i=0;i<map.PairedDrawCount;i++)
                if(map.PairedHomes(i)==(first,second)) return i;
            return -1;
        }

        private RidgeDeployment(RidgeRoster roster,RidgeMap map,RidgeConfig config,RidgeStart[]? recorded,int draw)
        {
            Roster=roster ?? throw new ArgumentNullException(nameof(roster));
            Config=config ?? throw new ArgumentNullException(nameof(config));
            if(map==null) throw new ArgumentNullException(nameof(map));
            RequestedDraw=draw;
            if(roster.Paired!=(draw>=0))
                throw new ArgumentException("A paired match needs a private draw.");
            if(recorded==null && !map.HasPrivateDeposits)
            {
                if(!map.DepositProposal)
                    throw new ArgumentException("A player report cannot found a match.",nameof(map));
                map=map.ForRoster(roster).WithPrivateDeposits();
            }
            if(!map.HasPrivateDeposits || !map.AcceptsRoster(roster.Count))
                throw new ArgumentException("The recorded districts do not match this roster.",nameof(map));
            Map=map.ForDeployment();
            if(!RidgeCapacity.Admits(roster.Count,config,Map.Scale.Profile))
                throw new ArgumentException("Combined rosters exceed the installed match profile.");
            if(recorded!=null && recorded.Length!=roster.Count)
                throw new ArgumentException("Each participant needs an assigned site.",nameof(recorded));
            starts=new RidgeStart[roster.Count];
            homes=new RidgeHomestead[roster.Count];
            var field=Map.WithActiveDeposits(config);
            if(recorded!=null)
            {
                // Restore only the supplied choices. Never search for a
                // replacement or correct an obsolete site in the recording.
                for(int i=0;i<recorded.Length;++i)
                {
                    var site=recorded[i];
                    if(!Map.AcceptsHome(site.Pad) || !Map.InHomeland(site.Pad,site.X,site.Y))
                        throw new ArgumentException("Invalid starting district.");
                    var home=RidgeHomestead.Survey(field,i,site.Pad,Config,site.X,site.Y,
                        site.Heading,RidgeHomestead.InitialHQ(i,false));
                    if(!home.Allowed) throw new ArgumentException($"Start {i}. {home.Reason}");
                    for(int j=0;j<i;j++)
                    {
                        var conflict=Conflict(i,home,j,homes[j]);
                        if(conflict!=null) throw new ArgumentException(conflict);
                    }
                    homes[i]=home;
                    starts[i]=site;
                }
                if(!Working(field)) throw new ArgumentException("A starting delivery is blocked by the deployment.");
                return;
            }
            Recommend(field);
        }

        internal enum SearchResult { Found, Impossible, Exhausted }

        // A rejected supplied choice is an argument error. Only the host
        // may distinguish proved failure on the finite recommendation set
        // from an incomplete search when considering another draw.
        internal sealed class Unavailable : ArgumentException
        {
            internal SearchResult Result { get; }
            internal Unavailable(SearchResult result) : base(result switch
            {
                SearchResult.Exhausted=>"Joint deployment search exhausted its deterministic work budget.",
                SearchResult.Impossible=>"No joint deployment among the surveyed recommendations.",
                _=>throw new ArgumentOutOfRangeException(nameof(result))
            }) => Result=result;
        }

        // One row per founder, one bit per rehearsed placement. A child
        // prunes only its own copy. A failed deeper reservation, including
        // a blocked final haul, cannot poison an alternative assignment.
        internal static SearchResult Reserve(BitArray[] eligible,int[] selected,int budget,
            Func<int,int,int,int,bool> compatible,Func<bool> working,
            Func<int,int,(int Used,long Distance,int Ticks)> rank,bool preferFirstHaul=false)
        {
            if(eligible.Length!=selected.Length || selected.Length==0 || budget<0)
                throw new ArgumentException("Invalid opening search.");
            Array.Fill(selected,-1);
            bool Search(int depth,BitArray[] open)
            {
                if(depth==selected.Length) return working();
                int seat=-1,fewest=int.MaxValue;
                for(int i=0;i<open.Length;i++)
                {
                    if(selected[i]>=0) continue;
                    int count=0;
                    for(int k=0;k<open[i].Length;k++)
                        if(open[i][k] && ++count>=fewest) break;
                    if(count==0) return false;
                    if(count<fewest) { seat=i; fewest=count; }
                }
                var choices=new List<((int Used,long First,long Second) Key,int Index)>(fewest);
                for(int k=0;k<open[seat].Length;k++)
                {
                    if(!open[seat][k]) continue;
                    var (used,distance,ticks)=rank(seat,k);
                    long first=preferFirstHaul ? ticks : distance;
                    long second=preferFirstHaul ? distance : ticks;
                    choices.Add(((used,first,second),k));
                }
                choices.Sort();
                var next=new BitArray[open.Length];
                foreach(var choice in choices)
                {
                    if(--budget<0) break;
                    selected[seat]=choice.Index;
                    bool viable=true;
                    for(int i=0;i<open.Length && viable;i++)
                    {
                        if(selected[i]>=0) continue;
                        var row=next[i]=new BitArray(open[i]);
                        viable=false;
                        for(int k=0;k<row.Length;k++)
                        {
                            if(!row[k]) continue;
                            if(compatible(seat,choice.Index,i,k)) viable=true;
                            else row[k]=false;
                        }
                    }
                    if(viable && Search(depth+1,next)) return true;
                    selected[seat]=-1;
                    if(budget<0) break;
                }
                return false;
            }
            return Search(0,eligible) ? SearchResult.Found :
                budget<0 ? SearchResult.Exhausted : SearchResult.Impossible;
        }

        // No result outlives this exact input: draw, private resources,
        // geometry, support profile, rules, roster, permissions and factions.
        // No reservation is installed on the map or in a live claim table.
        private void Recommend(RidgeMap field)
        {
            var choices=new List<RidgeStart>();
            var rows=new List<RidgeHomestead>[Roster.Count];
            for(int i=0;i<rows.Length;i++) rows[i]=new List<RidgeHomestead>();
            var selected=new int[rows.Length];
            RidgeMap? ground=null;
            int prepared=0;
            int shortfall=Roster.Count-Map.Capacity;
            bool shared=!Map.AutomaticDistricts && shortfall>0;
            void Offer(int pad)
            {
                var p=Map.Pad(pad);
                choices.Add(new RidgeStart(pad,p.X,p.Y));
            }
            SearchResult Try(bool onlyRequested=false)
            {
                var eligible=new BitArray[rows.Length];
                for(int seat=0;seat<rows.Length;seat++)
                {
                    var row=rows[seat];
                    var owner=Roster.Seat(seat);
                    var faction=Roster[seat].Faction;
                    for(int k=prepared;k<choices.Count;k++)
                        row.Add(RidgeHomestead.Proposal(field,owner,choices[k],Config,Roster.Paired,faction,ref ground));
                    var available=eligible[seat]=new BitArray(choices.Count);
                    for(int k=0;k<row.Count;k++) available[k]=row[k].Allowed && (!onlyRequested || k==seat);
                }
                prepared=choices.Count;
                // One pass per founder, public district and offered
                // placement. Never base a search outcome on elapsed time.
                int budget=checked(rows.Length*Map.Capacity*choices.Count);
                // An explicitly undersupplied map makes some founders share
                // a pickup. Prefer a usable early haul among those choices
                // after the same footprint, hostile separation and service checks.
                return Reserve(eligible,selected,budget,Compatible,Ready,Rank,preferFirstHaul:shared);
            }
            bool Compatible(int a,int k,int b,int l)
            {
                var first=choices[k]; var second=choices[l];
                if(Roster.Paired)
                {
                    if(PairedDraw(Map,a==0 ? first.Pad : second.Pad,a==0 ? second.Pad : first.Pad)<0)
                        return false;
                }
                if(k==l || Conflict(a,rows[a][k],b,rows[b][l])!=null) return false;
                if(first.Pad!=second.Pad || (Roster.HostileMask(a)&(1<<b))==0) return true;
                int node=HomeNode(first.Pad);
                return !CoversLoad(rows[a][k],node,Config.Speed(Hull.Worker,Roster[b].Faction)) &&
                    !CoversLoad(rows[b][l],node,Config.Speed(Hull.Worker,Roster[a].Faction));
            }
            (int Used,long Distance,int Ticks) Rank(int seat,int k)
            {
                int used=0,required=shortfall;
                var p=choices[k];
                long nearest=long.MaxValue;
                for(int j=0;j<selected.Length;j++)
                {
                    if(selected[j]<0) continue;
                    var q=choices[selected[j]];
                    if(p.Pad==q.Pad) used++;
                    if(shared)
                    {
                        int occupants=0;
                        for(int i=0;i<j && occupants<2;i++)
                            if(selected[i]>=0 && choices[selected[i]].Pad==q.Pad) occupants++;
                        if(occupants==1) required--;
                    }
                    if((Roster.HostileMask(seat)&(1<<j))==0) continue;
                    long dx=(long)p.X-q.X,dy=(long)p.Y-q.Y;
                    nearest=Math.Min(nearest,dx*dx+dy*dy);
                }
                if(shared && required>0)
                {
                    // Form distinct shared pickup rows before adding more
                    // crews to the same row. More crowded rows remain legal
                    // when there is no viable second frontage.
                    if(used==1) used=-2;
                    else
                        for(int j=0;j<rows.Length && used==0;j++)
                        {
                            if(j==seat || selected[j]>=0) continue;
                            for(int n=0;n<choices.Count;n++)
                            {
                                if(choices[n].Pad!=p.Pad || !rows[j][n].Allowed ||
                                    !Compatible(seat,k,j,n)) continue;
                                used=-1;
                                break;
                            }
                        }
                }
                if(nearest==long.MaxValue)
                {
                    // No opponent seated yet. Prefer a viable first site
                    // with room for each opponent's farthest actual option.
                    for(int j=0;j<rows.Length;j++)
                    {
                        if((Roster.HostileMask(seat)&(1<<j))==0) continue;
                        long farthest=0;
                        for(int n=0;n<choices.Count;n++)
                        {
                            if(!rows[j][n].Allowed) continue;
                            var q=choices[n];
                            long dx=(long)p.X-q.X,dy=(long)p.Y-q.Y;
                            farthest=Math.Max(farthest,dx*dx+dy*dy);
                        }
                        nearest=Math.Min(nearest,farthest);
                    }
                }
                // Both preferences order legal opportunities. Working
                // still verifies the occupied ground at the end of the search.
                int speed=Config.Speed(Hull.Worker,Roster[seat].Faction);
                int ticks=Config.GatherTicks+checked((int)Math.Ceiling(rows[seat][k].Haul*Duel.Rate/speed));
                return (used,-nearest,ticks);
            }
            bool Ready()
            {
                for(int i=0;i<selected.Length;i++)
                {
                    starts[i]=choices[selected[i]];
                    homes[i]=rows[i][selected[i]];
                }
                return Working(field);
            }
            if(Roster.Paired)
            {
                // First try the exact draw. The host retains the actual
                // chosen pair and the reason if that draw is unusable.
                var pair=Map.PairedHomes(RequestedDraw);
                Offer(pair.First);
                Offer(pair.Second);
                var preferred=Try(onlyRequested:true);
                if(preferred==SearchResult.Exhausted) throw new Unavailable(preferred);
                if(preferred==SearchResult.Found)
                {
                    AssignedDraw=RequestedDraw;
                    return;
                }
                DrawChange="Requested opening lacks joint clearance or service under the active rules.";
                choices.Clear();
                foreach(var row in rows) row.Clear();
                prepared=0;
            }
            foreach(int pad in Map.Homelands) Offer(pad);
            if(shared) AddApproaches();
            var result=Try();
            if(result==SearchResult.Impossible && !shared && !Roster.Paired)
            {
                AddApproaches();
                result=Try();
            }
            if(result!=SearchResult.Found) throw new Unavailable(result);
            if(Roster.Paired) AssignedDraw=PairedDraw(Map,starts[0].Pad,starts[1].Pad);

            void AddApproaches()
            {
                foreach(int pad in Map.Homelands)
                {
                    var ore=field.Site(HomeNode(pad));
                    int door=field.Scale.Site(Hull.Base).HalfY+field.Scale.Service(Hull.Worker);
                    // Turn the receiving face towards either end of the
                    // loading row. More distant sites permit opposed crews.
                    for(int slot=0;slot<SlotCount;slot+=SlotCount-1)
                    {
                        var edge=field.OpeningPickup(HomeNode(pad),slot);
                        int flank=Math.Sign(edge.X-ore.X);
                        for(int turn=-1;turn<=1;turn+=2)
                        {
                            int heading=turn<0 ? RidgeHeading.Turn-RidgeHeading.QuarterTurn : RidgeHeading.QuarterTurn;
                            for(int lane=0;lane<SlotCount;lane++)
                                choices.Add(new RidgeStart(pad,edge.X+flank*(door+2*Clearance),
                                    edge.Y-turn*RidgeMap.Lane(lane,flank*turn<0),heading));
                        }
                    }
                    // Span one local work area, then an observation
                    // diameter and enough room for a second frontage.
                    int extent=Math.Max(Config.Sight(Hull.Base),field.Scale.Sweep(Hull.Base));
                    int reach=checked(2*extent+RidgeHomestead.Radius);
                    for(int span=RidgeHomestead.Radius;span<=reach;span+=RidgeHomestead.Radius)
                    {
                        choices.Add(new RidgeStart(pad,ore.X-span,ore.Y));
                        choices.Add(new RidgeStart(pad,ore.X+span,ore.Y));
                        choices.Add(new RidgeStart(pad,ore.X,ore.Y-span));
                        choices.Add(new RidgeStart(pad,ore.X,ore.Y+span));
                    }
                }
            }
        }

        private string? Conflict(int a,RidgeHomestead first,int b,RidgeHomestead second)
        {
            if(first.Site.Overlaps(second.Site) ||
                CrewConflict(first,Roster[a].Faction,second,Roster[b].Faction,Config))
                return "The starting footprints overlap.";
            if((Roster.HostileMask(a)&(1<<b))!=0 && (!Separated(Map,Config,
                first.Site.X,first.Site.Y,second.Site.X,second.Site.Y) || InOpeningRange(first,second)))
                return "Hostile starting forces are too close.";
            return null;
        }

        // Resolve all occupied HQs jointly. A private preview sees only
        // the local crew, never the reason another assignment was refused.
        private bool Working(RidgeMap ground)
        {
            if(CampusReport.Enabled(Roster.Paired,Config))
            {
                var equipment=new List<RidgeSite>();
                for(int i=0;i<homes.Length;i++)
                    if(!RidgeHomestead.Support(equipment,ground,i,starts[i].Pad,Roster[i].Faction,Config))
                        return false;
                ground=ground.WithSites(Array.Empty<RidgeSite>(),equipment);
                foreach(var home in homes)
                    if(!ground.Fits(home.Site)) return false;
            }
            var field=ground.WithSites(Array.ConvertAll(homes,h=>h.Site),ground.Supports);
            for(int i=0;i<homes.Length;++i)
            {
                var home=homes[i];
                for(int j=0;j<home.Crew.Length;j++)
                {
                    var stand=home.Crew[j];
                    if(RidgeHomestead.Included(Config,j) &&
                        !RidgeConvoy.Fits(field,RidgeHomestead.Role(j),stand.X,stand.Y)) return false;
                }
                var occupied=home.OccupiedService(field,HomeNode(starts[i].Pad),Config);
                if(occupied==null) return false;
                homes[i]=occupied;
            }
            return true;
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
