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
        public const int OriginX = 6000, SouthY = 4000, NorthY = SouthY - 26000;
        public const int LaneHalfWidth = 3600, Bank = 12500;
        public const int HomeDepth = 215000, YardDepth = 112000;
        public const int FieldHalfWidth = HomeDepth + 24000;
        // Wire envelope only. The individual survey still owns its command bounds.
        private const int MaxMargin = FieldHalfWidth + RidgeCoast.ReturnWidth;
        public const int MinX = OriginX - MaxMargin, MaxX = OriginX + MaxMargin;
        public const int MinY = SouthY - 67000, MaxY = SouthY + 41000;
        public const int SiteCount = 14, MaxSites = SiteCount+8+RidgeCoast.SeamCount+RidgeCoast.ShoalCount;
        public const int PadCount = 20, SlotCount = 5, BerthCount = 50;
        public const int Clearance = 1150, Neck = 73000;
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
            0 => seat * 3, 1 => 12 + seat * 2, 2 => 16 + seat * 2,
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        internal static int CandidateSlot(int bank,int pad)
        {
            for(int slot=0;slot<RidgeMap.StartsPerBank;slot++)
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

        // Compatibility accessors for deterministic fixtures. Live callers always
        // use the immutable match's survey, including visibility and navigation.
        public static (int X, int Y) Home(int seat) => RidgeMap.Reference.Home(seat);
        public static (int X, int Y) Expansion(int seat) => RidgeMap.Reference.Expansion(seat);
        public static (int X, int Y) Tower(int seat) => RidgeMap.Reference.Tower(seat);
        public static (int X, int Y) Alloy(int seat) => RidgeMap.Reference.Alloy(seat);
        public static (int X, int Y) Reserve(int seat) => RidgeMap.Reference.Reserve(seat);
        public static (int X, int Y) Rare(int seat) => RidgeMap.Reference.Rare(seat);
        public static (int X, int Y) Pad(int id) => RidgeMap.Reference.Pad(id);
        public static (int X, int Y) Pickup(int seat, int type, int slot) => RidgeMap.Reference.Pickup(seat, type, slot);
        public static (int X, int Y) Delivery(int seat, bool expansion, int slot, bool north = false) => RidgeMap.Reference.Delivery(seat, expansion, slot, north);
        public static (int X, int Y) DeliveryAt(int pad, int slot, bool north) => RidgeMap.Reference.DeliveryAt(pad, slot, north);
        public static (int X, int Y) Build(int seat, bool expansion) => RidgeMap.Reference.Build(seat, expansion);
        public static (int X, int Y) BuildAt(int pad) => RidgeMap.Reference.BuildAt(pad);
        public static (int X, int Y) Exit(int seat, bool expansion, int slot) => RidgeMap.Reference.Exit(seat, expansion, slot);
        public static (int X, int Y) ExitAt(int pad, int slot) => RidgeMap.Reference.ExitAt(pad, slot);
        public static (int X, int Y) Start(int seat, int index) => RidgeMap.Reference.Start(seat, index);
        public static (int X, int Y) Berth(int seat, int index) => RidgeMap.Reference.Berth(seat, index);
        public static (int X, int Y) Muster(int pad, int index) => RidgeMap.Reference.Muster(pad, index);
        public static (int Seat, int Type, int X, int Y) Site(int id) => RidgeMap.Reference.Site(id);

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

        public const int Version = 7, LandFields = 64;
        // Keep capacity in field 64. A zero offset in field 65 represents
        // the original crossing interval on every pre-spacing survey.
        private const int GapIndex=LandFields+1;
        private const int Extension=GapIndex+1;
        public const int Fields=Extension+1;
        public const int CompactInset=40000, StationStep=2000, MaxStation=12000;
        public const int StationSteps=MaxStation/StationStep;
        public const int HeightMetres=(MaxY-SurveyMinY)/1000;
        public const int CrossingInterval=SouthY-NorthY;
        public const int DefaultGapMetres=CrossingInterval/1000, MinGapMetres=25, MaxGapMetres=28;
        public const int PassageCount=3, OriginalPassages=0b011;
        public const int BreakHalf=2000, ThirdHalf=10000, ApproachOffset=11000;
        public int OpenMask { get; }
        public int SpanY(int i)
        {
            if ((uint)i>=SpanCount) throw new ArgumentOutOfRangeException(nameof(i));
            if (deckSites!=null) return SpanCentre(i);
            return i switch
            {
                0 => MainY, 1 => BypassY, 2 => MiddleY,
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
            (OriginX+BankSign(bank)*ApproachOffset, WorldScale ? bank==0 ? SpanNearY(i) : SpanFarY(i) : SpanY(i));
        public RidgeMap WithPassages(int mask)
        {
            if ((uint)mask >= (1<<SpanCount)) throw new ArgumentOutOfRangeException(nameof(mask));
            return mask==OpenMask ? this : new RidgeMap(this,mask,deckSites,BuiltMask,ClearedMask);
        }
        public static int WidthMetres(bool compact,bool flanks=false) =>
            (FieldHalfWidth-(compact ? CompactInset : 0)+(flanks ? RidgeCoast.ReturnWidth : 0))/500;
        public static readonly RidgeMap Reference = new RidgeMap(new int[Fields]);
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
        public int GapMetres => DefaultGapMetres+plan[GapIndex];
        public float BypassZ => GapMetres;
        public float MiddleZ => GapMetres*.5f;
        public int MainY => SouthY-Station;
        public int BypassY => MainY-GapMetres*1000;
        public int MiddleY => (MainY+BypassY)/2;
        public int Span => plan[0];
        public int LandMargin => FieldHalfWidth - Span;
        public int Margin => LandMargin + (Flanks ? RidgeCoast.ReturnWidth : 0);
        public int Rear(int seat) => HomeDepth - Span + D(seat,0) * 350;
        public int Inland(int seat) => YardDepth - Span / 2 + D(seat,1) * 500;
        public int Dress(int seat) => D(seat,11);
        // A sight break behind the inland works, staggered shoulder copses
        // and a cut near the neck. The bank can be flanked on either side.
        // Half-extents include clearance for a turning chassis.
        public const int Breaks = 4;
        public (int X,int Y,int Width,int Depth) Cover(int seat,int i)
        {
            if((uint)seat>=Banks) throw new ArgumentOutOfRangeException(nameof(seat));
            if((uint)i>=Breaks) throw new ArgumentOutOfRangeException(nameof(i));
            return woodland[seat*RidgeFeature.PerBank+i];
        }
        private (int X,int Y,int Width,int Depth) SurveyCover(int seat,int i)
        {
            bool flip = D(seat,15)>0;
            int x= i switch
            {
                0 => Inland(seat)+27500+D(seat,8)*700,
                1 => 148000-Span*7/8+D(seat,16)*60,
                2 => 143000-Span*7/8+D(seat,17)*75,
                _ => 81200+D(seat,18)*22
            };
            int z=i switch
            {
                0 => 13000+D(seat,9)*860,
                1 => (flip ? 48000 : -23000)+D(seat,19)*72,
                2 => (flip ? -17000 : 43500)+D(seat,20)*59,
                _ => (D(seat,21)>0 ? 46000 : -22000)+D(seat,22)*73
            };
            var p=At(seat,x,z);
            return (p.X,p.Y,5300+D(seat,23+i)*16,6200+D(seat,26+i)*24);
        }
        private int YardZ(int seat) =>
            (D(seat,10)>2 ? 34700 : D(seat,10)<-2 ? -14800 : 19000)+D(seat,9)*580;

        public int CoverCount => Breaks - plan[62];
        public bool Active(RidgeConfig config,int node)
        {
            var site=Site(node);
            if(WetNode(node)) return (node-DrySites)/Banks<config.ShoalPairs;
            if(CoastNode(node)) return !IsRare(site.Type) || config.CoastSeams>1;
            if(site.Type==0) return true;
            bool rare=IsRare(site.Type);
            if(config.Fronts(rare)==2) return true;
            int desired=config.Region(rare);
            bool inland=desired==0 ? (rare ? plan[1]>=0 : (D(0,11)&4)==0) : desired==1;
            return (site.Type>=3)==inland;
        }
        private static int Limit(int i) => i == 0 ? 0 : i == LandFields ? MaxStarts - Banks : i == 63 ? StationSteps : i == 62 ? 2 : i == 1 ? 1 : ((i-2)%30) switch
        {
            0 => 6, 1 => 5, 2 => 1, 3 or 4 or 5 => 3, 6 => 1, 7 => 2,
            8 => 5, 9 => 5, 10 => 6, 11 => 30000, _ => 100
        };
        // A host can receive a blueprint without knowing which roll produced it.
        // The archive always stores all parameters, including any subsequent edits.
        private int? sourceSeed;
        internal int? SourceSeed => Survey.sourceSeed;
        private RidgeMap Revised(int[] values, bool? worldScale = null, RidgeScaleSnapshot? scale = null) =>
            new RidgeMap(values,worldScale??WorldScale,scale??Scale,Survey,shareGround:scale!=null) {
                sourceSeed = SourceSeed, restoreCoast = Survey.restoreCoast };

        // A caller may reuse its original survey across fixtures. Start with
        // separate terrain caches but retain unchanged public resource rows.
        internal RidgeMap ForDeployment(bool worldScale) =>
            Revised(plan,worldScale || WorldScale).WithSites(Array.Empty<RidgeSite>());

        public static RidgeMap Generate(int seed, bool compact = false, int coverCount = Breaks, bool extended = true)
        {
            if (coverCount<2 || coverCount>Breaks) throw new ArgumentOutOfRangeException(nameof(coverCount));
            var rng = new Random(seed);
            var parameters = new int[Fields];
            parameters[Extension]=extended ? 1+(int)((uint)seed%ShelfVariants) : 0;
            // The smaller board removes 40 m of inland travel on each bank.
            parameters[0] = compact ? CompactInset : 0;
            for(int attempt=0;attempt<32;attempt++)
            {
                parameters[62]=Breaks-coverCount;
                for (int i=1;i<62;i++) parameters[i] = rng.Next(-Limit(i),Limit(i)+1);
                parameters[63] = rng.Next(-StationSteps,StationSteps+1);
                parameters[GapIndex] = rng.Next(MinGapMetres,MaxGapMetres+1)-DefaultGapMetres;
                var candidate=new RidgeMap(parameters) { sourceSeed = seed };
                if(candidate.Playable()) return candidate;
            }
            // A template used for editor placement and checked by the same tests.
            // It contains no information about the separately selected occupants.
            var fallback=new int[Fields];
            fallback[62]=Breaks-coverCount;
            fallback[0]=parameters[0];
            fallback[Extension]=parameters[Extension];
            var safe=new RidgeMap(fallback) { sourceSeed = seed };
            if (!safe.Playable()) throw new InvalidOperationException("No accessible survey");
            return safe;
        }
        // All alternatives pass together. Neither acceptance nor retries
        // depend on which homes the server later draws.
        public bool Playable()
        {
            // Certification is for the initial survey, independent of later damage.
            if (FreePlacement) return Survey.Playable();
            if (OpenMask!=OriginalPassages) return WithPassages(OriginalPassages).Playable();
            if(Coast is RidgeCoast coast)
                foreach(var point in coast.Shoals)
                    if(!coast.Navigable(point.X,point.Y)) return false;
            double lo=double.MaxValue, hi=0;
            for (int seat=0;seat<2;seat++)
            {
                for(int i=0;i<WorkyardCount;i++)
                {
                    var door=WorkyardEntrance(seat,i);
                    if(Blocked(door.X,door.Y)) return false;
                }
                for(int i=0;i<PadCount;i++) if (Owner(i)==seat)
                {
                    var build=BuildAt(i);
                    if (Blocked(build.X,build.Y)) return false;
                    if (Structure(i)==Hull.Tower) continue;
                    for(int j=0;j<SlotCount;j++)
                    {
                        var exit=ExitAt(i,j);
                        var drop=DeliveryAt(i,j,false);
                        if(Blocked(exit.X,exit.Y) || Blocked(drop.X,drop.Y)) return false;
                    }
                    for(int j=0;j<BerthCount;j++)
                    {
                        var point=Muster(i,j);
                        if (Blocked(point.X,point.Y)) return false;
                    }
                }
                for(int i=0;i<DrySites;i++) if(Site(i).Seat==seat)
                    for(int j=0;j<SlotCount;j++)
                    {
                        var point=PickupAt(i,j);
                        if (Blocked(point.X,point.Y)) return false;
                    }
                for(int j=0;j<StartsPerBank;j++)
                {
                    int pad=Candidate(seat,j);
                    var home=Pad(pad);
                    if(Math.Abs(home.X-OriginX)<195000-Span) return false;
                    for(int i=0;i<=SlotCount+GuardStartCount;i++)
                    {
                        var start=StartAt(seat,pad,i);
                        if (Blocked(start.X,start.Y)) return false;
                    }
                    double best=double.MaxValue;
                    for(int n=0;n<2;n++)
                    {
                        var prev=ExitAt(pad,0);
                        var route=Route(prev.X,prev.Y,OriginX,n==0 ? BypassY : MainY);
                        if(route==null) return false;
                        double length=0;
                        foreach(var point in route)
                        {
                            double dx=point.X-prev.X,dy=point.Y-prev.Y;
                            length+=Math.Sqrt(dx*dx+dy*dy);
                            prev=point;
                        }
                        best=Math.Min(best,length);
                    }
                    lo=Math.Min(lo,best);
                    hi=Math.Max(hi,best);
                }
            }
            return hi<=lo*1.18 && (!Extended || NorthernRoutes());
        }
        public bool WorldScale { get; }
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
            Fingerprint==other.Fingerprint && WorldScale==other.WorldScale &&
            Scale.PhysicalRevision==other.Scale.PhysicalRevision && plan.AsSpan().SequenceEqual(other.plan));

        public RidgeMap AtScale(bool enabled = true)
        {
            if (enabled == WorldScale) return this;
            if (Survey != this) throw new InvalidOperationException("Change scale on the survey before deployment.");
            return Revised(plan,enabled);
        }

        public RidgeMap(int[] parameters, bool worldScale = false) : this(parameters, worldScale, RidgeScale.Default) { }
        private RidgeMap(int[] parameters, bool worldScale, RidgeScaleSnapshot scale,
            RidgeMap? prior=null,bool shareGround=false)
        {
            Scale = scale;
            WorldScale = worldScale;
            if (parameters.Length != Fields || !AssignedExtension(parameters[Extension]) || parameters[LandFields]<0 || parameters[62]<0 ||
                parameters[GapIndex]<MinGapMetres-DefaultGapMetres ||
                parameters[GapIndex]>MaxGapMetres-DefaultGapMetres ||
                (parameters[0]!=0 && parameters[0]!=CompactInset))
                throw new ArgumentException(nameof(parameters));
            for (int i=1;i<GapIndex;i++) if (Math.Abs((long)parameters[i]) > Limit(i))
                throw new ArgumentException(nameof(parameters));
            plan = (int[])parameters.Clone();
            Fingerprint=GeometryHash();
            if(!SameSurvey(prior)) prior=null;
            // Coast contours read the candidate pads. Woods reserve the
            // resulting seams. Both precede the first footprint assembly.
            if(prior!=null) pads=prior.pads;
            else
            {
                pads=new (int,int)[PadCount];
                for(int i=0;i<pads.Length;i++) pads[i]=SurveyPad(i);
            }
            resources=prior?.resources ?? new SurveyResources(this);
            woodland=new (int,int,int,int)[RidgeFeature.Limit];
            GroveCount=SurveyWoods(out var reserved);
            if(reserved!=null) woodShapes=GrowWoods(reserved);
            woodOrder=WoodOrder();
            woodIndex=Battlefield.WallIndex.Build(Array.ConvertAll(woodOrder,id=>
            {
                var p=woodland[id];
                return (p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth);
            }));
            ground=shareGround && prior!=null ? prior.ground : new SurveyGround(this);
            terrain=ground.Boxes;
            footprints = Footprints(0);
            OpenMask = OriginalPassages;
            walls = MovementWalls();
            TravelCuts=Relief ? Coast : null;
            terrainIndex=ground.Index;
            footprintIndex=Battlefield.WallIndex.Build(footprints);
            movementIndex=Battlefield.WallIndex.Build(walls);
        }
        private RidgeMap(RidgeMap survey,int mask,int[]? sites,int built,ulong cleared,
            Rows<RidgeSite>? structures=null,Rows<RidgeSite>? supports=null,int? cables=null)
        {
            original=survey.Survey;
            Scale=survey.Scale;
            WorldScale=survey.WorldScale;
            plan=survey.plan;
            pads=survey.pads;
            resources=survey.resources;
            woodland=survey.woodland;
            woodShapes=survey.woodShapes;
            GroveCount=survey.GroveCount;
            woodOrder=survey.woodOrder;
            woodIndex=survey.woodIndex;
            Fingerprint=survey.Fingerprint;
            deckSites=sites;
            BuiltMask=built; ClearedMask=cleared;
            CableMask=cables??(survey.CableMask&built);
            OpenMask=mask;
            FreePlacement=survey.FreePlacement || structures!=null;
            if(FreeSpans)
                lanes=survey.FreeSpans && ReferenceEquals(deckSites,survey.deckSites) &&
                    OpenMask==survey.OpenMask && BuiltMask==survey.BuiltMask && CableMask==survey.CableMask
                    ? survey.lanes : new RiverLayer(this);
            Structures=structures??survey.Structures;
            Supports=supports??survey.Supports;
            // A free bank removes static necks as well as changing the
            // occupiable lots. Publish its complete public shape once.
            ground=FreeBanks==survey.FreeBanks ? survey.ground : survey.ground.Free(this);
            terrain=ground==survey.ground && survey.ClearedMask==cleared
                ? survey.terrain : ground.Resolve(cleared);
            footprints=FreePlacement==survey.FreePlacement && Structures.SameStorage(survey.Structures)
                ? survey.footprints : Footprints(0);
            walls=MovementWalls();
            TravelCuts=survey.TravelCuts;
            terrainIndex=ReferenceEquals(terrain,survey.terrain) ? survey.terrainIndex :
                cleared==0 ? ground.Index : Battlefield.WallIndex.Build(terrain);
            footprintIndex=ReferenceEquals(footprints,survey.footprints) ? survey.footprintIndex : Battlefield.WallIndex.Build(footprints);
            movementIndex=Battlefield.WallIndex.Build(walls);
        }
        // Missing deck blocks travel, never rays. Use the same closed interval
        // as the physical collapse, leaving access to each bank's work site.
        private (int L,int T,int R,int B)[] MovementWalls()
        {
            var inflated = Footprints(Clearance);
            if(Wilds) return RiverWalls(inflated);
            int count=terrain.Length+inflated.Length;
            for(int i=0;i<PassageCount;i++) if (!Open(i)) count++;
            var result = new (int,int,int,int)[count];
            terrain.CopyTo(result,0);
            inflated.CopyTo(result,terrain.Length);
            int next=terrain.Length+inflated.Length;
            for(int i=0;i<PassageCount;i++) if (!Open(i))
            {
                int half=GapHalf(i), y=SpanY(i);
                result[next++]=(OriginX-half,y-LaneHalfWidth,OriginX+half,y+LaneHalfWidth);
            }
            return result;
        }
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
        internal readonly RidgeCoast? TravelCuts;

        public bool Blocked(int x,int y)
        {
            if (!Contains(x,y)) return true;
            if (WorldScale && !RiverClear(x,y,x,y,Clearance,Clearance)) return true;
            if (TravelCuts!=null && !TravelCuts.CutsClear(x,y,x,y,Clearance,Clearance)) return true;
            var rows=movementIndex==null ? default : new Battlefield.WallIndex.Rows(movementIndex,x,y,x,y);
            for(int i=0;i<walls.Length;i++)
            {
                if(movementIndex!=null && (i=rows.Next())==walls.Length) break;
                var w=walls[i];
                if (x<w.L || x>w.R || y<w.T || y>w.B) continue;
                if (!WorldScale || !SiteWall(i,out var site) || site.Blocks(x,y)) return true;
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

        private (int X,int Y) Basin(int seat, int slot)
        {
            if(!Relief)
                return At(seat,Rear(seat)-7600+D(seat,12+slot)*94,SouthY-RearStation(seat,slot));

            // Narrowing the north-south spread alone would put two homes in
            // one scout radius. Stagger the middle apron seaward. Keep both
            // inner courts clear of its tower and all historical muster rows.
            // Survey coordinates in mm, independent of the private draw.
            int flank=BasinStrip(seat,slot);
            int radial=HomeDepth-Span+(flank==0 ? 6300 : -15800)+D(seat,12+slot)*4;
            int north=11500+(flank>0 ? 19500 : flank<0 ? -16500 : 0)+D(seat,3+slot)*100;
            return At(seat,radial,north);
        }
        private (int X,int Y) Facing(int seat,int across,int z) => At(seat,across,z+Station);
        private int Forward(int seat) => Wilds ? WildForward(seat) : 26000 + D(seat,6)*350;
        public (int X,int Y) Home(int seat) => Basin(seat,0);
        public (int X,int Y) Expansion(int seat) => Facing(seat,Forward(seat),19000 + D(seat,7)*350);
        public (int X,int Y) Tower(int seat) => Facing(seat,Forward(seat),6000 + D(seat,7)*500);
        public (int X,int Y) Alloy(int seat) => SitePoint(seat*3);
        // Preserve the ore shuttle length, randomize which flank supplies
        // rare. Knowledge of this bank never predicts the opponent's seam.
        private int OreOffset(int seat) => ((D(seat,11) & 1) == 0 ? 4000 : -4000);
        public (int X,int Y) Reserve(int seat) => Facing(seat, Forward(seat)+OreOffset(seat),31000 + D(seat,7)*350);
        public (int X,int Y) Rare(int seat) => Facing(seat, Forward(seat)-OreOffset(seat),31000 + D(seat,7)*350);
        private readonly (int X,int Y)[] pads;
        public (int X,int Y) Pad(int id)
        {
            if ((uint)id >= pads.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return pads[id];
        }
        private (int X,int Y) SurveyPad(int id)
        {
            int seat = Owner(id);
            if (id >= 12 || id == Yard(seat) + 2)
            {
                var b = Basin(seat, id < 12 ? 0 : id < 16 ? 1 : 2);
                if (Structure(id) == Hull.Tower) return (b.X-BankSign(seat)*10000,b.Y-1500);
                return b;
            }
            if (id >= 6) return id == Yard(seat)
                ? At(seat, Inland(seat), YardZ(seat))
                : At(seat, Inland(seat)-9400,YardZ(seat)+4700);
            return (id%3) switch { 0 => Home(seat), 1 => Expansion(seat), _ => Tower(seat) };
        }
        private (int X,int Y) SitePoint(int id)
        {
            int seat = id < 6 ? id/3 : id<10 ? (id-6)/2 : id%2;
            if (id >= 10 || id == seat * 3)
            {
                var p = Basin(seat,id < 6 ? 0 : id < 12 ? 1 : 2);
                return (p.X,p.Y+10000);
            }
            if (id >= 6) return At(seat, Inland(seat)+(id%2==0 ? 1 : -1)*(D(seat,19)<0 ? -4000 : 4000),YardZ(seat)+12000);
            return id%3 == 1 ? Reserve(seat) : Rare(seat);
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
                for(int i=0;i<Sites.Length;i++) Sites[i]=map.SurveySite(i);
            }
        }
        public (int Seat,int Type,int X,int Y) Site(int id)
        {
            if ((uint)id>=resources.Sites.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return resources.Sites[id];
        }
        private (int Seat,int Type,int X,int Y) SurveySite(int id)
        {
            if(id>=SiteCount) return NorthernSite(id);
            var p = SitePoint(id);
            return (id<6 ? id/3 : id<10 ? (id-6)/2 : id%2, id<6 ? id%3 : id<10 ? 3+id%2 : 0,p.X,p.Y);
        }
        internal static int Lane(int seat, int slot, bool north)
        {
            if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
            // The 4 m lateral offset over the 6.4 m northern shuttle leaves
            // 1.78 m perpendicular clearance at this pitch. Both deposits
            // share one receiving bank and its five claimed slots.
            return BankSign(seat) * (slot - SlotCount / 2) * (north ? 2100 : 1800);
        }

        // The home ore face and the HQ receiving face line up across a clear
        // 4.4 m yard. The exposed northern deposits face the second crossing.
        public (int X, int Y) Pickup(int seat, int type, int slot)
        {
            return PickupAt(type < 3 ? seat * 3 + type : Mine(seat) + type - 3,slot);
        }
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
        private (int X,int Y) SurveyPickup((int Seat,int Type,int X,int Y) p,int slot)
        {
            int seat=p.Seat,type=p.Type;
            int lateral=Lane(seat,slot,type!=0);
            int depth=NodeHalfZ+RidgeSite.Access;
            if(WorldScale)
            {
                var size=Scale.DryOre(type);
                depth=size.HalfY+Scale.Service(Hull.Worker);
                // Smaller trays still require a full carrier between lanes.
                lateral=(int)Math.Round(lateral*Math.Max(1.0,(double)size.Width/size.SourceWidth));
            }
            return (p.X+lateral,p.Y+(type==0 ? -depth : depth));
        }

        public (int X, int Y) Delivery(int seat, bool expansion, int slot, bool north = false)
            => DeliveryAt(seat * 3 + (expansion ? 1 : 0), slot, north);

        public (int X, int Y) DeliveryAt(int pad, int slot, bool north)
        {
            int seat = Owner(pad);
            var p = Pad(pad);
            bool fromNorth = Structure(pad) == Hull.Depot || north;
            return (p.X + Lane(seat, slot, fromNorth), p.Y + (fromNorth ? -1 : 1) * (PadHalfZ + RidgeSite.Access));
        }

        public (int X, int Y) Build(int seat, bool expansion)
        {
            return BuildAt(seat * 3 + (expansion ? 1 : 2));
        }

        public (int X, int Y) BuildAt(int pad)
        {
            if (Structure(pad) == Hull.Base) return DeliveryAt(pad, 2, true);
            var p = Pad(pad);
            return (p.X, p.Y + (Structure(pad) == Hull.Depot ? PadHalfZ + RidgeSite.Access : -TowerHalf - 1350));
        }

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
        public (int X, int Y) Start(int seat, int index) => StartAt(seat,seat * 3,index);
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
                var unload = DeliveryAt(homePad, index - 1, false);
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
            private readonly ulong[] removedBy;
            // The slot, including its cold state, belongs to this physical
            // survey. A presentation edit can precede either bank's first use.
            private SurveyGround? free;
            internal SurveyGround Free(RidgeMap map)=>System.Threading.Volatile.Read(ref free) ??
                PublishGeometry(ref free,new SurveyGround(map));

            internal SurveyGround(RidgeMap map)
            {
                Boxes=map.Terrain(includeCleared:true);
                Index=Battlefield.WallIndex.Build(Boxes);
                Tiles=new RidgeTileRanges(OriginX-map.Margin,map.Top,OriginX+map.Margin,map.Bottom,Boxes);
                removedBy=map.Wilds ? new ulong[Boxes.Length] : Array.Empty<ulong>();
                if(!map.Wilds) return;
                // Terrain appends the bodies in bank and grove order. A
                // single witnessed opening retires every row of that stand.
                int row=Boxes.Length;
                for(int seat=Banks-1;seat>=0;seat--)
                for(int i=map.GroveCount-1;i>=0;i--)
                {
                    ulong bit=1UL<<RidgeFeature.Grove(seat,i);
                    int count=map.GroveBodies(seat,i).Length;
                    while(count-->0) removedBy[--row]=bit;
                }
            }

            internal bool Present(int row,ulong cleared)=>cleared==0 || (removedBy[row]&cleared)==0;

            internal (int L,int T,int R,int B)[] Resolve(ulong cleared)
            {
                if(cleared==0) return Boxes;
                // Preserve the original order of surviving rows and corners.
                int count=Boxes.Length;
                foreach(ulong mask in removedBy) if((mask&cleared)!=0) count--;
                var result=new (int,int,int,int)[count];
                int next=0;
                for(int i=0;i<Boxes.Length;i++)
                    if(Present(i,cleared)) result[next++]=Boxes[i];
                return result;
            }
        }

        // Preserve Quays' closed rectangles, including the operations room,
        // Drift and Old scar. The 1 mm insets leave both lane edges legal.
        private List<(int L,int T,int R,int B)> FixedTerrain()
        {
            const int left = OriginX - Bank + 1, right = OriginX + Bank - 1;
            (int,int,int,int) Cut(int seat,int index)
            {
                var p=Cover(seat,index);
                return (p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth);
            }
            var obstacles=new List<(int,int,int,int)>
            {
                (OriginX-Neck+1,MinY,OriginX+Neck-1,MainY-(Wilds?NorthReach:34000)-1),
                (OriginX-Neck+1,MainY+(Wilds?SouthReach:8000)+1,OriginX+Neck-1,MaxY),
                (left, MinY, right, BypassY - LaneHalfWidth - 1),
                (left, BypassY + LaneHalfWidth + 1, right, SpanY(2) - LaneHalfWidth - 1),
                (left, SpanY(2) + LaneHalfWidth + 1, right, MainY - LaneHalfWidth - 1),
                (left, MainY + LaneHalfWidth + 1, right, MaxY),
                (30850, 3850-Station, 45150, MaxY),
                (OriginX - 66500, -16150-Station, -37850, -850-Station),
                (51850, -16150-Station, OriginX + 66500, 1150-Station)
            };
            // The two flat banks on a free survey run to the edges of
            // their terrain. Only the sloping feeder cuts separate them.
            // Previous surveys retain their exact neck and water geometry.
            if(FreeBanks) obstacles.RemoveRange(0,6);
            else if(Wilds) obstacles.RemoveRange(2,4);
            for(int seat=0;seat<2;seat++) for(int i=0;i<CoverCount;i++) obstacles.Add(Cut(seat,i));
            if(Extended) AddNorthernLimits(obstacles);
            return obstacles;
        }

        internal (int L, int T, int R, int B)[] Terrain(bool includeCleared=false)
        {
            var obstacles=FixedTerrain();
            for(int seat=0;seat<Banks;seat++) for(int i=0;i<GroveCount;i++)
            {
                if(!includeCleared && Wilds && Cleared(RidgeFeature.Grove(seat,i))) continue;
                foreach(var g in GroveBodies(seat,i))
                    obstacles.Add((g.X-g.Width,g.Y-g.Depth,g.X+g.Width,g.Y+g.Depth));
            }
            return obstacles.ToArray();
        }

        internal (int L, int T, int R, int B)[] Footprints(int clearance)
        {
            int buildings=FreePlacement ? Structures.Length : PadCount;
            int equipment=clearance==0 ? 0 : FreePlacement ? Supports.Length : Extended ? Banks : 0;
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
                RidgeSite site;
                if (FreePlacement) site=Structures[i];
                else
                {
                    var pad = Pad(i);
                    site=new RidgeSite(i,Owner(i),Structure(i),pad.X,pad.Y);
                }
                walls[i]=Box(site.X,site.Y,site.HalfX,site.HalfY);
            }
            for (int i = 0; i < DrySites; i++)
            {
                var site = Site(i);
                if (WorldScale)
                {
                    var deposit=Scale.DryOre(site.Type);
                    walls[buildings+i]=Box(site.X,site.Y,deposit.HalfX,deposit.HalfY);
                }
                else walls[buildings + i] = Box(site.X, site.Y, PadHalfX, NodeHalfZ);
            }
            // Preserve the continuous reservation for historical surveys.
            if(Extended && clearance>0)
                for(int seat=0;seat<Banks;seat++)
                {
                    int civic=Math.Abs(Campus(seat,2).X-OriginX)-CivicWidth/2;
                    int left=Math.Min(civic,BayInner-RingDiameter/2), right=BayOuter+RingDiameter/2;
                    var mid=SurveyPoint(seat,(right+left)/2,Spine);
                    walls[PadCount+DrySites+seat]=Box(mid.X,mid.Y,(right-left)/2,RingDiameter/2);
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
