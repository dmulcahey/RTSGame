#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Decode one accepted survey, then vary its northern work area. No
    // treatment rerolls a single existing bridge, start or private choice.
    public sealed partial class RidgeMap
    {
        public const int FrontierVersion=8, LongEnd=321000, LowestY=SouthY-LongEnd-RidgeCoast.Reach;
        private const int WidenedNear=23000;
        // The first five values describe v7. Each newer survey family owns
        // four groups of five shapes, ordered Base, Richer, Larger, Combined.
        private const int FrontierProfiles=4, WildOffset=FrontierProfiles, FeederOffset=WildOffset+FrontierProfiles;
        private const int CoastOffset=FeederOffset+FrontierProfiles, FlankOffset=CoastOffset+FrontierProfiles;
        private const int BightOffset=FlankOffset+FrontierProfiles;
        // V14 keeps both inland and coastal relief in the existing public
        // extension field. Old records retain every shape and family number.
        private const int ReliefInlandOffset=BightOffset+FrontierProfiles;
        private const int ReliefCoastOffset=ReliefInlandOffset+FrontierProfiles;
        // V15 changes the coastal return only. Inland relief remains v14.
        private const int CapeOffset=ReliefCoastOffset+FrontierProfiles;
        // Both retired private test profiles stay unassigned. Neither
        // may silently open a raw survey with different ground.
        private const int RetiredOffset=CapeOffset+FrontierProfiles;
        private const int HeadlandOffset=RetiredOffset+2*FrontierProfiles;
        private const int GullyOffset=HeadlandOffset+FrontierProfiles;
        private const int OutcropOffset=GullyOffset+FrontierProfiles;
        private const int ForelandOffset=OutcropOffset+FrontierProfiles;
        private const int TerraceOffset=ForelandOffset+FrontierProfiles;
        private const int FoldOffset=TerraceOffset+FrontierProfiles;
        private const int EstuaryOffset=FoldOffset+FrontierProfiles;
        private static bool AssignedExtension(int n)=>
            (uint)n<=(1+RetiredOffset)*ShelfVariants ||
            n>(1+HeadlandOffset)*ShelfVariants && n<=(1+EstuaryOffset+FrontierProfiles)*ShelfVariants;
        private int ExtensionGroup=>plan[Extension]==0 ? 0 : (plan[Extension]-1)/ShelfVariants;
        private int ProfileOffset=>ExtensionGroup==0 ? 0 : (ExtensionGroup-1)/FrontierProfiles*FrontierProfiles;
        private int ShelfProfile=>ExtensionGroup-ProfileOffset;
        private int ShelfShape=>plan[Extension]==0 ? 0 : (plan[Extension]-1)%ShelfVariants+1;
        public bool Frontier=>ShelfProfile!=0;
        public bool Expanded=>ShelfProfile>=3;
        public bool Rich=>ShelfProfile==2 || ShelfProfile==4;
        public int NearEdge=>Frontier?WidenedNear:ShelfNear;
        public int FarEdge=>ShelfFar;
        public int NorthEnd=>Expanded?LongEnd:ShelfEnd;
        public int GateRadius(int gate)=>gate switch
        {
            0=>Wilds?WildRange(0,85000,132000):InnerGate,
            1=>Wilds?WildRange(1,158000,185000):OuterGate,
            _=>throw new ArgumentOutOfRangeException(nameof(gate))
        };

        public RidgeMap WithFrontier(bool expanded,bool rich)
        {
            if(!Extended)throw new InvalidOperationException("Roll a survey with a northern district first.");
            var raw=(int[])plan.Clone();
            raw[Extension]=ShelfShape+ShelfVariants*(ProfileOffset+1+(expanded?2:0)+(rich?1:0));
            return Revised(raw);
        }
        public RidgeMap OriginalShelf()
        {
            if(!Frontier) return this;
            var raw=(int[])plan.Clone();
            raw[Extension]=ShelfShape;
            return Revised(raw);
        }

        // A pair of work sites and corresponding breaks form one increment.
        // In a compact district use the same proportion and the same stock.
        private const int PairSize=4;
        public int Pairs=>(Rich?1:0)+(Expanded?1:0);
        private int InlandSites=>SiteCount+Pairs*PairSize;
        public int DrySites=>InlandSites+(Coastal?RidgeCoast.SeamCount:0);
        public int SiteTotal=>DrySites+(Coastal?RidgeCoast.ShoalCount:0);
        public bool CoastNode(int id)=>Coastal && id>=InlandSites && id<SiteTotal;
        public bool WetNode(int id)=>Coastal && id>=DrySites && id<SiteTotal;
        private int InlandGroves=>(Wilds?BaseGroves:0)+Pairs*2;
        public int GroveCount { get; }
        private int Region(int i)=>i+(Rich?0:2);
        // Jitter comes from the frozen public roll, paired across banks.
        private int Nudge(int i,int axis)
        {
            uint r=unchecked((uint)(D(0,11)*1789+D(1,11)*7919+i*2971+axis*239));
            return ((int)(r%31)-15)*100;
        }
        private (int Seat,int Type,int X,int Y) NorthernSite(int id)
        {
            if(CoastNode(id))
            {
                // Dry trays retain the inland ordering by bank, then by
                // material. Shoals follow in survey order, alternating banks.
                if(WetNode(id))
                {
                    int shoal=id-DrySites;
                    var water=Coast!.Shoals[shoal];
                    return (shoal%Banks,3,water.X,water.Y);
                }
                int index=id-InlandSites,bank=index/2,material=index%2;
                var seam=Coast!.Seams[material*Banks+bank];
                return (bank,3+material,seam.X,seam.Y);
            }
            int offset=id-SiteCount,seat=offset%PairSize/2;
            int i=Region(2*(offset/PairSize)+offset%2);
            if(Wilds)
            {
                var area=WildPocket(seat,i,false);
                var pos=At(seat,area.R,area.N);
                return (seat,3+i%2,pos.X,pos.Y);
            }
            var (r,n)=i switch { 0=>(81000,124000),1=>(116000,168000),
                2=>(65000,275000),_=>(158000,290000) };
            var p=At(seat,r+Nudge(i,0),n+Nudge(i,1));
            return (seat,3+i%2,p.X,p.Y);
        }
        public (int X,int Y,int Width,int Depth) Grove(int seat,int id)
        {
            if((uint)seat>=Banks)throw new ArgumentOutOfRangeException(nameof(seat));
            if((uint)id>=GroveCount)throw new ArgumentOutOfRangeException(nameof(id));
            return woodland[RidgeFeature.Grove(seat,id)];
        }
        private (int X,int Y,int Width,int Depth) SurveyGrove(int seat,int id)
        {
            if(Wilds) return WildGrove(seat,id);
            int i=Region(id);
            var (r,n)=i switch { 0=>(37000,126000),1=>(84000,168000),
                2=>(104000,262000),_=>(119000,299000) };
            var p=At(seat,r+Nudge(4+i,0),n+Nudge(4+i,1));
            return (p.X,p.Y,4800+Nudge(8+i,0)/2,5300+Nudge(8+i,1)/2);
        }
        public const int FrontierHeight=(MaxY-LowestY)/1000;
        public static int ReserveBase(int id)=>id<SiteCount?id:6+(id-SiteCount)%PairSize;
        public int Shares(int id)=>!CoastNode(id) && ReserveBase(id)>=6 && ReserveBase(id)<10?Pairs+1:1;
        public int Deposit(RidgeConfig config,int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            // Coastal sources have independent budgets. A denser coast
            // must not take stock from established inland routes.
            if(WetNode(id)) return config.ShoalAlloy;
            if(CoastNode(id)) return IsRare(Site(id).Type) ? config.CoastRare : config.CoastAlloy;
            if(Pairs==0 || id<6 || id>=10 && id<SiteCount) return config.Deposit(id);
            // Linked parts share active/density settings. Leave any integer
            // remainder at the old receiver. No new raw stock on a larger map.
            int basis=ReserveBase(id);
            int total=config.Deposit(basis), share=total/(1+Pairs);
            return id<SiteCount ? total-share*Pairs : share;
        }
    }
}
