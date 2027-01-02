#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // One placement source for simulation, AI, picking and Unity. All points
    // are signed wire millimetres. X increases east, Y increases south.
    // Bank geometry is independent of participant IDs and factions.
    public static class RidgeLayout
    {
        public const int OriginX = 6000, SouthY = 4000;
        public const int LaneHalfWidth = 3600, Bank = 12500;
        public const int HomeDepth = 215000, YardDepth = 112000;
        public const int FieldHalfWidth = HomeDepth + 24000;
        // Wire envelope only. The individual survey still owns its command bounds.
        private const int MaxMargin = RidgeMap.WidestLand + RidgeCoast.ReturnWidth;
        public const int MinX = OriginX - MaxMargin, MaxX = OriginX + MaxMargin;
        public const int MinY = SouthY - 67000, MaxY = SouthY + 41000;
        // Two production palettes, each with four inland resource
        // classes, plus four additional expansion pairs and one founding
        // seam per offered homeland. These size storage, not seat rights.
        public const int MaxInlandSites=8+8+RidgeMap.MaxHomelands;
        public const int MaxSites=MaxInlandSites+RidgeMap.MaxShoreSeams+RidgeMap.MaxWaterShoals;
        public const int SlotCount=5,BerthCount=50;
        public const int PadCount=12+2*(RidgeMap.MaxHomelands-2);
        public const int Clearance = 1150;
        // Both terraces are level at every building and loading lane. The
        // approaches rise 1:12 and 1:10. Powers and speed remain horizontal.
        public const int InnerToe=76000, InnerCrest=94000, FirstRise=1500,
            OuterToe=124000, OuterCrest=174000, FinalRise=5000;
        public static float Level(float x)
        {
            x=Math.Abs(x);
            return Math.Clamp((x-InnerToe*.001f)*FirstRise/(InnerCrest-InnerToe),0,FirstRise*.001f)
                + Math.Clamp((x-OuterToe*.001f)*FinalRise/(OuterCrest-OuterToe),0,FinalRise*.001f);
        }
        public const int PadHalfX = 2650, PadHalfZ = 1900, NodeHalfZ = 1100, TowerHalf = 1150;


        public static int Yard(int seat) => 6 + seat * 3;
        public static int Mine(int seat) => 6 + seat * 2;
        // The first two public site groups also contain expansion
        // structures. All further proposals contain a base and a post.
        public static int HomelandPad(int ordinal) => ordinal switch
        {
            0 or 1 => 3*ordinal,
            >=2 and <RidgeMap.MaxHomelands => 12+2*(ordinal-2),
            _=>throw new ArgumentOutOfRangeException(nameof(ordinal))
        };
        public static int HomelandIndex(int pad) => pad switch
        {
            0 or 3=>pad/3,
            >=12 and <PadCount when (pad&1)==0=>2+(pad-12)/2,
            _=>throw new ArgumentOutOfRangeException(nameof(pad))
        };
        public static int HomeNode(int pad) => pad < 6 ? pad : 10 + (pad - 12) / 2;
        public static int HomePost(int pad) => pad < 6 ? Yard(HomelandIndex(pad)) + 2 : pad + 1;
        public static bool IsRare(int type) => type == 2 || type == 4;
        public static Hull Structure(int pad) => pad >= 12 ? ((pad & 1) == 0 ? Hull.Base : Hull.Tower)
            : pad >= 6 ? (pad % 3 == 0 ? Hull.Depot : Hull.Tower)
            : (pad % 3) switch { 0 => Hull.Base, 1 => Hull.Depot, _ => Hull.Tower };
        // Fixed-site games reserve only the actual founding lot and its post.
        // Expansion sites are shared. The worker must still reach a legal foundation.
        public static bool Allowed(int homePad, int pad) =>
            (uint)homePad<PadCount && (uint)pad<PadCount &&
            (pad==homePad || pad==HomePost(homePad) || pad is 1 or 2 or 4 or 5 or 6 or 7 or 9 or 10);
    }

    // The survey is public neutral geometry only. Occupancy is rolled independently
    // by the helper and never encoded here. Clients receive bounded offsets, never
    // a PRNG stream, a home marker or the server's generation seed.
    public sealed partial class RidgeMap
    {
        // Published reports can share a survey with a running AI match.
        // Build cold geometry privately and publish complete immutable rows.
        // A second simultaneous reader always receives the winning instance.
        private static T PublishGeometry<T>(ref T? slot,T value) where T:class =>
            System.Threading.Interlocked.CompareExchange(ref slot,value,null) ?? value;

        // A change to the physical survey for identical public fields is
        // incompatible with every saved board, checkpoint and peer.
        public const int Version = 38, LandFields = 64;
        // Public terrain and capacity determine the engineering survey.
        private const int Extension=LandFields+1;
        public const int Fields=Extension+1;
        public const int CompactInset=40000, StationStep=2000, MaxStation=12000;
        public const int StationSteps=MaxStation/StationStep;
        public const int HeightMetres=(BasinDepth+RidgeCoast.Reach)/1000;
        public const int BreakHalf=2000, BrokenLip=BreakHalf+1;
        public PassageSet OpenMask { get; }
        public int SpanY(int i)
        {
            int y=SpanNearY(i);
            return y+(SpanFarY(i)-y)/2;
        }
        public bool Open(int i) => (uint)i<SpanCount && OpenMask.Contains(i);
        public (int X,int Y) Approach(int i,int end)
        {
            int x=PortalX(i,end switch {0=>-1,1=>1,_=>throw new ArgumentOutOfRangeException(nameof(end))},
                Scale.Wall(Hull.Worker));
            return (x,(int)Math.Round(SpanYAt(i,x)));
        }
        public RidgeMap WithPassages(PassageSet mask)
        {
            if (!mask.IsSubsetOf(BuiltMask)) throw new ArgumentOutOfRangeException(nameof(mask));
            return mask==OpenMask ? this : new RidgeMap(this,mask,deckSites,BuiltMask,ClearedMask);
        }
        public static (int Width,int Height) SurveyDimensions(bool compact) =>
            (WidthFromMargin(LandMarginFor(compact ? CompactInset : 0)+RidgeCoast.ReturnWidth),HeightMetres);
        private static int WidthFromMargin(int margin)=>margin/500;
        private static readonly Lazy<RidgeMap> reference=new(()=>Generate(0));
        public static RidgeMap Reference=>reference.Value;
        private readonly int[] plan;
        private readonly (int L,int T,int R,int B)[] terrain, footprints, walls;
        private readonly Battlefield.WallIndex? terrainIndex, footprintIndex, movementIndex;
        internal ReadOnlySpan<(int L,int T,int R,int B)> TerrainRows=>terrain;
        internal ReadOnlySpan<(int L,int T,int R,int B)> LotRows=>footprints;
        public int this[int i] => plan[i];
        private int D(int seat, int i) => plan[2 + 30 * seat + i];
        // Geographic stations are wire millimetres. Unity anchors the local
        // origin at the main truss. The generated banks use absolute positions.
        public int Station => plan[63]*StationStep;
        public int MainY => SouthY-Station;
        public int Span => plan[0];
        // The drainage divide and the chart edge are independent of the
        // inland mesh seam. Continue the outer basins into the tidal belt
        // and fit the shoreline there, wherever land actually survives.
        private const int CatchmentBelts=6;
        private const int OceanSlope=156000;
        private const int Divide=FieldHalfWidth*CatchmentBelts+StationStep/2+OceanSlope;
        internal const int WidestLand=Divide+OceanSlope-RidgeCoast.FlankReach;
        private static int LandMarginFor(int span)=>WidestLand-span*CatchmentBelts;
        public int LandMargin=>LandMarginFor(Span);
        public int WatershedMargin=>Divide-Span*CatchmentBelts;
        public int Margin=>LandMargin+RidgeCoast.ReturnWidth;
        // The shelf's seeded ecology is independent of open-water room.
        private int HabitatTop=>ShelfTop-RidgeCoast.ShelfReach;
        private int HabitatMargin=>LandMargin+RidgeCoast.FlankReach;
        public int Rear(int seat) => HomeDepth - Span + D(seat,0) * 350;
        public int Inland(int seat) => YardDepth - Span / 2 + D(seat,1) * 500;
        public int Dress(int seat) => D(seat,11);
        public const int Breaks = 4;
        public (int X,int Y,int Width,int Depth) Cover(int seat,int i)
        {
            if((uint)seat>=Banks) throw new ArgumentOutOfRangeException(nameof(seat));
            if((uint)i>=Breaks) throw new ArgumentOutOfRangeException(nameof(i));
            return woodland[seat*RidgeFeature.PerBank+i];
        }
        private int YardZ(int seat) =>
            (D(seat,10)>2 ? 34700 : D(seat,10)<-2 ? -14800 : 19000)+D(seat,9)*580;

        public int CoverCount => Breaks - plan[62];
        public bool Active(RidgeConfig config,int node)
        {
            var site=DepositClass(node);
            if(WetNode(node)) return (node-DrySites)%RidgeCoast.ShoalCount/Banks<config.ShoalPairs;
            if(CoastNode(node)) return !IsRare(site.Type) || config.CoastSeams>1;
            if(site.Type==0) return true;
            bool rare=IsRare(site.Type);
            if(config.Fronts(rare)==2) return true;
            int desired=config.Region(rare);
            bool inland=desired==0 ? (rare ? plan[1]>=0 : (D(0,11)&4)==0) : desired==1;
            return (site.Type>=3)==inland;
        }
        private static int Limit(int i) => i == 0 ? 0 : i == LandFields ? MaxHomelands : i == 63 ? StationSteps : i == 62 ? 2 : i == 1 ? 1 : ((i-2)%30) switch
        {
            0 => 6, 1 => 5, 2 => 1, 3 or 4 or 5 => 3, 6 => 1, 7 => 2,
            8 => 5, 9 => 5, 10 => 6, 11 => 30000, _ => 100
        };
        // A host can receive a blueprint without knowing which roll produced it.
        // The archive always stores all parameters, including any subsequent edits.
        private int? sourceSeed;
        internal int? SourceSeed => Survey.sourceSeed;
        private RidgeMap Revised(int[] values,RidgeScaleSnapshot? scale=null) =>
            new RidgeMap(values,scale??Scale,Survey,shareGround:scale!=null) { sourceSeed=SourceSeed };

        // Install occupancy on the surveyed ground without regenerating the landscape.
        internal RidgeMap ForDeployment()=>DepositBase(true);
        public RidgeMap DepositGround()=>DepositBase(FreePlacement);

        private RidgeMap DepositBase(bool free)
        {
            if(free==FreePlacement && deckSites==null && BuiltMask==PublicMask &&
                OpenMask==PublicMask && ClearedMask==0 && !HasWrecks && CutBounds.IsEmpty &&
                Structures.Length==0 && Supports.Length==0) return this;
            if(ReferenceEquals(resources,Survey.resources))
                return free ? Survey.WithSites(Array.Empty<RidgeSite>()) : Survey;
            return new RidgeMap(Survey,PublicMask,null,PublicMask,0,
                structures:free ? new Rows<RidgeSite>(Array.Empty<RidgeSite>()) : null,deposits:resources);
        }

        public static RidgeMap Generate(int seed,bool compact=false,int coverCount=Breaks,
            bool expanded=true,bool rich=true)=>
            GenerateSurvey(seed&int.MaxValue,compact,coverCount,expanded,rich,0);

        private static RidgeMap GenerateSurvey(int seed,bool compact,int coverCount,
            bool expanded,bool rich,int capacity) =>
            new RidgeMap(DrawSurvey(seed,compact,coverCount,expanded,rich,capacity)) { sourceSeed=seed };

        // Drawing the public fields and constructing the physical survey
        // are separate work. A repeat roll needs no second terrain flood.
        internal static int[] DrawSurvey(int seed,bool compact,int coverCount,
            bool expanded,bool rich,int capacity)
        {
            if(coverCount<2 || coverCount>Breaks) throw new ArgumentOutOfRangeException(nameof(coverCount));
            var rng=new Random(seed);
            var parameters=new int[Fields];
            parameters[0]=compact ? CompactInset : 0;
            for(int i=1;i<62;i++) parameters[i]=rng.Next(-Limit(i),Limit(i)+1);
            parameters[62]=Breaks-coverCount;
            parameters[63]=rng.Next(-StationSteps,StationSteps+1);
            parameters[LandFields]=capacity;
            parameters[Extension]=CurrentExtension(seed,expanded,rich);
            return parameters;
        }

        public bool Playable(RidgeConfig? rules=null)
        {
            var survey=Survey;
            if(survey!=this)return survey.Playable(rules);
            if(!AcceptsRoster(RidgeCapacity.PairedSeats) || rules!=null && rules.CoverCount!=CoverCount)
                return false;
            foreach(var point in Coast.Shoals)
                if(!Coast.Navigable(point.X,point.Y))return false;
            var field=ForDeployment();
            var setup=rules??RidgeConfig.Standard;
            foreach(int pad in Homelands)
                if(!RidgeHomestead.Opening(field,0,pad,setup).Allowed)return false;
            return PairedDrawCount>0;
        }

        public RidgeScaleSnapshot Scale { get; }
        // Rebuild the terrain, coast and movement bounds from the original
        // survey. Occupancy and seat memories belong to a particular match.
        public RidgeMap WithScale(RidgeScaleSnapshot scale)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            if (ReferenceEquals(scale, Scale)) return this;
            if (Survey != this) throw new InvalidOperationException("Rebuild from the survey before deployment.");
            return Revised(plan,scale:scale);
        }

        // Compare the actual survey if a detached copy reaches a renderer.
        // Site occupancy, passages and clearings are separate seat layers.
        public bool SameSurvey(RidgeMap? other) => other!=null && (Survey==other.Survey ||
            SurveyStamp==other.SurveyStamp &&
            Scale.PhysicalRevision==other.Scale.PhysicalRevision && plan.AsSpan().SequenceEqual(other.plan));

        // Validate an ordinary fresh draw against its wire fields without
        // building another terrain. A received blueprint carries no source seed.
        public bool MatchesDraw(int seed,bool compact,int cover)
        {
            seed&=int.MaxValue;
            if (!RidgeConfig.Setting(RidgeConfig.CoverIndex).Accepts(cover) ||
                (SourceSeed.HasValue && SourceSeed.Value!=seed) || !AutomaticDistricts ||
                Span!=(compact ? CompactInset : 0) || CoverCount!=cover ||
                plan[Extension]!=CurrentExtension(seed,true,true)) return false;
            return plan.AsSpan().SequenceEqual(DrawSurvey(seed,compact,cover,true,true,0));
        }

        internal static void ValidatePlan(int[] parameters)
        {
            if (parameters.Length != Fields || !AssignedExtension(parameters[Extension]) || !DistrictCount(parameters[LandFields]) || parameters[62]<0 ||
                (parameters[0]!=0 && parameters[0]!=CompactInset))
                throw new ArgumentException(nameof(parameters));
            for (int i=1;i<Extension;i++) if (Math.Abs((long)parameters[i]) > Limit(i))
                throw new ArgumentException(nameof(parameters));
        }

        public RidgeMap(int[] parameters) : this(parameters,RidgeScale.Default) { }
        private RidgeMap(int[] parameters,RidgeScaleSnapshot scale,
            RidgeMap? prior=null,bool shareGround=false)
        {
            ValidatePlan(parameters);
            Scale=scale;
            plan = (int[])parameters.Clone();
            if(prior!=null && (Scale.PhysicalRevision!=prior.Scale.PhysicalRevision ||
               !plan.AsSpan().SequenceEqual(prior.plan))) prior=null;
            // Drainage, relief and woodland precede any opening choices.
            woodland=new (int,int,int,int)[RidgeFeature.WoodLimit];
            SurveyTides();
            GroveCount=SurveyWoods(out woodShapes);
            woodOrder=WoodOrder();
            woodIndex=Battlefield.WallIndex.Build(Array.ConvertAll(woodOrder,id=>
            {
                var p=woodland[id];
                return (p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth);
            }));
            if(prior!=null)
            {
                homeSites=prior.homeSites;available=prior.available;
                pads=prior.pads;
                homeOre=prior.homeOre;
                access=prior.access;
                Coast.InheritFans(prior.Coast);
                InheritCrossingApproaches(prior);
            }
            else
            {
                homeSites=new int[MaxHomelands];
                pads=new (int,int)[PadCount];
                homeOre=new (int,int)[PadCount];
                for(int bank=0;bank<Banks;bank++)
                {
                    pads[HomelandPad(bank)+1]=Expansion(bank);
                    pads[HomelandPad(bank)+2]=Tower(bank);
                    pads[Yard(bank)]=At(bank,Inland(bank),YardZ(bank));
                    pads[Yard(bank)+1]=At(bank,Inland(bank)-9400,YardZ(bank)+4700);
                }
            }
            // Trial lots become concrete obstacles before their routes
            // are judged. Only the accepted public survey can escape.
            using var openings=prior==null ? SurveyHomes().GetEnumerator() : null;
            do
            {
                if(openings!=null && !openings.MoveNext()) throw new UnsupportedOpening();
                InitializeSpans();
                BuiltMask=OpenMask=PublicMask;
                lanes=new RiverLayer(this);
                fieldSurvey=prior?.fieldSurvey ?? new ResourceFields(this);
                resources=prior?.resources ?? new SurveyResources(this);
                ground=shareGround && prior!=null ? prior.ground : new SurveyGround(this);
                terrain=ground.Boxes;
                footprints = Footprints(0);
                walls = MovementWalls();
                terrainIndex=ground.Index;
                footprintIndex=Battlefield.WallIndex.Build(footprints);
                movementIndex=Battlefield.WallIndex.Build(walls);
            } while(openings!=null && !WorkingHomelands());
            openings?.Current.Finish();
            SurveyStamp=StampSurvey();
        }
        private RidgeMap(RidgeMap survey,PassageSet mask,int[]? sites,PassageSet built,ulong cleared,
            Rows<RidgeSite>? structures=null,Rows<RidgeSite>? supports=null,PassageSet? cables=null,CutLayer? cuts=null,
            SurveyResources? deposits=null)
        {
            original=survey.Survey;
            cutLayer=cuts??survey.cutLayer;
            wreckLayer=survey.wreckLayer;
            bool sameCuts=SameCuts(survey);
            if(sameCuts) woodCut=System.Threading.Volatile.Read(ref survey.woodCut);
            Scale=survey.Scale;
            plan=survey.plan;
            pads=survey.pads;
            homeOre=survey.homeOre;
            resources=deposits??survey.resources;
            woodland=survey.woodland;
            woodShapes=survey.woodShapes;
            GroveCount=survey.GroveCount;
            woodOrder=survey.woodOrder;
            woodIndex=survey.woodIndex;
            SurveyStamp=survey.SurveyStamp;
            deckSites=sites;
            BuiltMask=built; ClearedMask=cleared;
            CableMask=cables??survey.CableMask.Intersect(built);
            OpenMask=mask;
            FreePlacement=survey.FreePlacement || structures!=null;
            bool sameRiver=FreePlacement==survey.FreePlacement && ReferenceEquals(deckSites,survey.deckSites) &&
                OpenMask==survey.OpenMask && BuiltMask==survey.BuiltMask && CableMask==survey.CableMask;
            lanes=sameRiver ? survey.lanes : new RiverLayer(this);
            Structures=structures??survey.Structures;
            Supports=supports??survey.Supports;
            // The public tile index remains immutable. Only this map's
            // known cuts affect its ordered sight and movement walls.
            ground=survey.ground;
            bool sameGroves=((survey.ClearedMask^cleared)>>RidgeFeature.Fixed)==0;
            terrain=sameCuts && sameGroves ? survey.terrain : ground.Resolve(this);
            if(!sameCuts && terrain.AsSpan().SequenceEqual(survey.terrain)) terrain=survey.terrain;
            footprints=ReferenceEquals(resources,survey.resources) && FreePlacement==survey.FreePlacement &&
                Structures.SameStorage(survey.Structures)
                ? survey.footprints : Footprints(0);
            // A cut through individual stems may leave every wall intact.
            // Only the immutable rectangle index can then carry across.
            bool sameWalls=sameRiver && ReferenceEquals(terrain,survey.terrain) &&
                ReferenceEquals(footprints,survey.footprints) && Supports.SameStorage(survey.Supports);
            walls=sameWalls ? survey.walls : MovementWalls();
            terrainIndex=ReferenceEquals(terrain,survey.terrain) ? survey.terrainIndex :
                ReferenceEquals(terrain,ground.Boxes) ? ground.Index : Battlefield.WallIndex.Build(terrain);
            footprintIndex=ReferenceEquals(footprints,survey.footprints) ? survey.footprintIndex : Battlefield.WallIndex.Build(footprints);
            movementIndex=sameWalls ? survey.movementIndex : Battlefield.WallIndex.Build(walls);
        }
        private (int L,int T,int R,int B)[] MovementWalls()=>RiverWalls(Footprints(Clearance));

        public bool Contains(int x,int y,int clearance=0) =>
            x>=OriginX-Margin+(long)clearance && x<=OriginX+Margin-(long)clearance &&
            y>=Top+(long)clearance && y<=Bottom-(long)clearance;

        // MovementWalls and the convoy variants have the same ordered
        // terrain, structure, deposit, workyard and support sections.
        internal bool SiteWall(int index,out RidgeSite site)
        {
            int offset=index-terrain.Length;
            if ((uint)offset<Structures.Length) { site=Structures[offset]; return true; }
            offset-=footprints.Length;
            if ((uint)offset<Supports.Length) { site=Supports[offset]; return true; }
            site=default;
            return false;
        }

        // The coast owns the nonrectangular part of the movement surface.
        // A seat's occupancy and decks can change without changing its chart.

        public bool Blocked(int x,int y)
        {
            if (!Contains(x,y)) return true;
            if (!RiverClear(x,y,x,y,Clearance,Clearance)) return true;
            if (!Coast.CutsClear(x,y,x,y,Clearance,Clearance) ||
                !GroundPassage(x,y,x,y,Clearance,Clearance)) return true;
            var rows=movementIndex==null ? default : new Battlefield.WallIndex.Rows(movementIndex,x,y,x,y);
            for(int i=0;i<walls.Length;i++)
            {
                if(movementIndex!=null && (i=rows.Next())==walls.Length) break;
                var w=walls[i];
                if (x<w.L || x>w.R || y<w.T || y>w.B) continue;
                if (DryTidalMargin(i,w,x,y,x,y,Clearance,Clearance,0,1)) continue;
                if (!SiteWall(i,out var site) || site.Blocks(x,y)) return true;
            }
            return false;
        }
        public bool Visible(int x,int y,int tx,int ty) => Battlefield.Clear(terrain,x,y,tx,ty,index:terrainIndex) &&
            Battlefield.Clear(footprints,x,y,tx,ty,true,Structures.Span,index:footprintIndex);
        internal bool Clear(double x,double y,double tx,double ty) =>
            Battlefield.Clear(walls,x,y,tx,ty,survey:this,index:movementIndex);
        internal Stack<(int X,int Y)>? Route(double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked = null,Duel? game=null) =>
            RouteLeg(x,y,tx,ty,parked,game).AsStack();

        internal Battlefield.Leg RouteLeg(double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked=null,Duel? game=null) =>
            Battlefield.Resolve(x,y,tx,ty,parked,this,walls,sea:null,halfX:Clearance,halfY:Clearance,
                piers:null,index:movementIndex,game:game,batch:null,prime:null,land:null);

        private static int BankSign(int seat) => seat switch
        {
            0 => -1, 1 => 1, _ => throw new ArgumentOutOfRangeException(nameof(seat))
        };

        private static (int X, int Y) At(int seat, int across, int z) =>
            (OriginX + BankSign(seat) * across, SouthY - z);


        private (int X,int Y) Facing(int seat,int across,int z) => At(seat,across,z+Station);
        private int Forward(int seat) => WildForward(seat);
        public (int X,int Y) Expansion(int seat) => Facing(seat,Forward(seat),19000 + D(seat,7)*350);
        public (int X,int Y) Tower(int seat) => Facing(seat,Forward(seat),6000 + D(seat,7)*500);
        public (int X,int Y) Alloy(int seat) => ResourcePoint(seat*3);
        public (int X,int Y) Reserve(int seat) => ResourcePoint(seat*3+1);
        public (int X,int Y) Rare(int seat) => ResourcePoint(seat*3+2);
        private readonly (int X,int Y)[] pads,homeOre;
        public (int X,int Y) Pad(int id)
        {
            if ((uint)id >= ActivePads) throw new ArgumentOutOfRangeException(nameof(id));
            return pads[id];
        }
        private (int X,int Y) PreferredSite(int id)
        {
            if((uint)id>=FoundingSites || InlandResource(id).Type!=0)
                throw new ArgumentOutOfRangeException(nameof(id));
            return homeOre[OpeningPad(id)];
        }
        // Public proposals, realized host deposits and disclosed seat geometry
        // own distinct tables. Only the first enters the public terrain stamp.
        private readonly SurveyResources resources;
        private sealed class SurveyResources
        {
            internal readonly (int Bank,int Type,int X,int Y)[] Sites;
            internal readonly int Dry;
            internal (int X,int Y)[]? Pickups;

            internal readonly SeamMask Known,Bodies;
            internal readonly int DryCount;
            internal readonly ushort[]? Yields;
            internal SurveyResources(RidgeMap map)
            {
                Dry=DryCount=map.DrySites;
                Sites=new (int,int,int,int)[map.SiteTotal];
                for(int i=0;i<Sites.Length;i++)
                {
                    Sites[i]=map.SurveyResource(i);
                    Known=Known.With(i);
                    if(i<Dry) Bodies=Bodies.With(i);
                }
            }

            internal SurveyResources(RidgeMap map,ReadOnlySpan<(int Id,int X,int Y)> rows,
                ReadOnlySpan<ushort> yields)
            {
                Dry=map.DrySites;
                Sites=new (int,int,int,int)[map.SiteTotal];
                foreach(var row in rows)
                {
                    var kind=map.DepositClass(row.Id);
                    Known=Known.With(row.Id);
                    Sites[row.Id]=(kind.Bank,kind.Type,row.X,row.Y);
                    if(row.Id<Dry) { Bodies=Bodies.With(row.Id); DryCount++; }
                }
                if(!yields.IsEmpty) Yields=yields.ToArray();
            }

            internal SurveyResources(SurveyResources source,SeamMask bodies,int count)
            {
                Sites=source.Sites;
                Dry=source.Dry;
                Yields=source.Yields;
                Known=source.Known;
                Bodies=bodies;
                DryCount=count;
            }
        }

        // IDs survive capture, exhausted stock and a change of observer.
        // The geographic bank is a nominal resource group, independent of extraction rights.
        internal const int DepositVersion=1;
        internal bool HasPrivateDeposits=>resources.Yields!=null;
        internal bool DepositProposal=>ReferenceEquals(resources,Survey.resources);
        internal SeamMask DisclosedDeposits=>DepositProposal ? default : resources.Known;
        internal ushort DepositYield(int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            if(!HasPrivateDeposits) throw new InvalidOperationException("A seat has no private deposit yield.");
            return resources.Yields![id];
        }
        public (int Bank,int Type) DepositClass(int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            var p=Survey.resources.Sites[id];
            return (p.Bank,p.Type);
        }

        public bool TrySite(int id,out (int Bank,int Type,int X,int Y) site)
        {
            if(!resources.Known.Contains(id)) { site=default; return false; }
            site=resources.Sites[id];
            return true;
        }
        public (int Bank,int Type,int X,int Y) Site(int id)
        {
            if ((uint)id>=resources.Sites.Length) throw new ArgumentOutOfRangeException(nameof(id));
            if(!TrySite(id,out var site)) throw new InvalidOperationException("Undisclosed deposit.");
            return site;
        }

        // The same coarse, public search tile applies before deployment,
        // on the host, after an observation and after forgetting a report.
        public (int X,int Y) ProspectArea(int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            var p=Survey.resources.Sites[id];
            return ProspectArea(p.X,p.Y);
        }
        internal (int X,int Y) ProspectArea(int x,int y)
        {
            static int Centre(int value,int start,int last)
            {
                const int half=DuelView.ProspectHalfWidth;
                int low=start+((value-start)/(2*half))*(2*half);
                return Math.Min(low+half-1,last);
            }
            return (Centre(x,OriginX-Margin,OriginX+Margin),Centre(y,Top,Bottom));
        }

        public bool SameDeposits(RidgeMap? other) => other!=null && (ReferenceEquals(resources,other.resources) ||
            HasPrivateDeposits==other.HasPrivateDeposits && DepositProposal==other.DepositProposal &&
            resources.Known==other.resources.Known && resources.Sites.AsSpan().SequenceEqual(other.resources.Sites) &&
            (!HasPrivateDeposits || resources.Yields!.AsSpan().SequenceEqual(other.resources.Yields)));

        private RidgeMap ReplaceDeposits(SurveyResources placement) =>
            new RidgeMap(this,OpenMask,deckSites,BuiltMask,ClearedMask,deposits:placement);

        // A filtered table never points at its authority. Keep at most one
        // projection here. Callers that retain a matching seat layer can
        // keep using it until the disclosed set or physical layers change.
        private RidgeMap? disclosure;
        internal RidgeMap WithDisclosedDeposits(SeamMask known)
        {
            if(DepositProposal && known!=default || !known.Fits(SiteTotal) ||
                (known.Low & ~resources.Known.Low)!=0 || (known.High & ~resources.Known.High)!=0)
                throw new ArgumentException("Cannot disclose unknown deposits.",nameof(known));
            if(!HasPrivateDeposits && !DepositProposal && known==resources.Known) return this;
            var held=System.Threading.Volatile.Read(ref disclosure);
            if(held!=null && held.DisclosedDeposits==known) return held;
            using var revealed=new RidgeCapacity.Scratch<(int Id,int X,int Y)>(SiteTotal);
            var rows=revealed.Items;
            int n=0;
            for(int i=0;i<SiteTotal;i++)
            {
                if(!known.Contains(i)) continue;
                var p=resources.Sites[i];
                rows[n++]=(i,p.X,p.Y);
            }
            var next=ReplaceDeposits(new SurveyResources(this,rows.Slice(0,n),default));
            System.Threading.Volatile.Write(ref disclosure,next);
            return next;
        }

        // Authoritative recovery and seat publications own their storage.
        // A private restore includes every row and yield. Missing geometry
        // stays missing on a seat even when all other rows are disclosed.
        internal RidgeMap WithDeposits(ReadOnlySpan<(int Id,int X,int Y)> rows,bool host,
            ReadOnlySpan<ushort> yields=default)
        {
            if(host && (this!=Survey || rows.Length!=SiteTotal || yields.Length!=SiteTotal) ||
                !host && (rows.Length>SiteTotal || !yields.IsEmpty))
                throw new ArgumentException("Invalid deposit authority or count.");
            int previous=-1;
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];
                if((uint)row.Id>=SiteTotal || row.Id<=previous ||
                    !Survey.DepositFits(row.Id,row.X,row.Y,rows.Slice(0,i)))
                    throw new ArgumentException("Invalid deposit placement.",nameof(rows));
                previous=row.Id;
            }
            return ReplaceDeposits(new SurveyResources(this,rows,yields));
        }
        // Keep every realized row for restoration, reactivation and paid
        // cargo. Only dry ground currently in play has a solid deposit.
        // Occupied layers share the immutable placements and yields.
        internal RidgeMap WithActiveDeposits(RidgeConfig rules)
        {
            if(!HasPrivateDeposits) throw new InvalidOperationException("Deposit activation requires the host.");
            var bodies=default(SeamMask);
            int count=0;
            for(int id=0;id<DrySites;id++)
                if(Active(rules,id)) { bodies=bodies.With(id); count++; }
            return bodies==resources.Bodies ? this :
                ReplaceDeposits(new SurveyResources(resources,bodies,count));
        }

        // Called only after the seat reader checks every disclosed ID and
        // coordinate against the prior frame. Never reuse a host table.
        internal RidgeMap WithRecognizedDeposits(RidgeMap prior)
        {
            if(prior==null || prior.DepositProposal || prior.HasPrivateDeposits ||
                !SameSurvey(prior) || prior.Scale.PhysicalRevision!=Scale.PhysicalRevision)
                throw new ArgumentException("Unrecognized seat geometry.",nameof(prior));
            return ReferenceEquals(prior.resources,resources) ? this : ReplaceDeposits(prior.resources);
        }
        internal static int Lane(int slot, bool north)
        {
            if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
            // The 4 m lateral offset over the 6.4 m northern shuttle leaves
            // 1.78 m perpendicular clearance at this pitch. Both deposits
            // share one receiving bank and its five claimed slots.
            return (slot - SlotCount / 2) * (north ? 2100 : 1800);
        }

        // The suggested home and its seam share a direct working frontage.
        // A later free placement can move the receiver independently.
        public (int X,int Y) PickupAt(int node, int slot)
        {
            var p=Site(node);
            // Shoals have a single point and ignore the requested slot.
            if(node>=resources.Dry) return (p.X,p.Y);
            if((uint)slot>=SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
            var rows=System.Threading.Volatile.Read(ref resources.Pickups) ?? BuildPickups();
            return rows[node*SlotCount+slot];
        }
        private (int X,int Y)[] BuildPickups()
        {
            var rows=new (int,int)[resources.Dry*SlotCount];
            for(int node=0;node<resources.Dry;node++)
                if(resources.Known.Contains(node))
                    for(int slot=0;slot<SlotCount;slot++)
                        rows[node*SlotCount+slot]=SurveyPickup(resources.Sites[node],slot,node);
            return PublishGeometry(ref resources.Pickups,rows);
        }
        // An opening checks just the proposed home seam. A rejected
        // district must not build every deposit's rows. Reuse a published
        // row when present, otherwise compute that slot from the same site.
        internal (int X,int Y) OpeningPickup(int node,int slot)
        {
            if((uint)node>=resources.Dry) throw new ArgumentOutOfRangeException(nameof(node));
            if((uint)slot>=SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
            var rows=System.Threading.Volatile.Read(ref resources.Pickups);
            var site=Site(node);
            return rows==null ? SurveyPickup(site,slot,node) : rows[node*SlotCount+slot];
        }
        private (int X,int Y) SurveyPickup((int Bank,int Type,int X,int Y) p,int slot,int node=-1)
        {
            int type=p.Type;
            int lateral=Lane(slot,type!=0);
            var size=Scale.DryOre(type);
            int depth=size.HalfY+Scale.Service(Hull.Worker);
            lateral=(int)Math.Round(lateral*Math.Max(1.0,(double)size.Width/size.SourceWidth));
            if(type==0)
            {
                foreach(int pad in Homelands)
                {
                    if(node>=0 ? HomeNode(pad)==node : homeOre[pad]==(p.X,p.Y))
                        return (p.X+lateral,p.Y+(p.Y>pads[pad].Y ? -depth : depth));
                }
                throw new InvalidOperationException("Unassigned opening load.");
            }
            return (p.X+lateral,p.Y+depth);
        }

        private RidgeSite PadSite(int pad)
        {
            var p = Pad(pad);
            return new RidgeSite(pad, 0, Structure(pad), p.X, p.Y, scale: Scale);
        }

        // The receiving lanes must clear the same scaled plate that blocks travel.
        public bool NorthFace(int pad,int node)=>Site(node).Y<Pad(pad).Y;

        public (int X, int Y) DeliveryAt(int pad, int slot, bool north) =>
            PadSite(pad).Delivery(slot, north);

        public (int X, int Y) BuildAt(int pad) => PadSite(pad).Approach(0);

        public (int X,int Y) ExitAt(int pad,int slot) => PadSite(pad).Exit(slot);

        public const int GuardStartCount=3;

        // Stable tile IDs refer to the complete public survey. Long rays
        // and navigation use their original compacted order. Removing a
        // grove never renumbers the tiles or publishes a seat's clearing.
        private readonly SurveyGround ground;
        internal RidgeTileRanges TerrainTiles=>ground.Tiles;

        private sealed class SurveyGround
        {
            internal readonly (int L,int T,int R,int B)[] Boxes;
            internal readonly Battlefield.WallIndex? Index;
            internal readonly RidgeTileRanges Tiles;
            // An owner below zero is permanent substrate. Every raw
            // woodland rectangle has one feature, even when they overlap.
            private readonly int[] wood;
            internal SurveyGround(RidgeMap map)
            {
                var ids=new List<int>();
                Boxes=map.Terrain(true,ids);
                wood=ids.ToArray();
                Index=Battlefield.WallIndex.Build(Boxes);
                Tiles=new RidgeTileRanges(OriginX-map.Margin,map.Top,OriginX+map.Margin,map.Bottom,Boxes);
            }

            internal int Wood(int row)=>wood[row];

            internal (int L,int T,int R,int B)[] Resolve(RidgeMap map)
            {
                if(map.ClearedMask==0 && map.CutBounds.IsEmpty) return Boxes;
                // Keep every fixed row and emit each affected feature
                // once, in survey order. The public tiles stay shared.
                int count=0;
                for(int i=0;i<wood.Length;i++)
                {
                    int id=wood[i];
                    if(id<0) count++;
                    else if(i==0 || id!=wood[i-1]) count=checked(count+map.StandingWood(id).Length);
                }
                var result=new (int,int,int,int)[count];
                int next=0;
                for(int i=0;i<wood.Length;i++)
                {
                    int id=wood[i];
                    if(id<0) result[next++]=Boxes[i];
                    else if(i==0 || id!=wood[i-1])
                    {
                        var pieces=map.StandingWood(id);
                        pieces.CopyTo(result.AsSpan(next));
                        next+=pieces.Length;
                    }
                }
                return result;
            }
        }

        private List<(int L,int T,int R,int B)> FixedTerrain(bool cut=false,List<int>? ids=null)
        {
            var obstacles=new List<(int,int,int,int)>
            {
                (30850,3850-Station,45150,MaxY),
                (OriginX-66500,-16150-Station,-37850,-850-Station),
                (51850,-16150-Station,OriginX+66500,1150-Station)
            };
            if(ids!=null) while(ids.Count<obstacles.Count) ids.Add(-1);
            for(int seat=0;seat<Banks;seat++) for(int i=0;i<CoverCount;i++)
            {
                int id=seat*RidgeFeature.PerBank+i;
                if(cut)
                    foreach(var box in WoodAfterCuts(id)) obstacles.Add(box);
                else
                {
                    var p=Cover(seat,i);
                    obstacles.Add((p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth));
                    ids?.Add(id);
                }
            }
            Coast.AddRocks(obstacles);
            if(ids!=null) while(ids.Count<obstacles.Count) ids.Add(-1);
            return obstacles;
        }

        internal (int L, int T, int R, int B)[] Terrain(bool includeCleared=false)=>Terrain(includeCleared,null);

        private (int L,int T,int R,int B)[] Terrain(bool includeCleared,List<int>? ids)
        {
            bool cut=!includeCleared && !CutBounds.IsEmpty;
            var obstacles=FixedTerrain(cut,ids);
            for(int seat=0;seat<Banks;seat++) for(int i=0;i<GroveCount;i++)
            {
                int id=RidgeFeature.Grove(seat,i);
                if(!includeCleared && Cleared(id)) continue;
                if(cut)
                    foreach(var box in WoodAfterCuts(id)) obstacles.Add(box);
                else
                    foreach(var g in GroveBodies(seat,i))
                    {
                        obstacles.Add((g.X-g.Width,g.Y-g.Depth,g.X+g.Width,g.Y+g.Depth));
                        ids?.Add(id);
                    }
            }
            return obstacles.ToArray();
        }

        internal (int L, int T, int R, int B)[] Footprints(int clearance)
        {
            int buildings=FreePlacement ? Structures.Length : ActivePads;
            int equipment=clearance>0 && FreePlacement ? Supports.Length : 0;
            var walls = new (int L, int T, int R, int B)[buildings + resources.DryCount + Banks*WorkyardCount + equipment];
            (int, int, int, int) Box(int x, int y, int halfX, int halfZ) =>
                (x - halfX - clearance, y - halfZ - clearance, x + halfX + clearance, y + halfZ + clearance);
            if (FreePlacement && clearance>0)
            {
                // A travelling support can move every tick. Inflate the
                // already resolved sight boxes without re-rolling any lots.
                for (int i=0;i<footprints.Length;i++)
                {
                    var p=footprints[i];
                    walls[i]=(p.L-clearance,p.T-clearance,p.R+clearance,p.B+clearance);
                }
                // Block travel only. Observation can reach any facade point.
                for (int i=0;i<Supports.Length;i++)
                {
                    var site=Supports[i];
                    walls[footprints.Length+i]=Box(site.X,site.Y,site.HalfX,site.HalfY);
                }
                return walls;
            }
            for (int i = 0; i < buildings; i++)
            {
                var site = FreePlacement ? Structures[i] : PadSite(i);
                walls[i]=Box(site.X,site.Y,site.HalfX,site.HalfY);
            }
            int cursor=buildings;
            for (int i = 0; i < DrySites; i++)
            {
                if(!resources.Bodies.Contains(i)) continue;
                var site=resources.Sites[i];
                var deposit=Scale.DryOre(site.Type);
                walls[cursor++]=Box(site.X,site.Y,deposit.HalfX,deposit.HalfY);
            }
            int next=walls.Length-Banks*WorkyardCount;
            for(int seat=0;seat<Banks;seat++)
            for(int i=0;i<WorkyardCount;i++)
            {
                var lot=Workyard(seat,i);
                walls[next++]=Box(lot.X,lot.Y,lot.Width,lot.Depth);
            }
            return walls;
        }
    }
}
