#nullable enable
using UnityEngine;

namespace Crossing
{
    // CU-W01 promenade trees and CW-W01 orchard. Each crown grows from a
    // single branch end, leaving daylight between the arms of the tree.
    internal static class RidgeGrove
    {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // Offscreen placement study only. Set before building the survey's
        // plants and restore after that scene. No effect on site admission.
        private static float succession;
        internal static float CrownSuccession
        {
            get=>succession;
            set
            {
                if (!(value>=-1 && value<=1))
                    throw new System.ArgumentOutOfRangeException(nameof(value));
                succession=value;
            }
        }
#else
        private const float CrownSuccession=0;
#endif

        // The conifer masters are unit-height. PlantFactor applies the
        // catalogue override, so convert the requested metres to authoring
        // space against the default mesh once, before that final scale.
        private static Vector3 ConiferSize(string key,float width,float height,float taper)
        {
            var tree=ValleyTerrain.PlantEnvelope(key);
            return new Vector3(width/tree.Shape.size.x,height/tree.Rise,width*taper/tree.Shape.size.z);
        }

        // A common species transition across the highlands and the
        // older stands. On this coast most plantable land is below 12 m.
        // Windward spurs favour spires, sheltered wet pockets spreading
        // limbs. A second, finer field breaks up the foot of each belt.
        private static float FirLine(Vector3 foot,int climate,float wet,float exposure)
        {
            float fold=Mathf.PerlinNoise(81+climate%179+.016f*foot.x+.008f*foot.z,
                31+climate%241-.013f*foot.x+.021f*foot.z);
            float pocket=Mathf.PerlinNoise(37+.043f*foot.x-.021f*foot.z,
                29+climate%127+.016f*foot.x+.057f*foot.z);
            float ridge=Mathf.SmoothStep(0,1,Mathf.InverseLerp(5,18,foot.y+12*(fold-.5f)));
            return Mathf.Clamp01(.38f+.44f*ridge+.23f*exposure-.35f*wet+
                .97f*(fold-.5f)+.41f*(pocket-.5f));
        }

        // Seat the downhill edge of a root flare, instead of balancing
        // a large bole on a single grade sample. Never chase the drop
        // beyond a ledge. The trunk and its canopy receive one pose.
        private static Vector3 SeatTree(RidgeMap map,int x,int y,Vector3 foot,float diameter,
            float flareMmPerMetre=RidgeMap.FlareMmPerMetre)
        {
            int r=Mathf.Clamp(Mathf.RoundToInt(flareMmPerMetre*diameter),RidgeMap.MinFlare,RidgeMap.MaxFlare);
            int low=Mathf.Min(Mathf.Min(map.Grade(x-r,y),map.Grade(x+r,y)),
                Mathf.Min(map.Grade(x,y-r),map.Grade(x,y+r)));
            foot.y-=.001f*Mathf.Clamp(map.Grade(x,y)-low,0,.78f*r);
            return foot;
        }

        private static float ForestFlush(int climate,Vector3 foot) =>
            Mathf.PerlinNoise(63+climate%191+.083f*foot.x+.031f*foot.z,
                78+.097f*foot.z-.034f*foot.x);

        private static float Ramp(float low,float high,float value) =>
            Mathf.SmoothStep(0,1,Mathf.InverseLerp(low,high,value));

        private static float BlossomLight(float canopy,float light) =>
            Ramp(.17f,.62f,light)*(1-Ramp(.22f,.71f,canopy));

        internal static bool FlowerBed(RidgeMap map,int x,int y) =>
            BlossomLight(map.WoodlandDensity(x,y)*.001f,map.MeadowLight(x,y)*.001f)>.26f;

        // A shared understory continues across the last surveyed root.
        // Read the actual public canopy and meadow light at the seat,
        // including the shadow of the wood over otherwise fertile soil.
        // The wet rim is a measured height above water, in metres.
        internal static (float Bracken,float Blossom,float Rush) Understory(
            float canopy,float light,float moisture,float exposure,float pocket,float freeboard)
        {
            float shade=Ramp(.17f,.91f,canopy+.21f*(1-light));
            float seep=(1-Ramp(.21f,.86f+.34f*pocket,freeboard))*
                Ramp(.18f,.69f,.57f*moisture+.57f*pocket-.38f*exposure);
            float duff=Ramp(.24f,.78f,.58f*shade+.39f*moisture+.39f*pocket-
                .24f*exposure-.18f*light);
            float opening=BlossomLight(canopy,light);
            return (duff*(1-.81f*seep),opening*(1-seep),seep*(1-.56f*shade));
        }

        // Underground runners share a moist pocket across nearby stems.
        // The open side carries small unfurling plants, with mature crowns
        // in knots on the sheltered side. Measure the final native outline
        // in metres after site selection, never grow beyond its support.
        internal static Vector3 FernCrown(RidgeMap map,Vector3 foot,Bounds shape,
            Vector3 support,float moisture)
        {
            int climate=map.Dress(foot.x<0 ? 0 : 1);
            float flush=ForestFlush(climate,foot);
            float hollow=Mathf.PerlinNoise(41+climate%83+.44f*foot.x+.26f*foot.z+1.7f*flush,
                19+.37f*foot.z-.29f*foot.x);
            float patch=Ramp(.33f,.71f,.36f*hollow+.64f*flush+.43f*(Mathf.Clamp01(moisture)-.47f));
            int seed=unchecked(climate^Mathf.RoundToInt(1000*foot.x)*73856093^
                Mathf.RoundToInt(1000*foot.z)*19349663);
            float age=Mathf.Clamp01(.08f+.81f*patch+.44f*(RootDraw(seed,1)-.49f));
            float arch=RootDraw(seed,2);
            // A damp swale carries overlapping ranks of mature fronds;
            // a thin carpet of new runners stops short of the same width.
            // The bed has already been fitted to the sill and slope.
            float bank=Ramp(.32f,.81f,.52f*patch+.62f*moisture);
            // A mature rosette occupies the heart of the colony. Young
            // runners share the same damp band without all trying to
            // grow through the canopy at once. Fill the short axis first.
            float head=Ramp(.37f,.81f,.49f*age+.61f*RootDraw(seed,3)+.19f*(hollow-.5f));
            float breadth=.45f+1.04f*age+.14f*arch+bank*head*(.33f+.49f*age);
            // Lift the whole leading rank above the low runners. Nearby
            // crowns share a broad rootstock but keep different apices.
            float flushFront=Ramp(.31f,.86f,.62f*moisture+.34f*patch+.27f*flush-.14f);
            float spread=Mathf.Max(breadth,flushFront*(1.34f+.63f*arch+.27f*head));
            float width=Mathf.Min(support.x,spread/shape.size.x);
            float depth=Mathf.Min(support.z,width*(.54f+.18f*patch+.15f*arch+
                Mathf.Max(bank,flushFront)*(.32f-.20f*head)));
            float height=Mathf.Min(.27f+.57f*age+.19f*(1-arch)+bank*head*(.16f+.24f*age),.79f*width*shape.size.x);
            height=Mathf.Max(height,Mathf.Min(.72f*width*shape.size.x,flushFront*(.55f+.51f*head+.17f*age)));
            return new Vector3(width,Mathf.Min(support.y,height/shape.size.y),depth);
        }

        // Sweep the long axis across the light without inflating the
        // plant envelope. Trade depth and height for width. The width
        // times depth and width times height products stay unchanged.
        private static void Sweep(ref float width,ref float height,ref float taper,float factor)
        {
            width*=factor;
            height/=factor;
            taper/=factor*factor;
        }

        private static bool PublicSeedbed(RidgeMap map,int x,int y,out int grade,out Vector3 up)
        {
            up=default;
            if (!WoodBed(map,x,y,out grade) || grade<RidgeCoast.Water+240) return false;
            up=ValleyTerrain.StandUp(map,x,y,530);
            if (up.y<.83f) return false;
            // A cuttable stem must leave with its owning stand. Check
            // actual lobes, leaving all open space between them eligible.
            bool Inside((int X,int Y,int Width,int Depth) p)=>
                Mathf.Abs(x-p.X)<=p.Width && Mathf.Abs(y-p.Y)<=p.Depth;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for (int i=0;i<map.CoverCount;i++)
                    if (Inside(map.Cover(bank,i))) return false;
                for (int i=0;i<map.GroveCount;i++)
                    if (Inside(map.Grove(bank,i)) &&
                        RidgeFeature.WoodlotContains(map,RidgeFeature.Grove(bank,i),x,y)) return false;
            }
            return true;
        }

