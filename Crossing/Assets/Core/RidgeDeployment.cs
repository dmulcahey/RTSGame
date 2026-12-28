#nullable enable
using System;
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
            Map=(map ?? throw new ArgumentNullException(nameof(map))).Survey.ForDeployment();
            if(roster.Paired)
                throw new ArgumentException("This deployment needs an explicit roster.");
            if(recorded!=null && recorded.Length!=roster.Count)
                throw new ArgumentException("Each participant needs an assigned site.",nameof(recorded));
            if(!RidgeCapacity.Admits(roster.Count,config,Map.Scale.Profile))
                throw new ArgumentException("Combined rosters exceed the installed match profile.");
            starts=new RidgeStart[roster.Count];
            homes=new RidgeHomestead[roster.Count];
            // Only host suggestions can skip crew setup for an occupied HQ.
            // Restore must validate the recorded crew before testing conflicts.
            bool spread=recorded==null && roster.Count>RidgeCapacity.PairedSeats;
            bool early=recorded==null;
            DeferOverlap(ref early);
            int[] used=new int[RidgeMap.Banks];
            for(int i=0;i<homes.Length;i++)
            {
                int bank=roster[i].Bank;
                bool Occupied(RidgeSite site)
                {
                    for(int j=0;j<i;j++)
                        if(site.Overlaps(homes[j].Site)) return true;
                    return false;
                }
                bool Available(RidgeHomestead candidate)
                {
                    for(int j=0;j<i;j++)
                        if((!early && candidate.Site.Overlaps(homes[j].Site)) ||
                           CrewConflict(candidate,roster[i].Faction,homes[j],roster[j].Faction,config) ||
                           spread && (roster.HostileMask(i)&(1<<j))!=0 && InOpeningRange(candidate,homes[j])) return false;
                    return true;
                }

                if(recorded==null)
                {
                    int slots=Map.Slots(bank),first=used[bank]++%slots,basin=first;
                    // Keep the round-robin resource assignment where possible.
                    // A bank may offer several eligible basins to the same seat.
                    RidgeHomestead? home=null;
                    for(int trial=0;trial<(spread ? slots : 1);trial++)
                    {
                        basin=(first+trial)%slots;
                        home=RidgeHomestead.TryAssign(Map,i,Candidate(bank,basin),config,Available,early ? Occupied : null);
                        if(home!=null) break;
                    }
                    if(home==null) throw new InvalidOperationException(
                        $"No accessible headquarters site for participant {i} in basin {Candidate(bank,first)}.");
                    homes[i]=home;
                    starts[i]=new RidgeStart(bank,basin,home.Site.X,home.Site.Y,home.Site.Heading);
                }
                else
                {
                    var site=recorded[i];
                    if(site.Bank!=bank || (uint)site.Basin>=Map.Slots(bank) ||
                        !Map.Contains(site.X,site.Y) || RidgeBridgePermit.BankOf(site.X)!=bank)
                        throw new ArgumentException("Invalid starting bank or basin.");
                    var home=RidgeHomestead.Survey(Map,i,Candidate(bank,site.Basin),config,site.X,site.Y,site.Heading,
                        RidgeHomestead.InitialHQ(i,false),bank);
                    if(!home.Allowed) throw new ArgumentException($"Start {i} at ({site.X}, {site.Y}). {home.Reason}");
                    if(!Available(home)) throw new ArgumentException("The starting footprints overlap.");
                    homes[i]=home;
                    starts[i]=site;
                }
            }
        }

        // Host suggestions only. The occupied surfaces, not HQ centres,
        // determine whether any armed founder could already fire. Do not
        // rely on fog or a temporary screen to separate hostile starts.
        private bool InOpeningRange(RidgeHomestead a,RidgeHomestead b)
        {
            RidgeBody Body(RidgeHomestead home,int index,Hull kind)
            {
                var site=home.Site;
                var point=index<0 ? (site.X,site.Y) : home.Crew[index];
                return RidgeBody.From(kind,point.X,point.Y,site.Heading,0,0,Roster[site.Seat].Faction,Map.Scale);
            }
            for(int i=-1;i<a.Crew.Length;i++)
            {
                if(i>=0 && !RidgeHomestead.Included(Config,i)) continue;
                var gun=i<0 ? Hull.Base : RidgeHomestead.Role(i);
                var x=Body(a,i,gun);
                int reach=Config.Damage(gun)>0 ? Config.Range(gun) : 0;
                for(int j=-1;j<b.Crew.Length;j++)
                {
                    if(j>=0 && !RidgeHomestead.Included(Config,j)) continue;
                    var other=j<0 ? Hull.Base : RidgeHomestead.Role(j);
                    int radius=Math.Max(reach,Config.Damage(other)>0 ? Config.Range(other) : 0);
                    if(radius==0) continue;
                    var y=Body(b,j,other);
                    if(x.To(y).Square<=(long)radius*radius) return true;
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
