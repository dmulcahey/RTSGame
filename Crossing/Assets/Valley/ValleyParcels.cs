#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        public const float ParcelPitch=.5f;
        internal const int ParcelStep=(int)(1000*ParcelPitch);

        // The tidal apron extends the survey beyond the two ground textures.
        internal static int SurveyRows(int parcelRows) => parcelRows+RidgeCoast.Reach/ParcelStep;

        // Use the same keyed, local draws for fields and their tree cohorts.
        internal static uint PlantMix(uint key, int index)
        {
            unchecked
            {
                uint h = key + (uint)index*0x9e3779b9u;
                h = (h^(h>>16))*0x7feb352du;
                h = (h^(h>>15))*0x846ca68bu;
                return h^(h>>16);
            }
        }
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

            public float Growth(int climate,float x,float z) => Profile(climate,x,z).a;

            public Color Profile(int climate,float x,float z)
            {
                if (soil!=null)
                {
                    float u=(x+extent.z)/extent.x, v=(z+extent.w)/extent.y;
                    if (u>0 && u<1 && v>0 && v<1) return soil.GetPixelBilinear(u,v);
                }
                float wet=Hollow(climate,x,z);
                return new Color(wet,wet,1-wet,wet);
            }
        }

        // One plan per public bank. Field colour and planting share
        // local metres with the terrain. Nothing here reads a
        // faction, occupied pad, observer, chosen crossing or clearance state.
        private readonly struct FieldPlan
        {
            // Above the wet margin and below the onset of drilled rows,
            // in metres of nominal material fade in ValleySurface.
            private const float GrassRim = 1.1f;
            private readonly int climate;
            private readonly Habitat habitat;
            public Color Profile(Vector2 p) => habitat.Profile(climate,p.x,p.y);
            private readonly RidgeMap survey;
            private readonly uint district;
            private readonly bool longFields;
            private readonly float skew, phase;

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
            public FieldPlan(RidgeMap map, int bank, Habitat habitat=default)
            {
                this.habitat=habitat;
                climate = map.Dress(bank);
                survey = map;
                // Alternate long riverside holdings with shorter cross-slope
                // fields. Even equal dressing rolls give different banks.
                longFields = ((map.Dress(0)^map.Dress(1))&1) == bank;
                district = PlantMix(unchecked((uint)climate),bank+1);
                skew = ((district >> 8)&31)*.018f-.28f;
                phase = (district >> 16)&255;
            }

            // Signed distance to the same flood ribbon and swales for
            // both the sharp property cuts and the much broader soil beds.
            private float Drainage(float x,float z,out float bend,out float hollow,out float rise,
                out float eroded,out float catchment,out Vector2 grade)
            {
                bend = Mathf.PerlinNoise(19+phase+x*.012f,55+z*.011f)-.5f;
                hollow = Hollow(climate,x,z)-.5f;
                rise = survey.Terrace(x,z)-RidgeMap.ShelfRise*.001f;
                return Bench(x,z,bend,hollow,rise,out eroded,out catchment,out grade);
            }

            // In the estuary the limits of a worked bench follow the relief.
            // A six-metre reach spans three survey cells. Opposing slopes
            // measure grade and their mean distinguishes a spur from a bowl
            // at the same height. Work in metres, before any viewer's roads,
            // holdings or live canopy can affect the public substrate.
            private float Bench(float x,float z,float bend,float hollow,float rise,
                out float eroded,out float catchment,out Vector2 grade)
            {
                const float span=3*RidgeMap.ReliefPitch*.001f;
                float left=survey.Terrace(x-span,z),right=survey.Terrace(x+span,z);
                float near=survey.Terrace(x,z-span),far=survey.Terrace(x,z+span);
                float level=rise+RidgeMap.ShelfRise*.001f;
                float dx=(right-left)/(2*span), dz=(far-near)/(2*span);
                grade=new Vector2(dx,dz);
                float slope=grade.magnitude;
                // A high shoulder sheds water and a depression retains it.
                // Let a low roll keep its soil. A six metre sample must not
                // turn each slight inflection into bare stone and marsh.
                float bowl=(left+right+near+far-4*level)/(4*span);
                float fold=ReliefResponse(bowl,.078f);
                float run=SlopeRunoff(slope,fold,out eroded);
                float flood=1-Smooth(.3f,3.3f,level-.8f*bend);
                catchment=Mathf.Clamp01(.35f+.26f*fold+.41f*flood+.23f*hollow+.27f*bend-.24f*run);
                // Work only drained, gently sloping pockets above the wash.
                // One continuous contour replaces the cadastral grid. A
                // negative margin puts both planted stalks and rows outside.
                float usable=3.4f+18*bend-8*hollow-8*catchment;
                return Mathf.Min(usable,Mathf.Min(7-88*slope,4*(level-.45f)));
            }

            // Signed topographic position in slope units. A planar incline
            // has no convergence, even when its runoff is fast.
            internal static float ReliefResponse(float grade,float shoulder)
                => grade/Mathf.Sqrt(grade*grade+shoulder*shoulder);

            public Color32 Soil(float x,float z,Color32 plot)
            {
                Drainage(x,z,out float bend,out float hollow,out float rise,
                    out float eroded,out float basin,out var grade);
                float cover=plot.a*(1f/255);
                float humus=cover*Mathf.Max(0,1-plot.b*(2f/255));
                float rut=cover*Mathf.Max(0,plot.b*(2f/255)-1);
                // Follow the local contour across the slope and a longer
                // profile through the toe. These replace the second axial
                // stencil, with the same four public survey reads at bake.
                // Flat benches have no aspect. A broad meander there avoids
                // choosing a different drainage axis on each side of a crest.
                const float span=10*RidgeMap.ReliefPitch*.001f;
                float level=rise+RidgeMap.ShelfRise*.001f;
                float slope=grade.magnitude;
                var axis=slope>.0001f ? grade/slope : Vector2.right;
                float acrossX=axis.y*span, acrossZ=-axis.x*span;
                float trench=(survey.Terrace(x+acrossX,z+acrossZ)+survey.Terrace(x-acrossX,z-acrossZ)
                    -2*level)/ (2*span);
                const float reach=1.72f*span;
                float alongX=axis.x*reach, alongZ=axis.y*reach;
                float foot=(survey.Terrace(x+alongX,z+alongZ)+survey.Terrace(x-alongX,z-alongZ)
                    -2*level)/(2*reach);
                float toe=ReliefResponse(.64f*trench+.36f*foot,.089f)*Smooth(.004f,.062f,slope);
                float flush=Hollow(climate,.30f*x+11*bend+17,.27f*z-7*bend-7)-.5f;
                float pool=Mathf.Clamp01(basin+.37f*toe+.42f*flush);
                float outcrop=Mathf.Clamp01(.15f+.63f*eroded-.27f*toe-.13f*pool
                    -.21f*humus+.09f*Smooth(3,22,rise)-.16f*hollow+.13f*bend-.33f*flush);
                // A broad spur drains quickly without losing its entire
                // root mat. Use the metre-scale slope to expose the cuts,
                // not the long convex profile that sheds the rain. Fines
                // collect in irregular ribbons across the dry interfluves.
                float lee=Smooth(-.32f,.26f,.74f*hollow+.65f*flush+.26f*bend+.18f*toe+.31f*humus);
                float breakage=Smooth(.13f,.44f,slope+.13f*eroded+.09f*outcrop-.16f*lee);
                float turf=Smooth(1.25f,5.7f,level-RidgeCoast.Water*.001f)*(1-breakage)*
                    (1-Smooth(.30f,.66f,pool))*(.39f+.61f*lee);
                // The ground, blade fields and rosettes share one public
                // profile. Break the damp fill of high open benches into
                // folds of retained fines and short runs of old straw.
                // Keep the actual rut, duff, bank and steep cut.
                float pasture=turf*cover*(1-Smooth(.02f,.31f,humus+rut));
                if (pasture>0)
                {
                    int u=RidgeLayout.OriginX+Mathf.RoundToInt(x*1000);
                    int v=survey.MainY-Mathf.RoundToInt(z*1000);
                    pasture*=MeadowSky(survey.MeadowLight(u,v)*.001f,
                        survey.WoodlandDensity(u,v)*.001f,level-RidgeCoast.Water*.001f);
                    if (pasture>0)
                    {
                        float fold=MeadowFold(climate,x,z,hollow);
                        float fines=Smooth(.30f,.70f,fold+.21f*toe+.28f*flush-.17f*eroded);
                        turf=Mathf.Lerp(turf,Mathf.Lerp(.06f,1,fines),pasture);
                    }
                }
                pool+=turf*Mathf.Max(0,.56f+.11f*lee-pool);
                outcrop*=1-.79f*turf;
                float water=Mathf.Clamp01(.34f+.56f*pool+.28f*hollow+.19f*humus-.18f*outcrop+.11f*turf);
                float growth=Mathf.Clamp01(.25f+.90f*water+.18f*humus-.33f*outcrop+.27f*flush)
                    *(1-.56f*rut);
                return new Color(water,pool,outcrop,growth);
            }

            // Share the exact surveyed height used by the drainage model
            // with the ground alpha. Dry shelves can cross the old axis.
            public float BenchSample(float x,float z,out byte crop,out float cultivated,out float aboveWater)
            {
                float dry=Drainage(x,z,out float bend,out float hollow,out float rise,out _,out _,out _);
                aboveWater=rise+(RidgeMap.ShelfRise-RidgeCoast.Water)*.001f;
                // Keep a single local drill direction through each
                // bank's broken holdings. No crop or phase discontinuity
                // can cut a line through grass or a grove.
                int maturity=46+(int)((district>>8)%54);
                crop=(byte)(longFields ? 127-maturity : 128+maturity);
                // Drainage permits cultivation. Only the longer dry
                // stretches carry grain. Avoid drilling every level
                // yard and allow meadow to cross a disused headland.
                float tended=Smooth(.03f,.20f,bend-.64f*hollow);
                cultivated=Mathf.Clamp(dry,0,Mathf.Lerp(GrassRim,5,tended));
                return Mathf.Abs(dry);
            }
        }

        // Shared by the public soil bake and the low, passable planting.
        // Both sample the same metre-space sweep along the valley folds.
        // Humid, low shelves and the forest keep their own communities.
        private static float MeadowSky(float sun,float cover,float height) =>
            Smooth(.18f,.68f,sun)*(1-Smooth(.14f,.52f,cover))*Smooth(3.1f,7.4f,height);

        private static float MeadowFold(int climate,float x,float z,float bend) =>
            Hollow(climate,.79f*x+.64f*z+7*bend,2.31f*z-1.46f*x-11*bend);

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

        // HighlandStand and the two ground textures use the same public stems.
        // Deposit a soft skirt under each crown, swept downslope with a small
        // keyed drift on level ground. The root stays put. Overlapping skirts
        // join into a bed without counting how many trees remain standing.
        // Work in metres at both pitches and touch only the footprint. No
        // resident stem list, visibility query or change to the terrain.
        private static void HighlandLitter(RidgeMap survey,Texture2D target,
            float x0,float z0,float stepX,float stepZ,int[]? bankGrade=null)
        {
            int width=target.width, height=target.height;
            var texels=target.GetPixelData<byte>(0);
            foreach (var (x,y,radius,seed) in survey.HighlandForest())
            {
                float cx=(x-RidgeLayout.OriginX)*.001f-x0, cz=(survey.MainY-y)*.001f-z0;
                float crown=radius*.001f, reach=crown+CopseFalloff;
                int left=Mathf.Max(0,Mathf.FloorToInt((cx-reach)/stepX));
                int right=Mathf.Min(width,Mathf.CeilToInt((cx+reach)/stepX));
                int start=Mathf.Max(0,Mathf.FloorToInt((cz-reach)/stepZ));
                int end=Mathf.Min(height,Mathf.CeilToInt((cz+reach)/stepZ));
                if (left>=right || start>=end) continue;

                var up=StandUp(survey,x,y,radius/2);
                uint draw=PlantMix((uint)seed,0);
                float angle=(draw&65535)*(2*Mathf.PI/65536);
                var fall=new Vector2(up.x+.14f*Mathf.Cos(angle),up.z+.14f*Mathf.Sin(angle)).normalized;
                float curl=((draw>>16)/65535f-.5f)*1.2f/reach;
                float bed=.62f+.36f*survey.WoodlandDensity(x,y)*.001f;
                // On the downslope side the dripline forks around a
                // scoured collar. Leaves collect between the buttresses
                // and below them, leaving streaks of bare loam above.
                // The blade and terrain shaders see the same bed at both
                // pitches. Neither reads private occupancy or live cuts.
                float core=.38f*crown;
                float grade=Smooth(.001f,.14f,1-up.y);
                float arm=.39f+.31f*((draw>>16)/65535f);
                float scour=.71f+.29f*grade;
                for (int row=start;row<end;row++)
                for (int col=left;col<right;col++)
                {
                    int index=row*width+col, k=4*index;
                    // Dry receiving ground only. Preserve prepared tracks
                    // and aprons on the positive side of the wear channel.
                    if (bankGrade!=null ? bankGrade[index]<=RidgeCoast.Water :
                        texels[k+3]==0 || texels[k+2]>128) continue;
                    float dx=(col+.5f)*stepX-cx, dz=(row+.5f)*stepZ-cz;
                    float d2=dx*dx+dz*dz;
                    if (d2>=reach*reach) continue;
                    float run=dx*fall.x+dz*fall.y, uphill=Mathf.Min(0,run);
                    float side=dz*fall.x-dx*fall.y+curl*run*run;
                    float distance=Mathf.Sqrt(d2+.94f*side*side+1.46f*uphill*uphill);
                    float skirt=1-Smooth(core,reach,distance);
                    float weight=skirt*Mathf.Lerp(1,bed,Smooth(core,crown,distance));
                    // Use the same bounded footprint. The two arms spread
                    // across the contour on low benches and narrow on
                    // exposed faces. Taper fully before the next cell.
                    float foot=Mathf.Max(0,run);
                    float fork=side<0 ? arm : 1.23f-arm;
                    float offset=Mathf.Abs(side)-foot*(1-.49f*grade)*fork;
                    float vein=1-Smooth(.08f*reach,.46f*reach,Mathf.Abs(offset));
                    float apron=Smooth(0,.36f*reach,foot)*(1-Smooth(.36f*reach,reach,Mathf.Sqrt(d2)));
                    weight=Mathf.Max(weight*(1-.21f*scour*apron*(1-vein)),apron*vein*bed);
                    if (bankGrade!=null)
                        texels[k+1]=(byte)Mathf.Max(texels[k+1],Mathf.RoundToInt(255*weight));
                    else
                        texels[k+2]=(byte)Mathf.Min(texels[k+2],Mathf.RoundToInt(128*(1-weight)));
                }
            }
        }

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
            var coast=survey.Coast;

            // The estuary wraps the public bank material down both flanks.
            // Starting at ShelfTop dropped their moisture, fines and roots.
            // Keep one rectangle and its existing two-metre sampling pitch.
            int south=coast.Bottom;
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
            HighlandLitter(survey,floor,x0,z0,stepX,stepZ,grade);
            floor.Apply(true,true);
            stone.SetTexture("_BankFloor",floor);
            stone.SetVector("_BankArea",new Vector4(x0,z0,width*.001f,depth*.001f));
        }

        private const float CopseFalloff=1.72f;
        // A bridge permit is not a paved bank. Only the physical channel
        // below the drainage join has continuous prepared bearing strips.
        internal static (int Min,int Max) PreparedShore(RidgeMap map,(int Min,int Max) band) =>
            (Mathf.Max(band.Min,map.MainY-RidgeMap.DrainageStart),band.Max);

        private static float TraceWeight(float radius,float distance) =>
            1-Smooth(radius-.65f,radius+CopseFalloff,distance);

        // Public terrain textures share an origin and lifetime. Red
        // describes the crop, green is the headland distance, blue is wear
        // (below 128 for a copse floor) and alpha blends out at the watershed.
        internal static Habitat BindParcels(RidgeMap map, int width, int height, int south,
            Material stone, ref Texture2D? parcels, ref Texture2D? soil, List<UnityEngine.Object> owned)
        {
            stone.SetFloat("_Cultivated",1);
            var rockFrame=map.Geology;
            stone.SetVector("_BedrockFrame",new Vector4(rockFrame.East,rockFrame.North,
                rockFrame.Along,rockFrame.Across));
            // BindDistrict already supplied an empty, public map in the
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
            else if (parcels.width != width || parcels.height != height) parcels.Reinitialize(width,height);

            const float pitch=ParcelPitch;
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
            for (int j=0;j<height;j++)
            {
                float z=(j+.5f-south)*pitch, n=z+map.Station*.001f;
                float Dry(int side)
                {
                    var bank=map.RiverAt(side,z);
                    return Mathf.Lerp(RidgeMap.ThirdHalf*.001f,side*bank.Dry,bank.Blend);
                }
                bool drainage=map.SurveyedDrainage(map.MainY-Mathf.RoundToInt(z*1000));
                float left=!drainage ? Dry(-1) : 0;
                float right=!drainage ? Dry(1) : 0;
                for (int i=0;i<width;i++)
                {
                    int k=j*width+i;
                    float x=(i+.5f-width*.5f)*pitch, r=Mathf.Abs(x);
                    // Extend the continuous soil across the old gate
                    // rectangles. Meet the surveyed dry edge and fade
                    // only into the surrounding bank material.
                    float outer=Mathf.Min(map.LandMargin*.001f-r,Mathf.Min(
                        n-(RidgeLayout.SouthY-map.Bottom)*.001f,map.NorthEnd*.001f-n));
                    if (outer<=0) { paint[k]=new Color32(0,0,128,0); continue; }
                    (x<0 ? west : east).BenchSample(x,z,out byte seed,out float depth,out float lift);
                    // Fade through the first two vertical metres of a
                    // surveyed shore. One column may have several banks.
                    float rim=drainage ? 4*lift : r-(x<0 ? left : right);
                    // Meet the undressed bank at the actual join. Move
                    // the start of the blend with the seeded drainage
                    // rather than revealing a rectangle at one offset.
                    if (rim<=0) { paint[k]=new Color32(0,0,128,0); continue; }
                    float blend=1;
                    if (outer<17 || rim<8)
                    {
                        float wet=Mathf.Clamp01(Hollow(x<0 ? map.Dress(0) : map.Dress(1),x,z));
                        blend=Smooth(0,5+12*wet,outer)*Smooth(0,3+5*wet,rim);
                    }
                    depth=Mathf.Min(depth,rim-3);
                    paint[k]=new Color32(seed,(byte)(255*Mathf.Clamp01(depth*.20f)),128,(byte)(255*blend));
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

            // Before laying down any road, continue the humus bed of
            // the extraction margins beneath their broken tree line.
            foreach(var (x,y,_,heart,_,run,scree) in SeamBeds(map))
            {
                var p=Texel(x,y);
                float radius=.83f+1.74f*heart;
                float humus=-(.53f+.42f*heart)*(1-.43f*scree);
                Trace(p,p,radius,humus);
                // Rooted runs and soil end at the same surveyed shoulder.
                // On a bare mineral rib let the substrate show through.
                if(run.sqrMagnitude>0)
                    Trace(p,p+run/pitch,radius*(.93f-.35f*scree),humus*(.88f-.45f*scree));
            }

            // CU-Y43/44 and FS-Y39. The prepared bank spans the entire
            // permitted interval, including the lane at either extreme.
            Vector2 Landing((int Min,int Max) band)
            {
                int middle=(band.Min+band.Max)/2;
                float lane=RidgeLayout.LaneHalfWidth*.001f;
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    int sign=bank==0 ? -1 : 1;
                    int x=RidgeLayout.OriginX+sign*RidgeMap.ApproachOffset;
                    Trace(Texel(x,band.Min),Texel(x,band.Max),lane,.42f,landing:true);
                    if (map.FreePlacement) continue;
                    var stand=Texel(x,middle);
                    Trace(stand,stand,1.52f,1,rut:true,landing:true);
                    Trace(stand,Texel(x,band.Min),1.32f,.94f,rut:true,landing:true);
                    Trace(stand,Texel(x,band.Max),1.32f,.94f,rut:true,landing:true);
                }
                return new Vector2((map.MainY-middle)*.001f,(band.Max-band.Min)*.0005f+lane);
            }
            foreach(var road in map.CrossingApproaches)
                Trace(Texel(road.X,road.Y),Texel(road.TX,road.TY),
                    road.HalfWidth*.001f,1,rut:true,landing:true);
            // The distant seats have their own positions, grade and width.
            // Stop at the bearing rather than painting a track across water.
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var pier=map.BridgeAnchor(RidgeMap.Upstream,bank);
                var stand=map.Approach(RidgeMap.Upstream,bank);
                Trace(Texel(pier.X,pier.Y),Texel(stand.X,stand.Y),
                    map.UpstreamDeck.HalfWidth*.001f,1,rut:true,landing:true);
            }
            Vector2 highBank, southBank, middleBank;
            if (map.FreePlacement)
            {
                // All three orders share the same neutral reaches. Bound the
                // lip by the dry ground and the wear by the available widths.
                // Neither endpoint nor slot identifies a selected crossing.
                Vector2 Shore((int Min,int Max) s) => new Vector2(
                    (map.MainY-(s.Min+s.Max)/2)*.001f, (s.Max-s.Min)*.0005f);
                southBank=middleBank=highBank=Shore(PreparedShore(map,map.BridgeShores[0]));
                const int shoulder=RidgeMap.BridgeHalfWidth-RidgeLayout.LaneHalfWidth;
                foreach (var reach in map.BridgeRanges(2))
                {
                    var band=PreparedShore(map,(reach.Min-shoulder,reach.Max+shoulder));
                    if(band.Max>=band.Min) Landing(band);
                }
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
                    foreach (var body in map.GroveBodies(bank,i)) Understory(body,true);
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
                for (int i=0;i<map.SurveyBasins;i++)
                {
                    int pad=RidgeLayout.Candidate(bank,i);
                    Track(map.ExitAt(pad,0),map.BuildAt(RidgeLayout.HomePost(pad)));
                    int node=RidgeLayout.HomeNode(pad);
                    for (int slot=0;slot<RidgeLayout.SlotCount;slot++)
                        Track(map.PickupAt(node,slot),map.DeliveryAt(pad,slot,map.NorthFace(pad,node)),.59f);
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
            for (int id=0;!map.FreePlacement && id<map.ActivePads;id++)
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
                if (map.FreePlacement && node.Type == 0)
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
                    // The outer stands collect loose aggregate where the
                    // hauliers swing out. Keep this on the public loading
                    // face. No projected link to a possible headquarters.
                    var axle=(right-left).normalized;
                    float depth=run*pitch;
                    Trace(left+along*run*.39f,right+along*run*.39f,depth*.47f,.48f);
                    foreach(int side in new[]{-1,1})
                    {
                        var toe=side<0 ? left : right;
                        var bend=(.28f+.31f*(PlantMix((uint)id,side)&255)/255f)*run;
                        var elbow=toe+along*bend+axle*(side*run*.31f);
                        Trace(toe,elbow,depth*.23f,.73f);
                        Trace(elbow,elbow+along*(run-bend),depth*.19f,.86f,rut:true);
                    }
                    for (int lane=0;lane<RidgeLayout.SlotCount;lane++)
                    {
                        var stand = map.PickupAt(id,lane);
                        var start = Texel(stand.X,stand.Y);
                        var end = start+along*run*(.91f+.07f*((lane+id)%3));
                        Trace(start-along*(.52f/pitch),end,.42f,.99f,rut:true);
                    }
                }
                if (map.FreePlacement || node.Type==0 || id>=map.FoundingSites) continue;
                int pad=node.Type<=2 ? node.Seat*3+1 : RidgeLayout.Yard(node.Seat);
                Track(load,map.DeliveryAt(pad,RidgeLayout.SlotCount/2,true));
            }
            // Let FieldPlan.Soil retain moisture and build humus under the
            // same crowns before the low planting samples its habitat.
            HighlandLitter(map.Survey,parcels,-width*.5f*pitch,-south*pitch,pitch,pitch);
            // Drainage varies over metres. One sample for each four field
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
                    // Bank climates used to meet under an unbroken course.
                    // Ease them through each other on the exposed divide.
                    const float join=RidgeMap.ReliefShoe*.001f;
                    profile[j*columns+i]=Mathf.Abs(x)<join && map.SurveyedDrainage(map.MainY-Mathf.RoundToInt(z*1000))
                        ? Color32.Lerp(west.Soil(x,z,paint[k]),east.Soil(x,z,paint[k]),Smooth(-join,join,x))
                        : (x<0 ? west : east).Soil(x,z,paint[k]);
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
