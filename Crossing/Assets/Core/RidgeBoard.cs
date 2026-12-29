#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Persist finished public geometry, never the generator seed or deployment.
        // The same validated record is handed to the helper and both players.
        public const int Banks = 2, StartsPerBank=3, MaxStarts=Banks*StartsPerBank;
        // One candidate per opposing bank in the paired draw. This count
        // describes the encoded choices, not the number of legal deployments.
        public const int PairedDrawCount = StartsPerBank * StartsPerBank;
        // The pair playing this match is independent of the number of starts.
        // Public district capacity. Zero expands from a fresh paired draw.
        // An explicit 2..6 restricts opportunities, including deliberate
        // sharing. Larger even counts record the actual expanded survey.
        private int Districts=>plan[LandFields];
        public bool AutomaticDistricts=>Districts==0 || Districts>MaxStarts;
        public int Capacity=>Districts==0 ? MaxStarts : Districts;
        public int SurveyBasins=>Math.Max(StartsPerBank,Capacity/Banks);
        public int ActivePads=>PairedPadCount+2*Banks*(SurveyBasins-StartsPerBank);
        public int Slots(int bank)=>(uint)bank<Banks ? (Capacity+Banks-1-bank)/Banks :
            throw new ArgumentOutOfRangeException(nameof(bank));

        private static bool DistrictCount(int count)=>count==0 ||
            count>=Banks && count<=Banks*RidgeCapacity.Participants &&
            (count<=MaxStarts || count%Banks==0);
        private RidgeMap ResizeDistricts(int count)
        {
            if(count==Districts) return Survey;
            var raw=(int[])plan.Clone();
            raw[LandFields]=count;
            return Survey.Revised(raw);
        }
        public RidgeMap WithCapacity(int count)=>count>=Banks && count<=MaxStarts ?
            ResizeDistricts(count) : throw new ArgumentOutOfRangeException(nameof(count));
        public RidgeMap AutomaticCapacity()=>ResizeDistricts(0);
        public static bool IsUnavailable(ArgumentException error)=>error is UnsupportedOpening;

        internal static int LargestBank(RidgeRoster roster)
        {
            int west=0;
            for(int i=0;i<roster.Count;i++) if(roster[i].Bank==0) west++;
            return Math.Max(west,roster.Count-west);
        }
        public bool AcceptsRoster(int seatsPerBank,bool paired)=>
            seatsPerBank>0 && seatsPerBank<=RidgeCapacity.Participants &&
            (paired ? SurveyBasins==StartsPerBank :
                !AutomaticDistricts || SurveyBasins==Math.Max(StartsPerBank,seatsPerBank));

        // No allocation or participant ID enters the survey. The number of
        // viable public choices on each bank covers the larger party. The
        // physical search and distances on the two banks remain independent.
        public RidgeMap ForRoster(RidgeRoster roster)
        {
            if(roster==null) throw new ArgumentNullException(nameof(roster));
            int largest=LargestBank(roster);
            if(AcceptsRoster(largest,roster.Paired)) return Survey;
            return ResizeDistricts(roster.Paired || largest<=StartsPerBank ? 0 : Banks*largest);
        }
        public bool AcceptsHome(int bank,int pad,bool paired)=>
            (uint)bank<Banks && (uint)pad<ActivePads && Owner(pad)==bank &&
            Structure(pad)==Hull.Base && CandidateSlot(bank,pad)<(paired ? StartsPerBank : Slots(bank));

        // Rotate and optionally reverse the three surveyed basins on one bank.
        // Limits govern district reuse in explicit rosters. The paired draw shuffles
        // all basins before choosing a slot, so every basin remains possible.
        // Never send the allocation or identify unused slots.
        public int StartBasin(int bank,int slot,int permutation)
        {
            if((uint)bank>=Banks || SurveyBasins!=StartsPerBank || (uint)slot >= Slots(bank) || (uint)permutation>=StartsPerBank*2)
                throw new ArgumentOutOfRangeException();
            return (permutation%StartsPerBank + (permutation<StartsPerBank ? slot : StartsPerBank-slot))%StartsPerBank;
        }
        private sealed class UnsupportedOpening : ArgumentException
        {
            internal UnsupportedOpening(string reason="No bank pair supports the requested headquarters, haul lanes and public crossings.")
                : base(reason) { }
        }

        private IEnumerable<SurveyAccess> SurveyHomes()
        {
            var size=Scale.Site(Hull.Base);
            var ore=Scale.DryOre(0);
            int frontage=size.HalfY+ore.HalfY+2*Scale.Service(Hull.Worker);
            int width=Math.Max(size.HalfX,ore.HalfX)+Scale.Service(Hull.Worker);
            int north=size.HalfY+Clearance;
            var obstacles=new RidgeTileRanges(OriginX-Margin,Top,OriginX+Margin,Bottom,
                Terrain(includeCleared:true));
            access=new SurveyAccess(this,obstacles);
            int sight=RidgeConfig.Standard.Sight(Hull.Scout);
            int separation=Math.Max(sight,Math.Max(2*width,2*RidgeHomestead.Radius));
            bool Place(int bank,int slot,int x,int y)
            {
                int pad=Candidate(bank,slot);
                int sign=BankSign(bank);
                int key=unchecked((x*31+y)*31+pad);
                if(!MainlandAccess(bank,x,y)) return false;
                for(int j=0;j<slot;j++)
                {
                    var prior=Pad(Candidate(bank,j));
                    long dx=prior.X-x,dy=prior.Y-y;
                    if(dx*dx+dy*dy<=(long)separation*separation) return false;
                }
                var site=new RidgeSite(pad,bank,Hull.Base,x,y,scale:Scale);
                if(!site.Foundation(this).Supported) return false;
                // Work from both receiving aprons. The hash only orders
                // equally good options. A shallow, dry, connected haul and
                // a supported extraction yard decide where this seam goes.
                int first=BankSign(WildIndex(key^0x52bb4,Banks));
                int best=int.MaxValue;
                (int X,int Y) chosen=default;
                for(int side=0;side<2;side++)
                {
                    int direction=side==0 ? first : -first;
                    int bearing=direction==first ? key : ~key;
                    int lateral=WildRange(bearing,-width,width);
                    int depth=frontage+WildRange(bearing^0x4c145,3*Clearance,7*Clearance);
                    int south=depth+ore.HalfY+Clearance;
                    int half=(north+south+1)/2;
                    int centre=y+direction*(half-north);
                    int allowance=width+Math.Abs(lateral);
                    if((x-MainCourse(centre))*sign<=allowance+Bank ||
                       !Coast.Dry(x,centre,allowance,half) || TidalBank(x,centre,allowance,half) ||
                       CliffBank(x,centre,allowance,half) ||
                       obstacles.Intersects((x-allowance,centre-half,x+allowance,centre+half)) ||
                       OccupiedSite(x,centre,allowance,half)) continue;
                    var yard=new RidgeSite(-1,bank,Hull.Base,x,centre,allowance,half,scale:Scale);
                    var range=yard.Grade(this);
                    if(range.Low<=RidgeCoast.Water || range.High-range.Low>2*FirstRise ||
                       !TimberBoxClear(x,centre,allowance,half)) continue;
                    var receiver=site.Delivery(SlotCount/2,direction<0);
                    var deposit=(X:x+lateral,Y:y+direction*depth);
                    var pickup=(X:deposit.X,Y:deposit.Y-direction*(ore.HalfY+Scale.Service(Hull.Worker)));
                    if(!MainlandAccess(bank,receiver.X,receiver.Y) ||
                        !access.Supports(receiver.X,receiver.Y,pickup.X,pickup.Y)) continue;
                    int rise=Math.Abs(Grade(receiver.X,receiver.Y)-Grade(pickup.X,pickup.Y));
                    int cost=range.High-range.Low+rise+(int)Length(receiver.X,receiver.Y,pickup.X,pickup.Y);
                    if(cost>=best) continue;
                    best=cost;
                    chosen=deposit;
                }
                if(best==int.MaxValue) return false;
                homeOre[pad]=chosen;
                pads[pad]=(x,y);
                pads[HomePost(pad)]=(x-sign*(size.HalfX+Scale.Site(Hull.Tower).HalfX+Clearance),y);
                return true;
            }
            try
            {
                foreach(var ready in DistrictPairs(Place))yield return ready;
                throw new UnsupportedOpening();
            }
            finally { access.Release(); }
        }

        // Rank pairs by geographic separation and real working room
        // before engineering any link. The two catchments need neither
        // identical travel time nor the same mix of strategic advantages.
        private IEnumerable<SurveyAccess> DistrictPairs(Func<int,int,int,int,bool> place)
        {
            var sites=SurveyNarrows();
            sites.RemoveAll(s=>s.West.Area==0 || s.East.Area==0 || !s.West.Exit || !s.East.Exit);
            if(sites.Count==0) yield break;
            var pairs=new List<(long Reach,long Separation,int West,int East)>();
            foreach(var a in access.Regions(0))
            foreach(var b in access.Regions(1))
            {
                long separation=(long)Length(a.East,a.North,b.East,b.North);
                pairs.Add((-Math.Min(a.Reach,b.Reach),-separation,a.Id,b.Id));
            }
            pairs.Sort();
            if(pairs.Count==0) yield break;

            // Keep the best catchment with a pier and a walkable turn.
            // Where its partner lacks either, try a connected
            // alternative on that bank first. Preserve the area/separation
            // order within each set and retain viable inland starts.
            var initial=pairs[0];
            var ports=new HashSet<(int Bank,int Id)>();
            bool west=false,east=false;
            for(int bank=0;bank<Banks;bank++)
            foreach(var region in access.Regions(bank))
            {
                if(region.Port==SurveyAccess.ShoreAccess.None) continue;
                if(bank==0 && region.Id==initial.West) west=true;
                if(bank==1 && region.Id==initial.East) east=true;
                if(region.Port==SurveyAccess.ShoreAccess.Separate) ports.Add((bank,region.Id));
            }
            bool Prefer(int a,int b)=>
                !west && b==initial.East && ports.Contains((0,a)) ||
                !east && a==initial.West && ports.Contains((1,b));
            if(!west || !east)
            {
                var alternate=pairs.FindAll(p=>Prefer(p.West,p.East));
                if(alternate.Count>0)
                {
                    pairs.RemoveAll(p=>Prefer(p.West,p.East));
                    pairs.InsertRange(0,alternate);
                }
            }
            var original=(causeways,trimmed,reliefSurface,inlandTravel,cliffs,tidalSpans,breached,upstream);
            var trees=(WoodShape[])woodShapes.Clone();
            var failed=new HashSet<(int,int)>();
            foreach(var pair in pairs)
            {
                if(failed.Contains((0,pair.West)) || failed.Contains((1,pair.East))) continue;
                int Links(CrossingSite s)=>(s.West.District==pair.West ? 1 : 0)+(s.East.District==pair.East ? 1 : 0);
                sites.Sort((a,b)=>(-Links(a),a.Work,a.Span.Y).CompareTo((-Links(b),b.Work,b.Span.Y)));
                ClearStarts();
                access.Choose(0,pair.West);
                access.Choose(1,pair.East);
                if(!access.CanSeat(0)){failed.Add((0,pair.West));continue;}
                if(!access.CanSeat(1)){failed.Add((1,pair.East));continue;}
                // A port corridor can be isolated by a tributary.
                // Serve the homelands from the other end of the river
                // when a natural shelf leads inland from there instead.
                if(!TrySeatCrossingApproaches(0))
                {
                    // A failed outlet on one bank must not discard working
                    // access from the other. The far end may still be useful
                    // after transport, clearing or bridge construction.
                    for(int bank=0;bank<Banks;bank++)
                        TrySeatCrossingApproaches(0,banks:1<<bank);
                }
                var bankWorks=(causeways,trimmed,reliefSurface,inlandTravel,cliffs,tidalSpans,breached,upstream);
                var stands=(WoodShape[])woodShapes.Clone();
                bool Connect()
                {
                    // A district can have several independent bends. A bad
                    // landing at one site says nothing about the next.
                    var tried=new List<CrossingSite>();
                    foreach(var choice in sites)
                    {
                        if(tried.Exists(t=>t.West.District==choice.West.District &&
                            t.East.District==choice.East.District && t.Span.ConflictsWith(choice.Span))) continue;
                        tried.Add(choice);
                        (causeways,trimmed,reliefSurface,inlandTravel,cliffs,tidalSpans,breached,upstream)=bankWorks;
                        Array.Copy(stands,woodShapes,stands.Length);
                        if(SeatUpstream(choice) && TrySeatCrossingApproaches(Upstream)) return true;
                    }
                    return false;
                }
                if(Connect())
                {
                    // When a bank has few suitable worksites, select a
                    // different HQ before giving up its only industrial site.
                    for(int pass=0;pass<2;pass++)
                    {
                        ClearStarts();
                        bool reserve=pass!=0;
                        if(reserve && (!access.CanSeat(0) || !access.CanSeat(1))) break;
                        access.UseWorksites(reserve);
                        bool found=PlaceStarts(place);
                        access.UseWorksites(false);
                        if(!found) break;
                        if(!reserve && (!access.CanSeat(0) || !access.CanSeat(1))) continue;
                        access.UseWorksites(true);
                        yield return access;
                        access.UseWorksites(false);
                        break;
                    }
                }
                (causeways,trimmed,reliefSurface,inlandTravel,cliffs,tidalSpans,breached,upstream)=original;
                Array.Copy(trees,woodShapes,trees.Length);
            }
        }

        private void ClearStarts()
        {
            for(int bank=0;bank<Banks;bank++)
            for(int slot=0;slot<SurveyBasins;slot++)
            {
                int id=Candidate(bank,slot);
                homeOre[id]=pads[id]=pads[HomePost(id)]=default;
            }
        }

        // Each suggestion must actually commission a crew, approach the
        // deposit and reach a receiving face once all lots are occupied.
        private bool WorkingHomelands()
        {
            var field=ForDeployment();
            for(int bank=0;bank<Banks;bank++)
            for(int slot=0;slot<SurveyBasins;slot++)
            {
                var home=RidgeHomestead.Opening(field,bank,Candidate(bank,slot),RidgeConfig.Standard);
                if(!home.Allowed) return false;
            }
            for(int a=0;a<SurveyBasins;a++)
            for(int b=0;b<SurveyBasins;b++)
            {
                var p=Pad(Candidate(0,a));var q=Pad(Candidate(1,b));
                if(!RidgeDeployment.Separated(this,RidgeConfig.Standard,p.X,p.Y,q.X,q.Y))return false;
            }
            return true;
        }

        public int Width => WidthFromMargin(Margin);
        public string Code => ((uint)Fingerprint).ToString("X8", CultureInfo.InvariantCulture);
        // Code is the short human label. Replication and restoration compare
        // the physical survey itself, in addition to the generating fields.
        // Only permanent public geometry belongs here. Occupancy and cuts
        // have their own state and must never change or leak into this stamp.
        public ulong SurveyStamp { get; private set; }
        public int Fingerprint=>unchecked((int)(SurveyStamp^(SurveyStamp>>32)));

        private ulong StampSurvey()
        {
            // Ordered integer words, independent of platform byte order and
            // framework hash randomization. Computed once per new survey.
            ulong mark=14695981039346656037UL;
            void Add(int word)=>mark=unchecked((mark^(uint)word)*1099511628211UL);
            void Words(ReadOnlySpan<int> data)
            {
                Add(data.Length);
                foreach(int item in data) Add(item);
            }
            Add(Version);
            Words(plan);
            if(Districts!=0) { Add(Capacity);Add(SurveyBasins); }
            foreach(char c in Scale.PhysicalRevision) Add(c);
            Add(Width); Add(Height); Add(Top); Add(Bottom);
            Words(course);
            Words(ReliefSurface.Elevations);
            Add(Tributaries.Length);
            foreach(var r in Tributaries) { Add(r.X);Add(r.Low);Add(r.High);Add(r.Group); }
            Add(TidalWalls.Length);
            foreach(var r in TidalWalls) { Add(r.L);Add(r.T);Add(r.R);Add(r.B); }
            Add(Coast.Cuts.Length);
            foreach(var c in Coast.Cuts)
            {
                Add(c.X);Add(c.Y);Add(c.EndX);Add(c.EndY);Add((int)c.Region);Add(c.ApronDepth);
            }
            // A local sediment fan can change a dry swept path without
            // changing the coastline. Bind its exact finished vertices.
            if(!Coast.Fans.IsEmpty)
            {
                Add(Coast.Fans.Length);
                foreach(var p in Coast.Fans) { Add(p.X);Add(p.Y);Add(Coast.CoastalVertex(p.X,p.Y)); }
            }
            Add(Coast.Seams.Length);
            foreach(var p in Coast.Seams) { Add(p.X);Add(p.Y); }
            Add(Coast.Shoals.Length);
            foreach(var p in Coast.Shoals) { Add(p.X);Add(p.Y); }
            Add(TidalSpans.Length);
            foreach(var t in TidalSpans)
            {
                Add(t.X);Add(t.Y);Add(t.TX);Add(t.TY);Add(t.HalfWidth);Add(t.StartHeight);Add(t.EndHeight);
            }
            void Routes(ReadOnlySpan<CrossingApproach> routes)
            {
                Add(routes.Length);
                foreach(var r in routes)
                {
                    Add(r.Span);Add(r.Bank);Add(r.X);Add(r.Y);Add(r.TX);Add(r.TY);Add(r.HalfWidth);Add(r.Natural?1:0);
                }
            }
            Routes(TravelApproaches);
            Routes(CrossingApproaches);
            foreach(var p in pads) { Add(p.X);Add(p.Y); }
            // Public industrial sites determine usable clearances even on
            // identical relief. Live construction belongs to match state.
            Add(CampusSites);
            for(int bank=0;bank<Banks;bank++)
            for(int slot=0;slot<CampusSites;slot++)
            {
                var site=Campus(bank,slot);
                Add(site.X);Add(site.Y);
            }
            Add(SiteTotal);
            foreach(var p in resources.Sites) { Add(p.Seat);Add(p.Type);Add(p.X);Add(p.Y); }
            Add(GroveCount);
            foreach(var p in woodland) { Add(p.X);Add(p.Y);Add(p.Width);Add(p.Depth); }
            Add(Forest.Plants.Length);
            foreach(var p in Forest.Plants) { Add(p.X);Add(p.Y);Add(p.Radius);Add(p.Seed); }
            return mark;
        }

        // The ore trays are dressed from the survey fields. Their established
        // random stream stays fixed across protocol revisions.
        private const int LoadSalt=775;
        public int LoadSeed=>FieldHash(LoadSalt);

        private int FieldHash(int salt)
        {
            int hash=salt+Capacity;
            for(int i=0;i<Fields;i++)
                if(i!=LandFields) hash=unchecked(hash*16777619 ^ plan[i]);
            return hash;
        }

        public int Agreement(RidgeConfig rules) => unchecked(rules.Hash*31+Fingerprint);

        public string Blueprint()
        {
            var line=new StringBuilder(Version.ToString(CultureInfo.InvariantCulture));
            line.Append(',').Append(Districts.ToString(CultureInfo.InvariantCulture));
            for(int i=0;i<Fields;i++)
                if(i!=LandFields) line.Append(',').Append(plan[i].ToString(CultureInfo.InvariantCulture));
            return line.Append(',').Append(SurveyStamp.ToString("X16",CultureInfo.InvariantCulture)).ToString();
        }

        public static bool TryBlueprint(string input,out RidgeMap layout)
        {
            layout=null!;
            if(string.IsNullOrEmpty(input) || input.Length>Fields*8+33) return false;
            var numbers=input.Split(',');
            if(numbers.Length!=Fields+2 || numbers[^1].Length!=16 ||
                !ulong.TryParse(numbers[^1],NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out _) || numbers[0]!=Version.ToString(CultureInfo.InvariantCulture) ||
                !int.TryParse(numbers[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count) ||
                !DistrictCount(count)) return false;
            var raw=new int[Fields];
            raw[LandFields]=count;
            for(int i=0,k=2;i<Fields;i++)
            {
                if(i==LandFields) continue;
                var token=numbers[k++];
                if(!int.TryParse(token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out raw[i]) ||
                    token!=raw[i].ToString(CultureInfo.InvariantCulture)) return false;
            }
            try
            {
                var board=new RidgeMap(raw);
                if(board.Blueprint()!=input) return false;
                layout=board;
                return true;
            }
            catch(ArgumentException) { return false; }
        }

        public bool Resite(int station,int coverCount,bool compact,out RidgeMap revised)
        {
            revised=this;
            if(station< -MaxStation || station>MaxStation || station%StationStep!=0 || coverCount<2 || coverCount>Breaks) return false;
            int[] raw=(int[])plan.Clone();
            raw[0]=compact?CompactInset:0;
            raw[62]=Breaks-coverCount;
            raw[63]=station/StationStep;
            try { revised=Revised(raw); }
            catch(UnsupportedOpening) { return false; }
            return true;
        }

        public static bool TryRollBoard(int seed,bool compact,int cover,RidgeMap? template,out RidgeMap revised)
        {
            revised=template!;
            if(!RidgeConfig.Setting(RidgeConfig.CoverIndex).Accepts(cover)) return false;
            try
            {
                int draw=seed&int.MaxValue;
                var raw=DrawSurvey(draw,compact,cover,template?.Expanded??true,template?.Rich??true,MaxStarts);
                raw[LandFields]=template?.Districts??0;
                var board=new RidgeMap(raw) { sourceSeed=draw };
                if(!board.Playable()) return false;
                revised=board;
                return true;
            }
            catch(UnsupportedOpening) { return false; }
        }
    }

    public sealed partial class Duel
    {
        public int BoardAgreement => layout.Agreement(Config);
    }

    public sealed partial class RidgePresets
    {
        // Separate namespace from personal rules. Reuse the established
        // bounded UTF-8 reader, immutable sequence and atomic file publisher.
        private RidgePresets Boards => new RidgePresets(Path.Combine(folder,"Boards"));

        public readonly struct BoardCopy
        {
            public readonly string Title;
            public readonly int Slot;
            public readonly RidgeMap Map;
            public readonly RidgeConfig Setup;
            public readonly bool HasDeposits;

            internal BoardCopy(string title,int slot,RidgeMap map,RidgeConfig setup,bool deposits)
            { Title=title; Slot=slot; Map=map; Setup=setup; HasDeposits=deposits; }
        }

        // This local format is independent of the public survey version. Its
        // optional deposit list uses stable rule keys, never menu labels or
        // setting indices. No AI, costs, home choice or live stock is captured.
        private const string BoardFile="# Board 1 ";
        private static readonly string[] DepositKeys={
            "west.home","west.reserve","west.rare","east.home","east.reserve","east.rare",
            "west.yardAlloy","west.yardRare","east.yardAlloy","east.yardRare","frontierReserve",
            "alloyFronts","rareFronts","alloyRegion","rareRegion",
            "coastSeams","shoalPairs","coastAlloy","coastRare","shoalAlloy"
        };

        private static int DepositIndex(string key)
        {
            for(int i=0;i<RidgeConfig.Count;i++) if(RidgeConfig.Setting(i).Key==key) return i;
            throw new InvalidOperationException("Missing board setting "+key);
        }

        private static string NamedBody(int slot,string title,RidgeMap map,RidgeConfig? deposits)
        {
            var body=new StringBuilder(Header(slot)).Append(title).Append('\n').Append(map.Blueprint())
                .Append('\n').Append(BoardFile).Append(map.Code).Append('\n');
            if(deposits!=null)
                foreach(string key in DepositKeys)
                    body.Append(key).Append('=').Append(deposits[DepositIndex(key)].ToString(CultureInfo.InvariantCulture)).Append('\n');
            return body.ToString();
        }

        public bool TrySaveBoard(string title,RidgeMap map,RidgeConfig? deposits,out int slot,out string error)
        {
            if(!ValidTitle(title))
            {
                slot=0;
                error=$"Use a name of up to {NameLength} characters including a letter or digit.";
                return false;
            }
            slot=0;
            error="Cannot add a map. Check access to RidgeRules/Boards.";
            try
            {
                PrepareFolder();
                var b=Boards;
                b.PrepareFolder();
                int next=b.Latest()+1;
                if(next>LastSlot) { error="No more local map slots."; return false; }
                string body=NamedBody(next,title,map,deposits);
                b.Publish(b.RevisionPath(next),Checksum(body)+body,false);
                slot=next;
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
        public bool TryOpenBoard(int slot,RidgeConfig current,out int last,out BoardCopy saved,out string error)
        {
            saved=default;
            last=0;
            error="Board is missing, damaged or incompatible.";
            try
            {
                PrepareFolder();
                var b=Boards;
                b.PrepareFolder();
                last=b.Latest();
                if(last==0) { error="No saved boards yet.";return false; }
                if(slot==0) slot=last;
                if(slot<1 || slot>last) return false;
                string text=Read(b.RevisionPath(slot));
                string[] lines=text.Split('\n');
                bool deposits=lines.Length==6+DepositKeys.Length;
                if((!deposits && lines.Length!=6) || !lines[2].StartsWith("# Name ",StringComparison.Ordinal))
                    return false;
                string title=lines[2].Substring("# Name ".Length);
                if(!ValidTitle(title) || !RidgeMap.TryBlueprint(lines[3],out var loaded) ||
                    !current.TrySet(RidgeConfig.CoverIndex,loaded.CoverCount,out var setup)) return false;
                if(deposits)
                {
                    int[] draft=setup.ToArray();
                    for(int i=0;i<DepositKeys.Length;i++)
                    {
                        string key=DepositKeys[i], value=lines[5+i];
                        if(!value.StartsWith(key+"=",StringComparison.Ordinal) ||
                            !int.TryParse(value.Substring(key.Length+1),NumberStyles.None,CultureInfo.InvariantCulture,
                                out draft[DepositIndex(key)])) return false;
                    }
                    if(!RidgeConfig.TryCreate(draft,out setup)) return false;
                }
                string body=NamedBody(slot,title,loaded,deposits ? setup : null);
                if(text!=Checksum(body)+body) return false;
                saved=new BoardCopy(title,slot,loaded,setup,deposits);
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
    }
}
