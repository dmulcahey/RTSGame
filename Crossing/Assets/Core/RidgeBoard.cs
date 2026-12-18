#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Persist finished public geometry, never the generator seed or deployment.
        // The same validated record is handed to the helper and both players.
        public const int Players = 2, StartsPerBank=3, MaxStarts=Players*StartsPerBank;
        // The pair playing this match is independent of the number of starts.
        // Field 64 encodes withheld slots so a zero-filled plan offers all six.
        public int Capacity => MaxStarts-plan[LandFields];
        public int Slots(int bank) => (Capacity+Players-1-bank)/Players;
        public RidgeMap WithCapacity(int count)
        {
            if(count<Players || count>MaxStarts) throw new ArgumentOutOfRangeException(nameof(count));
            var raw=(int[])plan.Clone();
            raw[LandFields]=MaxStarts-count;
            return new RidgeMap(raw);
        }

        public RidgeMap WithGap(int metres)
        {
            if (metres<MinGapMetres || metres>MaxGapMetres)
                throw new ArgumentOutOfRangeException(nameof(metres));
            if (metres==GapMetres) return this;
            int[] raw=(int[])plan.Clone();
            raw[GapIndex]=metres-DefaultGapMetres;
            return new RidgeMap(raw);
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
        public int Width => Margin / 500;
        public string Code => ((uint)Fingerprint).ToString("X8", CultureInfo.InvariantCulture);
        public int Fingerprint { get; private set; }
        private const int CapacityVersion=5, SpacingVersion=6;
        public int BoardVersion => Coastal ? CoastVersion : FeederWoods ? FeederVersion : Wilds ? WildVersion :
            Frontier ? FrontierVersion : Extended ? Version : plan[GapIndex]==0 ? CapacityVersion : SpacingVersion;
        private int GeometryHash(bool legacy=false)
        {
            int hash=legacy ? 4*31+Players : BoardVersion*31+Capacity;
            for (int i=0; i<LandFields; i++) hash=unchecked(hash*16777619 ^ plan[i]);
            if (!legacy && BoardVersion>=SpacingVersion) hash=unchecked(hash*16777619 ^ plan[GapIndex]);
            if(!legacy && Extended) hash=unchecked(hash*16777619 ^ plan[Extension]);
            return hash;
        }
        public int Agreement(RidgeConfig rules) => unchecked(rules.Hash*31+Fingerprint);

        // Two arterial roads leave the bridgeheads. The first leg respects the
        // certified approaches. Beyond those, use the same corner graph as orders.
        // A public road must never disclose an opening or bend as new sites appear.
        public IEnumerable<(int X,int Y,int U,int V)> Roads(int seat)
        {
            int direction=BankSign(seat);
            if (FreePlacement && (Structures.Length!=0 || Supports.Length!=0 ||
                BuiltMask!=Survey.BuiltMask || OpenMask!=Survey.OpenMask || ClearedMask!=Survey.ClearedMask))
            {
                foreach(var road in Survey.WithSites(Array.Empty<RidgeSite>()).Roads(seat)) yield return road;
                yield break;
            }

            // Join the two bridgeheads to the resources and the civilian works.
            // Leave the unoccupied house plots alone. Both possible bends are on
            // the public survey, chosen without consulting a player's buildings.
            int centreSlot=RidgeLayout.SlotCount/2;
            var yard=FreePlacement ? PickupAt(RidgeLayout.Mine(seat)+(D(seat,7)&1),centreSlot)
                                   : ExitAt(RidgeLayout.Yard(seat),0);
            IEnumerable<(int,int,int,int)> Join((int X,int Y) a,(int X,int Y) b)
            {
                var chain=Route(a.X,a.Y,b.X,b.Y);
                if(chain==null) throw new InvalidOperationException("Unreachable public apron");
                foreach(var point in chain)
                {
                    yield return (a.X,a.Y,point.X,point.Y);
                    a=point;
                }
            }
            if(Extended)
            {
                foreach (int gate in new[]{GateRadius(0),GateRadius(1)})
                {
                    var foot=SurveyPoint(seat,gate,OldNorth);
                    foreach(var edge in Join(yard,foot)) yield return edge;
                    foreach(var edge in Join(foot,SurveyPoint(seat,gate,Spine-RingDiameter/2-5000)))
                        yield return edge;
                }
                foreach(int n in new[]{Street,Spine-RingDiameter/2-5000})
                    foreach(var edge in Join(SurveyPoint(seat,BayInner,n),SurveyPoint(seat,GateRadius(1),n))) yield return edge;
            }
            if(Frontier)
            {
                var left=At(seat,NearEdge+5400,Spine-28600);
                var right=At(seat,FarEdge-3600,Spine-28600);
                var a=At(seat,NearEdge+5400,NorthEnd-10400);
                var b=At(seat,FarEdge-3600,NorthEnd-10400);
                foreach(var e in Join(At(seat,BayInner,Spine-RingDiameter/2-5000),left)) yield return e;
                foreach(var e in Join(At(seat,GateRadius(1),Spine-RingDiameter/2-5000),right)) yield return e;
                foreach(var e in Join(left,a)) yield return e;
                foreach(var e in Join(right,b)) yield return e;
                foreach(var e in Join(a,b)) yield return e;
                for(int i=RidgeLayout.SiteCount;i<SiteTotal;i++)
                {
                    var p=Site(i);
                    if(p.Seat!=seat)continue;
                    var start=At(seat,Math.Abs(p.X-RidgeLayout.OriginX),p.Y<RidgeLayout.SouthY-ShelfEnd ? NorthEnd-10400 : Street);
                    if(Wilds && Expanded && Blocked(start.X,start.Y)) start=WorkyardEntrance(seat,2);
                    foreach(var e in Join(start,PickupAt(i,2)))yield return e;
                }
            }
            for(int k=0;k<WorkyardCount;k++)
            {
                var target=WorkyardEntrance(seat,k);
                var join=k==2 ? At(seat,NearEdge+5400,NorthEnd-10400) :
                    (RidgeLayout.OriginX+direction*69000,k==0?MainY:BypassY);
                foreach(var e in Join(join,target)) yield return e;
            }
            for(int lane=0;lane<2;lane++)
            {
                int centre=lane==0?MainY:BypassY;
                var mouth=(RidgeLayout.OriginX+direction*13000,centre);
                var junction=(RidgeLayout.OriginX+direction*69000,centre+(lane==0? -2200:0)+D(seat,7)*320);
                foreach(var edge in Join(mouth,junction)) yield return edge;
                foreach(var edge in Join(junction,yard)) yield return edge;
            }
            if (FreePlacement)
            {
                // A through route follows the public outcrop line instead of
                // ending at any of the historical production door positions.
                var centre=PickupAt(seat*3,centreSlot);
                foreach(var edge in Join(yard,centre)) yield return edge;
                for(int i=1;i<StartsPerBank;i++)
                {
                    var end=PickupAt(RidgeLayout.HomeNode(RidgeLayout.Candidate(seat,i)),centreSlot);
                    foreach(var edge in Join(centre,end)) yield return edge;
                }
                yield break;
            }
            foreach(var edge in Join(ExitAt(3*seat+1,0),yard)) yield return edge;
            for(int i=0;i<StartsPerBank;i++)
            {
                var basin=ExitAt(RidgeLayout.Candidate(seat,i),0);
                foreach(var edge in Join(yard,basin)) yield return edge;
            }
        }

        internal string LegacyCode => ((uint)GeometryHash(true)).ToString("X8", CultureInfo.InvariantCulture);
        public string Blueprint() => Blueprint(false);
        internal string Blueprint(bool legacy)
        {
            if (legacy && BoardVersion!=CapacityVersion)
                throw new InvalidOperationException("Variable spacing requires a newer board format.");
            var line=new StringBuilder();
            line.Append(legacy ? 4 : BoardVersion).Append(',').Append(legacy ? Players : Capacity);
            for(int i=0;i<LandFields;i++) line.Append(',').Append(plan[i].ToString(CultureInfo.InvariantCulture));
            if (BoardVersion>=SpacingVersion) line.Append(',').Append(plan[GapIndex].ToString(CultureInfo.InvariantCulture));
            if(Extended) line.Append(',').Append(plan[Extension].ToString(CultureInfo.InvariantCulture));
            return line.ToString();
        }
        public static bool TryBlueprint(string input,out RidgeMap layout)
        {
            layout=Reference;
            if(string.IsNullOrEmpty(input)||input.Length>Fields*8+16) return false;
            var numbers=input.Split(',');
            // V4's second field meant required participants. Those maps had
            // six physical basins. Preserve their identity when reading old files.
            if(!int.TryParse(numbers[0],NumberStyles.None,CultureInfo.InvariantCulture,out int version) ||
                version<4 || version>CoastVersion || numbers[0]!=version.ToString(CultureInfo.InvariantCulture)) return false;
            bool legacy=version==4, extended=version>=Version, spaced=version>=SpacingVersion;
            if(numbers.Length!=LandFields+2+(extended ? 2 : spaced ? 1 : 0) ||
               (legacy && numbers[1]!="2") ||
               !int.TryParse(numbers[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count) ||
               count<Players || count>MaxStarts) return false;
            var raw=new int[Fields];
            raw[LandFields]=legacy ? 0 : MaxStarts-count;
            for(int i=0;i<LandFields;i++)
                if(!int.TryParse(numbers[i+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out raw[i])) return false;
            // A v6 zero offset would give one board two different save names.
            if (spaced && (!int.TryParse(numbers[LandFields+2],NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,out raw[GapIndex]) || (!extended && raw[GapIndex]==0))) return false;
            if(extended && (!int.TryParse(numbers[LandFields+3],NumberStyles.None,
                CultureInfo.InvariantCulture,out raw[Extension]) || raw[Extension]<1 || raw[Extension]>Extensions)) return false;
            try
            {
                var board=new RidgeMap(raw);
                if(!legacy && board.BoardVersion!=version) return false;
                if(board.Blueprint(legacy)!=input || !board.Playable()) return false;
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
            var candidate=new RidgeMap(raw);
            if(!candidate.Playable()) return false;
            revised=candidate;
            return true;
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

        public bool TrySaveBoard(RidgeMap map,out int slot,out string error)
        {
            slot=0;
            error="Cannot save board.";
            if(!map.Playable()) return false;
            try
            {
                PrepareFolder();
                var b=Boards;
                b.PrepareFolder();
                int next=b.Latest()+1;
                if(next>LastSlot) return false;
                string body=Header(next)+"Ridge "+map.Code+"\n"+map.Blueprint()+"\n";
                b.Publish(b.RevisionPath(next),Checksum(body)+body,false);
                slot=next;
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
        public bool TryBoard(int slot,out int last,out RidgeMap map,out string error)
        {
            map=RidgeMap.Reference;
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
                if(lines.Length!=5 || !RidgeMap.TryBlueprint(lines[3],out var loaded)) return false;
                string code=lines[3].StartsWith("4,",StringComparison.Ordinal) ? loaded.LegacyCode : loaded.Code;
                string body=Header(slot)+"Ridge "+code+"\n"+lines[3]+"\n";
                if(text!=Checksum(body)+body) return false;
                map=loaded;
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
    }
}
