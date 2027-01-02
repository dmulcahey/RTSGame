#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A home is one of the actual surveyed pads. The private -1
    // (undisclosed) sentinel never becomes a place on the chart.
    internal readonly struct PadId
    {
        private readonly int ordinal;
        private PadId(int index) => ordinal=checked(index+1);
        internal int Index => ordinal!=0 ? ordinal-1 : throw new InvalidOperationException("Missing pad.");
        internal static bool TryHome(RidgeMap map,int index,out PadId pad)
        {
            pad=map.AcceptsHome(index) ? new PadId(index) : default;
            return pad.ordinal!=0;
        }
    }

    public sealed partial class RidgeMap
    {
        // Two physical outer coasts. They neither partition dry land
        // nor identify participants. A pad is a distinct surveyed site.
        public const int Banks=2;
        public const int MaxHomelands=2*RidgeCapacity.Participants;
        private int Districts=>plan[LandFields];
        private int[] homeSites=Array.Empty<int>();
        private int available;
        public bool AutomaticDistricts=>Districts==0;
        public int Capacity=>Survey.available;
        public ReadOnlySpan<int> Homelands=>Survey.homeSites.AsSpan(0,Capacity);
        public int ActivePads=>12+2*Math.Max(0,Capacity-2);
        public bool AcceptsHome(int pad)=>Homelands.IndexOf(pad)>=0;
        public bool AcceptsRoster(int seats)=>seats>=RidgeCapacity.PairedSeats &&
            seats<=RidgeCapacity.Participants && (seats<=Capacity || !AutomaticDistricts);
        public int PairedDrawCount=>checked(Capacity*(Capacity-1));

        // A draw privately ranks two distinct starts. The deployment solver
        // applies the players' actual rules, bodies and hostile separation.
        public (int First,int Second) PairedHomes(int draw) => (PairedHome(draw,0),PairedHome(draw,1));

        internal int PairedHome(int draw,int ordinal)
        {
            if((uint)draw>=(uint)PairedDrawCount)throw new ArgumentOutOfRangeException(nameof(draw));
            if((uint)ordinal>=RidgeCapacity.PairedSeats)throw new ArgumentOutOfRangeException(nameof(ordinal));
            int width=Capacity-1;
            int a=draw/width,b=draw%width;
            return Homelands[ordinal==0 ? a : b<a ? b : b+1];
        }

        private static bool DistrictCount(int count)=>count==0 ||
            count>=RidgeCapacity.PairedSeats && count<=MaxHomelands;
        private RidgeMap ResizeDistricts(int count)
        {
            if(count==Districts) return Survey;
            var raw=(int[])plan.Clone();
            raw[LandFields]=count;
            return Survey.Revised(raw);
        }
        public RidgeMap WithCapacity(int count)=>count!=0 && DistrictCount(count) ?
            ResizeDistricts(count) : throw new ArgumentOutOfRangeException(nameof(count));
        public RidgeMap AutomaticCapacity()=>ResizeDistricts(0);
        public static bool IsUnavailable(ArgumentException error)=>error is UnsupportedOpening or RidgeDeployment.Unavailable;
        public RidgeMap ForRoster(RidgeRoster roster)
        {
            if(roster==null) throw new ArgumentNullException(nameof(roster));
            if(!AcceptsRoster(roster.Count))throw new UnsupportedOpening("Not enough usable starting sites.");
            return Survey;
        }
        private sealed class UnsupportedOpening : ArgumentException
        {
            internal UnsupportedOpening(string reason="No complete founding arrangement was found on the surveyed ground.")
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
            bool Place(int component,int slot,int x,int y)
            {
                int pad=HomelandPad(slot);
                int key=unchecked((x*31+y)*31+pad);
                if(!access.InComponent(component,x,y)) return false;
                for(int j=0;j<slot;j++)
                {
                    var prior=Pad(HomelandPad(j));
                    long dx=prior.X-x,dy=prior.Y-y;
                    if(dx*dx+dy*dy<=(long)separation*separation) return false;
                }
                var site=new RidgeSite(pad,0,Hull.Base,x,y,scale:Scale);
                if(!site.Foundation(this).Supported) return false;
                // Work from both receiving aprons. The hash only orders
                // equally good options. A shallow, dry, connected haul and
                // a supported extraction yard decide where this seam goes.
                int first=WildIndex(key^0x52bb4,2)==0 ? -1 : 1;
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
                    if(CrossesWake(x,centre,x,centre,allowance,half) ||
                       !Coast.Dry(x,centre,allowance,half) || TidalBank(x,centre,allowance,half) ||
                       CliffBank(x,centre,allowance,half) ||
                       obstacles.Intersects((x-allowance,centre-half,x+allowance,centre+half)) ||
                       OccupiedSite(x,centre,allowance,half)) continue;
                    var yard=new RidgeSite(-1,0,Hull.Base,x,centre,allowance,half,scale:Scale);
                    var range=yard.Grade(this);
                    if(range.Low<=RidgeCoast.Water || range.High-range.Low>2*FirstRise ||
                       !TimberBoxClear(x,centre,allowance,half)) continue;
                    var receiver=site.Delivery(SlotCount/2,direction<0);
                    var deposit=(X:x+lateral,Y:y+direction*depth);
                    if(Math.Abs(lateral)>RidgeHomestead.Radius || depth>RidgeHomestead.Radius ||
                       !OreFooting(deposit.X,deposit.Y,ore.HalfX,ore.HalfY,pad,out _,out _)) continue;
                    var pickup=(X:deposit.X,Y:deposit.Y-direction*(ore.HalfY+Scale.Service(Hull.Worker)));
                    if(!access.InComponent(component,receiver.X,receiver.Y) || !ExtractionAccess(pickup.X,pickup.Y) ||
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
                int toward=chosen.X==x ? (WildIndex(key,2)==0 ? -1 : 1) : Math.Sign(chosen.X-x);
                pads[HomePost(pad)]=(x-toward*(size.HalfX+Scale.Site(Hull.Tower).HalfX+Clearance),y);
                return true;
            }
            try
            {
                // Crossings are selected from physical opportunities before
                // occupation. A disconnected lake needs no token bridge.
                var sites=SurveyNarrows();
                sites.Sort((a,b)=>(a.Work,a.Span.X,a.Span.Y,a.Span.TX,a.Span.TY)
                    .CompareTo((b.Work,b.Span.X,b.Span.Y,b.Span.TX,b.Span.TY)));
                if(!SeatCrossings(sites))throw new UnsupportedOpening();
                InitializeSpans();
                foreach(var draft in PlaceStarts(Place))
                {
                    foreach(int id in draft) access.CanSeat(id);
                    access.UseWorksites(true);
                    yield return access;
                    access.UseWorksites(false);
                }
                throw new UnsupportedOpening();
            }
            finally { access.Release(); }
        }

        private void ClearStarts()
        {
            access.ClearChoices();
            foreach(int id in Homelands)
                homeOre[id]=pads[id]=pads[HomePost(id)]=default;
            available=0;
        }

        // After all proposals are seated, rehearse first delivery. Private
        // deployment verifies the actual faction, grants and active rules.
        private bool WorkingHomelands()
        {
            var field=ForDeployment();
            foreach(int pad in Homelands)
                if(!RidgeHomestead.Opening(field,0,pad,RidgeConfig.Standard).Allowed)return false;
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
            Add(Capacity);
            foreach(int pad in Homelands) Add(pad);
            foreach(char c in Scale.PhysicalRevision) Add(c);
            Add(Width); Add(Height); Add(Top); Add(Bottom);
            Words(course);
            Add(NorthOutletHalf);Add(SouthOutletHalf);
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
            Add(PublicCount);
            Add(SpanCount);
            foreach(var t in Spans)
            {
                Add(t.X);Add(t.Y);Add(t.TX);Add(t.TY);Add(t.HalfWidth);Add(t.StartHeight);Add(t.EndHeight);
            }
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
            for(int i=0;i<ActivePads;i++) { var p=pads[i]; Add(p.X);Add(p.Y); }
            Add(CampusSites);
            foreach(int pad in Homelands)
            for(int slot=0;slot<CampusSites;slot++)
            {
                bool present=TryCampusForHome(pad,slot,out var site);
                Add(present ? 1 : 0);
                if(present){ Add(site.X);Add(site.Y); }
            }
            Add(SiteTotal);
            foreach(var p in resources.Sites) { Add(p.Bank);Add(p.Type);Add(p.X);Add(p.Y); }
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
                var raw=DrawSurvey(draw,compact,cover,template?.Expanded??true,template?.Rich??true,0);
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
