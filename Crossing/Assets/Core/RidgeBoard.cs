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
        // Field 64 encodes withheld slots so a zero-filled plan offers all six.
        public int Capacity => MaxStarts-plan[LandFields];
        public int Slots(int bank) => (Capacity+Banks-1-bank)/Banks;
        public RidgeMap WithCapacity(int count)
        {
            if(count<Banks || count>MaxStarts) throw new ArgumentOutOfRangeException(nameof(count));
            var raw=(int[])plan.Clone();
            raw[LandFields]=MaxStarts-count;
            return Revised(raw);
        }

        public RidgeMap WithGap(int metres)
        {
            if (metres<MinGapMetres || metres>MaxGapMetres)
                throw new ArgumentOutOfRangeException(nameof(metres));
            if (metres==GapMetres) return this;
            int[] raw=(int[])plan.Clone();
            raw[GapIndex]=metres-DefaultGapMetres;
            return Revised(raw);
        }

        // Rotate and optionally reverse the three surveyed basins on one bank.
        // Only the first Slots(bank) are allocated. The server privately selects
        // one of those slots. Never send the allocation or identify unused slots.
        public int StartBasin(int bank,int slot,int permutation)
        {
            if((uint)bank>1 || (uint)slot >= Slots(bank) || (uint)permutation>=StartsPerBank*2)
                throw new ArgumentOutOfRangeException();
            return (permutation%StartsPerBank + (permutation<StartsPerBank ? slot : StartsPerBank-slot))%StartsPerBank;
        }
        // The startup grant includes a public seam and a possible receiving
        // face. Place both together on the finished terrain. None of these
        // tests cuts a road, levels a plate, clears a stand or draws a seat.
        private (int X,int Y) HomeSeam((int X,int Y) home)
        {
            var ore=Scale.DryOre(0);
            int depth=Scale.Site(Hull.Base).HalfY+ore.HalfY+2*Scale.Service(Hull.Worker);
            return (home.X,home.Y+depth+RidgeHomestead.Haul);
        }

        private sealed class UnsupportedOpening : ArgumentException
        {
            internal UnsupportedOpening() : base("No bank pair has six supported headquarters, haul lanes and public crossings.") { }
        }

        private IEnumerable<SurveyAccess> SurveyHomes()
        {
            var size=Scale.Site(Hull.Base);
            var ore=Scale.DryOre(0);
            int depth=HomeSeam(default).Y;
            int width=Math.Max(size.HalfX,ore.HalfX)+Scale.Service(Hull.Worker);
            int north=size.HalfY+Clearance,south=depth+ore.HalfY+Clearance;
            int half=(north+south+1)/2;
            var obstacles=new RidgeTileRanges(OriginX-Margin,Top,OriginX+Margin,Bottom,
                Terrain(includeCleared:true));
            var interior=new System.Collections.BitArray?[Banks];
            access=new SurveyAccess(this,obstacles,interior);
            int sight=RidgeConfig.Standard.Sight(Hull.Scout);
            int separation=Math.Max(sight,Math.Max(2*width,north+south));
            bool Place(int bank,int slot,int x,int y)
            {
                int pad=Candidate(bank,slot);
                int sign=BankSign(bank);
                int centre=y+half-north;
                if((x-MainCourse(centre))*sign<=width+Bank ||
                   !Coast.Dry(x,centre,width,half) || TidalBank(x,centre,width,half) ||
                   CliffBank(x,centre,width,half) || WoodedEdge(width+half,x,centre,static _=>true)>=0 ||
                   obstacles.Intersects((x-width,y-north,x+width,y+south)) ||
                   OccupiedSite(x,centre,width,half)) return false;
                for(int j=0;j<slot;j++)
                {
                    var prior=Pad(Candidate(bank,j));
                    long dx=prior.X-x,dy=prior.Y-y;
                    if(dx*dx+dy*dy<=(long)separation*separation) return false;
                }
                var site=new RidgeSite(pad,bank,Hull.Base,x,y,scale:Scale);
                if(!site.Foundation(this).Supported) return false;
                var yard=new RidgeSite(-1,bank,Hull.Base,x,centre,width,half,scale:Scale);
                var range=yard.Grade(this);
                if(range.Low<=RidgeCoast.Water || range.High-range.Low>2*FirstRise ||
                   !TimberBoxClear(x,centre,width,half)) return false;
                var receiver=site.Delivery(SlotCount/2,false);
                if(!MainlandAccess(bank,receiver.X,receiver.Y)) return false;
                pads[pad]=(x,y);
                pads[HomePost(pad)]=(x-sign*(size.HalfX+Scale.Site(Hull.Tower).HalfX+Clearance),y);
                return true;
            }
            // Preserve the preferred crossing and harbour draws, including
            // their opposite travel extremes. Only after those are exhausted
            // try each displaced inland district on the same natural ground.
            int alternatives=0;
            for(int bank=0;bank<Banks;bank++) if(interior[bank]!=null) alternatives|=1<<bank;
            // A bank whose nearest and broadest districts coincide may
            // also have a third, inland approach. Only try it once every
            // established near, harbour and distant pairing has failed.
            static IEnumerable<int> Choices(int banks)
            {
                for(int subset=0;subset<=banks;subset++)
                    if((subset&~banks)==0) yield return subset;
            }
            foreach(int reserve in Choices(alternatives&access.DistantBanks))
            foreach(int distant in Choices(access.DistantBanks&~reserve))
            foreach(int inland in Choices(alternatives&~access.DistantBanks))
                foreach(var result in DistrictPairs(Place,inland|reserve,distant,interior)) yield return result;
            throw new UnsupportedOpening();
        }

        private IEnumerable<SurveyAccess> DistrictPairs(Func<int,int,int,int,bool> place,
            int inland,int distant,System.Collections.BitArray?[] interior)
        {
            // The road ties the public spans to this district. Reserve
            // that grade ahead of lots, so two structurally different
            // banks can compete on travel rather than projected radius.
            var original=(causeways,trimmed,reliefSurface,inlandTravel,cliffs);
            var trees=(WoodShape[])woodShapes.Clone();
            // Rank the same sites once. Keep the first viable engineered
            // grade while checking the other districts. Later proposals
            // retain only coordinates. Nothing survives this opening.
            var reserve=new List<(int Shift,(int X,int Y)[] Pads)>();
            var held=original;
            WoodShape[]? heldTrees=null;
            int available=access.BanksWithChoices&~inland;
            for(int shift=0;shift<=available;shift++)
            {
                if((shift&~available)!=0 || (shift&access.DistantBanks)!=distant) continue;
                access.Choose(shift,inland,interior);
                ClearStarts();
                if(TrySeatCrossingApproaches())
                {
                    foreach(bool opposed in MatchApproaches(place))
                    {
                        if(opposed)
                        {
                            if(reserve.Count==0)
                            {
                                held=(causeways,trimmed,reliefSurface,inlandTravel,cliffs);
                                heldTrees=(WoodShape[])woodShapes.Clone();
                            }
                            reserve.Add((shift,((int X,int Y)[])pads.Clone()));
                            continue;
                        }
                        if(!access.CanSeat(0) || !access.CanSeat(1)) continue;
                        access.UseWorksites(true);
                        yield return access;
                        access.UseWorksites(false);
                    }
                    // Discard only this district's engineered grade and
                    // clearance. Try another connected bank on this map.
                    (causeways,trimmed,reliefSurface,inlandTravel,cliffs)=original;
                    Array.Copy(trees,woodShapes,trees.Length);
                }
            }
            // Exact worker and Scout clearance, deployment, and measured
            // travel fairness remain mandatory even on a disjoint field.
            foreach(var district in reserve)
            {
                access.Choose(district.Shift,inland,interior);
                ClearStarts();
                if(district.Shift==reserve[0].Shift)
                {
                    (causeways,trimmed,reliefSurface,inlandTravel,cliffs)=held;
                    Array.Copy(heldTrees!,woodShapes,woodShapes.Length);
                }
                else if(!TrySeatCrossingApproaches()) continue;
                Array.Copy(district.Pads,pads,pads.Length);
                if(access.CanSeat(0) && access.CanSeat(1))
                {
                    access.UseWorksites(true);
                    yield return access;
                    access.UseWorksites(false);
                }
                (causeways,trimmed,reliefSurface,inlandTravel,cliffs)=original;
                Array.Copy(trees,woodShapes,trees.Length);
            }
        }

        private void ClearStarts()
        {
            for(int bank=0;bank<Banks;bank++)
            for(int slot=0;slot<StartsPerBank;slot++)
            {
                int id=Candidate(bank,slot);
                pads[id]=pads[HomePost(id)]=default;
            }
        }

        private IEnumerable<bool> MatchApproaches(Func<int,int,int,int,bool> place)
        {
            const int ratio=TravelRatio;
            // Start near the middle of the playable bank, then search
            // out and back. A half-width travel band leaves room for
            // ordinary Scout launches from the other side of a base.
            var pools=new List<(int Cost,int X,int Y)>[Banks];
            int lower=0,upper=int.MaxValue;
            int dy=new RidgeSite(0,0,Hull.Base,0,0,scale:Scale).Delivery(SlotCount/2,false).Y;
            for(int bank=0;bank<Banks;bank++)
            {
                var choices=pools[bank]=CostedApproaches(bank,dy);
                if(choices.Count==0) yield break;
                choices.Sort();
                lower=Math.Max(lower,choices[0].Cost);
                upper=Math.Min(upper,choices[choices.Count-1].Cost);
            }

            bool Match(int start,int end,int descending=-1)
            {
                ClearStarts();
                for(int bank=0;bank<Banks;bank++)
                {
                    int slot=0;
                    var choices=pools[bank];
                    bool reverse=bank==descending || descending==Banks;
                    int first=reverse
                        ? end==int.MaxValue ? choices.Count-1 : ~choices.BinarySearch((end,int.MaxValue,int.MaxValue))-1
                        :
                        choices.BinarySearch((start,int.MinValue,int.MinValue));
                    if(reverse && first<0) return false;
                    int step=reverse ? -1 : 1;
                    for(int i=first<0?~first:first;i>=0 && i<choices.Count;i+=step)
                    {
                        var p=choices[i];
                        if(p.Cost>end || p.Cost<start) break;
                        if(place(bank,slot,p.X,p.Y) && ++slot==StartsPerBank) break;
                    }
                    if(slot!=StartsPerBank) return false;
                }
                return true;
            }

            // A valid distance band may have a crowded inner rim.
            // Search the far ends too when no founding sites survived.
            for(int pass=0;pass<2;pass++)
            for(int width=(ratio-100)/2;width<=ratio-100;width*=2)
            {
                // The two banks need not share an exact travel radius.
                // Even disjoint ranges can fit inside one legal band.
                int first=(int)((100L*lower+99+width)/(100+width));
                if(first>upper) continue;
                int preferred=Math.Max(first,Math.Min(upper,LandMargin/2));
                bool Fits(int start)=>Match(start,(int)((long)start*(100+width)/100),pass==0 ? -1 : Banks);
                if(Fits(preferred)) yield return false;
                for(int start=preferred;start<upper;)
                {
                    start=Math.Min(upper,start+Math.Max(AccessPitch,start*width/200));
                    if(Fits(start)) yield return false;
                }
                for(int start=preferred;start>first;)
                {
                    start=Math.Max(first,start-Math.Max(AccessPitch,start*width/200));
                    if(Fits(start)) yield return false;
                }
            }

            // A scout can take a supported shortcut missed by the
            // worker cost field. If no band worked, nominate opposing
            // extremes for the same live route checks after all districts.
            int shorter=pools[0][pools[0].Count-1].Cost<=pools[1][pools[1].Count-1].Cost ? 0 : 1;
            if(Match(0,int.MaxValue,shorter)) yield return true;
            if(Match(0,int.MaxValue,1-shorter)) yield return true;
        }

        // Opening fairness concerns the playable path from a real
        // launch. The field ranks cells before occupancy and can miss
        // shortcuts across shoulders or detours around finished sites.
        private const int TravelRatio=118;
        private bool FairApproaches()
        {
            // Enforce the minimum public approach across the full width
            // of either crossing even before detours are considered.
            const int minimumApproach=390000;
            for(int lane=0;lane<SpanCount;lane++)
            {
                if(!Open(lane)) continue;
                int end=SpanY(lane),margin=LaneClearance(lane);
                double total=0;
                for(int bank=0;bank<Banks;bank++)
                {
                    double shortest=double.PositiveInfinity;
                    for(int i=0;i<StartsPerBank;i++)
                    {
                        var p=Pad(Candidate(bank,i));
                        int y=Math.Max(end-margin,Math.Min(end+margin,p.Y));
                        shortest=Math.Min(shortest,Length(p.X,p.Y,OriginX,y));
                    }
                    total+=shortest;
                }
                if(total<minimumApproach) return false;
            }

            var field=ForDeployment();
            double Shorter(int bank,int slot)
            {
                var start=RidgeHomestead.Opening(field,bank,Candidate(bank,slot),RidgeConfig.Standard);
                if(!start.Allowed) return double.PositiveInfinity;
                var land=field.WithSites(new[]{start.Site});
                for(int i=0;i<RidgeSite.ExitCount;i++)
                {
                    var p=RidgeConvoy.Door(start.Site,Hull.Scout,i);
                    if(!RidgeConvoy.Fits(land,Hull.Scout,p.X,p.Y)) continue;
                    double distance=double.PositiveInfinity;
                    for(int lane=0;lane<SpanCount;lane++)
                    {
                        if(!Open(lane)) continue;
                        var steps=RidgeConvoy.Plan(land,Hull.Scout,p.X,p.Y,OriginX,SpanY(lane));
                        if(steps==null) return double.PositiveInfinity;
                        var prev=p;
                        double length=0;
                        foreach(var next in steps)
                        {
                            length+=Length(prev.X,prev.Y,next.X,next.Y);
                            prev=next;
                        }
                        distance=Math.Min(distance,length);
                    }
                    return distance;
                }
                return double.PositiveInfinity;
            }
            var low=new double[]{double.PositiveInfinity,double.PositiveInfinity};
            var high=new double[Banks];
            for(int i=0;i<StartsPerBank;i++)
            for(int bank=0;bank<Banks;bank++)
            {
                double d=Shorter(bank,i);
                if(double.IsInfinity(d) || double.IsNaN(d) || d<=0) return false;
                low[bank]=Math.Min(low[bank],d);
                high[bank]=Math.Max(high[bank],d);
                if(100*high[bank]>TravelRatio*low[1-bank] || 100*high[1-bank]>TravelRatio*low[bank])
                    return false;
            }
            return true;
        }

        public int Width => WidthFromMargin(Margin);
        public string Code => ((uint)Fingerprint).ToString("X8", CultureInfo.InvariantCulture);
        public int Fingerprint { get; private set; }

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
            line.Append(',').Append(Capacity.ToString(CultureInfo.InvariantCulture));
            for(int i=0;i<Fields;i++)
                if(i!=LandFields) line.Append(',').Append(plan[i].ToString(CultureInfo.InvariantCulture));
            return line.ToString();
        }

        public static bool TryBlueprint(string input,out RidgeMap layout)
        {
            layout=null!;
            if(string.IsNullOrEmpty(input) || input.Length>Fields*8+16) return false;
            var numbers=input.Split(',');
            if(numbers.Length!=Fields+1 || numbers[0]!=Version.ToString(CultureInfo.InvariantCulture) ||
                !int.TryParse(numbers[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count) ||
                count<Banks || count>MaxStarts) return false;
            var raw=new int[Fields];
            raw[LandFields]=MaxStarts-count;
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
                var board=GenerateSurvey(seed&int.MaxValue,compact,cover,template?.Expanded??true,
                    template?.Rich??true,template?.Capacity??MaxStarts);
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
