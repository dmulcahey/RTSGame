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
        public const int SiteCount = 14, PairedInlandSites = SiteCount+8;
        public const int PairedMaxSites = PairedInlandSites+RidgeMap.MaxShoreSeams+RidgeMap.MaxWaterShoals;
        public const int MaxInlandSites = PairedInlandSites+RidgeMap.Banks*(RidgeCapacity.Participants-RidgeMap.StartsPerBank);
        public const int MaxSites = MaxInlandSites+RidgeMap.MaxShoreSeams+RidgeMap.MaxWaterShoals;
        public const int PairedPadCount = 20, SlotCount = 5, BerthCount = 50;
        public const int PadCount = PairedPadCount+2*(MaxInlandSites-PairedInlandSites);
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
        public static int Candidate(int seat, int i) => i switch
        {
            0 => seat * 3,
            >0 and <RidgeCapacity.Participants => 12+2*((i-1)*RidgeMap.Banks+seat),
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        internal static int CandidateSlot(int bank,int pad)
        {
            for(int slot=0;slot<RidgeCapacity.Participants;slot++)
                if(Candidate(bank,slot)==pad) return slot;
            throw new ArgumentOutOfRangeException(nameof(pad));
        }
        public static int Alternative(int seat) => Candidate(seat, 1);
        public static int Owner(int id) => id < 12 ? id % 6 / 3 : (id - 12) % 4 / 2;
        public static int HomeNode(int pad) => pad < 6 ? pad : 10 + (pad - 12) / 2;
        public static int HomePost(int pad) => pad < 6 ? Yard(Owner(pad)) + 2 : pad + 1;
        public static bool IsRare(int type) => type == 2 || type == 4;
        public static Hull Structure(int pad) => pad >= 12 ? ((pad & 1) == 0 ? Hull.Base : Hull.Tower)
            : pad >= 6 ? (pad % 3 == 0 ? Hull.Depot : Hull.Tower)
            : (pad % 3) switch { 0 => Hull.Base, 1 => Hull.Depot, _ => Hull.Tower };
        public static bool Allowed(int seat, int homePad, int pad) =>
            (uint)pad < PadCount && Owner(pad) == seat && (pad == homePad || pad == HomePost(homePad)
            || pad == seat * 3 + 1 || pad == seat * 3 + 2 || pad == Yard(seat) || pad == Yard(seat) + 1);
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
        public const int Version = 34, LandFields = 64;
        // Public terrain and capacity determine the engineering survey.
        private const int Extension=LandFields+1;
        public const int Fields=Extension+1;
        public const int CompactInset=40000, StationStep=2000, MaxStation=12000;
        public const int StationSteps=MaxStation/StationStep;
        public const int HeightMetres=(BasinDepth+RidgeCoast.Reach)/1000;
        public const int PassageCount=3, OriginalPassages=0b011;
        public const int BreakHalf=2000, UpstreamLip=BreakHalf+1, ThirdHalf=10000;
        // Keep the public approach clear of the closed channel even before
        // steel is installed. Scale-specific work stands resolve the hull too.
        public const int ApproachOffset=ThirdHalf+Clearance+Battlefield.CornerPad;
        public int OpenMask { get; }
        public int SpanY(int i)
        {
            if ((uint)i>=SpanCount) throw new ArgumentOutOfRangeException(nameof(i));
            if (deckSites!=null) return SpanCentre(i);
            return i switch
            {
                0 => MainY, Upstream => UpstreamDeck.Y,
                // Public midpoints describe only a survey. A footing locks
                // the position for this match without changing the map code.
                _ => BandCentre(i)
            };
        }
        public static int GapHalf(int i) => i switch
        {
            0 or 1 => BreakHalf, >=2 and <MaxPassages => ThirdHalf,
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        public bool Open(int i) => (uint)i<SpanCount && (OpenMask & (1<<i))!=0;
        public (int X,int Y) Approach(int i,int bank) =>
            (SpanX(i)+BankSign(bank)*(i==Upstream ? SpanHalfLength(i)+Scale.Wall(Hull.Worker) : ApproachOffset),
                bank==0 ? SpanNearY(i) : SpanFarY(i));
        public RidgeMap WithPassages(int mask)
        {
            if ((uint)mask >= (1<<SpanCount)) throw new ArgumentOutOfRangeException(nameof(mask));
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
            var site=Site(node);
            if(WetNode(node)) return (node-DrySites)%RidgeCoast.ShoalCount/Banks<config.ShoalPairs;
            if(CoastNode(node)) return !IsRare(site.Type) || config.CoastSeams>1;
            if(site.Type==0) return true;
            bool rare=IsRare(site.Type);
            if(config.Fronts(rare)==2) return true;
            int desired=config.Region(rare);
            bool inland=desired==0 ? (rare ? plan[1]>=0 : (D(0,11)&4)==0) : desired==1;
            return (site.Type>=3)==inland;
        }
        private static int Limit(int i) => i == 0 ? 0 : i == LandFields ? Banks*RidgeCapacity.Participants : i == 63 ? StationSteps : i == 62 ? 2 : i == 1 ? 1 : ((i-2)%30) switch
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
        internal RidgeMap ForDeployment()=>Survey.WithSites(Array.Empty<RidgeSite>());

        public static RidgeMap Generate(int seed,bool compact=false,int coverCount=Breaks,
            bool expanded=true,bool rich=true)=>
            GenerateSurvey(seed&int.MaxValue,compact,coverCount,expanded,rich,MaxStarts);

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
            parameters[LandFields]=capacity==MaxStarts ? 0 : capacity;
            parameters[Extension]=CurrentExtension(seed,expanded,rich);
            return parameters;
        }

        // Validate the same private rehearsal that a paired host or Watch
        // will open. The draw can use any of the three basins on either
        // bank, even when a preset reduces its number of occupied slots.
        public bool Playable(RidgeConfig? rules=null)
        {
            var survey=Survey;
            if(survey!=this) return survey.Playable(rules);
            if(!AcceptsRoster(1,true) || rules!=null && rules.CoverCount!=CoverCount) return false;
            foreach(var point in Coast.Shoals)
                if(!Coast.Navigable(point.X,point.Y)) return false;
            var field=ForDeployment();
            for(int bank=0;bank<Banks;bank++)
            for(int slot=0;slot<StartsPerBank;slot++)
                if(!RidgeHomestead.Opening(field,bank,Candidate(bank,slot),rules??RidgeConfig.Standard).Allowed)
                    return false;
            return true;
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
                (SourceSeed.HasValue && SourceSeed.Value!=seed) || Capacity!=MaxStarts ||
                Span!=(compact ? CompactInset : 0) || CoverCount!=cover ||
                plan[Extension]!=CurrentExtension(seed,true,true)) return false;
            return plan.AsSpan().SequenceEqual(DrawSurvey(seed,compact,cover,true,true,MaxStarts));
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
            woodland=new (int,int,int,int)[RidgeFeature.Limit];
            SurveyTides();
            GroveCount=SurveyWoods(out woodShapes);
            woodOrder=WoodOrder();
            woodIndex=Battlefield.WallIndex.Build(Array.ConvertAll(woodOrder,id=>
            {
                var p=woodland[id];
                return (p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth);
            }));
            OpenMask=OriginalPassages;
            causeways=PermanentLinks();
            if(prior!=null)
            {
                pads=prior.pads;
                homeOre=prior.homeOre;
                access=prior.access;
                Coast.InheritFans(prior.Coast);
                InheritCrossingApproaches(prior);
            }
            else
            {
                pads=new (int,int)[ActivePads];
                homeOre=new (int,int)[ActivePads];
                for(int bank=0;bank<Banks;bank++)
                {
                    pads[Candidate(bank,0)+1]=Expansion(bank);
                    pads[Candidate(bank,0)+2]=Tower(bank);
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
        private RidgeMap(RidgeMap survey,int mask,int[]? sites,int built,ulong cleared,
            Rows<RidgeSite>? structures=null,Rows<RidgeSite>? supports=null,int? cables=null,CutLayer? cuts=null)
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
            resources=survey.resources;
            woodland=survey.woodland;
            woodShapes=survey.woodShapes;
            GroveCount=survey.GroveCount;
            woodOrder=survey.woodOrder;
            woodIndex=survey.woodIndex;
            SurveyStamp=survey.SurveyStamp;
            deckSites=sites;
            BuiltMask=built; ClearedMask=cleared;
            CableMask=cables??(survey.CableMask&built);
            OpenMask=mask;
            FreePlacement=survey.FreePlacement || structures!=null;
            bool sameRiver=FreePlacement==survey.FreePlacement && ReferenceEquals(deckSites,survey.deckSites) &&
                OpenMask==survey.OpenMask && BuiltMask==survey.BuiltMask && CableMask==survey.CableMask;
            if(FreePlacement) lanes=sameRiver ? survey.lanes : new RiverLayer(this);
            Structures=structures??survey.Structures;
            Supports=supports??survey.Supports;
            // The public tile index remains immutable. Only this map's
            // known cuts affect its ordered sight and movement walls.
            ground=survey.ground;
            terrain=sameCuts && survey.ClearedMask==cleared ? survey.terrain : ground.Resolve(this);
            if(!sameCuts && terrain.AsSpan().SequenceEqual(survey.terrain)) terrain=survey.terrain;
            footprints=FreePlacement==survey.FreePlacement && Structures.SameStorage(survey.Structures)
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
            Battlefield.Route(x,y,tx,ty,parked,this,walls,halfX:Clearance,halfY:Clearance,index:movementIndex,game:game);

        private static int BankSign(int seat) => seat switch
        {
            0 => -1, 1 => 1, _ => throw new ArgumentOutOfRangeException(nameof(seat))
        };

        private static (int X, int Y) At(int seat, int across, int z) =>
            (OriginX + BankSign(seat) * across, SouthY - z);


        private int BasinStrip(int bank,int slot) =>
            slot==0 ? 0 : (slot==1)==(D(bank,2)>0) ? -1 : 1;
        // All three public slips and their approach woods belong to the
        // return shore. They keep the same projected Y on old and new charts.
        internal int RearStation(int bank,int slot) =>
            SouthY-(13500+BasinStrip(bank,slot)*34500+D(bank,3+slot)*1150);

        private (int X,int Y) Facing(int seat,int across,int z) => At(seat,across,z+Station);
        private int Forward(int seat) => WildForward(seat);
        public (int X,int Y) Home(int seat) => Pad(Candidate(seat,0));
        public (int X,int Y) Expansion(int seat) => Facing(seat,Forward(seat),19000 + D(seat,7)*350);
        public (int X,int Y) Tower(int seat) => Facing(seat,Forward(seat),6000 + D(seat,7)*500);
        public (int X,int Y) Alloy(int seat) => ResourcePoint(seat*3);
        public (int X,int Y) Reserve(int seat) => ResourcePoint(seat*3+1);
        public (int X,int Y) Rare(int seat) => ResourcePoint(seat*3+2);
        private readonly (int X,int Y)[] pads,homeOre;
        public (int X,int Y) Pad(int id)
        {
            if ((uint)id >= pads.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return pads[id];
        }
        private (int X,int Y) PreferredSite(int id)
        {
            int seat = id < 6 ? id/3 : id<10 ? (id-6)/2 : id%2;
            if (id >= 10 || id == seat * 3)
                return homeOre[Candidate(seat,id<6 ? 0 : 1+(id-10)/Banks)];
            return Pad(Candidate(seat,id<6 ? 0 : 1));
        }
        internal bool Outer(int id)
        {
            var ore=Site(id);
            if(ore.Type==0) return false;
            var receiver=Pad(ore.Type<=2 ? ore.Seat*3+1 : Yard(ore.Seat));
            return Math.Abs(ore.X-OriginX)>Math.Abs(receiver.X-OriginX);
        }
        // Only public millimetre geometry belongs here. Stocks, visibility,
        // active sources and lane claims are evaluated by the current match.
        private readonly SurveyResources resources;
        private sealed class SurveyResources
        {
            internal readonly (int Seat,int Type,int X,int Y)[] Sites;
            internal readonly int Dry;
            internal (int X,int Y)[]? Pickups;

            internal SurveyResources(RidgeMap map)
            {
                Dry=map.DrySites;
                Sites=new (int,int,int,int)[map.SiteTotal];
                for(int i=0;i<Sites.Length;i++) Sites[i]=map.SurveyResource(i);
            }
        }
        public (int Seat,int Type,int X,int Y) Site(int id)
        {
            if ((uint)id>=resources.Sites.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return resources.Sites[id];
        }
        internal static int Lane(int seat, int slot, bool north)
        {
            if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
            // The 4 m lateral offset over the 6.4 m northern shuttle leaves
            // 1.78 m perpendicular clearance at this pitch. Both deposits
            // share one receiving bank and its five claimed slots.
            return BankSign(seat) * (slot - SlotCount / 2) * (north ? 2100 : 1800);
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
                for(int slot=0;slot<SlotCount;slot++)
                    rows[node*SlotCount+slot]=SurveyPickup(resources.Sites[node],slot);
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
            return rows==null ? SurveyPickup(resources.Sites[node],slot) : rows[node*SlotCount+slot];
        }
        private (int X,int Y) SurveyPickup((int Seat,int Type,int X,int Y) p,int slot)
        {
            int seat=p.Seat,type=p.Type;
            int lateral=Lane(seat,slot,type!=0);
            var size=Scale.DryOre(type);
            int depth=size.HalfY+Scale.Service(Hull.Worker);
            lateral=(int)Math.Round(lateral*Math.Max(1.0,(double)size.Width/size.SourceWidth));
            if(type==0)
            {
                for(int slotId=0;slotId<SurveyBasins;slotId++)
                {
                    int pad=Candidate(seat,slotId);
                    if(homeOre[pad]==(p.X,p.Y))
                        return (p.X+lateral,p.Y+(p.Y>pads[pad].Y ? -depth : depth));
                }
                throw new InvalidOperationException("Unassigned opening load.");
            }
            return (p.X+lateral,p.Y+depth);
        }

        private RidgeSite PadSite(int pad)
        {
            var p = Pad(pad);
            return new RidgeSite(pad, Owner(pad), Structure(pad), p.X, p.Y, scale: Scale);
        }

        // The receiving lanes must clear the same scaled plate that blocks travel.
        public bool NorthFace(int pad,int node)=>Site(node).Y<Pad(pad).Y;

        public (int X, int Y) DeliveryAt(int pad, int slot, bool north) =>
            PadSite(pad).Delivery(slot, north);

        public (int X, int Y) BuildAt(int pad) => PadSite(pad).Approach(0);

        // Central exit first, then the four adjacent openings. Stay on the
        // river side of the producer, off the five ore and cargo positions.
        public (int X, int Y) Exit(int seat, bool expansion, int slot)
        {
            return ExitAt(seat * 3 + (expansion ? 1 : 0), slot);
        }

        public (int X, int Y) ExitAt(int pad, int slot)
        {
            int seat = Owner(pad);
            bool expansion = Structure(pad) == Hull.Depot;
            int dz = slot switch
            {
                0 => 0, 1 => 2000, 2 => -2000, 3 => 4000, 4 => expansion ? -4000 : 6000,
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
            var p = Pad(pad);
            return (p.X - BankSign(seat) * 6000, p.Y - (expansion ? -2000 : 1000) - dz);
        }

        // Deployment index is local to this opening only, never a unit ID.
        public const int GuardStartCount=3;
        public (int X,int Y) GuardStart(int seat,int rank)
        {
            if ((uint)rank>=GuardStartCount) throw new ArgumentOutOfRangeException(nameof(rank));
            return At(seat,Inland(seat)-17500,YardZ(seat)-9500+rank*5500);
        }

        public (int X,int Y) StartAt(int seat, int homePad, int index)
        {
            var home = Pad(homePad);
            if (index >= 1 && index <= SlotCount)
            {
                var load = PickupAt(HomeNode(homePad), index - 1);
                var unload = DeliveryAt(homePad,index-1,NorthFace(homePad,HomeNode(homePad)));
                return (load.X, (load.Y + unload.Y) / 2);
            }
            if(index==0) return (home.X - BankSign(seat)*12000, home.Y + 3500);
            if ((uint)(index-SlotCount-1)<GuardStartCount) return GuardStart(seat,index-SlotCount-1);
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        // Spread the muster positions across both approaches and the inner
        // service road. Keep even the last rank out of the northern haul lanes.
        public (int X, int Y) Berth(int seat, int index)
        {
            if ((uint)index >= BerthCount) throw new ArgumentOutOfRangeException(nameof(index));
            if (index < 25) return Facing(seat, 13900 + index / 5 * 2300, -6600 + index % 5 * 2400);
            if (index < 35) return Facing(seat, 13300 + (index - 25) / 5 * 2400, 22000 + index % 5 * 2500);
            return Facing(seat, 13000 + (index - 35) / 5 * 2300, 7000 + index % 5 * 2500);
        }

        // Rally-free production stays in local reserve. Two lines near the
        // mountains leave the drop face, exits and through road clear.
        public (int X, int Y) Muster(int pad, int index)
        {
            int seat = Owner(pad);
            if (pad < 6 && Structure(pad) == Hull.Depot) return Berth(seat, index);
            if ((uint)index >= BerthCount) throw new ArgumentOutOfRangeException(nameof(index));
            var site=Pad(pad);
            int x = Math.Abs(site.X-OriginX) + 8400 + 2300 * (index / 13);
            return At(seat, x, SouthY-site.Y-15000 + index % 13 * 2500);
        }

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
                if(map.ClearedMask==0 && map.CutPatches.IsEmpty) return Boxes;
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
            bool cut=!includeCleared && !CutPatches.IsEmpty;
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
            var walls = new (int L, int T, int R, int B)[buildings + DrySites + Banks*WorkyardCount + equipment];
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
            for (int i = 0; i < DrySites; i++)
            {
                var site = Site(i);
                var deposit=Scale.DryOre(site.Type);
                walls[buildings+i]=Box(site.X,site.Y,deposit.HalfX,deposit.HalfY);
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