        // The taller generation on a quiet, dry shelf. Let a single
        // lopsided parasol reach out over the water. Both native parts
        // share the same root and bearing, including on a sloping bed.
        internal static bool PoolTree(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 towardsWater,float shelter,float age,float turn)
        {
            if (!PublicSeedbed(map,x,y,out int grade,out var up) || up.y<.88f) return false;
            var foot=new Vector3(x-RidgeLayout.OriginX,grade-65,map.MainY-y)*.001f;
            // In a sheltered hollow, successive high forks overhang the
            // low, broad trees on the strand. Both occupy one dry socket.
            float seedbed=ForestFlush(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),foot);
            int form=shelter+.61f*seedbed+.29f*age>1.05f ? 2 : 1;
            var (name,height,_)=RidgeEast.TreeDesign(form);
            var arm=ValleyTerrain.PlantEnvelope(name+"Leaf").Shape.center;
            float yaw=Mathf.Atan2(towardsWater.x,towardsWater.y)-Mathf.Atan2(arm.x,arm.z);
            float rise=(form==2 ? .31f+.24f*age : .29f+.32f*age+.13f*shelter)*height;
            float spread=form==2 ? .83f : .88f+.24f*shelter;
            foot=SeatTree(map,x,y,foot,RidgeScale.Default.Get(name).WidthM*spread*rise/height,Flare(form));
            if (foot.y<=RidgeCoast.Water*.001f) return false;
            ValleyTerrain.Crown(plants,plants,foot,form,rise,yaw*Mathf.Rad2Deg+turn,spread);
            return true;
        }

        // A strip of young growth below the high forest. The oldest stems
        // stand up in lee pockets, the exposed ends spread into low scrub.
        // As with highland recruits this is one whole native conifer per
        // socket, independent of the removable stands and their timber.
        internal static bool NurseTree(RidgeMap map,ValleyMesh? plants,int x,int y,
            float shelter,float age,float core,float taper,float yaw,float overstory=0)
        {
            if (!PublicSeedbed(map,x,y,out int grade,out var up)) return false;
            float leader=age*core;
            // A sheltered nursery can send up several stems together.
            // Isolated weak shoots on open slopes leave the original
            // heather/fern socket to the meadow, including on a repaint.
            float dry=Ramp(1100,5400,grade-RidgeCoast.Water);
            float wood=map.WoodlandDensity(x,y)*.001f;
            float pasture=dry*(1-Ramp(.07f,.32f,wood));
            if (leader+.29f*shelter+overstory<.58f*dry+.31f*pasture) return false;
            // Young firs survive in drifts below the ridge, rather than
            // each tuft throwing a miniature tree onto an open lawn. The
            // same seed falls back to its ground fan on a patch repaint.
            var foot=new Vector3(x-RidgeLayout.OriginX,grade-65,map.MainY-y)*.001f;
            float flush=ForestFlush(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),foot);
            float drift=Ramp(.35f,.68f,.52f*flush+.38f*shelter+.29f*wood+.32f*overstory);
            if(overstory<.26f && leader+.42f*drift<.72f+.17f*pasture) return false;
            float height=.76f+.71f*core+leader*(1.39f+3.31f*shelter);
            float spread=.93f+1.03f*core+leader*(1.21f-.44f*shelter);
            // A retained parent and its younger neighbours share one
            // envelope each. Seat the enlarged flare before placing it.
            float scrub=Ramp(.28f,.84f,core)*(1-overstory)*(1-leader);
            height=Mathf.Lerp(height*(1-.42f*scrub),7.3f+2.4f*age+1.1f*shelter,overstory);
            spread=Mathf.Lerp(spread*(1+.28f*scrub),3.8f+1.32f*shelter+.81f*core,overstory);
            float shoulder=drift*Ramp(.16f,.79f,leader+.49f*overstory);
            spread*=1+.26f*shoulder;
            height*=1+.37f*shoulder;
            // A short, swept rank follows the older gallery into a bank,
            // tapering off into open grass. Keep the existing recruits,
            // never bolster a low tree with another translucent layer.
            float swept=Ramp(.24f,.73f,.55f*wood+.42f*core+.36f*(1-dry))*(1-overstory);
            height*=1-.31f*swept;
            Sweep(ref spread,ref height,ref taper,1+.16f*swept);
            leader=Mathf.Max(leader,overstory);
            foot=SeatTree(map,x,y,foot,spread);
            if (foot.y<=RidgeCoast.Water*.001f) return false;
            // Patch repaints own only the low plants, not the standing trees.
            if (plants==null) return true;
            string key=shelter+.34f*(taper-.78f)+.26f*swept>.61f && up.y>.91f ? "LarchWide" : "FirWide";
            var turn=Quaternion.FromToRotation(Vector3.up,Vector3.Lerp(Vector3.up,up,.34f-.25f*leader))*
                Quaternion.Euler(0,yaw,0);
            plants.AddStand(key,Matrix4x4.TRS(foot,turn,ConiferSize(key,spread,height,taper)));
            return true;
        }

        // Locate a continuation of the forest floor on the adjoining
        // shoulder. Prefer the toe of a grade change or a break in the
        // canopy. A steep face and open water cannot support a bed.
        // Search only three sites and carry the winning contour back to
        // the parent. No new seed cells, mesh layers or per-view work.
        private static bool Skirt(RidgeMap map,int x,int y,Vector2 light,Vector2 fall,
            float bend,float reach,float density,out Vector2 bed,out Vector2 run,out float toe)
        {
            bed=run=default;
            toe=0;
            var rock=map.Geology;
            var strike=new Vector2(rock.East,rock.North);
            var direction=light+Vector2.ClampMagnitude(fall,.64f);
            if (direction.sqrMagnitude<.012f) direction=strike*(bend<0 ? -1 : 1);
            direction.Normalize();
            var cross=new Vector2(-direction.y,direction.x);
            int root=map.Grade(x,y);
            // A steep fall can lead straight off a cliff. Swing both
            // outer runners along the shoulder and back onto its ledge.
            float sweep=Mathf.Lerp(.66f,-.26f,Ramp(.17f,.53f,fall.magnitude));
            float best=.16f;
            for (int i=-1;i<=1;i++)
            {
                float arc=bend*.37f+i*.96f;
                float span=(.23f+6.35f*reach)*(1+i*bend*.29f);
                var step=(direction*(i==0 ? 1 : sweep)+cross*arc).normalized*span;
                int u=x+Mathf.RoundToInt(step.x*1000),v=y-Mathf.RoundToInt(step.y*1000);
                if (!WoodBed(map,u,v,out int h)) continue;
                int a=x+(u-x)/2,b=y+(v-y)/2;
                if (!WoodBed(map,a,b,out int mid)) continue;
                var normal=ValleyTerrain.StandUp(map,u,v,810);
                if (normal.y<.86f) continue;
                // A hollow or break in slope catches leaves and fallen
                // branches. A straight open meadow needs only its turf.
                float notch=Ramp(.014f,.14f,Mathf.Abs((root+h-2*mid)*.001f)/span);
                float lower=Ramp(.07f,.37f,(root-h)*.001f/span);
                float cover=map.WoodlandDensity(u,v)*.001f;
                float face=Ramp(.08f,.49f,density-cover);
                float shelf=.62f*notch+.38f*lower;
                float score=.48f*shelf+.43f*face+.21f*(1-Mathf.Abs(cover-.27f))-
                    .29f*(1-Ramp(.86f,.95f,normal.y));
                if (score<=best) continue;
                var contour=new Vector2(-normal.z,normal.x);
                if (Vector2.Dot(contour,strike)<0) contour=-contour;
                var tangent=Vector2.Dot(cross,strike)<0 ? -cross : cross;
                run=(contour+strike*.083f+tangent*(.14f*(1-notch))).normalized;
                if (Vector2.Dot(run,cross)<0) run=-run;
                bed=step;
                best=score;
                toe=shelf;
            }
            return bed.sqrMagnitude>0;
        }

        // A seed tree influences several younger neighbours across the
        // glade. Index only the largest parent in each search cell for
        // this planting pass. Distance, elevation and relative age decide
        // the reach, never which side of a cell edge a root happens to sit.
        // All surveyed stems still grow and retain their own clearable root.
        private sealed class SeedTrees
        {
            private const int Reach=12000; // mm, across two mature drip lines
            private readonly int west,north,columns,rows;
            private readonly (int X,int Y,int Radius)[] parent;

            internal SeedTrees(RidgeMap map)
            {
                west=RidgeLayout.OriginX-map.Margin;
                north=map.Top;
                columns=2*map.Margin/Reach+3;
                rows=(map.Bottom-north)/Reach+3;
                parent=new (int,int,int)[columns*rows];
                foreach (var (x,y,r,_) in map.HighlandForest())
                {
                    int index=Index(x,y);
                    if (parent[index].Radius<r) parent[index]=(x,y,r);
                }
            }

            private int Index(int x,int y)=>Mathf.Clamp((y-north)/Reach+1,1,rows-2)*columns+
                Mathf.Clamp((x-west)/Reach+1,1,columns-2);

            // Horizontal pull into shelter. Ignore a parent across a wall
            // or a cut, and leave the dominant tree free of its own shade.
            internal Vector2 Shelter(RidgeMap map,int x,int y,int radius,int height,out Vector2 link)
            {
                int index=Index(x,y);
                float best=0,bond=0;
                link=default;
                Vector2 pull=default;
                for (int j=-1;j<=1;j++)
                for (int i=-1;i<=1;i++)
                {
                    var p=parent[index+j*columns+i];
                    if (p.Radius==0) continue;
                    int dx=p.X-x,dz=y-p.Y;
                    int d2=dx*dx+dz*dz;
                    if (d2>=Reach*Reach || d2==0) continue;
                    float d=Mathf.Sqrt(d2);
                    // Peers can share a drip line even when neither one
                    // shades the other. Measure the actual gap between
                    // crowns. Do not join groups across water or a cliff.
                    float joint=1-Ramp(.82f,1.65f,d/(p.Radius+radius));
                    float shade=Ramp(1,1.63f,p.Radius/(float)radius)*(1-Ramp(p.Radius,Reach,d));
                    if ((shade<=best && joint<=bond) || map.RiverWet(x+dx/2,y-dz/2)) continue;
                    float relief=Mathf.Abs(height-map.Grade(p.X,p.Y))/d;
                    float slope=1-Ramp(.22f,.67f,relief);
                    joint*=slope;
                    if (joint>bond)
                    {
                        bond=joint;
                        link=new Vector2(dx,dz)*(joint/d);
                    }
                    shade*=slope;
                    if (shade<=best) continue;
                    best=shade;
                    pull=new Vector2(dx,dz)*(shade/d);
                }
                return pull;
            }
        }

        // One public root per surveyed highland tree. This layer grows at
        // map preparation, including both banks. It has no harvest sockets.
        internal static void HighlandStand(RidgeMap map,ValleyMesh plants)
        {
            var parents=new SeedTrees(map);
            foreach (var (x,y,radius,seed) in map.HighlandForest())
            {
                int stem=map.Grade(x,y);
                var foot=new Vector3(x-RidgeLayout.OriginX,stem-65,map.MainY-y)*.001f;
                int bank=x<RidgeLayout.OriginX ? 0 : 1;
                int season=map.Dress(bank);
                var up=ValleyTerrain.StandUp(map,x,y,radius/2);
                // Separate the fringe stream so a changed tree form
                // cannot reshuffle its neighbours or the next cell.
                int tap=16;
                float Pick(float a,float b)=>Mathf.Lerp(a,b,RootDraw(seed,tap++));
                var (wet,exposure,down)=ValleyTerrain.WoodClimate(map,bank,x,y);
                float density=map.WoodlandDensity(x,y)*.001f;
                float flush=ForestFlush(season,foot);
                var under=parents.Shelter(map,x,y,radius,stem,out var link);
                float cover=under.magnitude;
                float sun=map.MeadowLight(x,y)*.001f;
                float joint=link.magnitude;
                float groveMass=Ramp(.30f,.81f,.43f*density+.23f*(1-sun)+.52f*joint+
                    .21f*wet-.17f*exposure);
                var (age,margin,opening)=Crown(map,plants,foot,up,radius,season,wet,exposure,down,
                    density,flush,seed,x,y,false,under,link,groveMass);
                // Clones spread across several drip lines in a damp hollow.
                // The same cohort thins to short, sprawling growth on a spur.
                float shelter=Mathf.Clamp01(.27f+.41f*age+.39f*wet-.20f*exposure);
                float vigor=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.28f,.80f,
                    flush+.34f*(shelter-.43f)+.16f*(density-.5f)));
                // Fern colonies run across neighbouring drip lines. On a
                // nearly level bench a shared curl takes over from the fall
                // line instead of spinning the skirt anew at every trunk.
                float curl=Mathf.PerlinNoise(103+season%83+.026f*foot.z-.014f*foot.x,
                    28+.019f*foot.x+.023f*foot.z);
                float eddy=6.28f*(curl-.5f);
                var seep=down+.079f*new Vector2(Mathf.Cos(eddy),Mathf.Sin(eddy));
                // The drip line extends out of the wood towards the lit
                // bank. On a steep scarp stay closer to the contour.
                seep+=opening*(margin*Mathf.Lerp(.57f,.17f,exposure));
                float arc=Mathf.Atan2(seep.y,seep.x)+Pick(-.45f,.45f);
                if (Pick(0,1)<.23f*(1-margin)) arc+=Mathf.PI;
                var outwards=new Vector2(Mathf.Cos(arc),Mathf.Sin(arc));
                var along=new Vector2(-outwards.y,outwards.x);
                float bend=Pick(-.73f,.82f),reach=radius*.001f;
                float extension=Pick(.38f,.92f);
                var floor=Understory(density,sun,wet,exposure,
                    flush,(stem-RidgeCoast.Water)*.001f);
                float shade=Mathf.Clamp01(.49f*density+.29f*shelter+.22f*vigor+.38f*cover);
                float pocket=Mathf.Clamp01(.55f*wet+.27f*density+.32f*flush-.17f*exposure+.31f*cover);
                bool grove=pocket>.36f;
                bool upland=foot.y>12 && exposure>.38f;
                bool flowering=Pick(0,1)<floor.Blossom*(.29f+.52f*margin)*(1-cover);
                bool scrub=Pick(0,1)<(.06f+.31f*vigor+.11f*margin-.19f*density)*
                    Ramp(.16f,.65f,joint+.37f*cover+.31f*groveMass);
                // Move growth from closed shade to exposed roots while
                // staying within the same number of shoots per root.
                float mantle=Mathf.Lerp(3.92f*vigor,1.53f+2.44f*vigor,margin);
                // Trade scattered single sprays for deep banks along
                // shared roots. Dense windbreaks have an open duff floor
                // behind the ferns. Preserve the per-stem shoot bound.
                float bankGrowth=Ramp(.29f,.77f,.48f*joint+.38f*pocket+.37f*margin+.26f*vigor-
                    .27f*groveMass*(1-margin));
                // Only the leader on a shared drip line carries the full
                // fan of shoots. The subordinate bole has a short arc of
                // runners and a patch of exposed duff towards the glade.
                float shared=Ramp(.18f,.75f,cover+.56f*joint+.28f*groveMass-.44f*age);
                mantle=Mathf.Min(4,mantle*(.61f+.62f*bankGrowth)*(1-.37f*shared));
                int shoots=1+Mathf.FloorToInt(mantle+Pick(0,1));
                float orientation=Pick(0,360);

                // Keep the seeded site budget. A snag, exposed root or buried
                // group of stones takes a shoot's place. Tie the fronds to
                // that actual feature, including their younger outer edge.
                var basal=outwards*(.42f+reach*Pick(.14f,.51f))+along*bend;
                var centre=basal;
                float span=Mathf.Lerp(.32f,.53f,extension)*shoots*(1+.28f*margin);
                float toe=0;
                bool trail=false;
                bool crossing=shoots>=2 && (cover>.27f || joint>.48f && margin<.77f);
                if (crossing)
                {
                    // A slanting bed links the young stem to its seed tree.
                    // A few low fronds remain at the stem on the open side.
                    var inner=cover>.27f ? under/cover : link/joint;
                    along=new Vector2(-inner.y,inner.x);
                    outwards=inner;
                    centre=inner*(.63f+reach*(.36f+.48f*extension))+along*bend;
                    span*=.81f;
                }
                else if (shoots>=2 && (margin>.36f || exposure>.57f) &&
                    Skirt(map,x,y,opening,down,bend,extension,density,out var bed,out var run,out toe))
                {
                    trail=true;
                    centre=bed;
                    along=run;
                    outwards=new Vector2(run.y,-run.x);
                    pocket=Mathf.Clamp01(pocket+.34f*toe);
                    span*=.87f;
                }
                bool nurse=false,rootArm=false,rock=false;
                bool relic=margin>.42f && age>.28f && flush+.23f*toe>.42f;
                float blowdown=Ramp(.41f,.78f,.44f*age+.33f*joint+.37f*exposure+.24f*toe);
                if (shoots>=3 && (grove && density>.51f || relic) &&
                    Pick(0,1)<.08f+.27f*age+.37f*blowdown+(relic ? .24f : 0) &&
                    (!trail || PublicSeedbed(map,x+Mathf.RoundToInt(centre.x*1000),
                        y-Mathf.RoundToInt(centre.y*1000),out _,out _)))
                {
                    float length=relic ? Pick(2.11f,3.57f) : Pick(2.86f,4.96f);
                    nurse=FallenFork(map,plants,x,y,centre,along,length,rootArm:false);
                    if (nurse)
                    {
                        span=length*.52f;
                        // A snagged limb lies across the side of a
                        // decaying stem. Both pieces need full support.
                        if (shoots>=4 && flush>.59f)
                        {
                            var fork=(along*(bend<0 ? -1 : 1)+outwards*1.4f).normalized;
                            float arm=length*Pick(.29f,.47f);
                            var basePoint=centre+along*(.29f*length*bend);
                            if (FallenFork(map,plants,x,y,basePoint+fork*(.48f*arm),fork,arm,true))
                                shoots--;
                        }
                    }
                }
                if (!trail && !nurse && shoots>=3 && age>.37f && Pick(0,1)<.22f+.46f*age)
                {
                    float length=Pick(1.17f,2.04f)*(.69f+.54f*age);
                    var rootCentre=outwards*(.14f+.5f*length);
                    rootArm=FallenFork(map,plants,x,y,rootCentre,outwards,length,rootArm:true);
                    if (rootArm) centre=rootCentre+along*(.26f*bend);
                }
                if (!nurse && !rootArm && shoots>=3 && Pick(0,1)<.16f+.32f*exposure)
                {
                    int u=x+Mathf.RoundToInt(centre.x*1000),v=y-Mathf.RoundToInt(centre.y*1000);
                    rock=WoodBed(map,u,v,out _) && ValleyTerrain.SettledChips(map,plants,u,v,
                        Pick(.42f,.76f),orientation,Pick(.58f,.91f));
                }
                if (nurse || rootArm || rock) shoots--;
                // Let a few young trees grow beside the log instead of
                // replacing the tallest fern in every thicket.
                int recruit=scrub && shoots>1 ? (trail || bend>=0 ? shoots-1 : 0) : -1;
                for (int i=0;i<shoots;i++)
                {
                    // Stagger two overlapping ranks. On the inside of the
                    // bend a bank of raised fans covers the low runners.
                    float t=2*(i+Pick(.22f,.78f))/shoots-1;
                    float core=1-t*t;
                    bool fringe=(i&1)==0;
                    float side=fringe ? 1 : -1;
                    float back=nurse ? side*Pick(.31f,.51f) :
                        rock || rootArm ? side*Pick(.32f,.58f)+.36f*t*t :
                        (.23f+.27f*reach)*t*t+bend*t+side*Pick(.17f,.51f);
                    var delta=centre+along*(span*t)+outwards*back;
                    // Keep a crown-side rosette and a trailing runner on
                    // longer banks. Neighbouring stands share the same
                    // strike, with daylight left between shelf pockets.
                    if (crossing && !rock && !nurse && !rootArm)
                    {
                        float stride=.86f+.42f*floor.Bracken+.27f*age;
                        float sweep=side*(.28f+.56f*RootDraw(seed,83+i))+bend*(1-t*t);
                        delta=centre+along*sweep+outwards*(t*stride*span);
                    }
                    else if (trail && i==0 && shoots>=2)
                        delta=Vector2.Lerp(basal,centre,shoots>=4 ? .08f : .34f);
                    else if (trail && i==1 && shoots>=4)
                        delta=Vector2.Lerp(basal,centre,.58f)+along*(.41f*bend);
                    else if (trail && i==shoots/2 && !nurse && !rock) delta=centre;
                    int u=x+Mathf.RoundToInt(delta.x*1000),v=y-Mathf.RoundToInt(delta.y*1000);
                    if (!WoodBed(map,u,v,out int grade)) continue;
                    float strength=Mathf.Clamp01(.37f+.38f*core+.36f*vigor+Pick(-.21f,.16f));
                    bool sapling=i==recruit && delta.sqrMagnitude>.49f && PublicSeedbed(map,u,v,out _,out _);
                    if (sapling)
                    {
                        var root=new Vector3(u-RidgeLayout.OriginX,grade-65,map.MainY-v)*.001f;
                        var normal=ValleyTerrain.StandUp(map,u,v,460);
                        if (normal.y<.78f) continue;
                        // A young generation reaching into a break in the
                        // canopy. Keep the same one shoot and seeded draws.
                        float freedom=Mathf.Clamp01(.26f+flush+.38f*exposure-.62f*density);
                        string tree=Pick(0,1)<.25f+.46f*floor.Bracken+.28f*floor.Rush-.31f*exposure &&
                            normal.y>.91f ? "LarchWide" : "FirWide";
                        float rise=Pick(.83f,1.17f)*(.65f+Mathf.Lerp(1.04f,3.35f,freedom)*strength);
                        float spread=Pick(.78f,1.08f)*(.63f+Mathf.Lerp(.96f,1.54f,freedom)*strength);
                        float bent=Mathf.Clamp01(.72f*cover+.33f*exposure+.22f*(1-flush));
                        rise*=1-.38f*bent;
                        float taper=Pick(.58f,.95f);
                        Sweep(ref spread,ref rise,ref taper,1+.17f*bent);
                        var size=ConiferSize(tree,spread,rise,taper);
                        root=SeatTree(map,u,v,root,spread);
                        var turn=Quaternion.FromToRotation(Vector3.up,Vector3.Lerp(Vector3.up,normal,.19f))*
                            Quaternion.Euler(0,orientation+Pick(-35,35),0);
                        plants.AddStand(tree,Matrix4x4.TRS(root,turn,size));
                        continue;
                    }
                    // A flower flush belongs to the outside of an existing
                    // colony, leaving its rooted inner fans and debris.
                    bool blossom=flowering && shoots>=2 && (fringe || core<.57f) &&
                        !nurse && !rootArm && FlowerBed(map,u,v);
                    bool fern=floor.Rush<.51f && (nurse || rock || rootArm ||
                        .62f*floor.Bracken+.41f*toe+.24f*core+.27f*shade+.16f*side>
                        .32f+.24f*RootDraw(seed,i+93)+(upland ? .11f : 0));
                    string key=blossom ? "NurseryBloom" : fern ? "NurseryGreen" : "StrandSedge";
                    float runner=trail && i==0 ? .69f : Mathf.Lerp(.61f,1.28f,RootDraw(seed,i+71));
                    float habit=key=="NurseryGreen" ?
                        Mathf.Lerp(.81f,fringe ? 1.27f : 1.85f,core)*(.84f+.23f*pocket)*runner :
                        .54f+.32f*extension+.24f*floor.Rush;
                    if (fern && !blossom) strength=Mathf.Clamp01(strength+.24f*shade);
                    // Fans shelter against a root plate or a fallen trunk.
                    // A stony patch collects moisture only at its low edge.
                    float lee=Mathf.Clamp01(.41f*pocket+.31f*floor.Bracken+.25f*shade+.18f*core+
                        (nurse || rootArm ? .27f : rock ? .26f*side : 0));
                    float cushion=Mathf.Clamp01(.66f*margin+.43f*core+(nurse || rootArm ? .29f : 0));
                    // Spread the runners sideways without doubling their
                    // height when WildFan thickens the hummock.
                    habit*=1-(fern && !blossom ? .09f : .30f)*cushion;
                    float fan=trail || crossing ? Mathf.Atan2(along.x,along.y)*Mathf.Rad2Deg : orientation;
                    ValleyTerrain.WildFan(map,plants,key,u,v,grade,strength,shade,habit,
                        Pick(.53f,.94f),fan+Pick(-62,62)+(fringe ? 180 : 0),lee,meadow:false,cushion:cushion);
                }
            }
        }

        // Use the surveyed surface on both sides of the coastal join.
        private static bool WoodBed(RidgeMap map,int x,int y,out int grade)
        {
            grade=0;
            int radial=Mathf.Abs(x-RidgeLayout.OriginX);
            if (radial>map.Margin || y<map.Top || y>map.Bottom || map.RiverWet(x,y)) return false;
            if ((!map.SurveyedDrainage(y) || radial>=map.LandMargin || y<=map.ShelfTop) &&
                map.Coast.Wet(x,y)) return false;
            grade=map.Grade(x,y);
            return grade>RidgeCoast.Water+65;
        }

        // The highland batch has no harvest sockets. A leafless native
        // fork is local deadwood, with the wood kit's own distance cutoff.
        private static bool FallenFork(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 centre,Vector2 along,float length,bool rootArm)
        {
            bool Bed(float t,out Vector3 foot)
            {
                var p=centre+along*(length*(t-.5f));
                int u=x+Mathf.RoundToInt(p.x*1000),v=y-Mathf.RoundToInt(p.y*1000);
                foot=default;
                if (!WoodBed(map,u,v,out int grade)) return false;
                foot=new Vector3(u-RidgeLayout.OriginX,grade-65,map.MainY-v)*.001f;
                return true;
            }
            if (!Bed(0,out var start) || !Bed(1,out var tip)) return false;
            var axis=tip-start;
            if (Mathf.Abs(axis.y)>.31f*length) return false;
            for (int j=1;j<8;j++)
            {
                float t=j*.125f;
                if (!Bed(t,out var seat) || Mathf.Abs(start.y+axis.y*t-seat.y)>.082f) return false;
            }
            const string key="QuayUprightWood";
            var tree=ValleyTerrain.PlantEnvelope(key);
            // The crown forks towards local -X. Roll that face upwards
            // so the shoulder of the branch breaks through its fern bed.
            var turn=Quaternion.LookRotation(Vector3.Cross(axis,Vector3.up),axis);
            float girth=length/tree.Rise;
            // The lee of the log collects ferns. Wet, decaying forks spread
            // sideways, a fresh split stands proud on exposed gravel. Roll
            // around the seated axis so both ends and the slope test agree.
            float flush=ForestFlush(map.Dress(start.x<0 ? 0 : 1),start);
            float wash=Mathf.InverseLerp(4.6f,.37f,start.y-ValleyFall.Water);
            float decay=Mathf.Clamp01(.73f*flush+.49f*wash);
            float split=RootDraw(unchecked(x*109+73*y),3)*2-1;
            turn*=Quaternion.Euler(0,split*Mathf.Lerp(13,rootArm ? 29 : 51,decay),0);
            float lift=rootArm ? Mathf.Lerp(.84f,.52f,decay) : Mathf.Lerp(1.07f,.84f,decay);
            var size=new Vector3(lift*girth,axis.magnitude/tree.Rise,
                (rootArm ? 1.41f : 1.08f)*girth);
            plants.AddStand(key,Matrix4x4.TRS(start,turn,size));
            return true;
        }

        // One keyed draw per decision, with no per-tree Random storage.
        private static float RootDraw(int seed,int tap) =>
            (ValleyTerrain.PlantMix(unchecked((uint)seed),tap)>>8)*(1f/16777216);

        // Aim a stand's larger arms into its real light wells. Sample the
        // same public succession as the forest floor, including clearings
        // too small to survive a district-scale noise field. The lattice
        // ends at the survey boundary. A missing neighbour is not a glade.
        private static Vector2 Opening(RidgeMap map,int x,int y)
        {
            const int step=3*RidgeMap.ReliefPitch;
            if (Mathf.Abs(x-RidgeLayout.OriginX)+step>map.Margin ||
                y-step<map.Top || y+step>map.Bottom) return default;
            return new Vector2(map.WoodlandDensity(x-step,y)-map.WoodlandDensity(x+step,y),
                map.WoodlandDensity(x,y+step)-map.WoodlandDensity(x,y-step))*.001f;
        }

        // A shared patch crosses the boundary of removable stands. An
        // opening is strongest where the actual ground already has light.
        private static float Glade(int season,Vector3 foot,float density,float edge,out float patch)
        {
            patch=Mathf.PerlinNoise(17+season%163+.038f*foot.x-.011f*foot.z,
                51+season%89+.012f*foot.x+.026f*foot.z);
            return Mathf.SmoothStep(0,1,Mathf.InverseLerp(.21f,.78f,
                1-density+.62f*(patch-.5f)+.24f*edge));
        }

        // A mature tier has a much broader root plate than an upright
        // or parasol. Seat the inner flare, not the outmost trailing roots.
        private static float Flare(int form)=>form==2 ? 96 : form==1 ? 61 : 72;

        // Cohorts share the glade field. Sheltered uprights put growth
        // into the leader. Old tiers reach into a gap and wet parasols
        // run out over the bank. Young growth stays beneath their forks.
        // The study moves the same cohorts from recruitment to release,
        // without another stream of sites, kits or neighbouring draws.
        private static (Vector3 Size,Vector2 Reach) BroadleafHabit(int form,Vector3 size,
            int seed,float age,float patch,float gap,float wet,float exposure,Vector2 light,Vector2 down)
        {
            float bank=wet*Mathf.Clamp01(.43f+.68f*gap+.24f*exposure);
            float open=Mathf.Clamp01(gap+.43f*bank+.20f*exposure);
            float gallery=(1-open)*(1-exposure)*(form==0 ? 1 : .39f);
            // Mature spreading arms in wet, sheltered margins. Bright,
            // exposed shoulders carry more of the younger wind-pruned forms.
            float shelter=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.21f,.74f,wet-.26f*exposure+.23f*(patch-.5f)));
            float releaseAge=Mathf.Lerp(-.43f,.84f,shelter);
            float bias=Mathf.Lerp(releaseAge,Mathf.Sign(CrownSuccession),Mathf.Abs(CrownSuccession));
            float cohort=age+.49f*(patch-.5f)+.32f*(RootDraw(seed,13)-.5f)+
                bias*(.18f+.12f*open);
            float elder=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.26f,.79f,cohort));
            float young=(1-elder)*(.55f+.45f*open);
            float release=elder*open;
            float spread=release*(form==0 ? .66f : 1);
            // Open-grown crowns keep their lateral arms. Young woodland
            // stems form narrow columns beneath a high, tilted fork.
            // Reduce the cross-grain span in shade to leave sky windows.
            float width=1-.20f*young-.22f*gallery+.17f*spread;
            float height=1-.19f*young-.08f*spread-.03f*bank+.12f*gallery;
            float depth=1-.25f*young-.24f*(1-open)+.11f*spread;
            // Keep the previous largest local axis for LOD selection.
            float limit=Mathf.Max(size.x,Mathf.Max(size.y,size.z));
            var habit=Vector3.Min(Vector3.one*limit,Vector3.Scale(size,new Vector3(width,height,depth)));
            var aim=light*(.19f+.12f*release)+Vector2.ClampMagnitude(down,.52f)*(.12f+.26f*bank);
            // The low parasol fork reaches 0.73 m up per metre out at
            // its middle LOD. Leave room for the root seat below it when
            // a young crown is wider than it is tall. Removable stands
            // retain the full first horizontal axis of their root bed.
            float lean=Mathf.Min(.16f+.13f*spread,.48f*habit.y/Mathf.Max(size.x,Mathf.Max(habit.x,habit.z)));
            return (habit,Vector2.ClampMagnitude(aim,lean));
        }

        // Age is relative to the nearest mature stem. Release the upper
        // branches of peers into a connected roof over the lower storey.
        // Shrink the unsupported fringe in bright gaps. A lone tree can
        // still be tall, but never acquires the mass of a whole grove.
        private static (float Upper,float Span,float Skirt) Layers(float age,float cover,
            float mass,float patch,float gap,float flush,float exposure)
        {
            float shelter=mass*(1-.4f*exposure);
            float release=Ramp(.14f,.53f,age+.19f*mass+.38f*(patch-.5f)+.27f*(flush-.5f)-.68f*cover);
            float upper=shelter*release;
            float skirt=Ramp(.21f,.68f,cover+.33f*gap+.29f*mass)*(1-release);
            // Under a taller neighbour the juvenile skirt stays below
            // the shared roof. Leave the mature spreading arms intact.
            float overtopped=Ramp(.18f,.68f,cover+.36f*gap+.31f*skirt-.41f*age)*(1-upper);
            float span=.56f*upper+(.25f*mass+.23f*skirt)*(1-.89f*overtopped)-.26f*gap*(1-mass);
            return (upper,span,skirt);
        }

        // Dominant crowns reach over smaller neighbours in fertile pockets.
        // A light well leaves a bank of short successors and occasional old
        // trees with lateral arms. Preserve every surveyed root, including
        // the small ones. No extra stems or disconnected filler crowns.
        private static (float Age,float Margin,Vector2 Light) Crown(RidgeMap map,ValleyMesh plants,Vector3 foot,Vector3 up,
            int radius,int season,float wet,float exposure,Vector2 down,float density,float flush,
            int seed,int x,int y,bool exterior,Vector2 under,Vector2 link=default,float groveMass=0)
        {
            int tap=0;
            float Pick(float a,float b)=>Mathf.Lerp(a,b,RootDraw(seed,tap++));
            float family=FirLine(foot,season,wet,exposure)+Pick(-.10f,.10f);
            float diameter=radius*.002f;
            float age=Mathf.InverseLerp(2.6f,10,diameter);
            var light=exterior ? Vector2.zero : Opening(map,x,y);
            float edge=Mathf.Clamp01(light.magnitude);
            float gap=Glade(season,foot,density,edge,out float patch);
            float leader=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.23f,.67f,
                age+.44f*(flush-.5f)+Pick(-.14f,.14f)));
            float thicket=gap*(1-leader);
            // Wind prunes young crowns. Below the fir line let old forks
            // reach over the same light wells as their fern beds. Wet
            // hollows carry these groups higher up the sheltered flanks.
            float margin=Ramp(.21f,.81f,.76f*edge+.52f*gap+.15f*wet);
            float lee=Ramp(.35f,.81f,.59f*wet+.39f*(1-exposure)+.28f*flush+.14f*edge);
            float belt=margin*Mathf.Max(1-Ramp(12,29,foot.y),lee)*(1-.74f*Ramp(.56f,.96f,density));
            float survivor=Ramp(.31f,.72f,.61f*age+.49f*patch+.24f*edge+.15f*wet+.08f*flush);
            float spur=Ramp(.47f,.81f,patch+.31f*exposure-.23f*wet);
            family=Mathf.Lerp(family+.25f*spur+.38f*thicket,.16f,belt*survivor);
            // A young tree tucked against an older one fans out below
            // its neighbour. Isolated stems throw their longer arms into
            // the sun. Preserve the species budget and sampled root.
            float cover=under.magnitude;
            float low=Ramp(.19f,.75f,cover+.27f*thicket+.22f*wet*gap);
            float shoulder=Ramp(.08f,.68f,.53f*margin+.47f*gap+.31f*wet)*(1-cover);
            light=Vector2.ClampMagnitude(light-under*.72f,1);
            leader*=1-.72f*low;
            var layers=exterior ? default : Layers(age,cover,groveMass,patch,gap,flush,exposure);
            // Follow the same species belt across neighbours. Suppress
            // scattered juvenile firs in sheltered deciduous stands.
            float gallery=layers.Upper*(1-spur)*Ramp(.26f,.74f,wet+.29f*patch+.18f*(1-exposure));
            family=Mathf.Lerp(family,.24f,.52f*gallery);
            leader=Mathf.Max(leader,layers.Upper);
            light=Vector2.ClampMagnitude(light+link*(.36f*layers.Upper),1);
            float yaw=Pick(0,360);
            float taper=Mathf.Lerp(Pick(.65f,1.04f),.98f,.56f*layers.Upper);
            // The oldest stems already carry a full crown. Give the same
            // middle generation a longer arm on the shared side of a stand.
            float growth=layers.Span*(1-.74f*Ramp(.45f,.98f,age));
            float width=diameter*Pick(.93f,1.13f)*(1+growth);
            Vector3 Root(float span,float flare=RidgeMap.FlareMmPerMetre) => exterior ?
                foot-Vector3.up*(.065f+.035f*span*(1-up.y)) : SeatTree(map,x,y,foot,span,flare);
            if (family<.42f)
            {
                // Multi-tier limbs and low forks carry the bare margins.
                // Reserve the upright habit for high interior gallery
                // stems with actual competition for the sky.
                float fork=RootDraw(seed,9);
                float release=Ramp(.14f,.73f,.62f*age+.34f*edge+.25f*wet+.41f*(fork-.5f));
                bool spreading=up.y>.93f && .57f*wet+.35f*low+.37f*gap+.28f*fork>.76f+.31f*gallery;
                bool layered=up.y>.84f && (leader>.56f && patch<.64f ||
                    .43f*margin+.27f*release+.49f*shoulder+.42f*low>.41f+.27f*fork);
                int form=spreading ? 1 : layered ? 2 : 0;
                var (name,_,_)=RidgeEast.TreeDesign(form);
                var frame=RidgeScale.Default.Get(name);
                float lift=Mathf.Max(leader,release);
                width*=Mathf.Lerp(.74f,1.04f,lift)+.15f*margin+.10f*gap;
                float habit=form==1 ? 1.08f : form==2 ? 1.36f : 1.57f;
                float height=diameter*habit*Mathf.Lerp(.66f,1.17f,lift)*
                    Mathf.Lerp(1.08f,.94f,gap)*Pick(.86f,1.17f)*(1-.29f*low);
                height*=1+.53f*layers.Upper*(1-age);
                taper*=Mathf.Lerp(.77f,1,release);
                // In a closed stand a spreading arm branches around its
                // neighbour instead of growing through it. Pack the same
                // plan area across the shorter axis without growing taller.
                float sweep=.13f*low+.12f*shoulder;
                float forkRoom=1+sweep*(1-.92f*groveMass);
                Sweep(ref width,ref height,ref taper,forkRoom);
                height*=forkRoom/(1+sweep);
                // A low fork on a tilted bed must still clear the uphill
                // shoulder. Do not press the lowest bough into the grade.
                height=Mathf.Max(height,width*(.50f+1.42f*(1-up.y)));
                // Keep the native root and its paired fork together as
                // one leaning tree. Vary the crosswind span, never a
                // separately transformed fan of free-floating foliage.
                var original=new Vector3(width/frame.WidthM,height/frame.HeightM,width*taper/frame.DepthM);
                var (size,armReach)=BroadleafHabit(form,original,seed,lift*layers.Upper+age*(1-layers.Upper),
                    patch,gap,wet,exposure,light,down);
                string leaf=name+"Leaf";
                float strength=Mathf.Clamp01(armReach.magnitude*4);
                if (strength>.10f)
                {
                    // Follow the actual, off-centre forks of each kit.
                    var arm=Vector3.Scale(ValleyTerrain.PlantEnvelope(leaf).Shape.center,size);
                    float aim=Mathf.Atan2(armReach.x,armReach.y)-Mathf.Atan2(arm.x,arm.z);
                    yaw=Mathf.LerpAngle(yaw,aim*Mathf.Rad2Deg,.68f*strength);
                }
                var bole=Vector3.Lerp(Vector3.up,up,.07f+.09f*(1-age))+
                    new Vector3(armReach.x,0,armReach.y);
                var turn=Quaternion.FromToRotation(Vector3.up,bole)*Quaternion.Euler(0,yaw,0);
                var pose=Matrix4x4.TRS(Root(width,Flare(form)),turn,size);
                plants.AddStand(name+"Wood",pose);
                plants.AddStand(leaf,pose);
            }
            else
            {
                // Irregular emergent leaders above a continuous skirt of
                // shorter, fuller trees. Upright stems even on a steep face.
                var fall=Vector2.ClampMagnitude(down,.48f);
                var reach=fall*.14f+Vector2.ClampMagnitude(light,.86f)*.13f;
                var axis=Vector3.Lerp(Vector3.up,up,.07f+.09f*(1-age))+
                    new Vector3(reach.x,0,reach.y);
                // One high spine with gaps and low swept shoulders. The
                // leaders are slender, understory on exposed rock much
                // broader and shorter than a scaled-down forest tree.
                float mat=Ramp(.25f,.83f,.56f*thicket+.48f*margin+.21f*exposure+.37f*low)*(1-leader);
                mat=Mathf.Max(mat,layers.Skirt);
                // The released hemlock can stand above a sheltered wood.
                // Along an exposed edge keep its fork low and swept.
                bool spire=leader>.63f && thicket<.21f+.37f*layers.Upper &&
                    family+.19f*density+.12f*wet-.22f*exposure>.72f;
                // The larch's lowest branches trail close to the ground.
                // Across a steep bed use the higher fir whorl and turn
                // the long axis of the skirt across the fall line.
                float slant=mat*Ramp(.017f,.13f,1-up.y);
                float sheltered=.42f*wet+.23f*flush+.24f*patch+.27f*low-.32f*exposure;
                bool trailing=slant<.26f && sheltered>.40f+.12f*age;
                string key=spire ? "Fir" : trailing ? "LarchWide" : "FirWide";
                float height=diameter*Mathf.Lerp(1.26f,2.18f,leader)*(spire ? 1.10f : 1)*
                    (1-.17f*exposure)*(1-.62f*mat+.29f*slant)*Pick(.82f,1.13f)*
                    (1-.08f*low);
                height*=1+.31f*layers.Upper*(1-age);
                width*=spire ? .68f+.11f*layers.Upper : Mathf.Lerp(.91f-.21f*density,.96f-.14f*slant,mat);
                // Emergent conifers keep their spire. Below them use
                // swept hummocks of different widths in the same light.
                if (!spire)
                {
                    // Express a windward skirt or the shorter, draped
                    // habit below the seed trees, within the same area.
                    float skirt=trailing ? .16f*low+.05f*wet : .19f*shoulder+.13f*exposure;
                    Sweep(ref width,ref height,ref taper,1+skirt);
                    height=Mathf.Max(height,width*(.39f+1.22f*(1-up.y)));
                    if (light.sqrMagnitude>.06f)
                    {
                        float reachYaw=Mathf.Atan2(light.x,light.y)*Mathf.Rad2Deg;
                        if (Mathf.Abs(Mathf.DeltaAngle(yaw,reachYaw))>90) reachYaw+=180;
                        yaw=Mathf.LerpAngle(yaw,reachYaw,.52f*low+.22f*shoulder);
                    }
                }
                if (slant>0)
                {
                    float contour=Mathf.Atan2(up.x,up.z)*Mathf.Rad2Deg;
                    if (Mathf.Abs(Mathf.DeltaAngle(yaw,contour))>90) contour+=180;
                    yaw=Mathf.LerpAngle(yaw,contour,slant);
                    taper=Mathf.Lerp(taper,.64f,slant);
                    axis=Vector3.Lerp(axis,up,slant);
                }
                var size=ConiferSize(key,width,height,taper);
                var turn=Quaternion.FromToRotation(Vector3.up,Vector3.Lerp(Vector3.up,axis,.37f))*
                    Quaternion.Euler(0,yaw,0);
                plants.AddStand(key,Matrix4x4.TRS(Root(width),turn,size));
            }
            return (age,margin,light);
        }

        // The adjoining slopes come from the actual hinterland triangles,
        // outside the public height grid. Sample those faces before upload.
        // Share scratch and crown competition across all visible tile seams.
        internal sealed class ReturnWood
        {
            private readonly RidgeMap map;
            private readonly float edge;
            private readonly uint seed;
            // One jittered socket per three survey pitches, shared across
            // tile seams. At most one crown (wood + leaf) or one shrub.
            private const float Cell=3*RidgeMap.ReliefPitch*.001f;
            private readonly System.Collections.Generic.List<Vector3> points=new();
            private readonly System.Collections.Generic.List<int> faces=new();
            private readonly System.Collections.Generic.Dictionary<Vector2Int,Vector3> shade=new();

            public ReturnWood(RidgeMap survey)
            {
                map=survey;
                edge=(map.MainY-map.Bottom)*.001f;
                seed=unchecked((uint)(map.Dress(0)*7919+map.Dress(1)));
            }

            private bool Space(Vector2Int slot,Vector3 foot,float radius)
            {
                for(int j=-2;j<=2;j++)
                for(int i=-2;i<=2;i++)
                {
                    if(!shade.TryGetValue(new Vector2Int(slot.x+i,slot.y+j),out var p) || p.y==0) continue;
                    float x=p.x-foot.x,z=p.z-foot.z,gap=.64f*(p.y+radius);
                    if(x*x+z*z<gap*gap) return false;
                }
                shade.Add(slot,new Vector3(foot.x,radius,foot.z));
                return true;
            }

            public void Add(Mesh mesh,ValleyMesh plants)
            {
                const float tide=ValleyFall.Water+.24f;
                if(mesh.bounds.min.z>=edge || mesh.bounds.max.y<=tide) return;
                mesh.GetVertices(points);
                mesh.GetTriangles(faces,0);
                for(int n=0;n<faces.Count;n+=3)
                {
                    var a=points[faces[n]];
                    var b=points[faces[n+1]];
                    var c=points[faces[n+2]];
                    if(a.z>=edge && b.z>=edge && c.z>=edge) continue;
                    if(a.y<=tide && b.y<=tide && c.y<=tide) continue;
                    var ab=b-a;
                    var ac=c-a;
                    var normal=Vector3.Cross(ab,ac);
                    if(normal.y<=.001f || normal.y*normal.y<.78f*.78f*normal.sqrMagnitude) continue;
                    // Project the same world socket onto whichever real face
                    // contains it, including whole tiles behind the return.
                    var lo=Vector3.Min(a,Vector3.Min(b,c));
                    var hi=Vector3.Max(a,Vector3.Max(b,c));
                    int right=Mathf.FloorToInt(hi.x/Cell),back=Mathf.FloorToInt(hi.z/Cell);
                    for(int j=Mathf.FloorToInt(lo.z/Cell);j<=back;j++)
                    for(int i=Mathf.FloorToInt(lo.x/Cell);i<=right;i++)
                    {
                        int key=unchecked((int)ValleyTerrain.PlantMix(ValleyTerrain.PlantMix(seed,i),j));
                        float dx=(i+RootDraw(key,0))*Cell-a.x,dz=(j+RootDraw(key,1))*Cell-a.z;
                        float u=(dz*ac.x-dx*ac.z)/normal.y;
                        float v=(ab.z*dx-ab.x*dz)/normal.y;
                        if(u<0 || v<0 || u+v>1) continue;
                        var foot=a+ab*u+ac*v;
                        var slot=new Vector2Int(i,j);
                        if(foot.z>=edge || foot.y<=tide || shade.ContainsKey(slot)) continue;
                        Plant(plants,slot,foot,normal.normalized,key);
                    }
                }
            }

            private void Plant(ValleyMesh plants,Vector2Int slot,Vector3 foot,Vector3 up,int key)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(foot.x*1000);
                int y=map.MainY-Mathf.RoundToInt(foot.z*1000);
                int season=map.Dress(foot.x<0 ? 0 : 1);
                float fold=Mathf.PerlinNoise(19+season%167+.019f*foot.x,47+.025f*foot.z);
                // Let the high woods reach the tips of dry capes. Salt
                // exposure and bare rock break them up along each cove.
                float soil=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.78f,.94f,up.y));
                float shelter=soil*Mathf.SmoothStep(0,1,
                    Mathf.InverseLerp(ValleyFall.Water+.45f,ValleyFall.Water+5f,foot.y));
                int step=Mathf.RoundToInt(16000*Mathf.Max(Mathf.Abs(up.x),Mathf.Abs(up.z))/up.y);
                var habitat=map.ExteriorWood(x,y,Mathf.RoundToInt(1000*foot.y),step);
                float density=habitat.Canopy*.001f;
                float wet=Mathf.Clamp01(.28f+.37f*fold+.52f*Mathf.InverseLerp(8,-2,foot.y));
                float exposure=Mathf.Clamp01((1-up.y)*1.7f+.42f*(1-wet)+.55f*(1-shelter));
                if(density>.15f && RootDraw(key,2)<shelter*density)
                {
                    int radius=Mathf.RoundToInt(1000*Mathf.Clamp(1.15f+density*2.1f+
                        (fold-.35f)*2.1f+1.63f*RootDraw(key,3)-exposure,1.3f,5)*Mathf.Lerp(.74f,1,shelter));
                    if(Space(slot,foot,radius*.001f))
                    {
                        int tree=unchecked((int)ValleyTerrain.PlantMix((uint)key,8));
                        Crown(map,plants,foot,up,radius,season,wet,exposure,
                            new Vector2(up.x,up.z),density,ForestFlush(season,foot),tree,x,y,true,default);
                        return;
                    }
                }
                if(RootDraw(key,4)>=soil*(.16f+.46f*wet+.24f*density)) return;
                shade.Add(slot,Vector3.zero);
                float size=.38f+(.66f+.85f*density)*RootDraw(key,5);
                var tilt=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,360*RootDraw(key,6),0);
                string shrub=shelter>.65f && RootDraw(key,7)<.08f+.21f*habitat.Grass*.001f ?
                    "NurseryBloom" : "NurseryGreen";
                plants.AddStand(shrub,Matrix4x4.TRS(foot-Vector3.up*(.09f*size),tilt,size*Vector3.one));
            }
        }

        // A changed drainage line can pass through a previously dry stand.
        // Check the final root socket, including the fallback seed tree.
        private static bool FloodedRoot(RidgeMap map,int x,int y) => map.SurveyedDrainage(y) &&
            (map.Grade(x,y)<=RidgeCoast.Water+65 || map.RiverWet(x,y));

        // A seed tree, its light gaps and its successive cohorts share
        // one public feature. Work in survey millimetres until placing the
        // final root. No tree is planted against the union's bounding box.
        internal static ValleyMesh EstuaryStand(RidgeMap map,int bank,int index,ValleyMesh wood,int variant)
        {
            var leaves=new ValleyMesh();
            var canopy=new System.Collections.Generic.List<(Vector2 Foot,float Radius)>();
            int climate=map.Dress(bank),paired=0;
            Vector3 Root(int x,int y)=>new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
            float Room(int x,int y,out (int X,int Y,int Width,int Depth) home)
            {
                float best=0;
                home=default;
                if (FloodedRoot(map,x,y)) return 0;
                foreach (var body in map.GroveBodies(bank,index))
                {
                    float room=ValleyTerrain.GrowingRoom(body,x-body.X,body.Y-y);
                    if (room<=best) continue;
                    home=body;
                    best=room;
                }
                return best;
            }
            // Overlapping lobes can recruit the same patch. Resolve their
            // competition against the earlier roots and actual drip lines.
            float Shade(Vector2 foot,out float gap)
            {
                float shade=0;
                gap=float.PositiveInfinity;
                foreach (var (centre,radius) in canopy)
                {
                    float distance=(foot-centre).magnitude;
                    gap=Mathf.Min(gap,distance);
                    shade=Mathf.Max(shade,1-distance/radius);
                }
                return shade;
            }
            // A grove owns the roots and the whole stand's lifetime. A
            // bough can overhang the neighbouring ground. Do not crop the
            // silhouette or the height of a tree to its supporting rectangle.
            // Sample the same irregular seed field on either side of a seam,
            // admitting each stem only once, in the deepest supporting body.
            var sites=new System.Collections.Generic.List<(int X,int Y,float Room,float Age,
                float Wet,float Exposure,Vector2 Down,int Seed,float Density,float Fir)>();
            var pine=map.Scale.Get("FirWide");
            int pitch=Mathf.Max(RidgeLayout.Clearance,Mathf.RoundToInt(1000*pine.WidthM));
            int season=unchecked(climate+variant*104729);
            foreach (var body in map.GroveBodies(bank,index))
            {
                int left=Mathf.FloorToInt((body.X-body.Width)/(float)pitch);
                int bottom=Mathf.FloorToInt((body.Y-body.Depth)/(float)pitch);
                int right=Mathf.FloorToInt((body.X+body.Width)/(float)pitch);
                int top=Mathf.FloorToInt((body.Y+body.Depth)/(float)pitch);
                for (int row=bottom;row<=top;row++)
                for (int col=left;col<=right;col++)
                {
                    int seed=unchecked(season^col*73856093^row*19349663);
                    var jitter=new System.Random(seed);
                    int x=col*pitch+jitter.Next(pitch),y=row*pitch+jitter.Next(pitch);
                    float room=Room(x,y,out var home);
                    if (home!=body || room+RidgePlanting.WindMargin<RidgeLayout.Clearance*.001f) continue;
                    var (wet,exposed,down)=ValleyTerrain.WoodClimate(map,bank,x,y);
                    // Long bands of mature wood break into light wells and
                    // low fringe. Variation in exposure breaks the bands on
                    // crests and lets the sheltered side grow back uphill.
                    float u=(x-RidgeLayout.OriginX)*.001f,v=(map.MainY-y)*.001f;
                    float stand=Mathf.PerlinNoise(71+season%193+.021f*u+.009f*v,
                        139+season%157-.014f*u+.029f*v);
                    float roomLight=Mathf.InverseLerp(.9f,5.6f,room);
                    float age=Mathf.Clamp01(1.43f*stand+.38f*wet-.25f*exposed+
                        .24f*roomLight-.46f+.20f*(float)jitter.NextDouble());
                    float density=map.WoodlandDensity(x,y)*.001f;
                    float fir=FirLine(Root(x,y),climate,wet,exposed);
                    // Keep the ground flora alive in glades, releasing
                    // the upper layer in broad bands rather than lots.
                    age=Mathf.Clamp01(age*Mathf.Lerp(.21f,1.13f,
                        Mathf.SmoothStep(0,1,Mathf.InverseLerp(.13f,.71f,density))));
                    sites.Add((x,y,room,age,wet,exposed,down,seed,density,fir));
                }
            }
            // Small remnants can fall entirely between seeds. Keep a real
            // harvest socket in the interior of the deepest remaining body.
            if (sites.Count==0)
            {
                (int X,int Y,int Width,int Depth) site=default;
                foreach (var body in map.GroveBodies(bank,index))
                    if (Mathf.Min(body.Width,body.Depth)>Mathf.Min(site.Width,site.Depth) &&
                        !FloodedRoot(map,body.X,body.Y)) site=body;
                if (site.Width==0) return leaves;
                var (wet,exposed,down)=ValleyTerrain.WoodClimate(map,bank,site.X,site.Y);
                float density=map.WoodlandDensity(site.X,site.Y)*.001f;
                float fir=FirLine(Root(site.X,site.Y),climate,wet,exposed);
                sites.Add((site.X,site.Y,Room(site.X,site.Y,out _),.48f,wet,exposed,down,season,density,fir));
            }
            sites.Sort((a,b)=>
            {
                int age=b.Age.CompareTo(a.Age);
                if (age!=0) return age;
                int depth=b.Room.CompareTo(a.Room);
                if (depth!=0) return depth;
                return a.X==b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);
            });

            // Old emergents take the sky first, then smaller broad crowns
            // fill the shoulders. Give both pieces the same slope, wind
            // lean and unscaled root socket. The renderer supplies native
            // scale and chooses the shared wood / foliage levels as usual.
            foreach (var site in sites)
            {
                var (x,y,room,age,wet,exposed,down,seed,density,fir)=site;
                if (paired!=0 && age<.31f) break;
                if (density<.22f || paired!=0 && fir>.56f+(seed&255)*.0008f) continue;
                var foot=Root(x,y);
                var ground=new Vector2(foot.x,foot.z);
                float shade=Shade(ground,out float gap);
                if (shade>.48f || gap<3.4f) continue;
                var draw=new System.Random(unchecked(seed*937+13));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                bool leader=paired==0 || age>.64f && gap>Pick(7.3f,11.6f);
                // Keep the seeded crown and taper draws aligned across the stand.
                if (!(leader && age>.51f && Pick(0,1)<.69f)) _=draw.NextDouble();
                int form=leader && age>.68f && density>.55f && Pick(0,1)<.52f ? 2 :
                    wet>.54f && density<.62f && fir<.41f ? 1 : 0;
                var (name,_,_)=RidgeEast.TreeDesign(form);
                var native=map.Scale.Get(name);
                float support=Mathf.InverseLerp(.9f,4.7f,room);
                float breadth=leader ? Pick(1.42f,1.83f) : Pick(.88f,1.33f);
                breadth*=Mathf.Lerp(.70f,1.14f,age)*Mathf.Lerp(.76f,1,support);
                breadth*=Mathf.Lerp(.66f,1,Mathf.InverseLerp(.11f,.48f,density))*
                    (form==1 ? 1.13f : form==2 ? .89f : .94f);
                float radius=.5f*Mathf.Max(native.WidthM,native.DepthM)*breadth;
                if (gap<.79f*radius) continue;
                // Continue the light wells through the harvestable grove.
                // Preserve the competition radius, cutting socket and
                // first horizontal axis used to grow each removable bed.
                var light=Opening(map,x,y);
                float clearing=Glade(climate,foot,density,Mathf.Clamp01(light.magnitude),out float patch);
                float rise=breadth*Pick(1.03f,1.38f)*(1-.17f*exposed);
                rise*=leader ? Mathf.Lerp(1.06f,.83f,clearing) :
                    Mathf.Lerp(.94f,.64f,Mathf.Clamp01(clearing+.65f*shade));
                var up=ValleyTerrain.StandUp(map,x,y,RidgeLayout.Clearance);
                var lean=Vector3.Lerp(Vector3.up,up,.28f)+
                    new Vector3(down.x,0,down.y)*(.08f+.12f*exposed);
                foot=SeatTree(map,x,y,foot,2*radius,Flare(form));
                rise*=form==1 ? .84f : form==2 ? 1.09f : Mathf.Lerp(.93f,1.29f,density);
                lean=Vector3.Lerp(Vector3.up,lean.normalized,.63f);
                var turn=Quaternion.FromToRotation(Vector3.up,lean)*Quaternion.Euler(0,draw.Next(360),0);
                float taper=Mathf.Lerp(.85f,1.06f,clearing)*Pick(.68f,1.03f);
                var original=new Vector3(breadth,rise,breadth*taper);
                var (size,reach)=BroadleafHabit(form,original,seed,age,patch,clearing,wet,exposed,light,down);
                // Pitch the fork about the first horizontal axis. That axis
                // also seeds the removable bed, so keep its bits untouched.
                var pose=Matrix4x4.TRS(foot,turn,original);
                var fore=turn*Vector3.forward;
                var stem=turn*Vector3.up;
                float bend=fore.x*reach.x+fore.z*reach.y;
                float norm=1/Mathf.Sqrt(1+bend*bend);
                pose.SetColumn(1,(stem+bend*fore)*(size.y*norm));
                pose.SetColumn(2,(fore-bend*stem)*(size.z*norm));
                wood.AddStand(name+"Wood",pose);
                leaves.AddStand(name+"Leaf",pose);
                paired++;
                canopy.Add((ground,radius));
            }

            // Interleaved firs bridge the lower crown line. A strong flush
            // overtops a neighbouring broadleaf in damp pockets. In light
            // gaps grow shorter, scattered successors, not miniature walls.
            foreach (var site in sites)
            {
                var (x,y,room,age,wet,exposed,down,seed,density,fir)=site;
                var foot=Root(x,y);
                var ground=new Vector2(foot.x,foot.z);
                float shade=Shade(ground,out float gap);
                if (gap<1.61f || shade>.77f || density<.15f) continue;
                var draw=new System.Random(unchecked(seed*499+87));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                if (age<.29f && Pick(0,1)>.25f+.88f*age) continue;
                float light=Mathf.Clamp01(1.16f-.83f*shade);
                float support=Mathf.InverseLerp(.94f,3.82f,room);
                float vigor=Mathf.Clamp01(.12f+.72f*age+.28f*support+.20f*wet-.32f*shade);
                // The number of samples before the spire draw depends on light and moisture.
                if (!(vigor>.70f && gap>3.5f && Pick(0,1)<.54f) && Pick(0,1)>=.36f+.26f*wet)
                    _=draw.NextDouble();
                bool spire=age>.54f && gap>3.15f && Pick(0,1)<.24f+.73f*fir;
                string key=spire || fir>.76f ? "Fir" : fir>.49f ? "FirWide" : "LarchWide";
                var native=map.Scale.Get(key);
                float rise=spire ? Pick(2.63f,3.87f) :
                    Mathf.Lerp(.55f,2.36f,vigor)*light*Pick(.78f,1.13f);
                float spread=Mathf.Min(rise*Pick(.88f,1.31f),gap*1.8f/native.WidthM);
                rise=Mathf.Min(rise,1.48f*spread);
                // Preserve the surveyed stems and competition radii.
                // At the same roots expose the high forks to light and
                // compress the overtopped generation under their shelter.
                spread*=spire ? .83f : Mathf.Lerp(1.11f,.89f,density);
                float clearing=Glade(climate,foot,density,Mathf.Clamp01(Opening(map,x,y).magnitude),out float patch);
                rise*=spire ? Mathf.Lerp(1.07f,.86f,clearing) :
                    Mathf.Lerp(.98f,.68f,Mathf.Clamp01(clearing+.41f*shade));
                foot=SeatTree(map,x,y,foot,spread*native.WidthM);
                var up=ValleyTerrain.StandUp(map,x,y,RidgeLayout.Clearance);
                var lean=Vector3.Lerp(Vector3.up,up,.37f)+
                    new Vector3(down.x,0,down.y)*(.06f+.14f*exposed);
                lean=Vector3.Lerp(Vector3.up,lean.normalized,spire ? .36f : .62f);
                var turn=Quaternion.FromToRotation(Vector3.up,lean)*Quaternion.Euler(0,draw.Next(360),0);
                float crown=spread*(spire ? .85f : 1-.28f*density);
                float shelter=Ramp(.17f,.79f,shade+.54f*patch+.18f*wet-.32f*age);
                if (!spire) rise*=1-.44f*shelter;
                var size=ConiferSize(key,crown*native.SourceWidth*.001f,
                    rise*native.SourceHeight*.001f,Pick(.74f,1.08f));
                var pose=Matrix4x4.TRS(foot,turn,size);
                leaves.AddStand(key,pose);
                canopy.Add((ground,native.WidthM*spread*.5f));
            }

            // The original broadleaf pairs must remain first. Give each
            // bole one asymmetric root bed in its own supporting lobe.
            for (int i=0;i<paired;i++)
            {
                var m=leaves.Plants![i].Item2;
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                int y=map.MainY-Mathf.RoundToInt(1000*m.m23);
                if (Room(x,y,out var home)>0)
                    RootBed(leaves,map,home,new Vector2(m.m00,m.m20).normalized,m);
            }

            // Preserve the mixed, paired canopy above. The old dressing
            // pass assumed one species and a rectangular belt. Recruit its
            // young growth at the actual drip lines and contour openings.
            var recruits=new System.Collections.Generic.List<Vector2>();
            float Support(int x,int y)=>Room(x,y,out _);
            void ShoulderRoot(string key,int x,int y,int yaw,Vector3 size,Vector3 up)
            {
                if (FloodedRoot(map,x,y)) return;
                var foot=Root(x,y);
                float shade=Shade(new Vector2(foot.x,foot.z),out float gap);
                if (gap<.23f) return;
                if (key=="NurseryGreen")
                    size=FernCrown(map,foot,ValleyTerrain.PlantEnvelope(key,map.Scale).Shape,size,shade);
                var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }

            // The fern mantle breaks around the actual parent canopies.
            // A low, flowering fringe gathers beyond the drip line.
            foreach (var (centre,radius) in canopy)
            {
                if (radius<.83f) continue;
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(centre.x*1000);
                int y=map.MainY-Mathf.RoundToInt(centre.y*1000);
                var draw=new System.Random(unchecked(x*923+y*717+climate));
                float angle=(float)draw.NextDouble()*2*Mathf.PI;
                int skirts=Mathf.CeilToInt(Mathf.Sqrt(radius*.68f));
                for (int i=0;i<skirts;i++,angle+=2.399963f)
                {
                    float reach=radius*(.38f+.59f*(float)draw.NextDouble());
                    int u=x+Mathf.RoundToInt(1000*reach*Mathf.Cos(angle));
                    int v=y-Mathf.RoundToInt(1000*reach*Mathf.Sin(angle));
                    bool young=i==0 && radius>1.6f;
                    ValleyTerrain.Copse(map,u,v,Mathf.Clamp01(radius*.48f),young,Floor);
                }
            }
            // Drifts crossing the light gaps follow the contour rather
            // than repeating a skirt at every tree. Recruit once per
            // patch of ground, even when adjacent lobes overlap. Keep
            // all fallen material on this same removable stand.
            foreach (var body in map.GroveBodies(bank,index))
            {
                var (wet,exposure,down)=ValleyTerrain.WoodClimate(map,bank,body.X,body.Y);
                var draw=new System.Random(unchecked(climate+body.X*251+body.Y*811+variant*113));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                float angle=down.sqrMagnitude>.0001f ? Mathf.Atan2(-down.x,down.y) : Pick(0,2*Mathf.PI);
                var along=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                var side=new Vector2(-along.y,along.x);
                float bow=Pick(-.54f,.54f),phase=Pick(-.33f,.33f);
                float area=body.Width*.002f*(body.Depth*.002f);
                int count=Mathf.Clamp(Mathf.CeilToInt(area/Mathf.Lerp(39,22,wet)),2,18);
                bool fallen=false,gravel=false,shoulder=false;
                for (int i=0;i<count;i++)
                {
                    float t=2*(i+Pick(.09f,.91f))/count-1;
                    var offset=along*(.89f*t)+side*(phase+bow*t*t+Pick(-.31f,.31f));
                    int x=body.X+Mathf.RoundToInt(offset.x*body.Width);
                    int y=body.Y-Mathf.RoundToInt(offset.y*body.Depth);
                    float room=Room(x,y,out var home);
                    if (room<.53f || home!=body) continue;
                    var foot=Root(x,y);
                    float shade=Shade(new Vector2(foot.x,foot.z),out float gap);
                    float shelter=Mathf.Clamp01(.20f+.63f*wet+.45f*shade-.19f*exposure);
                    // Replace a drift on the exposed shoulder with the
                    // original cut-bank fan. Its axis follows grade across
                    // the union, independent of the lot's orientation.
                    if (!shoulder && gap>1 && exposure>.26f)
                    {
                        var fan=new System.Random(unchecked(climate+x*347+y*71));
                        ShoulderFan(map,x,y,fan,angle,wet>.42f,Support,ShoulderRoot);
                        shoulder=true;
                    }
                    else ValleyTerrain.Copse(map,x,y,shelter,gap>.71f,Floor);
                    if (!gravel && gap>.64f && Pick(0,1)<.30f+.46f*exposure)
                        gravel=Shingle(foot,x,y,room,draw.Next(360),Pick(.22f,.38f));
                    if (!fallen && room>2.1f && gap>.72f && gap<2.6f && Pick(0,1)<.22f)
                        fallen=Windthrow(foot,x,y,room,angle+Pick(-.82f,.82f),Pick(1.73f,3.41f));
                }
            }

            // Only a low cap of broken stone shows through the moss.
            // Check the supported plane at the outside of the cluster,
            // including every native level's independently seated chips.
            bool Shingle(Vector3 foot,int x,int y,float room,int yaw,float width)
            {
                const string key="BeachcombOre";
                const float height=.145f;
                var rock=ValleyTerrain.PlantEnvelope(key,map.Scale);
                float span=rock.Radius*width+rock.Rise*height;
                if (room<span) return false;
                int r=Mathf.CeilToInt(1000*span);
                var up=ValleyTerrain.StandUp(map,x,y,r);
                if (up.y<.96f) return false;
                int level=map.Grade(x,y);
                for (int i=-1;i<=1;i++)
                for (int j=-1;j<=1;j++)
                {
                    int h=map.Grade(x+i*r,y+j*r)-level;
                    if (Mathf.Abs(r*(up.x*i-up.z*j)+h*up.y)>5) return false;
                }
                var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,new Vector3(width,height,width*.68f)));
                return true;
            }

            // A wind-thrown young fir follows its own ground at both
            // ends and between them. Keep the paired harvest sockets
            // upright. No fallen tree can introduce a new cutting target.
            bool Windthrow(Vector3 foot,int x,int y,float room,float angle,float length)
            {
                const string key="Fir";
                var tree=ValleyTerrain.PlantEnvelope(key,map.Scale);
                float radius=Mathf.Min(.55f,.19f*length);
                length=Mathf.Min(length,room-radius);
                if (length<1.46f) return false;
                int dx=Mathf.RoundToInt(length*1000*Mathf.Cos(angle));
                int dy=-Mathf.RoundToInt(length*1000*Mathf.Sin(angle));
                var axis=Root(x+dx,y+dy)-foot+Vector3.up*.11f;
                if (Mathf.Abs(axis.y)>.34f*length || axis.magnitude+radius>room) return false;
                for (int i=1;i<=8;i++)
                {
                    float t=i*.125f;
                    int u=x+Mathf.RoundToInt(dx*t),v=y+Mathf.RoundToInt(dy*t);
                    if (FloodedRoot(map,u,v) || Mathf.Abs(1000*(foot.y+t*axis.y)-map.Grade(u,v))>110) return false;
                    if (Shade(new Vector2(foot.x+axis.x*t,foot.z+axis.z*t),out _)>.85f) return false;
                }
                float spread=radius/tree.Radius;
                var turn=Quaternion.FromToRotation(Vector3.up,axis);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,
                    new Vector3(spread,axis.magnitude/tree.Rise,spread*.84f)));
                WindfallBed(x,y,length,new Vector2(axis.x,axis.z).normalized,
                    unchecked(x*83+y*239+climate),Floor);
                return true;
            }

            void Floor(string key,int x,int y,int yaw,Vector3 size)
            {
                float room=Room(x,y,out _);
                if (room<=0) return;
                var foot=Root(x,y);
                float shade=Shade(new Vector2(foot.x,foot.z),out float gap);
                if (gap<.23f) return;
                float hollow=ForestFlush(climate,foot);
                if (key is "FirWide" or "LarchWide")
                {
                    // Give each generation its own light well. Under
                    // contiguous shade leave the fern and sedge runs
                    // already placed by the same copse in the foreground.
                    var point=new Vector2(foot.x,foot.z);
                    if (gap<.89f || hollow-.41f*shade<.29f) return;
                    foreach (var prior in recruits)
                        if ((point-prior).sqrMagnitude<.91f*.91f) return;
                    var tree=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    float radius=tree.Radius*size.x;
                    float lift=Mathf.Lerp(1.73f,.73f,shade)*Mathf.Lerp(.69f,1,Mathf.Clamp01(hollow));
                    size.y*=lift;
                    float height=tree.Rise*size.y;
                    if (height<.71f) return;
                    var normal=ValleyTerrain.StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*radius)));
                    var axis=Vector3.Lerp(Vector3.up,normal,.24f);
                    var pose=Quaternion.FromToRotation(Vector3.up,axis)*Quaternion.Euler(0,yaw,0);
                    leaves.AddStand(key,Matrix4x4.TRS(foot,pose,size));
                    recruits.Add(point);
                    return;
                }
                // Keep the colony recognisable across several trees.
                // A sheltered terrace carries overlapping upright fronds,
                // the exposed side tapers to shorter sedge and seed heads.
                float flush=Mathf.PerlinNoise(17+foot.x*.14f+foot.z*.06f,climate%197+foot.z*.17f);
                float vigor=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.29f,.73f,
                    .35f*flush+.65f*hollow+.19f*shade));
                if (key=="NurseryGreen")
                {
                    // Keep the full rooted colony for slope, room and
                    // admission. Only its above-ground growth varies.
                    size*=1.18f+1.55f*vigor;
                    size.y*=Mathf.Lerp(.75f,1.33f,vigor)*(1-.34f*shade);
                }
                else if (key=="StrandSedge") size*=1.13f+.91f*vigor;
                else if (shade<.22f && key=="FieldBarley" && yaw%3!=0)
                {
                    // Flowering fans reach into the light between mature
                    // forks. Preserve the sampled height and rooted width.
                    var grass=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    key="NurseryBloom";
                    var flower=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    size=Vector3.Scale(size,new Vector3(grass.Radius/flower.Radius,
                        grass.Rise/flower.Rise,grass.Radius/flower.Radius));
                }
                var native=ValleyTerrain.PlantEnvelope(key,map.Scale);
                // Even the tallest saddle fronds arch out past the top of
                // the rosette. Avoid growing a narrow, upscaled leaf tower.
                if (key=="NurseryGreen")
                    size.y=Mathf.Min(size.y,native.Radius*size.x/native.Rise);
                float width=native.Radius*size.x,rise=native.Rise*size.y;
                var up=ValleyTerrain.StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*width)));
                float fit=Mathf.Min(1,room/(width+rise*new Vector2(up.x,up.z).magnitude));
                float gain=ValleyTerrain.CoastalGrowth(climate,foot,key,shade,1-up.y);
                fit=Mathf.Min(fit,gain);
                if (fit*rise<.18f) return;
                var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                size*=fit;
                if (key=="NurseryGreen")
                    size=FernCrown(map,foot,native.Shape,size,.61f*hollow+.39f*shade);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
            return leaves;
        }

        // A projecting root plate has two very different growing sites.
        // Short sedges run back into the cut, taller ferns
        // bank up below the stones. Sample the same curved shelves on
        // both sides, but clip and retire the two populations separately.
        private static void Cutbank(int side,int seam,int first,int lip,int width,bool standing,
            System.Action<string,int,int,int,Vector3> grow)
        {
            float step=Mathf.Min(first-lip,width)*.001f;
            if (step<=0) return;
            var source=new System.Random(unchecked(59*first+83*seam+lip));
            float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)source.NextDouble());
            float length=Mathf.Min(step,3.9f);
            float reach=Mathf.Min(width*.00023f,1.57f);
            float lean=Pick(-.36f,.36f);
            for (int layer=0;layer<2;layer++)
            {
                bool high=layer==0;
                int clusters=Mathf.CeilToInt((length+1)*(high ? 1.8f : 1.3f));
                for (int i=0;i<clusters;i++)
                {
                    float t=(i+Pick(.04f,.96f))/clusters;
                    float along=length*t+(high ? -.49f : .59f);
                    float curve=Mathf.Sin(4.8f*t+lean);
                    float across=reach*((high ? .53f : -.65f)+.27f*curve+Pick(-.2f,.2f));
                    float age=Pick(.51f,.98f)*(1-.55f*t*t);
                    float radius=Pick(.46f,1.02f)*(high ? 1.21f : .89f);
                    float heading=lean+curve*.66f;
                    bool herb=Pick(0,1)<(high ? .64f : .48f);
                    int count=Mathf.CeilToInt(4+11*radius*radius);
                    for (int j=0;j<count;j++)
                    {
                        float a=j*2.399963f+Pick(-.41f,.41f);
                        float r=Mathf.Sqrt((j+Pick(.04f,.95f))/count);
                        float u=radius*r*Mathf.Sin(a);
                        float v=radius*(.54f*r*Mathf.Cos(a)+.43f*r*r);
                        int x=seam+side*Mathf.RoundToInt(1000*(across+u*Mathf.Sin(heading)+v*Mathf.Cos(heading)));
                        int y=first-Mathf.RoundToInt(1000*(along+u*Mathf.Cos(heading)-v*Mathf.Sin(heading)));
                        float heart=age*(1-r*r);
                        bool blade=(herb && r<.72f) || r>.88f;
                        string key=blade ? "StrandSedge" : "NurseryGreen";
                        float span=(.34f+.74f*heart)*Pick(.64f,1.24f);
                        float rise=(.21f+.53f*heart)*Pick(.74f,1.29f);
                        var size=new Vector3(span,rise,span*Pick(.55f,.97f));
                        int yaw=source.Next(360);
                        if (standing!=(side*(x-seam)>0 && y>=lip)) continue;
                        grow(key,x,y,yaw,ValleyTerrain.MeadowCrown(key,size,heart));
                    }
                }
            }
        }

        // The same two stands shed seed across the open, unblocked
        // terrace. Only low regrowth lives here. Roots and the occupied
        // ground mask use the ordinary strand path, independently of
        // which woodland is standing or which seats have scouted it.
        internal static void WindwardBelt(RidgeMap map,RidgeCoast coast,int apron,
            System.Action<string,int,int,int,Vector3,Vector2?,bool> plant)
        {
            var survey=map.Survey;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var lot in survey.GroveBodies(bank,i))
            {
                int run=ValleyTerrain.WindwardReach(map,lot,includeShort:true);
                if (run==0) continue;
                var (side,seam,first,length)=SharedEdge(map,lot);
                if (side==0) continue;
                int lip=lot.Y-lot.Depth;
                float width=lot.Width*.001f;
                float depth=lot.Depth*.001f;
                float fetch=run*.001f;
                var seed=new System.Random(unchecked(map.Dress(bank)*571+first*31+seam*79+side));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                float phase=Draw(-Mathf.PI,Mathf.PI);
                // One long tongue tapers towards the shore, the other
                // starts in its lee. Shorter returns follow the shoulders
                // around the outer corners instead of blocking the cut.
                bool projects=first>lip;
                if (projects)
                    Cutbank(side,seam,first,lip,lot.Width,false,(key,x,y,yaw,size)=>
                    {
                        if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart && coast.Dry(x,y,apron,apron))
                            plant(key,x,y,yaw,size,null,false);
                    });
                float track=Mathf.Min(fetch+depth*1.7f,fetch*1.46f);
                int groups=Mathf.CeilToInt((track+depth)/2.85f);
                for (int j=0;j<groups;j++)
                {
                    float t=(j+Draw(.09f,.91f))/groups;
                    float near=Mathf.Lerp(-.65f*depth,track,t);
                    float swell=.36f*Mathf.Sin(9*t+phase)+.18f*Mathf.Sin(18*t+phase);
                    float turn=Mathf.SmoothStep(0,1,Mathf.InverseLerp(-.6f*depth,.89f*depth,near));
                    float inset=Mathf.Lerp(2.32f,projects ? .77f : 1.85f,turn)+swell;
                    float along=Draw(1.42f,3.42f);
                    float facing=Draw(-1.32f,1.32f)+side*.36f;
                    float vigour=Mathf.Clamp01(1.12f-.81f*t+Draw(-.26f,.26f));
                    float arm=Draw(.63f,1.22f)*(1.3f+.85f*vigour);
                    // Asymmetric starts around the old leaders have a
                    // broad heart, lobes of new shoots and worn hollows.
                    int buds=seed.Next(3,7);
                    for (int k=0;k<buds;k++)
                    {
                        float azimuth=phase+k*2.399963f+Draw(-.37f,.37f);
                        float lobe=k==0 ? 0 : Draw(.45f,1.31f);
                        float alongAxis=lobe*along*Mathf.Cos(azimuth);
                        float outwards=lobe*arm*Mathf.Sin(azimuth)+.17f*alongAxis*alongAxis;
                        float cx=width*inset+Mathf.Cos(facing)*outwards+Mathf.Sin(facing)*alongAxis;
                        float cy=near+Mathf.Cos(facing)*alongAxis-Mathf.Sin(facing)*outwards;
                        int bx=seam+side*Mathf.RoundToInt(cx*1000);
                        int by=lip-Mathf.RoundToInt(cy*1000);
                        int step=RidgeMap.ReliefPitch/2;
                        var fall=new Vector2(map.Grade(bx-step,by)-map.Grade(bx+step,by),
                            map.Grade(bx,by-step)-map.Grade(bx,by+step));
                        float lean=fall.sqrMagnitude>0 ? Mathf.Atan2(fall.y,fall.x) : facing;
                        float crown=Draw(.69f,1.41f)*(.78f+.57f*vigour);
                        float age=Mathf.Clamp01(.31f+.77f*vigour-.29f*lobe);
                        bool bud=Draw(0,1)<.18f*age;
                        int count=Mathf.CeilToInt(7.9f*crown*crown);
                        for (int b=0;b<count;b++)
                        {
                            float a=azimuth+2.399963f*b+Draw(-.38f,.38f);
                            float r=Mathf.Sqrt((b+Draw(.08f,.92f))/count);
                            // Bend off the fall line into narrow swaths of
                            // sedge, with spreading fans in their shelter.
                            // The lee edge runs out in small separate toes.
                            float tip=r*Mathf.Cos(a);
                            float sweep=r*Mathf.Sin(a);
                            float curl=Mathf.Sin(phase+azimuth)*.71f;
                            float u=crown*(.64f*sweep+curl*tip*tip);
                            float v=crown*tip*(1.61f+.23f*curl);
                            int x=bx+Mathf.RoundToInt(1000*(Mathf.Cos(lean)*u-Mathf.Sin(lean)*v));
                            int y=by+Mathf.RoundToInt(1000*(Mathf.Sin(lean)*u+Mathf.Cos(lean)*v));
                            float shelter=Mathf.Clamp01(.69f-.6f*sweep+.33f*curl);
                            float heart=age*(1-r*r)*shelter;
                            float mix=Draw(0,1);
                            bool blade=sweep>.22f || mix>.62f+.43f*heart;
                            string key=blade ? "StrandSedge" :
                                bud && r<.62f ? "NurseryBloom" : "NurseryGreen";
                            float span=(.48f+.88f*heart)*Draw(.63f,1.17f);
                            float rise=(.23f+.91f*heart)*Draw(.71f,1.24f);
                            var size=new Vector3(span,rise,span*Draw(.56f,.94f));
                            int yaw=seed.Next(360);
                            if (tip>.34f && sweep>-.39f && sweep<.08f) continue;
                            // Outer-facing folds only. Leave an open
                            // throat around the two inner corners. Keep
                            // the public working reserve on the waterline.
                            if (side*(x-seam)<lot.Width*(projects ? .24f : 1) || Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart ||
                                !coast.Dry(x,y,apron,apron)) continue;
                            plant(key,x,y,yaw,ValleyTerrain.MeadowCrown(key,size,heart),null,false);
                        }
                    }
                }
            }
        }

        // Public, immutable contact only. Both the fellable trees and
        // the low surviving verge follow the same length of shared slope.
        internal static (int Side,int Seam,int First,int Length) SharedEdge(RidgeMap map,
            (int X,int Y,int Width,int Depth) lot)
        {
            int side=0,seam=0,first=0,length=0;
            var survey=map.Survey;
            int bank=lot.X<RidgeLayout.OriginX ? 0 : 1;
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var neighbour in survey.GroveBodies(bank,i))
            {
                int dx=lot.X-neighbour.X;
                if (Mathf.Abs(dx)!=lot.Width+neighbour.Width) continue;
                int from=Mathf.Max(lot.Y-lot.Depth,neighbour.Y-neighbour.Depth);
                int to=Mathf.Min(lot.Y+lot.Depth,neighbour.Y+neighbour.Depth);
                if (to-from<=length) continue;
                side=dx>0 ? 1 : -1;
                seam=lot.X-side*lot.Width;
                first=from;
                length=to-from;
            }
            return (side,seam,first,length);
        }

        private static void ShoulderFan(RidgeMap map,int cx,int cy,System.Random shoots,float phase,
            bool flowering,System.Func<int,int,float> roomAt,
            System.Action<string,int,int,int,Vector3,Vector3> place)
        {
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)shoots.NextDouble());
            var grass=ValleyTerrain.PlantEnvelope("StrandSedge");
            var leaf=ValleyTerrain.PlantEnvelope("NurseryGreen");
            var bloom=ValleyTerrain.PlantEnvelope("NurseryBloom");
            // Regeneration follows the contour, not the division
            // between plots. Low fans share the stone with the young
            // trees and bend down-slope across the light openings.
            int r=RidgeMap.ReliefPitch/2;
            var fall=new Vector2(map.Grade(cx-r,cy)-map.Grade(cx+r,cy),
                map.Grade(cx,cy-r)-map.Grade(cx,cy+r));
            fall=fall.sqrMagnitude>0 ? fall.normalized : Vector2.down;
            var cross=new Vector2(-fall.y,fall.x);
            int count=shoots.Next(19,34);
            float fan=Range(1.51f,2.43f);
            for (int j=0;j<count;j++)
            {
                float a=phase+2.399963f*j+Range(-.46f,.46f);
                float age=Mathf.Sqrt((j+.5f)/count);
                float reach=age*Mathf.Cos(a);
                var v=fan*(cross*(reach*1.36f)+fall*(.68f*age*Mathf.Sin(a)+.65f*reach*reach));
                int x=cx+Mathf.RoundToInt(1000*v.x);
                int y=cy+Mathf.RoundToInt(1000*v.y);
                float room=roomAt(x,y);
                if (room<=0) continue;
                bool edge=Mathf.Cos(a+phase)<.36f || age>.78f;
                bool flowers=!edge && age<.44f && flowering;
                var envelope=edge ? grass : flowers ? bloom : leaf;
                float width=Range(.86f,1.53f)*(1-.32f*age);
                float height=Range(.82f,1.65f)*(1-.48f*age);
                var up=ValleyTerrain.StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*width*envelope.Radius)));
                float limit=room-height*envelope.Rise*new Vector2(up.x,up.z).magnitude;
                width=Mathf.Min(width,limit/envelope.Radius);
                if (width<.41f) continue;
                string key=edge ? "StrandSedge" : flowers ? "NurseryBloom" : "NurseryGreen";
                int yaw=shoots.Next(360);
                var size=new Vector3(width,height,width*Range(.62f,.98f));
                place(key,x,y,yaw,size,up);
            }
        }

        // Short, asymmetric beds collect at the visible side of a mature
        // bole. These are part of the woodlot, not the independent strand.
        // Clip every level to its wind allowance before posing on the bank.
        private static void RootBed(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,Vector2 belt,Matrix4x4 m)
        {
            const string key="NurseryGreen";
            var herb=ValleyTerrain.PlantEnvelope(key,map.Scale);
            int cx=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
            int cy=map.MainY-Mathf.RoundToInt(1000*m.m23);
            var draw=new System.Random(unchecked(cx*101+cy*53));
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            float start=Mathf.Atan2(belt.y,belt.x)+Range(-1.4f,1.4f);
            float sweep=Range(1.48f,3.76f);
            float reach=Range(.63f,1.11f);
            int sprouts=Mathf.CeilToInt(reach*sweep/.42f);
            for (int j=0;j<=sprouts;j++)
            {
                float t=(j+.5f)/(sprouts+1);
                float angle=start+sweep*t+Range(-.13f,.13f);
                float d=reach*Range(.65f,1.24f);
                int x=cx+Mathf.RoundToInt(1000*d*Mathf.Cos(angle));
                int y=cy-Mathf.RoundToInt(1000*d*Mathf.Sin(angle));
                float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                float age=Mathf.Sin(t*Mathf.PI)*Range(.6f,1);
                float height=Range(.32f,.49f)+.83f*age;
                float width=(.71f+.91f*age)*Range(.74f,1.18f);
                var yaw=Quaternion.Euler(0,draw.Next(360),0);
                float taper=Range(.71f,1);
                if (room<=0 || FloodedRoot(map,x,y)) continue;
                int r=Mathf.Max(1,Mathf.RoundToInt(500*width*herb.Radius));
                var slope=new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                    map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
                float allowance=room-herb.Rise*height*new Vector2(slope.x,slope.z).magnitude;
                if (allowance<herb.Radius*width*.72f) continue;
                width=Mathf.Min(width,allowance/herb.Radius);
                var foot=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
                var turn=Quaternion.FromToRotation(Vector3.up,slope)*yaw;
                var size=FernCrown(map,foot,herb.Shape,new Vector3(width,height,width*taper),age);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
        }

        private static void WindfallBed(int x,int y,float length,Vector2 along,int seed,
            System.Action<string,int,int,int,Vector3> place)
        {
            var across=new Vector2(-along.y,along.x);
            var seeds=new System.Random(seed);
            float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seeds.NextDouble());
            for (int j=0;j<4;j++)
            {
                int side=j%2==0 ? 1 : -1;
                // The youngest fronds hug the timber. Keep the last
                // growing pocket at the broken tip, not beyond the log.
                var heart=along*(length*(j*.29f+Draw(.03f,.13f)))+across*(side*Draw(.31f,.78f));
                float spread=Draw(.72f,1.21f),phase=Draw(-Mathf.PI,Mathf.PI);
                int count=Mathf.CeilToInt(spread*9);
                for (int i=0;i<count;i++)
                {
                    float r=Mathf.Sqrt((i+Draw(.14f,.86f))/count);
                    float t=i*2.399963f+phase+Draw(-.42f,.42f);
                    float arm=spread*r*Mathf.Cos(t),curl=r*Mathf.Sin(t)+.4f*arm*arm;
                    var d=heart+along*(1.34f*arm)+across*(.67f*curl+.34f*arm*side);
                    int a=x+Mathf.RoundToInt(1000*d.x),b=y-Mathf.RoundToInt(1000*d.y);
                    float age=(1-r*r)*Draw(.61f,1.18f);
                    string key=Draw(0,1)<.51f+.39f*age ? "NurseryGreen" : "StrandSedge";
                    float span=(.63f+.69f*age)*Draw(.81f,1.19f);
                    float rise=(.36f+.78f*age)*Draw(.78f,1.07f);
                    if (key=="StrandSedge") rise*=.73f;
                    var scale=new Vector3(span,rise,span*Draw(.60f,.91f));
                    int yaw=seeds.Next(360);
                    place(key,a,b,yaw,scale);
                }
            }
        }

        // The straight service tubes in ValleyMesh give the right end points
        // but catch long, unbroken highlights on the closest branches. Keep
        // their tapered ring convention, bending and fluting the grain.
        internal static void Limb(ValleyMesh wood, Vector3 start, Vector3 end,
                                  float radius, float taper, int seed)
        {
            Vector3 axis = (end - start).normalized;
            Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) > .94f ? Vector3.forward : Vector3.up).normalized;
            Vector3 v = Vector3.Cross(axis, u);
            int sides = radius > .14f ? 14 : 7;
            int bends = radius > .14f ? 6 : 4;
            float phase = (seed % 113) * 2.4f;
            float bow = Vector3.Distance(start, end) * .082f;
            // Alpha byte 3 selects bark on the field-works material.
            Color fissure = ((Color)new Color32(52, 42, 33, 3)).linear;
            Color bark = ((Color)new Color32(119, 102, 79, 3)).linear;
            int baseCap = wood.Add(start, -axis, fissure);
            int topCap = wood.Add(end, axis, fissure);
            for (int k = 0; k <= bends; ++k)
            {
                float t = k / (float)bends;
                float bend = phase + t * 4.2f;
                Vector3 side = u * Mathf.Cos(bend) + v * Mathf.Sin(bend);
                Vector3 center = Vector3.Lerp(start, end, t) + side * (bow * 4 * t * (1 - t));
                float width = radius * Mathf.Lerp(1, taper, t) * (k == 0 ? 1.21f : 1);
                for (int j = 0; j < sides; ++j)
                {
                    float grain = phase + j * 3.54f;
                    float relief = .48f + .32f * Mathf.Cos(grain) + .19f * Mathf.Sin(grain * 3 + t * 7);
                    float a = j * (Mathf.PI * 2 / sides) + .24f * t + .057f * Mathf.Sin(bend + grain);
                    Vector3 radial = u * Mathf.Cos(a) + v * Mathf.Sin(a);
                    Vector3 normal = (radial + axis * (.06f - .24f * Vector3.Dot(radial, side))).normalized;
                    int index = wood.Add(center + radial * (width * (.84f + relief * .26f)),
                                         normal, Color.Lerp(fissure, bark, relief));
                    int next = j + 1 == sides ? index + 1 - sides : index + 1;
                    if (k == 0) wood.Face(baseCap, next, index);
                    else wood.Face(index - sides, next - sides, next, index);
                    if (k == bends) wood.Face(topCap, index, next);
                }
            }
        }

        static Color Swatch(uint rgb)
            => ((Color)new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0)).linear;

        // Retain the existing wind weight at TEXCOORD0.x. The atlas starts
        // at the twig (.5,0) and runs to the outer bud (.5,1). Kind 1 is
        // broadleaf, 2 conifer. Untagged solid wood and core stay at zero.
        internal static void Spray(ValleyMesh leaves, Vector3 root, Vector3 reach, Vector3 halfWidth,
                                   float sag, uint deep, uint fresh, float sway, int kind)
        {
            Color shade = Swatch(deep), light = Swatch(fresh);
            Vector3 wing = halfWidth.normalized;
            Vector3 axis = reach.normalized;
            Vector3 normal = Vector3.Cross(wing, axis).normalized;
            if (normal.y < 0) normal = -normal;
            float fold = halfWidth.magnitude * (kind == 2 ? .39f : .23f);

            // Each side of the spine slopes away from the midrib. Keep the
            // spine rooted exactly on the wood while its tip curls down.
            for (int row = 0; row < 3; row++)
            {
                float v = row * .5f;
                Vector3 spine = root + reach * v - Vector3.up * (sag * v * v);
                for (int side = -1; side <= 1; side++)
                {
                    float u = .5f + side * .5f;
                    float rim = Mathf.Abs(side);
                    Vector3 point = spine + halfWidth * side - normal * (rim * fold * (.65f + .35f * v));
                    Vector3 n = (normal + wing * (.36f * side) + axis * (.55f * v)).normalized;
                    Color tint = Color.Lerp(shade, light, .07f + .74f * v + .18f * rim);
                    int i = leaves.Add(point, n, tint, new Vector4(v * sway, u, v, kind));
                    if (row == 0 || side == -1) continue;
                    leaves.Face(i - 4, i - 3, i, i - 1);
                    leaves.Face(i - 4, i - 1, i, i - 3);
                }
            }
        }

        internal static void Crown(ValleyMesh leaves, Vector3 center, float radius, int seed)
        {
            var random = new System.Random(seed);
            float Range(float low, float high) => Mathf.Lerp(low, high, (float)random.NextDouble());

            int forks = Mathf.Clamp(Mathf.RoundToInt(2.8f + radius * 2.4f), 4, 8);
            int shoots = radius < 1.08f ? 2 : 3;
            float phase = Range(0, Mathf.PI * 2);
            float sway = Mathf.Clamp(radius * .16f, .09f, .31f);
            uint shade = random.Next(2) == 0 ? 0x253621u : 0x303b1fu;
            for (int i = 0; i < forks; ++i)
            {
                // Short rising forks and longer outer arms form shelves.
                // The dark centre stays continuous under the leaf cutouts.
                float angle = phase + i * 2.4f + Range(-.36f, .36f);
                Vector3 axis = ValleyMesh.Radial(angle);
                Vector3 side = Vector3.Cross(axis, Vector3.up);
                bool inner = i % 4 == 2;
                float rise = inner ? .17f : Range(-.02f, .13f);
                Vector3 joint = center + radius * (axis * Range(.13f, .27f) + Vector3.up * rise);
                leaves.Pipe(center, joint, radius * .017f, 0x534331, 4, .58f, false);
                if (i % 2 == 0)
                    leaves.Bough(Vector3.Lerp(center, joint, .32f), (axis * .33f + Vector3.up * .12f) * radius,
                                 side * (.14f * radius), .062f * radius, shade, 0x526729u, sway * .45f,
                                 Range(-.14f, .14f));

                // An inset spray grows back along each fork at a steeper
                // inclination. This gives depth in oblique and overhead views.
                float roll = Range(.55f, 1.14f) * (i % 2 == 0 ? -1 : 1);
                Spray(leaves, joint, (axis * .38f + side * Range(-.22f, .22f) + Vector3.up * .21f) * radius,
                      (side * Mathf.Cos(roll) + Vector3.up * Mathf.Sin(roll)) * (.27f * radius),
                      radius * Range(.06f, .26f), shade, 0x617c39u, sway * .81f, 1);

                for (int j = 0; j < shoots; ++j)
                {
                    float turn = j == 0 ? 0 : (j == 1 ? 1 : -1) * Range(.67f, 1.45f);
                    float heading = angle + turn + Range(-.22f, .22f);
                    float span = inner ? Range(.09f, .18f) : Range(.14f, .26f);
                    float climb = inner ? Range(.04f, .11f) : Range(-.04f, .1f);
                    Vector3 tip = joint + radius * (ValleyMesh.Radial(heading) * span + Vector3.up * climb);
                    leaves.Pipe(joint, tip, radius * .01f, 0x594830, 3, .31f, false);

                    // The larger promenade trees use metre-scale sprays.
                    // Tilt successive branches independently of the camera.
                    bool trailing = !inner && j == 1 && random.Next(3) == 0;
                    Vector3 reach = ValleyMesh.Radial(heading + Range(-.36f, .36f));
                    float length = radius * Range(.5f, .74f);
                    float pitch = trailing ? -.22f : Range(.08f, .49f);
                    Vector3 along = (reach + Vector3.up * pitch).normalized;
                    Vector3 across = Vector3.Cross(reach, Vector3.up);
                    float tilt = Range(.11f, 1.08f) * ((i + j) % 2 == 0 ? 1 : -1);
                    Vector3 wing = across * Mathf.Cos(tilt) + Vector3.Cross(across, along) * Mathf.Sin(tilt);
                    float sag = length * (trailing ? Range(.24f, .38f) : Range(.11f, .29f));
                    uint fresh = random.Next(4) switch
                    {
                        0 => 0x687d39u, 1 => 0x859447u, 2 => 0x617737u, _ => 0x969944u
                    };
                    Spray(leaves, tip, along * length, wing * (length * Range(.4f, .58f)),
                          sag, shade, fresh, sway, 1);
                }
            }
        }
    }
}
