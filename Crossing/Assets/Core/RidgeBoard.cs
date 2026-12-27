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
        public int Width => Margin / 500;
        public string Code => ((uint)Fingerprint).ToString("X8", CultureInfo.InvariantCulture);
        public int Fingerprint { get; private set; }
        private const int CapacityVersion=5, SpacingVersion=6;
        public int BoardVersion => Estuary ? EstuaryVersion : Folded ? FoldVersion :
            Terraces ? TerraceVersion : Foreland ? ForelandVersion :
            Outcrops ? OutcropVersion : Gullies ? GullyVersion :
            Headlands ? HeadlandVersion :
            Capes ? CapeVersion : Relief ? ReliefVersion :
            Bights ? BightVersion : Flanks ? FlankVersion : Coastal ? CoastVersion :
            FeederWoods ? FeederVersion : Wilds ? WildVersion :
            Frontier ? FrontierVersion : Extended ? Version : plan[GapIndex]==0 ? CapacityVersion : SpacingVersion;
        private int GeometryHash(bool legacy=false)
        {
            int hash=legacy ? 4*31+Banks : BoardVersion*31+Capacity;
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
            if (FreePlacement && (Structures.Length!=0 || Supports.Length!=0 ||
                BuiltMask!=Survey.BuiltMask || OpenMask!=Survey.OpenMask || ClearedMask!=Survey.ClearedMask))
            {
                foreach(var road in Survey.WithSites(Array.Empty<RidgeSite>()).Roads(seat)) yield return road;
                yield break;
            }

            foreach(var (start,end) in RoadLinks(seat,reserve:false))
            {
                var a=start;
                var chain=Route(a.X,a.Y,end.X,end.Y);
                if(chain==null) throw new InvalidOperationException($"Unreachable public apron {a} to {end}");
                foreach(var point in chain)
                {
                    yield return (a.X,a.Y,point.X,point.Y);
                    a=point;
                }
            }
        }

        // Share the public terminals with forest succession. Resolve actual
        // paths only after the standing woodland and all walls are complete.
        private IEnumerable<((int X,int Y) Start,(int X,int Y) End)> RoadLinks(int seat,bool reserve)
        {
            int direction=BankSign(seat);
            // Join the two bridgeheads to the resources and the civilian works.
            // Leave the unoccupied house plots alone. Both possible bends are on
            // the public survey, chosen without consulting a player's buildings.
            int centreSlot=RidgeLayout.SlotCount/2;
            var yard=FreePlacement ? PickupAt(RidgeLayout.Mine(seat)+(D(seat,7)&1),centreSlot)
                                   : ExitAt(RidgeLayout.Yard(seat),0);
            if(Extended)
            {
                foreach (int gate in new[]{GateRadius(0),GateRadius(1)})
                {
                    var foot=SurveyPoint(seat,gate,OldNorth);
                    yield return (yard,foot);
                    yield return (foot,SurveyPoint(seat,gate,Spine-RingDiameter/2-5000));
                }
                foreach(int n in new[]{Street,Spine-RingDiameter/2-5000})
                    yield return (SurveyPoint(seat,BayInner,n),SurveyPoint(seat,GateRadius(1),n));
            }
            if(Frontier)
            {
                var left=At(seat,NearEdge+5400,Spine-28600);
                var right=At(seat,FarEdge-3600,Spine-28600);
                var a=At(seat,NearEdge+5400,NorthEnd-10400);
                var b=At(seat,FarEdge-3600,NorthEnd-10400);
                yield return (At(seat,BayInner,Spine-RingDiameter/2-5000),left);
                yield return (At(seat,GateRadius(1),Spine-RingDiameter/2-5000),right);
                yield return (left,a);
                yield return (right,b);
                yield return (a,b);
                for(int i=RidgeLayout.SiteCount;i<DrySites;i++)
                {
                    var p=Site(i);
                    if(p.Seat!=seat)continue;
                    var start=At(seat,Math.Abs(p.X-RidgeLayout.OriginX),p.Y<RidgeLayout.SouthY-ShelfEnd ? NorthEnd-10400 : Street);
                    // A return-shore seam can project onto water at the
                    // street. Short estuaries have no third workyard, so
                    // join their already connected outer upland turnout.
                    if(!reserve && Wilds && (Expanded || Estuary) && Blocked(start.X,start.Y))
                        start=Expanded ? WorkyardEntrance(seat,2) : b;
                    yield return (start,PickupAt(i,2));
                }
            }
            for(int k=0;k<WorkyardCount;k++)
            {
                var target=WorkyardEntrance(seat,k);
                var join=k==2 ? At(seat,NearEdge+5400,NorthEnd-10400) :
                    (RidgeLayout.OriginX+direction*69000,k==0?MainY:BypassY);
                yield return (join,target);
            }
            for(int lane=0;lane<2;lane++)
            {
                int centre=lane==0?MainY:BypassY;
                var mouth=(RidgeLayout.OriginX+direction*13000,centre);
                var junction=(RidgeLayout.OriginX+direction*69000,centre+(lane==0? -2200:0)+D(seat,7)*320);
                yield return (mouth,junction);
                yield return (junction,yard);
            }
            if (FreePlacement)
            {
                // A through route follows the public outcrop line instead of
                // ending at any of the historical production door positions.
                var centre=PickupAt(seat*3,centreSlot);
                yield return (yard,centre);
                for(int i=1;i<StartsPerBank;i++)
                {
                    var end=PickupAt(RidgeLayout.HomeNode(RidgeLayout.Candidate(seat,i)),centreSlot);
                    yield return (centre,end);
                }
                yield break;
            }
            yield return (ExitAt(3*seat+1,0),yard);
            for(int i=0;i<StartsPerBank;i++)
            {
                var basin=ExitAt(RidgeLayout.Candidate(seat,i),0);
                yield return (yard,basin);
            }
        }

        internal string LegacyCode => ((uint)GeometryHash(true)).ToString("X8", CultureInfo.InvariantCulture);
        public string Blueprint() => Blueprint(false);
        internal string Blueprint(bool legacy)
        {
            if (legacy && BoardVersion!=CapacityVersion)
                throw new InvalidOperationException("Variable spacing requires a newer board format.");
            var line=new StringBuilder();
            line.Append(legacy ? 4 : BoardVersion).Append(',').Append(legacy ? Banks : Capacity);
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
                version<4 || version>EstuaryVersion || numbers[0]!=version.ToString(CultureInfo.InvariantCulture)) return false;
            bool legacy=version==4, extended=version>=Version, spaced=version>=SpacingVersion;
            if(numbers.Length!=LandFields+2+(extended ? 2 : spaced ? 1 : 0) ||
               (legacy && numbers[1]!="2") ||
               !int.TryParse(numbers[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count) ||
               count<Banks || count>MaxStarts) return false;
            var raw=new int[Fields];
            raw[LandFields]=legacy ? 0 : MaxStarts-count;
            for(int i=0;i<LandFields;i++)
                if(!int.TryParse(numbers[i+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out raw[i])) return false;
            // A v6 zero offset would give one board two different save names.
            if (spaced && (!int.TryParse(numbers[LandFields+2],NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,out raw[GapIndex]) || (!extended && raw[GapIndex]==0))) return false;
            if(extended && (!int.TryParse(numbers[LandFields+3],NumberStyles.None,
                CultureInfo.InvariantCulture,out raw[Extension]) || raw[Extension]<1 || !AssignedExtension(raw[Extension]))) return false;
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
            var candidate=Revised(raw);
            if(!candidate.Playable()) return false;
            revised=candidate;
            return true;
        }

        // Retain the chosen coast during an editor round trip through inland.
        // V11–13 return to a plain v10 inland board on save. V14 persists
        // the relief generation on both sides of the edit. V15 and later
        // retain their distinct coasts over v14 inland only in the editor.
        private int restoreCoast;
        public bool TryShore(bool coastal,out RidgeMap revised)
        {
            revised=this;
            if(coastal==Coastal) return true;
            if(!FeederWoods) return false;
            var candidate=coastal ? WithCoast() : WithProfile(Relief ? ReliefInlandOffset : FeederOffset);
            if(!Relief || Capes || restoreCoast>=CapeOffset)
            {
                if(coastal && restoreCoast>CoastOffset) candidate=candidate.ShoreProfile(restoreCoast);
                if(!coastal) candidate.restoreCoast=ProfileOffset;
            }
            if(!candidate.Playable()) return false;
            revised=candidate;
            return true;
        }

        // Reroll terrain and bridge locations while retaining authored scale,
        // density, bank type, cover and available starts. Fresh coasts use
        // Estuary on every attempt. Preserve the chosen survey generation
        // on a reroll and explicit v14 relief controls on historical inputs.
        public static bool TryRollBoard(int seed,bool compact,int cover,RidgeMap? template,out RidgeMap revised,
            bool relief=false)
        {
            revised=template??Reference;
            if(!RidgeConfig.Setting(RidgeConfig.CoverIndex).Accepts(cover)) return false;
            bool expanded=template==null || !template.Frontier || template.Expanded;
            bool dense=template==null || !template.Frontier || template.Rich;
            bool coastal=template==null || !template.FeederWoods || template.Coastal;
            for(int attempt=0;attempt<12;attempt++)
            {
                var survey=Generate(unchecked(seed+attempt)&int.MaxValue,compact,cover)
                    .WithCapacity(template?.Capacity??MaxStarts).WithFrontier(expanded,dense);
                RidgeMap candidate;
                if(!coastal) candidate=survey.WithWilds();
                else if(template?.Coastal==true) candidate=survey.WithProfile(template.ProfileOffset);
                else if(relief) candidate=survey.WithCoast();
                else candidate=survey.WithCoast().WithEstuary();
                if(relief || template?.Relief==true) candidate=candidate.WithRelief();
                if(!candidate.Playable()) continue;
                // Like Resite, retain an unsaved coast choice while the
                // player is adjusting an inland draft in the map picker.
                if(!coastal && template!=null) candidate.restoreCoast=template.Survey.restoreCoast;
                revised=candidate;
                return true;
            }
            return false;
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

        // Retain the original five-line record for callers saving only a survey.
        public bool TrySaveBoard(RidgeMap map,out int slot,out string error) =>
            WriteBoard(null,map,null,out slot,out error);

        public bool TrySaveBoard(string title,RidgeMap map,RidgeConfig? deposits,out int slot,out string error)
        {
            if(!ValidTitle(title))
            {
                slot=0;
                error=$"Use a name of up to {NameLength} characters including a letter or digit.";
                return false;
            }
            return WriteBoard(title,map,deposits,out slot,out error);
        }

        private bool WriteBoard(string? title,RidgeMap map,RidgeConfig? deposits,out int slot,out string error)
        {
            slot=0;
            error="Cannot save this map. Check its routes or roll again.";
            if(!map.Playable()) return false;
            error="Cannot add a map. Check access to RidgeRules/Boards.";
            try
            {
                PrepareFolder();
                var b=Boards;
                b.PrepareFolder();
                int next=b.Latest()+1;
                if(next>LastSlot) { error="No more local map slots."; return false; }
                string body=title==null ? Header(next)+"Ridge "+map.Code+"\n"+map.Blueprint()+"\n" :
                    NamedBody(next,title,map,deposits);
                b.Publish(b.RevisionPath(next),Checksum(body)+body,false);
                slot=next;
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
        public bool TryBoard(int slot,out int last,out RidgeMap map,out string error)
        {
            bool found=TryOpenBoard(slot,RidgeConfig.Default,out last,out var saved,out error);
            map=found ? saved.Map : RidgeMap.Reference;
            return found;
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
                bool legacy=lines.Length==5, deposits=lines.Length==6+DepositKeys.Length;
                if((!legacy && !deposits && lines.Length!=6) || !lines[2].StartsWith("# Name ",StringComparison.Ordinal))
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
                string code=lines[3].StartsWith("4,",StringComparison.Ordinal) ? loaded.LegacyCode : loaded.Code;
                string body=legacy ? Header(slot)+"Ridge "+code+"\n"+lines[3]+"\n" :
                    NamedBody(slot,title,loaded,deposits ? setup : null);
                if(text!=Checksum(body)+body) return false;
                saved=new BoardCopy(title,slot,loaded,setup,deposits);
                error="";
                return true;
            }
            catch(Exception e) when(FileError(e)) { return false; }
        }
    }
}
