#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Sample this survey's root cover only while placing low foliage.
        // The very same linear texels feed the turf shader. No GPU readback,
        // camera position, player report or per-frame vegetation query.
        internal readonly struct Habitat
        {
            private readonly Texture2D? soil;
            private readonly Vector4 extent;

            public Habitat(Texture2D soil,int width,int height,int south,float pitch)
            {
                this.soil=soil;
                extent=new Vector4(width*pitch,height*pitch,width*.5f*pitch,south*pitch);
            }

            public float Growth(int climate,float x,float z)
            {
                if (soil==null) return Hollow(climate,x,z);
                float u=(x+extent.z)/extent.x, v=(z+extent.w)/extent.y;
                return u>0 && u<1 && v>0 && v<1
                    ? soil.GetPixelBilinear(u,v).a : Hollow(climate,x,z);
            }
        }

        // One plan per public bank. Field colour, planting and the turning
        // ends share local metres with the road mask. Nothing here reads a
        // faction, occupied pad, observer, chosen crossing or clearance state.
        private readonly struct FieldPlan
        {
            private const float CutJitter = .28f;
            // Above the wet margin and below the onset of drilled rows,
            // in metres of nominal material fade in ValleySurface.
            private const float GrassRim = 1.1f;
            private readonly int climate;
            private readonly Habitat habitat;
            public float Growth(float x,float z) => habitat.Growth(climate,x,z);
            private readonly RidgeMap survey;
            private readonly uint district;
            private readonly bool longFields;
            private readonly float bankEdge, skew, breadth, phase;

            // A river-side haul road on one bank, a hill-side haul road on
            // the other. The extent of wear varies with the local holdings.
            public float ServiceBias => (longFields ? 1f : -1f)*(.6f+.4f*((district>>24)/255f));

            // Use these same surveyed axes and metre offset for the worked
            // rows in ValleySurface. R still chooses the longer of U and V.
            public Vector2 RowPlan => new Vector2(skew,phase);

            // Spacing, widening in mature holdings, lateral bend and
            // curvature. Both the planted stalks and the ground use metres.
            public const float PlantingPhase = 13;
            public static readonly Vector4 Drill = new Vector4(.54f,.14f,.78f,.127f);
            public Vector2 Plant(Vector2 p, byte crop, float maturity, int row, float along, float scatter)
            {
                Vector2 across = (crop<128 ? new Vector2(1,-skew) : new Vector2(skew,1)).normalized;
                Vector2 bearing = new Vector2(-across.y,across.x);
                float station = Vector2.Dot(p,bearing);
                float spacing = Drill.x+Drill.y*maturity;
                float Bend(float at) => Drill.z*Mathf.Sin(at*Drill.w+maturity*PlantingPhase);
                float middle = Vector2.Dot(p,across)+phase;
                float centre = (Mathf.Floor((middle+Bend(station))/spacing)+row+.5f)*spacing;
                return p + bearing*along + across*(centre-middle-Bend(station+along)+scatter);
            }

            public FieldPlan(RidgeMap map, int bank, Habitat habitat=default)
            {
                this.habitat=habitat;
                climate = map.Dress(bank);
                survey = map;
                bankEdge = map.NearEdge*.001f;
                // Alternate long riverside holdings with shorter cross-slope
                // fields. Even equal dressing rolls give different banks.
                longFields = ((map.Dress(0)^map.Dress(1))&1) == bank;
                district = Mix(unchecked((uint)climate),bank+1);
                skew = ((district >> 8)&31)*.018f-.28f;
                breadth = (longFields ? 20f : 29f) + (district&7);
                phase = (district >> 16)&255;
            }

            private static uint Mix(uint key, int index)
            {
                unchecked
                {
                    uint h = key + (uint)index*0x9e3779b9u;
                    h = (h^(h>>16))*0x7feb352du;
                    h = (h^(h>>15))*0x846ca68bu;
                    return h^(h>>16);
                }
            }

            // Displace each shared cut by at most 28% of the mean spacing.
            // The nearest nominal cut and one neighbour then bracket the
            // sample, including at negative coordinates and across tile edges.
            private static float Cut(int i, float spacing, uint key) =>
                (i + ((Mix(key,i)&255)*(2*CutJitter/255)-CutJitter))*spacing;

            private static float Division(float p, float spacing, uint key, out int index, out float size)
            {
                int i = Mathf.FloorToInt(p/spacing+.5f);
                float line = Cut(i,spacing,key);
                float d = p-line;
                index = d < 0 ? i-1 : i;
                float other = Cut(d < 0 ? i-1 : i+1,spacing,key);
                size = Mathf.Abs(line-other);
                return Mathf.Min(Mathf.Abs(d),Mathf.Abs(p-other));
            }

            // Signed distance to the same flood ribbon and swales for
            // both the sharp property cuts and the much broader soil beds.
            private float Drainage(float x,float z,out float bend,out float hollow,out float rise,
                out float eroded,out float catchment)
            {
                bend = Mathf.PerlinNoise(19+phase+x*.012f,55+z*.011f)-.5f;
                hollow = Hollow(climate,x,z)-.5f;
                rise = survey.Terrace(x,z)-RidgeMap.ShelfRise*.001f;
                if (survey.Estuary) return Bench(x,z,bend,hollow,rise,out eroded,out catchment);
                eroded=catchment=0;
                float flood = Mathf.Abs(x)-bankEdge-12-bend*29-hollow*5;
                float swale = 10+rise*1.35f-bend*28-hollow*36;
                return Mathf.Min(flood,swale);
            }

            // In the estuary the limits of a worked bench follow the relief.
            // A six-metre reach spans three survey cells. Opposing slopes
            // measure grade and their mean distinguishes a spur from a bowl
            // at the same height. Work in metres, before any viewer's roads,
            // holdings or live canopy can affect the public substrate.
            private float Bench(float x,float z,float bend,float hollow,float rise,
                out float eroded,out float catchment)
            {
                const float span=3*RidgeMap.ReliefPitch*.001f;
                float left=survey.Terrace(x-span,z),right=survey.Terrace(x+span,z);
                float near=survey.Terrace(x,z-span),far=survey.Terrace(x,z+span);
                float level=rise+RidgeMap.ShelfRise*.001f;
                float dx=(right-left)/(2*span), dz=(far-near)/(2*span);
                float slope=Mathf.Sqrt(dx*dx+dz*dz);
                float bowl=(left+right+near+far-4*level)/(4*span);
                float fold=Mathf.Clamp(bowl*19,-1,1);
                float run=SlopeRunoff(slope,fold,out eroded);
                float flood=1-Smooth(.3f,3.3f,level-.8f*bend);
                catchment=Mathf.Clamp01(.27f+.51f*fold+.38f*flood+.40f*hollow+.24f*bend-.21f*run);
                // Work only drained, gently sloping pockets above the wash.
                // One continuous contour replaces the cadastral grid. A
                // negative margin puts both planted stalks and rows outside.
                float usable=3.4f+18*bend-8*hollow-8*catchment;
                return Mathf.Min(usable,Mathf.Min(7-88*slope,4*(level-.45f)));
            }

            public Color32 Soil(float x,float z,float road,Color32 plot)
            {
                float dry=Drainage(x,z,out float bend,out float hollow,out float rise,
                    out float eroded,out float basin);
                float cover=plot.a*(1f/255);
                float humus=cover*Mathf.Max(0,1-plot.b*(2f/255));
                float rut=cover*Mathf.Max(0,plot.b*(2f/255)-1);
                if (survey.Estuary)
                {
                    // Read the broader shoulders as well as the local fold.
                    // A convex spur exposes coarse stone. Its foot collects
                    // mineral fines and moist litter under the same roots.
                    const float reach=10*RidgeMap.ReliefPitch*.001f;
                    float riseAtFoot=(survey.Terrace(x-reach,z)+survey.Terrace(x+reach,z)+
                        survey.Terrace(x,z-reach)+survey.Terrace(x,z+reach))*.25f
                        -(rise+RidgeMap.ShelfRise*.001f);
                    float toe=Mathf.Clamp(riseAtFoot/reach*12,-1,1);
                    float pool=Mathf.Clamp01(basin+.31f*toe);
                    float outcrop=Mathf.Clamp01(.18f+.49f*eroded-.21f*toe-.17f*pool
                        -.21f*humus+.07f*Smooth(0,5,rise)-.32f*hollow+.21f*bend);
                    // A graded road sheds water into its soft shoulders.
                    // Carry the same damp verge into rooted low growth and
                    // the material. Neither uses live traffic or occupants.
                    float bank=road-ServiceRoadHalfWidth(survey,x,z);
                    float ditch=Smooth(.08f,.89f,bank)*(1-Smooth(1.42f,4.12f,bank))
                        *(1-rut)*(1-.53f*outcrop);
                    float water=Mathf.Clamp01(.39f+.52f*pool+.56f*hollow+.18f*humus-.17f*outcrop+.23f*ditch);
                    float growth=Mathf.Clamp01(.21f+.95f*water+.12f*humus-.20f*outcrop)
                        *(.62f+.38f*Smooth(2,6,road))*(1-.56f*rut);
                    return new Color(water,pool,outcrop,growth);
                }
                // The public terrace, in metres. The steeper banks shed
                // fines. Their feet are sheltered and hold water longer.
                float dx=survey.Terrace(x+3,z)-survey.Terrace(x-3,z);
                float dz=survey.Terrace(x,z+3)-survey.Terrace(x,z-3);
                float grade=Smooth(.045f,.64f,dx*dx+dz*dz);
                float flow=1-Smooth(-4,13,dry);
                float stone=Mathf.Clamp01(.19f+.48f*grade+.19f*Smooth(-2,3,rise)
                    +.24f*bend-.28f*hollow-.16f*flow-.12f*humus);
                float wet=Mathf.Clamp01(.49f+.83f*hollow+.21f*flow+.11f*humus-.12f*stone);
                float roots=Mathf.Clamp01(.16f+.83f*wet-.15f*stone+.08f*flow)
                    *(.73f+.27f*Smooth(2,6,road))*(1-.44f*rut);
                // R available water, G drainage, B mineral exposure,
                // A viable ground cover. Agriculture, litter and hard wear
                // stay on the existing higher resolution parcel survey.
                return new Color(wet,flow,stone,roots);
            }

            // Return the true planting distance. Green stores how far the
            // cultivated material develops. Cap it inside idle grassland,
            // without turning that entire surface into a planted hedge.
            public float Sample(float x, float z, out byte crop, out float cultivated)
            {
                float dry = Drainage(x,z,out float bend,out float hollow,out _,out _,out _);
                if (survey.Estuary)
                {
                    // Keep a single local drill direction through each
                    // bank's broken holdings. No crop or phase discontinuity
                    // can cut a line through grass or a grove.
                    int maturity=46+(int)((district>>8)%54);
                    crop=(byte)(longFields ? 127-maturity : 128+maturity);
                    cultivated=Mathf.Clamp(dry,0,5);
                    return Mathf.Abs(dry);
                }
                float u = x-skew*z + bend*26 + hollow*1.6f;
                float v = z+skew*x - bend*14 + hollow*2.1f;
                float cross = longFields ? u : v, run = longFields ? v : u;
                float side = Division(cross+phase,breadth,district,out int strip,out float width);
                uint row = Mix(district,strip);
                float shear = ((row>>8)&31)*.019f-.29f;
                float spacing = (longFields ? 43f : 23f) + row%17;
                float end = Division(run+cross*shear+((row>>16)&63),spacing,row,out int lot,out float length);
                uint farm = Mix(row,lot);

                // A continuous unploughed ribbon widens into the same wet
                // hollows that carry the nursery clusters. It crosses property
                // lines. Higher, drier ground keeps longer planted reaches.
                float edge = dry < 0 ? -dry : Mathf.Min(dry,Mathf.Min(side,end));
                bool grass = dry < 0 || (farm>>24) < (longFields ? 38u : 63u);
                cultivated = grass ? Mathf.Min(edge,GrassRim) : edge;
                if (!grass && LayeredGrowth(survey))
                {
                    // Wet hollows reclaim the low end of a holding. On the
                    // exposed side the seed thins into loose mineral soil.
                    // Both plant placement and the ground map read this same
                    // depth. Keep the actual verge and every drill axis fixed.
                    float drained=Smooth(1,10,dry);
                    float rooted=Smooth(-.31f,-.06f,hollow+.27f*bend);
                    cultivated=Mathf.Min(edge,Mathf.Lerp(GrassRim,5,drained*rooted));
                }

                // R controls both maturity and furrow direction. Keep it
                // constant within a holding and work its longer dimension.
                int age = longFields ? 40+(int)((farm>>8)%88) : 7+(int)((farm>>8)%80);
                bool north = longFields ? length>=width : width>length;
                crop = (byte)(north ? 127-age : 128+age);
                return edge;
            }
        }

        internal static float ParcelEdge(RidgeMap map, float x, float z) =>
            map.Wilds ? new FieldPlan(map,x<0 ? 0:1).Sample(x,z,out _,out _) : 100;

        // The passable flanks run near 15%. A constant incline sheds
        // some loam but does not expose an entire sheet of bedrock.
        // Concentrate erosion at convex breaks. A positive fold is a bowl.
        internal static float SlopeRunoff(float grade,float fold,out float eroded)
        {
            float run=Smooth(.052f,.224f,grade);
            eroded=Mathf.Clamp01(.64f*run-.78f*fold);
            return run;
        }

        // A public footprint of old litter persists even after the trees go.
        // Keep the same capsule on both sides of the inland map boundary.
        private static float Copse((int X,int Y,int Width,int Depth) g,bool elongated,out int dx,out int dy)
        {
            dx=elongated ? Mathf.Max(0,g.Width-g.Depth) : 0;
            dy=elongated ? Mathf.Max(0,g.Depth-g.Width) : 0;
            return (elongated ? Mathf.Min(g.Width,g.Depth) : Mathf.Max(g.Width,g.Depth))*.001f+.7f;
        }

        // The survey is symmetric around OriginX. Centre in integer
        // half-columns before scaling. Adding a rounded negative origin
        // can put the zero column on the wrong side of the climate seam.
        internal static float BankColumnX(int column,int columns,float pitch) =>
            (2*column+1-columns)*(.5f*pitch);

        // Eight horizons at one, two, four and eight cell radii. A ridge
        // hides a fraction of the upper dome equal to the sine of its
        // elevation. Remove the local upward tangent already represented
        // by the receiver normal. Signed relief around the same point
        // collects fines at concave feet and exposes the convex shoulders.
        // Public terrain only. Standing timber, occupancy and their shadows
        // are viewer-dependent, even after a player returns to this survey.
        internal static (byte Occlusion,byte Fines) BankRelief(int[] grade,int columns,int rows,
            int x,int y,float stepX,float stepZ)
        {
            int at=y*columns+x;
            int centre=grade[at];
            if (centre<=RidgeCoast.Water) return (0,128);
            float blocked=0, concavity=0;
            for (int v=-1;v<=1;v++)
            for (int u=-1;u<=1;u++)
            {
                if (u==0 && v==0) continue;
                int stride=v*columns+u;
                float unit=.001f/Mathf.Sqrt(u*u*stepX*stepX+v*v*stepZ*stepZ);
                float horizon=0;
                for (int d=1;d<=8;d*=2)
                {
                    if ((uint)(x+u*d)>=(uint)columns || (uint)(y+v*d)>=(uint)rows) break;
                    float slope=(grade[at+d*stride]-centre)*unit/d;
                    horizon=Mathf.Max(horizon,slope);
                    concavity+=slope;
                }
                if (horizon<=0) continue;
                float tangent=0;
                if ((uint)(x-u)<(uint)columns && (uint)(y-v)<(uint)rows)
                    tangent=Mathf.Max(0,(grade[at+stride]-grade[at-stride])*(.5f*unit));
                static float Sine(float slope) => slope/Mathf.Sqrt(1+slope*slope);
                blocked+=Mathf.Max(0,Sine(horizon)-Sine(tangent));
            }
            static byte Pack(float value) => (byte)Mathf.RoundToInt(255*Mathf.Clamp01(value));
            return (Pack(blocked/8),Pack(.5f+concavity/8));
        }

        // Bights introduced the surveyed mainland cuts used by the bank
        // surface. A different elevation or sight profile is not required.
        // The floor and its scans must activate and retire together.
        internal static bool BankSurface(RidgeMap map) => map.Survey.Bights;

        // The inland textures stop before the northern woods. Preserve their
        // original grids and mips. The coastal strip carries the same wet
        // hollows as riparian planting in R and historic copse cover in G.
        // B stores horizon loss and A stores fine deposits, neutral at
        // half scale. Only a change of survey rebuilds it. Rain, observed cuts,
        // traffic, working foundations and actual shadows remain live.
        internal static void BindBankFloor(RidgeMap map,Material stone,
            ref Texture2D? floor,List<UnityEngine.Object> owned)
        {
            var survey=map.Survey;
            if (floor!=null && (floor.isReadable || stone.GetTexture("_BankFloor")!=floor || !owned.Contains(floor)))
                throw new System.InvalidOperationException("Unowned public bank floor.");
            stone.SetVector("_BankArea",Vector4.zero);
            stone.SetTexture("_BankFloor",null);
            RidgeWorkload.PrepareWrite(ref floor,owned);
            // The geometry and photograph share one strike in radial
            // and seaward metres. Pack both unit axes once per survey.
            const int strike=RidgeCoast.RockStrike;
            float basis=1/Mathf.Sqrt(strike*strike+1);
            stone.SetVector("_BankAxes",new Vector4(strike*basis,basis,basis,-strike*basis));
            if (!BankSurface(survey) || survey.Coast is not { } coast) return;

            // The estuary wraps the public bank material down both flanks.
            // Starting at ShelfTop dropped their moisture, fines and roots.
            // Keep one rectangle and its existing two-metre sampling pitch.
            int south=survey.Estuary ? coast.Bottom : coast.ShelfTop;
            int tip=coast.BaseY;
            foreach (var cut in coast.Cuts)
                if (cut.Region<RidgeMap.Banks) tip=Mathf.Min(tip,cut.Bounds.T);
            foreach (var edge in coast.Shores)
                if (edge.Region<RidgeMap.Banks) tip=Mathf.Min(tip,Mathf.Min(edge.Y,edge.At(edge.Length).Y));
            const int pitch=2000; // Maximum millimetres per texel, as in Habitat.
            int width=coast.Right-coast.Left, depth=south-tip;
            int columns=(width+pitch-1)/pitch, rows=(depth+pitch-1)/pitch;
            floor=new Texture2D(columns,rows,TextureFormat.RGBA32,true,true)
            {
                name="Public bank hollows and litter",wrapMode=TextureWrapMode.Clamp,
                filterMode=FilterMode.Trilinear
            };
            owned.Add(floor);
            float x0=(coast.Left-RidgeLayout.OriginX)*.001f, z0=(survey.MainY-south)*.001f;
            float stepX=width*.001f/columns, stepZ=depth*.001f/rows;
            int west=survey.Dress(0), east=survey.Dress(1);
            var pixels=floor.GetPixelData<byte>(0);
            // One temporary elevation per texel. Never repeat a coastline
            // query while walking the surrounding horizon.
            var grade=new int[columns*rows];
            for (int j=0;j<rows;j++)
            for (int i=0;i<columns;i++)
            {
                float x=BankColumnX(i,columns,stepX), z=z0+(j+.5f)*stepZ;
                int index=j*columns+i, k=4*index;
                int u=RidgeLayout.OriginX+Mathf.RoundToInt(1000*x);
                int v=survey.MainY-Mathf.RoundToInt(1000*z);
                grade[index]=survey.Grade(u,v);
                pixels[k]=(byte)Mathf.RoundToInt(255*Mathf.Clamp01(Hollow(x<0 ? west : east,x,z)));
                pixels[k+1]=0;
            }
            for (int j=0;j<rows;j++)
            for (int i=0;i<columns;i++)
            {
                int k=4*(j*columns+i);
                var relief=BankRelief(grade,columns,rows,i,j,stepX,stepZ);
                pixels[k+2]=relief.Occlusion;
                pixels[k+3]=relief.Fines;
            }
            // Visit only the projected footprints, not every tree at every
            // texel. Distance is in metres even on a fractional final row.
            void Understory((int X,int Y,int Width,int Depth) g,bool grove)
            {
                float radius=Copse(g,grove,out int dx,out int dy);
                float cx=(g.X-coast.Left)*.001f, cz=(south-g.Y)*.001f;
                float halfX=dx*.001f, halfZ=dy*.001f;
                float spanX=halfX+radius+CopseFalloff, spanZ=halfZ+radius+CopseFalloff;
                int left=Mathf.Max(0,Mathf.FloorToInt((cx-spanX)/stepX));
                int right=Mathf.Min(columns,Mathf.CeilToInt((cx+spanX)/stepX));
                int start=Mathf.Max(0,Mathf.FloorToInt((cz-spanZ)/stepZ));
                int end=Mathf.Min(rows,Mathf.CeilToInt((cz+spanZ)/stepZ));
                for (int row=start;row<end;row++)
                for (int col=left;col<right;col++)
                {
                    float x=Mathf.Max(0,Mathf.Abs((col+.5f)*stepX-cx)-halfX);
                    float z=Mathf.Max(0,Mathf.Abs((row+.5f)*stepZ-cz)-halfZ);
                    int k=4*(row*columns+col)+1;
                    float coverage=TraceWeight(radius,Mathf.Sqrt(x*x+z*z));
                    pixels[k]=(byte)Mathf.Max(pixels[k],Mathf.RoundToInt(255*coverage));
                }
            }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for (int i=0;i<survey.CoverCount;i++) Understory(survey.Cover(bank,i),false);
                for (int i=0;i<survey.GroveCount;i++)
                    foreach (var body in survey.GroveBodies(bank,i)) Understory(body,true);
            }
            floor.Apply(true,true);
            stone.SetTexture("_BankFloor",floor);
            stone.SetVector("_BankArea",new Vector4(x0,z0,width*.001f,depth*.001f));
        }

        private const float CopseFalloff=1.72f;
        private static float TraceWeight(float radius,float distance) =>
            1-Smooth(radius-.65f,radius+CopseFalloff,distance);

        // Visual service ribbon in metres from the public road centre.
        // Inland roots and the shore share these dimensions. Reserved
        // bridge mouths, landings and actual clearance stay independent.
        private static readonly Vector4 ServiceWidths = new Vector4(2.73f,2.14f,55,106);
        private const float ServiceTaper=.51f;
        internal static float ServiceRoadHalfWidth(RidgeMap map,float x,float z)
        {
            var width=ServiceWidths;
            // A diagonal service leg crosses the gap without a square jog.
            float north=map.Estuary ? Smooth(0,map.BypassZ,z) : z<map.MiddleZ ? 0 : 1;
            return Mathf.Lerp(width.x,width.y,north)-ServiceTaper*Smooth(width.z,width.w,Mathf.Abs(x));
        }

        // Reuse the road texture's extent, pitch and lifetime. Red
        // describes the crop, green is the headland distance, blue is wear
        // (below 128 for a copse floor) and alpha blends out at the watershed.
        internal static Habitat BindParcels(RidgeMap map, byte[] roads, int width, int height, int south,
            Material stone, ref Texture2D? parcels, ref Texture2D? soil, List<UnityEngine.Object> owned)
        {
            stone.SetFloat("_Cultivated", map.Wilds ? 1 : 0);
            stone.SetFloat("_EstuarySoil",map.Estuary ? 1 : 0);
            stone.SetVector("_ServiceWidths",ServiceWidths);
            stone.SetFloat("_ServiceTaper",ServiceTaper);
            if (!map.Wilds) return default;
            // BindStreets already supplied an empty, public map in the
            // selected placement mode. Survey alone drops that mode.
            if (parcels == null)
            {
                parcels = new Texture2D(width,height,TextureFormat.RGBA32,true,true)
                {
                    name="Public field and service traces", wrapMode=TextureWrapMode.Clamp,
                    filterMode=FilterMode.Trilinear, anisoLevel=2
                };
                owned.Add(parcels);
            }
            else if (parcels.height != height) parcels.Reinitialize(width,height);

            const float pitch=.5f; // ValleyScene.RoadMask, two texels per metre
            stone.SetFloat("_ParcelDepth",height*pitch);
            var paint=parcels.GetPixelData<Color32>(0);
            var west = new FieldPlan(map,0);
            var east = new FieldPlan(map,1);
            var w = west.RowPlan;
            var e = east.RowPlan;
            stone.SetVector("_FieldCuts",new Vector4(w.x,w.y,e.x,e.y));
            stone.SetVector("_Drill",FieldPlan.Drill);
            stone.SetFloat("_PlantingPhase",FieldPlan.PlantingPhase);
            // Historical wear only. Both rollers and the parked ring have
            // the same ground preparation, whichever side arrives here.
            stone.SetVector("_WorksPlan",new Vector4(west.ServiceBias,east.ServiceBias,
                RidgeMap.RingDiameter*.0005f, RidgeCampusArt.RunningGear.Radius*
                    Mathf.Sin(2*Mathf.PI/RidgeCampusArt.RunningGear.Count)));
            float gateA=map.GateRadius(0)*.001f, gateB=map.GateRadius(1)*.001f;
            float toe=RidgeMap.OldNorth*.001f, top=RidgeMap.ShelfEntry*.001f;
            for (int j=0;j<height;j++)
            {
                float z=(j+.5f-south)*pitch, n=z+map.Station*.001f;
                float Dry(int side)
                {
                    var bank=map.RiverAt(side,z);
                    return Mathf.Lerp(RidgeMap.ThirdHalf*.001f,side*bank.Dry,bank.Blend);
                }
                float left=map.Estuary ? Dry(-1) : 0, right=map.Estuary ? Dry(1) : 0;
                for (int i=0;i<width;i++)
                {
                    int k=j*width+i;
                    float x=(i+.5f-width*.5f)*pitch, r=Mathf.Abs(x);
                    if (map.Estuary)
                    {
                        // Extend the continuous soil across the old gate
                        // rectangles. Meet the surveyed dry edge and fade
                        // only into the surrounding bank material.
                        float outer=Mathf.Min(map.LandMargin*.001f-r,Mathf.Min(
                            n-(RidgeLayout.SouthY-map.Bottom)*.001f,map.NorthEnd*.001f-n));
                        float rim=r-(x<0 ? left : right);
                        // Meet the undressed bank at the actual join. Move
                        // the start of the blend with the seeded drainage
                        // rather than revealing a rectangle at one offset.
                        if (outer<=0 || rim<=0) { paint[k]=new Color32(0,0,128,0); continue; }
                        float blend=1;
                        if (outer<17 || rim<8)
                        {
                            float wet=Mathf.Clamp01(Hollow(x<0 ? map.Dress(0) : map.Dress(1),x,z));
                            blend=Smooth(0,5+12*wet,outer)*Smooth(0,3+5*wet,rim);
                        }
                        (x<0 ? west : east).Sample(x,z,out byte seed,out float depth);
                        float verge=roads[k]*(8f/255)-ServiceRoadHalfWidth(map,x,z);
                        depth=Mathf.Min(depth,Mathf.Min(rim-3,verge));
                        paint[k]=new Color32(seed,(byte)(255*Mathf.Clamp01(depth*.20f)),128,(byte)(255*blend));
                        continue;
                    }
                    float low=Mathf.Min(Mathf.Min(map.LandMargin*.001f-r,r-map.NearEdge*.001f),
                        Mathf.Min(n-(RidgeLayout.SouthY-map.Bottom)*.001f,toe-n));
                    float high=Mathf.Min(Mathf.Min(map.FarEdge*.001f-r,r-map.NearEdge*.001f),
                        Mathf.Min(n-top,map.NorthEnd*.001f-n));
                    float pass=Mathf.Min(Mathf.Min(n-toe,top-n),RidgeMap.GateHalf*.001f-
                        Mathf.Min(Mathf.Abs(r-gateA),Mathf.Abs(r-gateB)));
                    float fade=Smooth(-5,3,Mathf.Max(low,Mathf.Max(pass,high)));
                    if (fade<=0) { paint[k]=default; continue; }
                    (x<0 ? west : east).Sample(x,z,out byte crop,out float d);
                    d=Mathf.Min(d,roads[k]*(8f/255)-1.65f);
                    paint[k]=new Color32(crop,(byte)(255*Mathf.Clamp01(d*.20f)),128,(byte)(255*fade));
                }
            }

            // Strokes stop at physical loading faces. The crop break around
            // cuttable woods is just leaf litter, even after the trees go.
            Vector2 Texel(int x,int y) => new Vector2(
                (x-RidgeLayout.OriginX)*.001f/pitch + width*.5f-.5f,
                (map.MainY-y)*.001f/pitch + south-.5f);
            void Trace(Vector2 a, Vector2 b, float radius, float strength, bool rut=false, bool landing=false)
            {
                float border=(radius+1.75f)/pitch;
                int x0=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.x,b.x)-border));
                int x1=Mathf.Min(width-1,Mathf.CeilToInt(Mathf.Max(a.x,b.x)+border));
                int z0=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.y,b.y)-border));
                int z1=Mathf.Min(height-1,Mathf.CeilToInt(Mathf.Max(a.y,b.y)+border));
                Vector2 axis=b-a;
                float scale=1/Mathf.Max(.0001f,axis.sqrMagnitude);
                for (int j=z0;j<=z1;j++)
                for (int i=x0;i<=x1;i++)
                {
                    Vector2 from=new Vector2(i,j)-a;
                    float d=(from-axis*Mathf.Clamp01(Vector2.Dot(from,axis)*scale)).magnitude*pitch;
                    float weight=TraceWeight(radius,d);
                    if (weight<=0) continue;
                    int k=j*width+i;
                    var p=paint[k];
                    // Continue the parcel surface round the end of the shelf.
                    // Keep the underlying meadow between the worn tracks.
                    if (landing)
                    {
                        p.a=(byte)Mathf.Max(p.a,Mathf.RoundToInt(255*Smooth(0,.73f,weight)));
                        p.b=(byte)Mathf.Max(128,p.b);
                    }
                    if (rut)
                    {
                        float tread=radius<1 ? d : Mathf.Abs(d-.72f);
                        weight*=.69f+.31f*(1-Smooth(.05f,.43f,tread));
                    }
                    int value=Mathf.RoundToInt(128+127*strength*weight);
                    p.b=(byte)(strength<0 ? Mathf.Min(p.b,value) : Mathf.Max(p.b,value));
                    paint[k]=p;
                }
            }
            void Track((int X,int Y) a,(int X,int Y) b,float radius=1.36f) =>
                Trace(Texel(a.X,a.Y),Texel(b.X,b.Y),radius,1,true);

            // CU-Y43/44 and FS-Y39. The prepared bank spans the entire
            // permitted interval, including the lane at either extreme.
            // Follow the closest service road already rasterised for this
            // survey. Never use a match's privately selected abutment.
            Vector2 Landing((int Min,int Max) band)
            {
                int middle=(band.Min+band.Max)/2;
                float lane=RidgeLayout.LaneHalfWidth*.001f;
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    int sign=bank==0 ? -1 : 1;
                    int x=RidgeLayout.OriginX+sign*RidgeMap.ApproachOffset;
                    Trace(Texel(x,band.Min),Texel(x,band.Max),lane,.42f,landing:true);
                    var stand=Texel(x,middle);
                    // Find the connection from the inland end of the approach.
                    // Looking from the water would select the tip of the next
                    // bridge instead of the road running behind its mouth.
                    var inland=Texel(RidgeLayout.OriginX+sign*map.NearEdge,middle);
                    int reach=Mathf.CeilToInt(map.NearEdge*.001f/pitch);
                    float best=reach*reach;
                    Vector2 join=stand;
                    for(int j=Mathf.Max(0,(int)stand.y-reach);j<=Mathf.Min(height-1,(int)stand.y+reach);j++)
                    for(int dx=0;dx<reach;dx++)
                    {
                        int i=(int)stand.x+sign*dx;
                        if ((uint)i>=width || roads[j*width+i]*(8f/255)>pitch) continue;
                        var target=new Vector2(i,j);
                        float score=(target-inland).sqrMagnitude;
                        if(score>=best) continue;
                        int tx=RidgeLayout.OriginX+Mathf.RoundToInt((i+.5f-width*.5f)*pitch*1000);
                        int ty=map.MainY-Mathf.RoundToInt((j+.5f-south)*pitch*1000);
                        if (!map.Visible(x,middle,tx,ty)) continue;
                        best=score;
                        join=target;
                    }
                    // Do not draw the long diagonals of an assigned berth
                    // across an entire free bank. Join the nearest road once.
                    if (map.FreeBanks)
                    {
                        if (join!=stand) Trace(join,stand,1.52f,.86f,rut:true,landing:true);
                        continue;
                    }
                    // A splayed turn enters the working strip from either end.
                    Vector2 turn=Vector2.Lerp(stand,join,.43f);
                    Trace(join,turn,1.52f,1,rut:true,landing:true);
                    Trace(turn,Texel(x,band.Min),1.32f,.94f,rut:true,landing:true);
                    Trace(turn,Texel(x,band.Max),1.32f,.94f,rut:true,landing:true);
                }
                return new Vector2((map.MainY-middle)*.001f,(band.Max-band.Min)*.0005f+lane);
            }
            Vector2 highBank, southBank, middleBank;
            if (map.FreeBanks)
            {
                // All three orders share the same neutral reaches. Bound the
                // lip by the dry ground and the wear by the available widths.
                // Neither endpoint nor slot identifies a selected crossing.
                Vector2 Shore((int Min,int Max) s) => new Vector2(
                    (map.MainY-(s.Min+s.Max)/2)*.001f, (s.Max-s.Min)*.0005f);
                highBank=Shore(map.BridgeShores[0]);
                southBank=middleBank=Shore(map.BridgeShores[1]);
                const int shoulder=RidgeMap.BridgeHalfWidth-RidgeLayout.LaneHalfWidth;
                foreach (var reach in map.BridgeRanges(2))
                    Landing((reach.Min-shoulder,reach.Max+shoulder));
            }
            else
            {
                highBank=Landing(map.BridgeBand(RidgeMap.NorthSite));
                southBank=Landing(map.BridgeBand(RidgeMap.SouthSite));
                middleBank=Landing(map.BridgeBand(2));
            }
            stone.SetVector("_HighBank",new Vector4(highBank.x,highBank.y,
                RidgeMap.ThirdHalf*.001f,RidgeLayout.Bank*.001f));
            stone.SetVector("_LowBanks",new Vector4(southBank.x,southBank.y,middleBank.x,middleBank.y));

            void Understory((int X,int Y,int Width,int Depth) g,bool grove)
            {
                float radius=Copse(g,grove,out int dx,out int dy);
                Trace(Texel(g.X-dx,g.Y-dy),Texel(g.X+dx,g.Y+dy),radius,-1);
            }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for (int i=0;i<map.CoverCount;i++) Understory(map.Cover(bank,i),false);
                for (int i=0;i<map.GroveCount;i++)
                    foreach (var body in map.GroveBodies(bank,i)) Understory(body,map.Coastal);
                if (map.FreePlacement) continue;
                // Prepare both faces for both factions, even if the workshop
                // never travels there. No active-campus information is read.
                for (int i=0;i<2;i++)
                {
                    var bay=map.Campus(bank,i);
                    var berth=new CampusReport { Radial=Mathf.Abs(bay.X-RidgeLayout.OriginX) };
                    Track(berth.Door(map,bank,true),berth.Ore(map,bank),1.84f);

                    // Let the inbound wheels cut the corner onto the public
                    // service street. Stay within the feeder and the apron.
                    int gate=map.GateRadius(i);
                    int sense=i==0 ? 1 : -1;
                    float bias=(bank==0 ? west : east).ServiceBias*sense;
                    int turn=Mathf.RoundToInt(RidgeMap.StreetWidth*(.58f+.19f*bias));
                    Vector2 Inlet(int r,int n)
                    {
                        var q=map.SurveyPoint(bank,r,n);
                        return Texel(q.X,q.Y);
                    }
                    var start=Inlet(gate,RidgeMap.Street-turn);
                    var corner=Inlet(gate,RidgeMap.Street);
                    var end=Inlet(gate+sense*turn,RidgeMap.Street);
                    var previous=start;
                    for(int part=1;part<=6;part++)
                    {
                        float t=part/6f;
                        var next=Vector2.Lerp(Vector2.Lerp(start,corner,t),Vector2.Lerp(corner,end,t),t);
                        Trace(previous,next,1.65f,.88f+.12f*bias,rut:true);
                        previous=next;
                    }
                }
                for (int i=0;i<RidgeMap.StartsPerBank;i++)
                {
                    int pad=RidgeLayout.Candidate(bank,i);
                    Track(map.ExitAt(pad,0),map.BuildAt(RidgeLayout.HomePost(pad)));
                    int node=RidgeLayout.HomeNode(pad);
                    for (int slot=0;slot<RidgeLayout.SlotCount;slot++)
                        Track(map.PickupAt(node,slot),map.DeliveryAt(pad,slot,false),.59f);
                }
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(bank,i);
                int radius=lot.Depth;
                Trace(Texel(lot.X-lot.Width+radius,lot.Y),Texel(lot.X+lot.Width-radius,lot.Y),radius*.001f+.5f,.32f);
                var door=map.WorkyardEntrance(bank,i);
                // CourtApron slopes to grade between the two drains. Carry
                // its wheel marks to the road and loose ballast to each wing.
                int front=lot.Y+(door.Y<lot.Y ? -radius : radius);
                int wing=lot.Width-radius/2;
                Trace(Texel(lot.X-wing,front),Texel(lot.X+wing,front),.85f,.50f);
                Track(door,(lot.X,lot.Y),1.72f);
                // A worn maintenance walk skirts the outside of the slab,
                // picking up its two side drains and continuing round the rear.
                int back=2*lot.Y-front;
                Vector2 Corner(int side,int y) => Texel(lot.X+side*lot.Width,y);
                for(int side=-1;side<=1;side+=2)
                {
                    Trace(Texel(lot.X+side*wing,front),Corner(side,front),.54f,.55f);
                    Trace(Corner(side,front),Corner(side,back),.42f,.72f,rut:true);
                }
                Trace(Corner(-1,back),Corner(1,back),.45f,.58f,rut:true);
            }
            for (int id=0;!map.FreePlacement && id<RidgeLayout.PadCount;id++)
            {
                var b=map.Pad(id);
                var p=Texel(b.X,b.Y);
                bool tower=RidgeLayout.Structure(id)==Hull.Tower;
                float radius=(tower ? RidgeLayout.TowerHalf : RidgeLayout.PadHalfX)*.001f;
                Trace(p,p,radius+1.55f,.78f);
                if (!tower) Track(b,map.ExitAt(id,0));
            }
            for (int id=0;id<map.SiteTotal;id++)
            {
                if (map.CoastNode(id)) continue;
                var node=map.Site(id);
                Trace(Texel(node.X-RidgeLayout.PadHalfX,node.Y),Texel(node.X+RidgeLayout.PadHalfX,node.Y),
                    RidgeLayout.NodeHalfZ*.001f+.84f,.77f);
                var load=map.PickupAt(id,RidgeLayout.SlotCount/2);
                Track(load,(node.X,node.Y));
                if (map.FreePlacement && map.WorldScale && node.Type == 0)
                {
                    // The public aprons have several worn haulier lanes. Paint
                    // every candidate equally, including deserted starts.
                    // Only the stockyard and its loading face inform the wear.
                    var face = Texel(load.X,load.Y);
                    var along = (face - Texel(node.X,node.Y)).normalized;
                    var first = map.PickupAt(id,0);
                    var last = map.PickupAt(id,RidgeLayout.SlotCount-1);
                    var left = Texel(first.X,first.Y);
                    var right = Texel(last.X,last.Y);
                    float run = (right-left).magnitude * .69f;
                    Trace(left+along*run*.39f,right+along*run*.39f,run*pitch*.47f,.48f);
                    for (int lane=0;lane<RidgeLayout.SlotCount;lane++)
                    {
                        var stand = map.PickupAt(id,lane);
                        var start = Texel(stand.X,stand.Y);
                        var end = start+along*run*(.91f+.07f*((lane+id)%3));
                        Trace(start-along*(.52f/pitch),end,.42f,.99f,rut:true);
                    }
                }
                if (map.FreePlacement || node.Type==0 || id>=RidgeLayout.SiteCount) continue;
                int pad=node.Type<=2 ? node.Seat*3+1 : RidgeLayout.Yard(node.Seat);
                Track(load,map.DeliveryAt(pad,RidgeLayout.SlotCount/2,true));
            }
            // Drainage varies over metres. One sample for each four road
            // texels in each direction, including the fractional last row.
            // Both grids span the same physical rectangle at every mip.
            int columns=(width+3)/4, rows=(height+3)/4;
            if (soil==null)
            {
                soil=new Texture2D(columns,rows,TextureFormat.RGBA32,true,true)
                {
                    name="Public soil and root cover", wrapMode=TextureWrapMode.Clamp,
                    filterMode=FilterMode.Trilinear, anisoLevel=2
                };
                owned.Add(soil);
            }
            else if (soil.width!=columns || soil.height!=rows) soil.Reinitialize(columns,rows);
            var profile=soil.GetPixelData<Color32>(0);
            for (int j=0;j<rows;j++)
            {
                float v=(j+.5f)*height/rows, z=(v-south)*pitch;
                int line=(int)v*width;
                for (int i=0;i<columns;i++)
                {
                    float u=(i+.5f)*width/columns, x=(u-width*.5f)*pitch;
                    int k=line+(int)u;
                    profile[j*columns+i]=(x<0 ? west : east).Soil(x,z,roads[k]*(8f/255),paint[k]);
                }
            }
            parcels.Apply(true,false);
            soil.Apply(true,false);
            stone.SetTexture("_Parcels",parcels);
            stone.SetTexture("_Habitat",soil);
            return new Habitat(soil,width,height,south,pitch);
        }
    }
}
