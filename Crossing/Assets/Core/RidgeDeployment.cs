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
            Map=(map ?? throw new ArgumentNullException(nameof(map))).Survey.ForDeployment(true);
            if(roster.Paired || config.PresetVersion!=RidgeConfig.WorldVersion)
                throw new ArgumentException("This deployment needs an explicit roster and world-scale rules.");
            if(recorded!=null && recorded.Length!=roster.Count)
                throw new ArgumentException("Each participant needs an assigned site.",nameof(recorded));
            if(!RidgeCapacity.Admits(roster.Count,config,Map.Scale.Profile))
                throw new ArgumentException("Combined rosters exceed the installed match profile.");
            starts=new RidgeStart[roster.Count];
            homes=new RidgeHomestead[roster.Count];
            // Only host suggestions can skip crew setup for an occupied HQ.
            // Restore must validate the recorded crew before testing conflicts.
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
                           CrewConflict(candidate,roster[i].Faction,homes[j],roster[j].Faction,config)) return false;
                    return true;
                }

                if(recorded==null)
                {
                    int basin=used[bank]++%Map.Slots(bank);
                    var home=RidgeHomestead.Suggest(Map,i,Candidate(bank,basin),config,Available,early ? Occupied : null);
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

        private static bool CrewConflict(RidgeHomestead a,Side sa,RidgeHomestead b,Side sb,RidgeConfig rules)
        {
            for(int i=0;i<a.Crew.Length;i++)
            {
                if(!RidgeHomestead.Included(rules,i)) continue;
                var p=a.Crew[i]; var q=b.Crew[i];
                if(Duel.IndustryOverlap(b.Site,sa,RidgeHomestead.Role(i),p.X,p.Y,0) ||
                   Duel.IndustryOverlap(a.Site,sb,RidgeHomestead.Role(i),q.X,q.Y,0)) return true;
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
