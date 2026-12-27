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

            if(Estuary)
            {
                foreach(var road in EstuaryRoads(seat)) yield return road;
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

        // The old rectangular perimeter is still part of the v22 woodland
        // survey. Paint the public haul tree *after* that survey is complete.
        // All leaves serve real work, regardless of the occupied starting pads.
        private List<(int X,int Y,int U,int V)> EstuaryRoads(int seat)
        {
            var edges=new List<(int X,int Y,int U,int V)>();
            var branch=new List<(int X,int Y)>();
            int sign=BankSign(seat);
            int centre=RidgeLayout.SlotCount/2;
            var mouth=RoadMouth(seat,MainY);

            // Find the nearest point on a built lane, not the nearest
            // intersection. Split at the actual junction so the inset,
            // road mask and verge all see the same connected centreline.
            ((int X,int Y) Point,int Edge) Nearest((int X,int Y) target,bool lowland)
            {
                var point=mouth;
                int edge=-1;
                long best=long.MaxValue;
                for(int i=0;i<edges.Count;i++)
                {
                    var (x,y,u,v)=edges[i];
                    if(lowland && Math.Min(y,v)<RidgeLayout.MinY) continue;
                    long dx=u-x,dy=v-y;
                    double t=Math.Clamp(((target.X-x)*dx+(target.Y-y)*dy)/(double)(dx*dx+dy*dy),0,1);
                    int px=x+(int)Math.Round(t*dx),py=y+(int)Math.Round(t*dy);
                    long a=target.X-px,b=target.Y-py;
                    long distance=a*a+b*b;
                    if(distance>=best) continue;
                    // A projected corner can round into a closed wall.
                    if(t>0 && t<1 && (!Clear(x,y,px,py) || !Clear(px,py,u,v))) continue;
                    best=distance;
                    point=(px,py);
                    edge=i;
                }
                return (point,edge);
            }

            void Trace((int X,int Y) a,(int X,int Y) b)
            {
                if(a==b) return;
                var chain=Route(a.X,a.Y,b.X,b.Y);
                if(chain==null) throw new InvalidOperationException($"Unreachable public apron {a} to {b}");
                branch.AddRange(chain);
            }

            void Join((int X,int Y) target,int gate=-1)
            {
                // Keep each narrow pass on its own route up from the
                // valley. Continue past its crest to a real loading face.
                var foot=gate<0 ? target : At(seat,GateRadius(gate),OldNorth);
                var (start,edge)=Nearest(foot,gate>=0);
                branch.Clear();
                Trace(start,foot);
                // A detour around a rock or stand may have come back
                // alongside the road. Join there instead of doubling back.
                for(int j=branch.Count-1;j>=0;j--)
                {
                    var turn=branch[j];
                    var (q,k)=Nearest(turn,gate>=0);
                    if(!Clear(q.X,q.Y,turn.X,turn.Y)) continue;
                    start=q;
                    edge=k;
                    branch.RemoveRange(0,j);
                    break;
                }
                if(gate>=0)
                {
                    var crest=At(seat,GateRadius(gate),ShelfEntry);
                    Trace(foot,crest);
                    Trace(crest,target);
                }
                if(edge>=0)
                {
                    var (x,y,u,v)=edges[edge];
                    if(start!=(x,y) && start!=(u,v))
                    {
                        edges[edge]=(x,y,start.X,start.Y);
                        edges.Add((start.X,start.Y,u,v));
                    }
                }
                foreach(var p in branch)
                {
                    if(start!=p) HaulGrade(start,p,edges,sign);
                    start=p;
                }
            }

            Join(RoadYard(seat));
            Join(RoadMouth(seat,BypassY));
            for(int i=0;i<StartsPerBank;i++)
            {
                int pad=RidgeLayout.Candidate(seat,i);
                Join(FreePlacement ? PickupAt(RidgeLayout.HomeNode(pad),centre) : ExitAt(pad,0));
            }
            if(!FreePlacement) Join(ExitAt(3*seat+1,0));
            for(int i=0;i<WorkyardCount && i<2;i++) Join(WorkyardEntrance(seat,i));

            var north=new List<(int X,int Y)>();
            for(int i=RidgeLayout.SiteCount;i<DrySites;i++)
                if(Site(i).Seat==seat) north.Add(PickupAt(i,centre));
            if(Expanded) north.Add(WorkyardEntrance(seat,2));
            // Even the smallest estuary has two dry coastal seams per
            // bank. Serve opposite sides through different shelf passes.
            north.Sort((a,b)=>a.X!=b.X ? sign*a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            Join(north[0],0);
            Join(north[north.Count-1],1);
            for(int i=1;i<north.Count-1;i++) Join(north[i]);
            return edges;
        }

        // Estimate earthwork from longitudinal grade and crossfall over
        // the travelled width. Compare one straight line with broad bows
        // on either side. Flat ground stays straight. A cheap alignment
        // can never excuse clipping a bend across water, rock or timber.
        private void HaulGrade((int X,int Y) a,(int X,int Y) b,
            List<(int X,int Y,int U,int V)> edges,int bank)
        {
            int dx=b.X-a.X,dy=b.Y-a.Y;
            double run=Battlefield.Length(dx,dy);
            const int width=RidgeLayout.LaneHalfWidth*2;
            if(run<4*width)
            {
                edges.Add((a.X,a.Y,b.X,b.Y));
                return;
            }
            int steps=(int)Math.Ceiling(run/(2*width));
            (int X,int Y) Station(int i,double offset)
            {
                double t=i/(double)steps;
                double bend=4*t*(1-t)*offset/run;
                return (a.X+(int)Math.Round(t*dx-bend*dy),a.Y+(int)Math.Round(t*dy+bend*dx));
            }
            double Cost(double offset)
            {
                var p=a;
                int h=Grade(p.X,p.Y);
                double value=0;
                for(int i=1;i<=steps;i++)
                {
                    var q=Station(i,offset);
                    if(offset!=0 && (bank*(q.X-RidgeLayout.OriginX)<RidgeLayout.Bank ||
                        !Contains(q.X,q.Y) || !Clear(p.X,p.Y,q.X,q.Y))) return double.MaxValue;
                    double x=q.X-p.X,y=q.Y-p.Y;
                    double length=Battlefield.Length(x,y);
                    int sideX=(int)Math.Round(-y*width/(2*length)),sideY=(int)Math.Round(x*width/(2*length));
                    int samples=(int)Math.Ceiling(length/ReliefPitch);
                    double step=length/samples;
                    for(int j=1;j<=samples;j++)
                    {
                        int u=p.X+(int)Math.Round(x*j/samples),v=p.Y+(int)Math.Round(y*j/samples);
                        int height=Grade(u,v);
                        double grade=(height-h)/step;
                        double tilt=(Grade(u+sideX,v+sideY)-Grade(u-sideX,v-sideY))/(double)width;
                        value+=step*(1+12*grade*grade+4*tilt*tilt);
                        h=height;
                    }
                    p=q;
                }
                return value;
            }
            double best=Cost(0),bow=0;
            for(int side=-2;side<=2;side++)
            {
                if(side==0) continue;
                double candidate=side*Math.Min(run/12,width);
                double cost=Cost(candidate);
                if(cost<best) { best=cost; bow=candidate; }
            }
            if(bow==0)
            {
                edges.Add((a.X,a.Y,b.X,b.Y));
                return;
            }
            var prev=a;
            for(int i=1;i<=steps;i++)
            {
                var next=Station(i,bow);
                edges.Add((prev.X,prev.Y,next.X,next.Y));
                prev=next;
            }
        }

        private (int X,int Y) RoadYard(int seat) => FreePlacement ?
            PickupAt(RidgeLayout.Mine(seat)+(D(seat,7)&1),RidgeLayout.SlotCount/2) :
            ExitAt(RidgeLayout.Yard(seat),0);

        internal static (int X,int Y) RoadMouth(int seat,int centre) =>
            (RidgeLayout.OriginX+BankSign(seat)*13000,centre);

        // Share the public terminals with forest succession. Resolve actual
        // paths only after the standing woodland and all walls are complete.
        private IEnumerable<((int X,int Y) Start,(int X,int Y) End)> RoadLinks(int seat,bool reserve)
        {
            int direction=BankSign(seat);
            // Join the two bridgeheads to the resources and the civilian works.
            // Leave the unoccupied house plots alone. Both possible bends are on
            // the public survey, chosen without consulting a player's buildings.
            int centreSlot=RidgeLayout.SlotCount/2;
            var yard=RoadYard(seat);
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
                var mouth=RoadMouth(seat,centre);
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
