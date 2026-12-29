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

        // Diagnostic landscape only. Each rotation puts three field treatments
        // in different reaches of one generated map. Rotate at a fixed seed to
        // compare each treatment under the very same lens and illumination.
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal static Vector4 StudyRotation { get; private set; }
        internal static Vector4 StudyField { get; private set; }
        internal static Vector4 StudyFold { get; private set; }

        internal static void SetStudy(Vector4 turns)
        {
            bool off=turns.Equals(Vector4.zero);
            if (!off && !StudyRotation.Equals(Vector4.zero))
                throw new System.InvalidOperationException("Invalid or overlapping landscape rotations.");
            if (!off)
                for (int i=0;i<4;i++)
                    if (!(turns[i]>=1 && turns[i]<=3 && turns[i]==Mathf.Floor(turns[i])))
                        throw new System.ArgumentException("Expected four landscape rotations from 1 through 3.");
            StudyRotation=turns;
            // Metres. Bend across the valley rather than following parcel
            // or tile edges. Blend the neighbouring beds over a third of a span.
            StudyField=off ? default : Projection;
            StudyFold=off ? default : Warp;
        }

        private static float Region(Vector3 world,float turn)
        {
            Vector4 u=Projection, v=Warp;
            float a=turn-world.x*u.x-world.z*u.y-.52f*Mathf.Sin(world.x*v.x+world.z*v.y)
                -.25f*Mathf.Cos(world.x*v.z+world.z*v.w);
            float i=Mathf.Floor(a);
            float start=i-3*Mathf.Floor(i/3)-1;
            float t=Mathf.InverseLerp(u.w,1-u.w,a-i);
            return Mathf.Lerp(start,start==1 ? -1 : start+1,t*t*(3-2*t));
        }

        private static readonly Vector4 Projection=new(1f/260,.4f/260,1,.34f);
        private static readonly Vector4 Warp=new(1f/238,1f/106,1f/133,-1f/211);
#endif

        internal static float StudyAt(Vector3 world,int family)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (StudyRotation.x!=0) return Region(world,StudyRotation[family]);
#endif
            return 0;
        }

        // Fit a whole native crown, in authoring axes. A slender leader
        // can trade height for breadth inside its drip line. At the rim
        // restore the short axis too, so a reverse view does not turn
        // the fork into a blade. Never increase the largest LOD axis.
        private static Vector3 CrownProfile(Vector3 size,float spread,float fullness,float room)
        {
            float major=Mathf.Max(size.x,size.z);
            float side=major;
            if (major<size.y*spread)
            {
                // Conserve the broad elevation area until the available
                // lateral room runs out. Only shorten beyond that point.
                float cap=Mathf.Max(major,Mathf.Min(room,size.y));
                side=Mathf.Min(cap,Mathf.Sqrt(major*size.y*spread));
                size.y=side/spread;
            }
            float scale=side/major;
            return new Vector3(Mathf.Max(size.x*scale,side*fullness),size.y,
                Mathf.Max(size.z*scale,side*fullness));
        }

        // The conifer masters are unit-height. PlantFactor applies the
        // catalogue override, so convert the requested metres to authoring
        // space against the default mesh once, before that final scale.
        private static Vector3 ConiferSize(string key,ref float width,float height,float taper,
            float shade,float edge)
        {
            var tree=ValleyTerrain.PlantEnvelope(key);
            var size=ConiferHabit(key,new Vector3(width/tree.Shape.size.x,height/tree.Rise,
                width*taper/tree.Shape.size.z),shade,edge);
            float room=width/Mathf.Max(tree.Shape.size.x,tree.Shape.size.z);
            width=size.x*tree.Shape.size.x;
            // Keep the already fitted root flare. Let fir spires break
            // the canopy, with low sweeping larch and fuller fir skirts
            // in the shoulders. Compare in native axes, not world metres.
            float reach=Mathf.Clamp01(.66f*edge+.34f*(1-shade));
            float fan=key=="Fir" ? .97f+.12f*reach :
                (key=="FirWide" ? 1.29f : 1.46f)+.25f*reach;
            return CrownProfile(size,fan,.71f+.19f*reach,room);
        }

        // Reallocate a squat recruit's side span to height. Keep the
        // native taper on a tall leader without squeezing the whorls
        // into a string. Neither trade exceeds the longest input axis.
        private static Vector3 ConiferHabit(string key,Vector3 size,float shade,float edge)
        {
            float spread=key=="LarchWide" ? 1.62f : key=="FirWide" ? 1.33f : 1.19f;
            float ceiling=Mathf.Max(1,spread+.18f*edge-.26f*shade);
            float minimum=(key=="Fir" ? .84f : .94f)+.05f*edge;
            float stretch=Mathf.Max(size.x,size.z)/size.y;
            if (stretch<minimum)
            {
                float gain=minimum/stretch;
                return new Vector3(size.x*gain,size.y,size.z*gain);
            }
            if (stretch<=ceiling) return size;
            float fit=Mathf.Sqrt(ceiling/stretch);
            return new Vector3(size.x*fit,size.y/fit,size.z*fit);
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
            // The same seam carries fir above and open forks below. Even
            // a high dry shelf retains pockets of hardwood on its lee.
            return Mathf.Clamp01(.37f+.27f*ridge+.24f*exposure-.32f*wet+
                .85f*(fold-.5f)+.37f*(pocket-.5f));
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

        // Public tidal steel replaces the sliver of open sky a new leader
        // might otherwise grow into. Bend the low bole away from the rail
        // without moving the socket, reducing the crown or changing sight.
        internal static Vector3 TidalLeader(RidgeMap map,int x,int y,int radius,Vector3 axis)
        {
            foreach(ref readonly var deck in map.Survey.TidalSpans)
            {
                int margin=radius+deck.HalfWidth;
                if(x<Mathf.Min(deck.X,deck.TX)-margin || x>Mathf.Max(deck.X,deck.TX)+margin ||
                    y<Mathf.Min(deck.Y,deck.TY)-margin || y>Mathf.Max(deck.Y,deck.TY)+margin)continue;
                // Measure from the nearest point on the oriented deck.
                // A diagonal's axis-aligned envelope also contains open sky.
                float vx=deck.TX-deck.X,vz=deck.Y-deck.TY;
                float length=Mathf.Sqrt(vx*vx+vz*vz);
                if(length<=0)continue;
                vx/=length;
                vz/=length;
                float rx=x-deck.X,rz=deck.Y-y;
                float along=rx*vx+rz*vz,lateral=rz*vx-rx*vz;
                along-=Mathf.Clamp(along,0,length);
                lateral-=Mathf.Clamp(lateral,-deck.HalfWidth,deck.HalfWidth);
                float dx=along*vx-lateral*vz,dz=along*vz+lateral*vx;
                float distance=Mathf.Sqrt(dx*dx+dz*dz);
                if(distance<=0 || distance>=radius) continue;
                float projection=(axis.x*dx+axis.z*dz)/distance;
                float reach=1-Ramp(.29f,.88f,distance/radius);
                float shift=reach*Mathf.Max(0,.21f*axis.y-projection)/distance;
                axis.x+=dx*shift;
                axis.z+=dz*shift;
            }
            return axis;
        }

        private static float ForestFlush(int climate,Vector3 foot) =>
            Mathf.PerlinNoise(63+climate%191+.083f*foot.x+.031f*foot.z,
                78+.097f*foot.z-.034f*foot.x);

        // A seed stand and the runners below it follow the same ledges
        // as exposed stone, continuing across neighbouring planting cells.
        private static (float Run,float Cross) Bedding(RidgeMap map,Vector3 foot)
        {
            var rock=map.Geology;
            return (rock.East*foot.x+rock.North*foot.z+rock.Along,
                rock.North*foot.x-rock.East*foot.z+rock.Across);
        }

        private static float Coppice(RidgeMap map,Vector3 foot,float flush)
        {
            var (run,cross)=Bedding(map,foot);
            float sweep=Mathf.PerlinNoise(21+.039f*run,58+.055f*cross);
            float vein=Mathf.PerlinNoise(34+.051f*run,11+.117f*cross+1.4f*sweep);
            return Ramp(.36f,.65f,.56f*vein+.26f*sweep+.18f*flush);
        }

        private static float Ramp(float low,float high,float value) =>
            Mathf.SmoothStep(0,1,Mathf.InverseLerp(low,high,value));

        private static float BlossomLight(float canopy,float light) =>
            Ramp(.17f,.62f,light)*(1-Ramp(.22f,.71f,canopy));

        internal static bool FlowerBed(RidgeMap map,int x,int y) =>
            BlossomLight(map.WoodlandDensity(x,y)*.001f,map.MeadowLight(x,y)*.001f)>.26f;

        // Read the actual public roof once per colony. Beneath an
        // unbroken crown, fronds keep to fallen wood and pockets of
        // seepage. Between crowns they form a deep, sun-facing bank.
        // A dark earth run or a washed gravel tongue can split the bank.
        internal static (float Duff,float Bank,float Wash) GroundLayer(RidgeMap.Canopy roof,
            float canopy,float light,float wet,float rock,float exposure,float patch,
            float pocket,float wear,float drainage)
        {
            float shelter=roof==RidgeMap.Canopy.Continuous ? 1 :
                roof==RidgeMap.Canopy.Patchy ? .52f : 0;
            float shade=Ramp(.44f,.88f,.64f*shelter+.35f*canopy+.22f*(1-light));
            float lip=Ramp(.05f,.49f,.56f*light+.36f*(1-shelter)+.29f*patch);
            float cut=Ramp(.37f,.85f,.41f*exposure+.61f*rock+.21f*(1-wet));
            float scour=Ramp(.48f,.89f,.62f*drainage+.31f*wet+.18f*(1-patch));
            float wash=Mathf.Max(wear,Mathf.Max(scour,cut)*Ramp(.14f,.75f,1-patch+.24f*rock));
            float transition=roof==RidgeMap.Canopy.Patchy ? 1 :
                Ramp(.07f,.51f,canopy+.37f*pocket+.13f*wet);
            float brush=Ramp(.22f,.74f,.44f*wet+.48f*patch+.32f*pocket-.32f*exposure);
            return (shade,brush*lip*transition*(1-shade)*(1-wash),wash);
        }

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
            // Moist gaps along the last drip line carry the fern bed out
            // into the grass. Keep the channel and the dry sward distinct.
            float rim=Ramp(.12f,.43f,canopy)*(1-Ramp(.49f,.81f,canopy))*Ramp(.86f,2.8f,freeboard);
            duff=Mathf.Max(duff,rim*Ramp(.29f,.69f,.54f*pocket+.56f*moisture-.24f*exposure));
            float basin=(1-Ramp(1.7f,6.6f,freeboard))*Ramp(.23f,.78f,moisture+.25f*pocket);
            seep=Mathf.Max(seep,basin*(1-Ramp(.62f,3.35f,freeboard)));
            duff=Mathf.Max(duff,Mathf.Max(basin,rim)*Ramp(.30f,.69f,.58f*pocket+.61f*moisture));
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
            // A break along a bed catches a whole clump. Across the
            // grain it drops to a low spreading runner in a few steps.
            var (run,cross)=Bedding(map,foot);
            float hollow=Mathf.PerlinNoise(41+climate%83+.12f*run,19+.48f*cross+1.35f*flush);
            float patch=Ramp(.34f,.68f,.65f*hollow+.35f*flush+.43f*(Mathf.Clamp01(moisture)-.47f));
            int seed=unchecked(climate^Mathf.RoundToInt(1000*foot.x)*73856093^
                Mathf.RoundToInt(1000*foot.z)*19349663);
            float age=Mathf.Clamp01(.08f+.81f*patch+.44f*(RootDraw(seed,1)-.49f));
            float arch=RootDraw(seed,2);
            // Two scales of growth. A continuous low runner crosses the
            // wet seam, with taller fronds in knots along the hollow.
            // Leave exposed litter between these knots on the dry side.
            // All three axes stay inside the caller's actual fitted bed.
            float bank=Ramp(.29f,.78f,.54f*patch+.57f*moisture+.21f*(flush-.5f));
            float head=Ramp(.43f,.69f,.54f*hollow+.32f*age+.14f*RootDraw(seed,3));
            float spread=Mathf.Lerp(.66f+.92f*age,1.83f+.37f*arch+.17f*head,bank);
            float width=Mathf.Min(support.x,spread/shape.size.x);
            float depth=Mathf.Min(support.z,width*Mathf.Lerp(.55f+.26f*arch,1.13f-.19f*head,bank));
            float rise=.23f+.14f*age+.11f*(1-arch)+.11f*bank+head*(.34f+.46f*bank);
            float height=Mathf.Min(rise,.73f*width*shape.size.x);
            return new Vector3(width,Mathf.Min(support.y,height/shape.size.y),depth);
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
            float terrace=Ramp(1200,4200,grade-RidgeCoast.Water);
            float armature=terrace>0 ? Coppice(map,foot,seedbed) : 0;
            float edge=terrace*(1-armature);
            int form=shelter+.61f*seedbed+.29f*age+.39f*terrace*armature-.51f*edge>1.05f ? 2 : 1;
            var (name,height,_)=RidgeEast.TreeDesign(form);
            var arm=ValleyTerrain.PlantEnvelope(name+"Leaf").Shape.center;
            float yaw=Mathf.Atan2(towardsWater.x,towardsWater.y)-Mathf.Atan2(arm.x,arm.z);
            float rise=(form==2 ? .36f+.37f*age+.12f*seedbed : .31f+.33f*age+.14f*shelter)*height;
            float spread=form==2 ? .93f : .91f+.25f*shelter;
            // Old high forks on the deep seam, broad lower fans at its
            // ends. Incline the open arm towards the break in the canopy.
            rise*=1+.13f*terrace*armature-.29f*edge;
            spread*=1+.25f*edge+.12f*terrace*armature;
            turn+=terrace*47f*(seedbed-.5f);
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
            // Advance as a ragged, sheltered fringe. Soil depth and
            // prevailing exposure decide which runners survive together.
            // The dry end of the same strand keeps its grass and ferns.
            var foot=new Vector3(x-RidgeLayout.OriginX,grade-65,map.MainY-y)*.001f;
            float flush=ForestFlush(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),foot);
            float exposure=map.WoodlandExposure(x,y)*.001f;
            float drift=Ramp(.37f,.76f,.48f*flush+.41f*shelter+.26f*wood+
                .33f*overstory-.21f*exposure);
            // On the dry fringe a single overstory draw used to raise a
            // whole procession of equally tall spires. Only the heart of
            // a connected patch carries a leader. Let the existing outer
            // sockets grow lower companions. The open rides retain grass.
            float rim=dry*(1-Ramp(.28f,.61f,wood));
            float knot=rim>0 ? Coppice(map,foot,flush) : 0;
            float brood=rim*Ramp(.36f,.78f,.76f*knot+.39f*shelter+.17f*core-.19f*exposure);
            float favour=.40f*brood-.23f*rim*(1-knot);
            if (leader+.29f*shelter+overstory+.16f*drift+favour<.62f*dry+.32f*pasture ||
                overstory<.26f && leader+.46f*drift+favour<.73f+.15f*pasture) return false;
            // Raise a few older seed firs over a wind-combed mantle. Young
            // runners stay low and spread as they approach the grass.
            float shoulder=drift*Ramp(.16f,.79f,leader+.49f*overstory);
            float swept=Ramp(.18f,.75f,.48f*exposure+.34f*core+.42f*(1-dry))*(1-overstory);
            float height=1.02f+.73f*core+leader*(1.45f+3.29f*shelter);
            float spread=1.02f+1.15f*core+leader*(1.16f-.43f*shelter);
            height=Mathf.Lerp(height*(1-.27f*swept),7.3f+2.4f*age+1.1f*shelter,overstory);
            spread=Mathf.Lerp(spread*(1+.23f*swept),3.8f+1.32f*shelter+.81f*core,overstory);
            spread*=1+.27f*shoulder;
            height*=1+.44f*shoulder;
            float head=Ramp(.38f,.83f,.52f*knot+.32f*leader+.49f*overstory);
            // Let the low side of the nursery remain a carpet below
            // a gap. The high side can send up an isolated pioneer.
            float open=map.MeadowLight(x,y)*.001f;
            if (open>.53f && brood<.29f && head<.69f) return false;
            height*=1-rim*(1-head)*.56f;
            height*=1-.38f*open*(1-head);
            spread*=1+brood*(.46f-.23f*head);
            string key=overstory>.58f && drift>.53f && (rim<.5f || head>.79f) ? "Fir" :
                shelter+.34f*(taper-.78f)+.26f*swept>.61f && up.y>.91f ? "LarchWide" : "FirWide";
            var size=ConiferSize(key,ref spread,height,taper,wood,1-drift);
            leader=Mathf.Max(leader,overstory);
            foot=SeatTree(map,x,y,foot,spread);
            if (foot.y<=RidgeCoast.Water*.001f) return false;
            // Patch repaints own only the low plants, not the standing trees.
            if (plants==null) return true;
            var lean=Vector3.Lerp(Vector3.up,up,.34f-.25f*leader);
            if (rim>0)
            {
                var strike=map.Geology;
                var side=new Vector3(strike.North,0,-strike.East);
                lean+=side*((flush-.5f)*rim*(.75f-.54f*head));
            }
            var turn=Quaternion.FromToRotation(Vector3.up,lean)*
                Quaternion.Euler(0,yaw,0);
            plants.AddStand(key,Matrix4x4.TRS(foot,turn,size));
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

        // Neighbours on opposite sides cancel in the light vector but
        // squeeze the same axis. Accumulate their double angles during
        // the existing root search. Keep the height of the competing
        // shoulder separate from the width of the opening.
        private struct CrownSpace
        {
            private Vector2 occupied;
            private float load,shade;
            // Two trees can share actual cover while their limbs occupy
            // different storeys. Keep the strongest such contact during
            // the existing dry-ground search. The same point on the line
            // between roots belongs to both crowns, in metres from each.
            internal Vector2 Neighbour { get; private set; }
            internal float Seam { get; private set; }
            internal float Bond { get; private set; }
            private float lower;

            internal void Meet(Vector2 toward,int radius,float separation,float slope,float rise)
            {
                if (separation>=1 || slope<=.5f) return;
                // Near-level crowns still compete sideways. With enough
                // headroom, one fork can spread above the next instead.
                float room=Ramp(.035f,.37f,Mathf.Abs(rise));
                float bond=room*(1-Ramp(.81f,1,separation))*slope;
                if (bond<=Bond) return;
                Bond=bond;
                Neighbour=toward;
                Seam=.001f*radius*separation;
                lower=rise>0 ? 1 : 0;
            }

            internal void Include(Vector2 toward,float contact,float rise)
            {
                occupied+=new Vector2(toward.x*toward.x-toward.y*toward.y,
                    2*toward.x*toward.y)*contact;
                load+=contact;
                shade=Mathf.Max(shade,contact*Ramp(-.26f,.46f,rise));
            }

            // Keep the lateral squeeze separate from the bearing. When
            // two crowns share a seam, direct the fork along it without
            // narrowing the whole stand for being on different levels.
            internal (Vector2 Along,float Yaw,float Strength) Corridor(Vector2 opening)
            {
                float length=occupied.magnitude;
                if (length<=.06f && Bond==0) return default;
                float t=.5f*Mathf.Atan2(occupied.y,occupied.x);
                var free=new Vector2(-Mathf.Sin(t),Mathf.Cos(t));
                float strength=Ramp(.06f,.69f,length/Mathf.Max(1,load));
                float yaw=-t*Mathf.Rad2Deg;
                if (Vector2.Dot(free,opening)<0)
                {
                    free=-free;
                    yaw+=180;
                }
                if (Bond>0)
                {
                    // Arch the high fork across the join. Its companion
                    // follows the sunny flank and grows out from under it.
                    var flank=new Vector2(-Neighbour.y,Neighbour.x);
                    if (Vector2.Dot(flank,opening)<0) flank=-flank;
                    var reach=lower>0 ? flank-Neighbour*.28f : Neighbour+flank*.23f;
                    float blend=Bond/(Bond+strength*(1-Bond));
                    yaw=Mathf.LerpAngle(yaw,Mathf.Atan2(reach.x,reach.y)*Mathf.Rad2Deg,blend);
                    free=new Vector2(Mathf.Sin(yaw*Mathf.Deg2Rad),Mathf.Cos(yaw*Mathf.Deg2Rad));
                }
                return (free,yaw,strength);
            }

            // A fork can reach lengthwise between neighbours while its
            // short side yields. The fir keeps a narrow leader. Low
            // larches and island trees spread beneath overtopping stems.
            // Work inside the existing native LOD envelope on every axis.
            internal Vector3 Fit(Vector3 size,bool forward,float aisle,float leader,
                float clearance,bool spire)
            {
                if (load==0) return size;
                float joined=Ramp(.06f,1.48f,load);
                float low=shade*(1-leader);
                // Retain the long branches of mature hardwoods. A
                // uniformly closed stand separates mainly in height,
                // rather than opening holes through its entire canopy.
                float across=1-.36f*aisle-.13f*joined*(1-aisle)*(.44f+.56f*low);
                float along=1-joined*((spire ? .11f : 0)+.06f*(1-leader))*(1-.71f*aisle);
                // A vertical gap releases the long arm from competition.
                // Keep an irregular, sweeping second tier beneath it. Stay
                // inside the fitted native axes and the original LOD span.
                float x=size.x*(forward ? across : along);
                float z=size.z*(forward ? along : across);
                float floor=Mathf.Max(x,z)*clearance;
                float y=Mathf.Min(size.y,Mathf.Max(floor,size.y*(1-low*(spire ? .21f : .37f))));
                if (Bond==0) return new Vector3(x,y,z);
                float limit=Mathf.Max(y,Mathf.Max(x,z));
                float breadth=1-.26f*lower;
                size.x=Mathf.Lerp(x,Mathf.Min(limit,size.x*(forward ? breadth : 1)),Bond);
                size.z=Mathf.Lerp(z,Mathf.Min(limit,size.z*(forward ? 1 : breadth)),Bond);
                floor=Mathf.Max(size.x,size.z)*clearance;
                size.y=Mathf.Min(Mathf.Min(size.y,limit),Mathf.Max(floor,y*(1-Bond*lower*(spire ? .14f : .23f))));
                return size;
            }
        }

        // Build once for this planting pass. Each survey root occupies one
        // row, including the small neighbours of old trees. A 12 m bin is
        // only a lookup accelerator. A tree may face a gap on one side and
        // be overtopped on the other, even within a single bin.
        private sealed class SeedTrees
        {
            private const int Reach=12000; // mm, across two mature drip lines
            private readonly int west,north,columns,rows;
            private readonly int[] first;
            internal readonly (int X,int Y,int Radius,int Seed,int Grade,int Next)[] Roots;

            internal SeedTrees(RidgeMap map)
            {
                west=RidgeLayout.OriginX-map.Margin;
                north=map.Top;
                columns=2*map.Margin/Reach+3;
                rows=(map.Bottom-north)/Reach+3;
                first=new int[columns*rows];
                // HighlandForest enumerates the same immutable survey array.
                // Size the transient table exactly, with no per-bin capacity.
                int count=0;
                foreach (var _ in map.HighlandForest()) count++;
                Roots=new (int,int,int,int,int,int)[count];
                int at=0;
                foreach (var (x,y,r,seed) in map.HighlandForest())
                {
                    int index=Index(x,y);
                    Roots[at]=(x,y,r,seed,map.Grade(x,y),first[index]);
                    first[index]=++at;
                }
            }

            private int Index(int x,int y)=>Mathf.Clamp((y-north)/Reach+1,1,rows-2)*columns+
                Mathf.Clamp((x-west)/Reach+1,1,columns-2);

            // The strongest parent and nearest interlocking bough set the
            // direction of a sheltered bed. All competing crowns contribute
            // to the light gap. Opposing crowns close the sky even when
            // their horizontal pulls cancel. Reject cliffs and wet cuts.
            internal (Vector2 Under,Vector2 Link,Vector2 Gap,float Pressure,int Parent,float Rank,
                Vector2 Companion,int Standard,float RelativeSize,CrownSpace Space) Shelter(
                RidgeMap map,int x,int y,int radius,int height,int seed)
            {
                int index=Index(x,y);
                float best=0,bond=0,weight=0;
                var space=new CrownSpace();
                // The strongest seed source on this slope groups several
                // crowns. It is a real survey stem, independent of iteration
                // order and of which neighbouring trees a viewer can see.
                static float Vigor(int r,int key) => r*(.78f+.22f*RootDraw(key,137));
                int parent=seed;
                float own=Vigor(radius,seed),strongest=own;
                Vector2 pull=default,link=default,gap=default,companion=default;
                // At a clearing the neighbouring tree can stand beyond
                // the reach of the present young crown. Rank once across
                // the width of an open-grown pair on the same shelf.
                int standard=seed;
                float standing=own,nearest=0;
                for (int j=-1;j<=1;j++)
                for (int i=-1;i<=1;i++)
                for (int row=first[index+j*columns+i];row!=0;row=Roots[row-1].Next)
                {
                    var p=Roots[row-1];
                    int dx=p.X-x,dz=y-p.Y;
                    int d2=dx*dx+dz*dz;
                    if (d2>=Reach*Reach || d2==0) continue;
                    float d=Mathf.Sqrt(d2);
                    float ratio=p.Radius/(float)radius;
                    float slope=1-Ramp(.22f,.67f,Mathf.Abs(height-p.Grade)/d);
                    float separation=d/(p.Radius+radius);
                    float joint=(1-Ramp(.82f,1.65f,separation))*slope;
                    float shade=Ramp(1,1.63f,ratio)*(1-Ramp(p.Radius,Reach,d))*slope;
                    bool pair=d<8750 && slope>.68f;
                    if ((!pair && joint<=0 && shade<=0) || map.RiverWet(x+dx/2,y-dz/2)) continue;
                    var toward=new Vector2(dx,dz)/d;
                    float other=Vigor(p.Radius,p.Seed);
                    if (pair)
                    {
                        if (other>standing || other==standing && p.Seed<standard)
                        {
                            standing=other;
                            standard=p.Seed;
                        }
                        float contact=other/d;
                        if (contact>nearest) { companion=toward; nearest=contact; }
                    }
                    if (joint<=0 && shade<=0) continue;
                    float strength=other*slope*(1-.46f*Ramp(p.Radius,Reach,d));
                    if (strength>strongest || strength==strongest && p.Seed<parent)
                    {
                        strongest=strength;
                        parent=p.Seed;
                    }
                    float influence=Mathf.Max(shade,joint*Ramp(.42f,1.23f,ratio));
                    // Actual overlap of the two drip lines, in survey mm.
                    // Equal radii on different terraces have distinct
                    // upper storeys. Compare grade plus relative vigour.
                    float overlap=influence*(1-Ramp(.63f,1.12f,separation));
                    if (overlap>0)
                    {
                        float rise=(p.Grade-height+2*(other-own))/(p.Radius+radius);
                        space.Include(toward,overlap,rise);
                        space.Meet(toward,radius,separation,slope,rise);
                    }
                    gap-=toward*influence;
                    weight+=influence;
                    if (joint>bond) { bond=joint; link=toward*joint; }
                    if (shade>best) { best=shade; pull=toward*shade; }
                }
                return (pull,link,Vector2.ClampMagnitude(gap,1),Ramp(.23f,2.3f,weight),
                    parent,own/strongest,companion,standard,own/standing,space);
            }
        }

        // Ground structure reaches through the canopy. Water and duff
        // collect on shaded shoulders. Bare ground reappears along sunlit
        // scree and in scour channels. Sheltered falls collect litter.
        private static float Seedbed(Vector3 foot,float wet,float exposure,float light,
            float density,float flush)
        {
            float colluvium=.58f*exposure+.44f*light+.21f*(1-flush);
            float humus=.66f*wet+.42f*density+.31f*flush;
            float pool=1-Ramp(1.7f,6.6f,foot.y-RidgeCoast.Water*.001f);
            return Mathf.Clamp(1.72f*(colluvium-humus)-.31f*wet*pool,-1,1);
        }

        // One public root per surveyed highland tree. This layer grows at
        // map preparation, including both banks. It has no harvest sockets.
        internal static void HighlandStand(RidgeMap map,ValleyMesh plants)
        {
            var parents=new SeedTrees(map);
            foreach (var (x,y,radius,seed,stem,_) in parents.Roots)
            {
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
                var (under,link,well,pressure,parent,rank,companion,standard,relative,space)=
                    parents.Shelter(map,x,y,radius,stem,seed);
                float cover=under.magnitude;
                float sun=map.MeadowLight(x,y)*.001f;
                float joint=link.magnitude;
                float groveMass=Ramp(.30f,.81f,.43f*density+.23f*(1-sun)+.52f*joint+
                    .21f*wet-.17f*exposure);
                float rim=companion==Vector2.zero ? 0 :
                    StandEdge(radius,up.y,density,sun,seed==standard);
                var (age,margin,opening)=Crown(map,plants,foot,up,radius,season,wet,exposure,down,
                    density,flush,seed,x,y,false,under,groveMass,well,pressure,sun,parent,rank,
                    rim,companion,relative,standard,space);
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
                float soil=Seedbed(foot,wet,exposure,sun,density,flush);
                float moss=Mathf.Max(0,-soil), scree=Mathf.Max(0,soil);
                pocket=Mathf.Clamp01(pocket+.43f*moss-.34f*scree);
                bool grove=pocket>.36f;
                bool upland=foot.y>12 && exposure>.38f;
                // Follow connected drip lines with bracken. In a meadow
                // opening the same bed spreads out into a low flowering
                // margin. Leave the darkest ground between boles as duff.
                float lip=Ramp(.21f,.74f,.58f*margin+.49f*sun+.34f*flush-.37f*cover);
                float bankGrowth=Ramp(.29f,.77f,.48f*joint+.38f*pocket+.37f*margin+.26f*vigor-
                    .27f*groveMass*(1-margin));
                float bedMass=bankGrowth*(.54f*floor.Bracken+.46f*pocket);
                bool flowering=Pick(0,1)<floor.Blossom*(.29f+.52f*margin+.32f*lip)*(1-cover);
                bool scrub=Pick(0,1)<(.06f+.31f*vigor+.11f*margin-.19f*density+.18f*bedMass)*
                    Ramp(.16f,.65f,joint+.37f*cover+.31f*groveMass)*(1-lip);
                float mantle=Mathf.Lerp(3.92f*vigor,1.53f+2.44f*vigor,margin);
                float shared=Ramp(.18f,.75f,cover+.56f*joint+.28f*groveMass-.44f*age);
                mantle=Mathf.Min(4,Mathf.Max(.36f+3.32f*Mathf.Max(lip,bedMass),
                    mantle*(.61f+.62f*bankGrowth)*(1-.37f*shared)));
                // A log carries a second rank of ferns. On a dry fan use
                // the same sockets for a stone train and its flowering rim.
                float deposit=Ramp(.35f,.72f,.42f*curl+.35f*exposure+.52f*flush);
                float mat=moss*Ramp(.24f,.71f,.48f*shade+.62f*flush+.31f*wet);
                // The same seed swath that raises the sheltered trees
                // sends a broken rank of runners below their light edge.
                float edge=lip*(1-Ramp(.36f,.72f,density))*(1-scree);
                float tongue=edge>0 ? edge*Ramp(.22f,.74f,.64f*Coppice(map,foot,flush)+
                    .39f*wet+.18f*flush-.22f*exposure) : 0;
                // A blowdown opens a shaft through the upper layer.
                // Connect the foot of the old tree to raised fronds
                // on its dark side and young runners on the light side.
                float breakage=Ramp(.24f,.76f,.39f*margin+.42f*age+.27f*curl+.18f*exposure-.22f*cover);
                float runnerBed=lip*Ramp(.27f,.73f,.49f*wet+.36f*curl+.40f*flush-.20f*exposure);
                // Use measured competition between neighbouring crowns,
                // including opposing limbs that cancel the lean vector.
                float ceiling=Ramp(.26f,.86f,pressure+.33f*cover+.19f*joint);
                float interior=ceiling*Ramp(.27f,.79f,density+.26f*shade-.63f*sun);
                float fringeMass=Ramp(.17f,.81f,.52f*margin+.48f*lip+.33f*joint+
                    .31f*Mathf.Abs(rim)-.28f*scree)*(1-interior);
                runnerBed=Mathf.Max(runnerBed,fringeMass*Ramp(.23f,.77f,.63f*wet+.45f*flush+.26f*curl));
                tongue=Mathf.Max(tongue,runnerBed*(1-scree));
                mat=Mathf.Max(mat,breakage*bankGrowth*Ramp(.16f,.59f,.70f*shade+.40f*wet));
                mat=Mathf.Max(mat,.86f*tongue);
                extension=Mathf.Lerp(extension,.97f,tongue);
                flowering&=runnerBed<.69f;
                mantle=Mathf.Lerp(mantle,3.9f,mat);
                mantle=Mathf.Lerp(mantle,1+2.8f*deposit,scree);
                flowering=flowering || RootDraw(seed,121)<scree*lip*(1-cover)*.74f;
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
                bool crossing=shoots>=2 && lip<.65f && scree<.66f && tongue<.43f &&
                    (cover>.27f || joint>.48f-.22f*bedMass && margin<.77f);
                if (crossing)
                {
                    // A slanting bed links the young stem to its seed tree.
                    // A few low fronds remain at the stem on the open side.
                    var inner=cover>.27f ? under/cover : link/joint;
                    along=new Vector2(-inner.y,inner.x);
                    outwards=inner;
                    centre=inner*(.63f+reach*(.36f+.48f*extension+.22f*bedMass))+along*bend;
                    span*=.81f+.31f*bedMass;
                }
                else if (shoots>=2 && (margin>.36f || exposure>.57f || tongue>.36f) &&
                    Skirt(map,x,y,opening,down,bend,extension,density,out var bed,out var run,out toe))
                {
                    trail=true;
                    centre=bed;
                    along=run;
                    outwards=new Vector2(run.y,-run.x);
                    pocket=Mathf.Clamp01(pocket+.34f*toe);
                    span*=.87f+.37f*tongue;
                }
                if (!crossing)
                {
                    span*=1+.43f*lip;
                    if (!trail) centre+=outwards*(.52f*lip*reach);
                }
                // A green shelf and a root torn out of the bank can belong
                // to the same tree. The shelf is a destination for runners,
                // never the socket for the buttress. Even a dry lip sheds
                // soil from its older roots where the face falls away.
                int beforeWood=plants.Plants?.Count??0;
                bool nurse=false,rock=false;
                float erosion=Ramp(.09f,.43f,down.magnitude);
                float lipLoss=Mathf.Max(erosion,Mathf.Max(toe,fringeMass));
                float veteran=Ramp(1.69f,3.55f,reach);
                float tear=Ramp(.26f,.84f,.47f*lipLoss+.39f*margin+.37f*breakage+
                    .21f*flush-.31f*interior);
                // Scoured banks put the roots of the oldest standing trees
                // on display. Spend an existing low-plant slot on a fitted
                // root plate before placing the loose wood and fern fans.
                bool oldBank=seed==standard && erosion>.19f && veteran>.23f &&
                    (margin>.31f || sun>.41f || toe>.26f);
                var ray=Vector2.zero;
                if (shoots>=3 && (oldBank || rim>.58f || RootDraw(seed,179)<tear*(.13f+.62f*veteran)))
                {
                    var face=opening+down*1.42f+(trail ? centre.normalized*.48f : outwards*.23f);
                    if(oldBank) face=Vector2.Lerp(face,down.normalized,.58f);
                    ray=Buttress(map,plants,x,y,face,reach,seed,mat);
                }
                bool rootArm=ray!=Vector2.zero;
                bool relic=margin>.35f && age>.25f && flush+.34f*toe>.36f ||
                    trail && tongue>.46f && age>.24f;
                float blowdown=Ramp(.41f,.78f,.44f*age+.33f*joint+.37f*exposure+.24f*toe);
                float fall=(.08f+.27f*age+.37f*blowdown+(relic ? .24f : 0)+.46f*mat+.24f*breakage)*(1-.86f*scree);
                if (!rootArm && shoots>=3 && (grove && density>.51f || relic || mat>.43f && age>.24f) &&
                    Pick(0,1)<fall &&
                    (!trail || PublicSeedbed(map,x+Mathf.RoundToInt(centre.x*1000),
                        y-Mathf.RoundToInt(centre.y*1000),out _,out _)))
                {
                    float length=relic ? Pick(2.82f,4.36f) : Pick(3.26f,5.74f);
                    // Older buried stems span the damp bed. Where the
                    // full log bridges uneven rock, try the shorter broken
                    // section across the slope with the same seat checks.
                    length*=1+.31f*mat*age;
                    nurse=FallenFork(map,plants,x,y,centre,along,length,false,mat);
                    if (!nurse && (mat>.44f || toe>.33f))
                    {
                        length*=.71f;
                        var across=down.sqrMagnitude>.0001f ? new Vector2(-down.y,down.x).normalized : outwards;
                        nurse=FallenFork(map,plants,x,y,centre,across,length,false,mat);
                        if (nurse)
                        {
                            along=across;
                            outwards=new Vector2(across.y,-across.x);
                        }
                    }
                    if (nurse) span=length*.52f;
                }
                if (!nurse && !rootArm && shoots>=3 && Pick(0,1)<.16f+.32f*exposure+.82f*scree*deposit)
                {
                    int u=x+Mathf.RoundToInt(centre.x*1000),v=y-Mathf.RoundToInt(centre.y*1000);
                    rock=WoodBed(map,u,v,out _) && ValleyTerrain.SettledChips(map,plants,u,v,
                        Pick(.42f,.76f)+.38f*scree*deposit,orientation,Pick(.58f,.91f));
                }
                // FallenFork can fit a second fragment. Charge both pieces
                // to this colony even when its second socket lies off axis.
                shoots-=(plants.Plants?.Count??0)-beforeWood;
                // Leave the long views under the roof open. Group the
                // surviving fans against a buttress or on one side of a
                // windfall so the actual soil and litter show between.
                if (interior>.33f)
                {
                    float shelterBed=nurse || rootArm ? .61f : rock ? .37f : .15f;
                    float retain=1-interior*(1-shelterBed)*(.82f+.18f*(1-pocket));
                    shoots=Mathf.Min(shoots,Mathf.FloorToInt(shoots*retain+RootDraw(seed,194)));
                    scrub=false;
                    flowering=false;
                    span*=1-.43f*interior;
                    if (!nurse && !rootArm && !rock && !trail)
                        centre=Vector2.Lerp(centre,outwards*(.21f+.26f*reach),interior);
                }
                // Trade two shoots for the wood and leaf of one young
                // fork where a dry shelf reaches beyond its parent crown.
                // Use the same public seedbed, seat and wall checks as
                // the strand. Retain two or more rooted fans at its foot.
                if (trail && !nurse && !rootArm && !rock && shoots>=4 &&
                    tongue>.37f && centre.sqrMagnitude>13f && RootDraw(seed,170)<tongue &&
                    PoolTree(map,plants,x+Mathf.RoundToInt(centre.x*1000),
                        y-Mathf.RoundToInt(centre.y*1000),centre,.27f+.16f*toe,
                        .15f+.28f*RootDraw(seed,171),37f*bend))
                {
                    shoots-=2;
                    scrub=false;
                    span*=.68f;
                }
                // Let a few young trees grow beside the log instead of
                // replacing the tallest fern in every thicket.
                int recruit=scrub && shoots>1 ? (trail || bend>=0 ? shoots-1 : 0) : -1;
                float sunny=lip*Ramp(.16f,.64f,sun+.26f*exposure-.38f*wet)*(1-cover);
                float seepage=Ramp(.19f,.73f,.58f*wet+.27f*mat+.32f*bedMass-.38f*scree);
                // The shared drip line runs between actual roots. Carry
                // low runners along its lit side, leaving the dark floor
                // and the far side of the opening free. Keep fitted log,
                // rock, buttress, sapling and ledge beds at their sockets.
                float bankRun=trail || nurse || rootArm || rock || recruit>=0 || shoots<2 ? 0 :
                    space.Bond*(1-interior)*(1-scree);
                var flank=new Vector2(-space.Neighbour.y,space.Neighbour.x);
                if (Vector2.Dot(flank,opening+down)<0) flank=-flank;
                for (int i=0;i<shoots;i++)
                {
                    // Stagger two overlapping ranks. On the inside of the
                    // bend a bank of raised fans covers the low runners.
                    float t=2*(i+Pick(.22f,.78f))/shoots-1;
                    float core=1-t*t;
                    bool fringe=(i&1)==0;
                    float side=fringe ? 1 : -1;
                    float back=nurse ? side*Pick(.37f,.61f)*(1+.41f*mat) :
                        rock ? side*Pick(.32f,.58f)+.36f*t*t :
                        (.23f+.27f*reach)*t*t+bend*t+side*Pick(.17f,.51f);
                    var delta=centre+along*(span*t)+outwards*back;
                    // Keep a crown-side rosette and a trailing runner on
                    // longer banks. Neighbouring stands share the same
                    // strike, with daylight left between shelf pockets.
                    if (rootArm)
                    {
                        // Keep one open face on the scanned roots. A crooked
                        // rank of fronds runs to their tips, with a separate
                        // low tongue beyond the plate on a longer shelf.
                        float alongRoot=.63f+.45f*t;
                        var skirt=new Vector2(-ray.y,ray.x);
                        // Colonise the shaded joint. Leave the sunward arm
                        // and enough bare earth to read the broken fork.
                        if(Vector2.Dot(skirt,opening+down)>0) skirt=-skirt;
                        delta=ray*alongRoot+skirt*(.39f+.16f*core+.11f*bend);
                        if (trail && shoots>1 && i==shoots-1)
                            delta=centre+along*(bend*.38f*span);
                        else if (trail && shoots>2 && i==shoots-2)
                            delta=Vector2.Lerp(delta,centre,.48f);
                    }
                    else if (crossing && !rock && !nurse)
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
                    if (bankRun>0)
                    {
                        float progress=.62f+.44f*t;
                        var frond=space.Neighbour*(space.Seam*progress)+
                            flank*(.29f+.21f*side+core*(.37f+.19f*space.Seam)+.28f*bend*t);
                        delta=Vector2.Lerp(delta,frond,bankRun);
                    }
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
                        var size=ConiferSize(tree,ref spread,rise,taper,cover,freedom);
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
                        .32f+.24f*RootDraw(seed,i+93)+(upland ? .11f : 0)+.55f*scree-.29f*mat);
                    string key=blossom ? "NurseryBloom" : fern ? "NurseryGreen" : "StrandSedge";
                    float runner=trail && i==0 ? .69f : Mathf.Lerp(.61f,1.28f,RootDraw(seed,i+71));
                    float habit=key=="NurseryGreen" ?
                        Mathf.Lerp(.81f,fringe ? 1.27f : 1.85f,core)*(.84f+.23f*pocket)*runner :
                        .54f+.32f*extension+.24f*floor.Rush;
                    if (fern && !blossom)
                    {
                        strength=Mathf.Clamp01(strength+.24f*shade);
                        habit*=1+.37f*mat*core;
                    }
                    // Fans shelter against a root plate or a fallen trunk.
                    // A stony patch collects moisture only at its low edge.
                    float lee=Mathf.Clamp01(.41f*pocket+.31f*floor.Bracken+.25f*shade+.18f*core+
                        (nurse || rootArm ? .27f : rock ? .26f*side : 0));
                    float cushion=Mathf.Clamp01(.66f*margin+.43f*core+(nurse || rootArm ? .29f : 0)+
                        .44f*tongue);
                    if (!blossom)
                    {
                        float bankWeight=fringeMass*core*(fringe ? .35f : 1);
                        strength=Mathf.Lerp(strength,.98f,bankWeight);
                        cushion=Mathf.Max(cushion,bankWeight);
                        habit=Mathf.Lerp(habit,fern ? 1.77f : .92f,bankWeight);
                        habit*=1-.55f*interior;
                        if (rootArm) habit*=.61f+.32f*core;
                    }
                    // Spread the runners sideways without doubling their
                    // height when WildFan thickens the hummock.
                    habit*=1-(fern && !blossom ? .09f : .30f)*cushion;
                    if (!blossom) habit*=1+(fern ? .19f*core*bedMass : 0)-.26f*lip;
                    // Keep the fitted sockets and the opening under the
                    // trees. Low wet runners follow the bank, with one
                    // taller rank on the inside. Sunny sprays fan out
                    // over shorter grass at the lip instead of a hedge.
                    if (blossom) habit*=1+sunny*(.34f*core-.12f);
                    else if (fern) habit*=1-seepage*(fringe ? .31f : .08f)-.18f*sunny;
                    else habit*=1-sunny*(.33f-.16f*core);
                    float fan=trail || crossing || seepage>.48f ?
                        Mathf.Atan2(along.x,along.y)*Mathf.Rad2Deg : orientation;
                    float arcWidth=Mathf.Lerp(62,22,seepage);
                    ValleyTerrain.WildFan(map,plants,key,u,v,grade,strength,shade,habit,
                        Pick(.53f,.94f),fan+Pick(-arcWidth,arcWidth)+(fringe ? 180 : 0),lee,meadow:false,cushion:cushion);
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

        // Both native levels have their high intertwined ribs on the -Z
        // side. Turn those ribs into the break and leave the +Z shoulder
        // for bracken. A broken ledge may only carry the shorter fan. Both
        // attempts start at the living tree's exact survey / cutting socket.
        private const float MinButtress=1.55f; // metres of dry ground
        private static Vector2 Buttress(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 face,float room,int seed,float mat)
        {
            if (room<MinButtress || face.sqrMagnitude<.001f) return default;
            float span=Mathf.Min(room,2.41f+.91f*RootDraw(seed,181));
            var cross=new Vector2(-face.y,face.x);
            float swing=.16f+.36f*RootDraw(seed,182);
            for (int i=0;i<2 && span>=MinButtress;i++)
            {
                var axis=(face+cross*swing).normalized;
                var ray=axis*span;
                if (FallenFork(map,plants,x,y,.5f*ray,axis,span,true,mat)) return ray;
                span*=.72f;
                swing-=.84f;
            }
            return default;
        }

        // Deadwood shares its owner and visibility with the surrounding bed.
        // Both scans run along local +Y with the planted face towards +X.
        internal static bool FallenFork(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 centre,Vector2 along,float length,bool rootArm,float mat=0)
        {
            bool Bed(Vector2 p,out Vector3 foot)
            {
                int u=x+Mathf.RoundToInt(p.x*1000),v=y-Mathf.RoundToInt(p.y*1000);
                foot=default;
                if (!WoodBed(map,u,v,out int grade)) return false;
                foot=new Vector3(u-RidgeLayout.OriginX,grade-65,map.MainY-v)*.001f;
                return true;
            }

            // Sample the same forest region for the entire fall. Only its
            // visual profile changes, without advancing the stand's RNG.
            if (!Bed(centre,out var heart)) return false;
            float region=map.WoodlandExposure(x+Mathf.RoundToInt(centre.x*1000),
                y-Mathf.RoundToInt(centre.y*1000))*.001f;
            int draw=unchecked(x*109+73*y);
            float gap=Mathf.Max(0,-region),storm=Mathf.Max(0,region);
            const float seatTolerance=.082f; // metres either side of the chord
            float decay=0;
            if (!rootArm)
            {
                float flush=ForestFlush(map.Dress(heart.x<0 ? 0 : 1),heart);
                float wash=Mathf.InverseLerp(4.6f,.37f,heart.y-ValleyFall.Water);
                decay=Mathf.Clamp01(.73f*flush+.49f*wash);
            }
            bool Seat(Vector2 a,Vector2 run,float span,bool roots,float thickness)
            {
                var delta=run*span;
                if (!Bed(a,out var start) || !Bed(a+delta,out var tip)) return false;
                var axis=tip-start;
                // A living root grips a steeper bank than a loose log can
                // rest on. Check the normal of the full support plane below.
                float maxGrade=roots ? .86f : .48f;
                if (Mathf.Abs(axis.y)>maxGrade*span) return false;
                float drop=0;
                for (int j=1;j<8;j++)
                {
                    float t=j*.125f;
                    if (!Bed(a+delta*t,out var seat)) return false;
                    float above=start.y+axis.y*t-seat.y;
                    if (Mathf.Abs(above)>seatTolerance) return false;
                    drop=Mathf.Max(drop,above);
                }
                string key=roots ? "RootCluster" : "FallenTrunk";
                var timber=ValleyTerrain.PlantEnvelope(key);
                float scale=span/timber.Shape.size.y;
                // Follow the rise along the wood. Do not enlarge its
                // cross section on steeper banks or bury the outer toes
                // by scaling living roots down with a rotten bole.
                float rise=thickness*(roots ? 1+.09f*gap : (1.26f+.41f*storm)*(1-.18f*decay));
                float width=thickness*(roots ? .94f+.12f*gap : 1.04f+.27f*storm);
                // Seat both shoulders on the surveyed crossfall. The wider
                // buttress runs from the tear towards the narrow outer toes.
                var across=new Vector2(-run.y,run.x);
                float side=timber.Shape.extents.z*scale*width;
                var mid=a+delta*.46f;
                if (!Bed(mid-across*side,out var left) || !Bed(mid+across*side,out var right))
                    return false;
                var lateral=right-left;
                float acrossGrade=.5f*lateral.y/side;
                float runGrade=axis.y/span;
                if (runGrade*runGrade+acrossGrade*acrossGrade>maxGrade*maxGrade) return false;
                // A narrow ridge can support the centre line with both
                // flanks still in the air. Seat the shoulders as well,
                // retaining the same 82 mm limit on bed deviations.
                float crown=start.y+axis.y*.46f-.5f*(left.y+right.y);
                if (Mathf.Abs(crown)>seatTolerance) return false;
                drop=Mathf.Max(drop,crown);
                var turn=Quaternion.LookRotation(Vector3.ProjectOnPlane(lateral,axis),axis);
                var size=new Vector3(rise*scale,axis.magnitude/timber.Shape.size.y,width*scale);
                start.y-=drop;
                plants.AddStand(key,Matrix4x4.TRS(start,turn,size));
                return true;
            }
            var basePoint=centre-along*(.5f*length);
            float thickness=.94f+.18f*RootDraw(draw,3)+mat*(rootArm ? .09f : .36f);
            if (!Seat(basePoint,along,length,rootArm,thickness)) return false;
            if (rootArm || RootDraw(draw,7)>=Mathf.Max(.84f*gap+.72f*storm,.73f*mat)) return true;
            // Sheltered moss beds retain the broad root plate. Exposed
            // windthrow collects a second snapped bole from across the fall.
            var sideAxis=new Vector2(-along.y,along.x)*(RootDraw(draw,9)<.5f ? -1 : 1);
            bool sheltered=gap>0 || mat>.54f;
            var branch=(sideAxis+along*(sheltered ? .42f : -1.1f)).normalized;
            var socket=basePoint+along*(length*(sheltered ? .10f : .74f));
            Seat(socket,branch,length*(.42f+.15f*RootDraw(draw,11)),sheltered,sheltered ? 1.15f : .88f);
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
        // Private studies may advance growth inside each existing cohort.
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

        // A mature tree on the sunlit edge can have a smaller root plate
        // than a shaded tree inside the wood. Give the tallest local fork
        // the upper storey and a lower, spreading crown to the next rank.
        // Positive for the main fork, negative for its smaller companions.
        private static float StandEdge(int radius,float vertical,float density,float sun,bool tallest)
        {
            float light=Ramp(.045f,.25f,sun)*(1-Ramp(.54f,.77f,sun));
            float wood=Ramp(.11f,.31f,density)*(1-Ramp(.57f,.82f,density));
            float bed=Ramp(.82f,.95f,vertical)*wood*light;
            if(tallest) return bed*Ramp(1710,2520,radius);
            return -bed*Ramp(1440,2290,radius)*(1-Ramp(2950,3970,radius));
        }

        // Use the existing competition neighbourhood to break a continuous
        // row of similar trees into one high standard and a second storey.
        // A sunlit lip carries low pioneers. Hold the breadth of the lower
        // branches in densely shaded ground where the crowns interlock.
        // A solitary root has no rank and keeps its open-grown silhouette.
        internal static (float Leader,float Under,float Window) ShelterTier(
            bool grouped,bool strongest,float relative,float density,float sun,
            float shelter,float exposure,float pressure)
        {
            if(!grouped) return default;
            float release=Ramp(.24f,.79f,.75f*sun+.47f*(1-density)+.25f*exposure-.28f*shelter);
            if(strongest) return (.58f+.42f*shelter,0,0);
            float suppressed=1-Ramp(.45f,1,relative);
            float under=Mathf.Max(suppressed,.49f+.31f*pressure+.20f*release);
            return (0,under,release*under);
        }

        // Dominant crowns reach over smaller neighbours in fertile pockets.
        // A light well leaves a bank of short successors and occasional old
        // trees with lateral arms. Preserve every surveyed root, including
        // the small ones. No extra stems or disconnected filler crowns.
        private static (float Age,float Margin,Vector2 Light) Crown(RidgeMap map,ValleyMesh plants,Vector3 foot,Vector3 up,
            int radius,int season,float wet,float exposure,Vector2 down,float density,float flush,
            int seed,int x,int y,bool exterior,Vector2 under,float groveMass=0,
            Vector2 well=default,float pressure=0,float sun=0,int? parent=null,float rank=1,
            float rim=0,Vector2 companion=default,float relative=1,int? standard=null,CrownSpace space=default)
        {
            int tap=0;
            float Pick(float a,float b)=>Mathf.Lerp(a,b,RootDraw(seed,tap++));
            float diameter=radius*.002f;
            float age=Mathf.InverseLerp(2.6f,10,diameter);
            var light=exterior ? Vector2.zero : Opening(map,x,y);
            float edge=Mathf.Clamp01(light.magnitude);
            float gap=Glade(season,foot,density,edge,out float patch);
            float cover=under.magnitude;
            if (exterior) sun=1-density;
            float region=map.WoodlandExposure(x,y)*.001f;
            // A common exposure field joins the dense lee and broken
            // headlands. Gaps are in physical growth and age, not lighting.
            float forest=Mathf.Clamp(.42f*region+.48f*exposure-.44f*wet+
                .39f*(patch-.5f)+.24f*(sun-.5f),-1,1);
            float hollow=Mathf.Max(0,-forest), headland=Mathf.Max(0,forest);
            float middle=1-hollow-headland;
            float backing=Ramp(.19f,.76f,.44f*density+.4f*groveMass-.36f*sun+
                .21f*flush-.19f*region);
            float lee=Ramp(.29f,.78f,.60f*wet+.34f*(1-exposure)+.29f*flush+.18f*edge);
            light=Vector2.ClampMagnitude(light+well*(.81f-.43f*backing)-under*.16f,1);
            gap=Ramp(.18f,.88f,.52f*gap+.37f*sun+.23f*edge+.36f*(1-backing));
            float margin=Ramp(.18f,.78f,.65f*edge+.45f*gap+.44f*light.magnitude+.09f*wet);
            float shoulder=margin*(1-cover);

            // Compete for the upper layer once. An old tree surrounded by
            // younger ones can grow tall even at the edge of a sunlit ride.
            // Use relative rank for trees that never approach full size on
            // a rocky slope. Keep the subordinate generation below the fork.
            float top=Ramp(.63f,.97f,rank);
            float veteran=Ramp(.28f,.8f,age+.24f*(RootDraw(seed,116)-.5f));
            float leader=Ramp(.21f,.82f,.54f*age+.35f*top+.28f*veteran+
                .16f*backing+.19f*(patch-.5f)-.36f*cover);
            float low=(1-leader)*Ramp(.15f,.78f,cover+.32f*pressure+.32f*(1-age)+.23f*gap);
            float wind=headland*(.56f+.44f*margin)+middle*exposure*.41f;
            float windAngle=1.73f+.87f*(patch-.5f)+.31f*(flush-.5f);
            var drift=new Vector2(Mathf.Sin(windAngle),Mathf.Cos(windAngle));

            // Related trees inherit their parent's habit. Evergreen groups
            // climb through the forked island trees on the broken ridges.
            // A wet interior closes with tiered hardwoods. Its emergent
            // firs and the low swept larches in the wind share no silhouette.
            float pine=FirLine(foot,season,wet,exposure);
            // A wet gallery carries open, low crowns beside a tall spine
            // of conifers. A dry hummock splits the gallery into groups.
            // Recruitment follows the bed, with occasional younger stems
            // crossing into the adjoining stand. Preserve each actual root.
            float mineral=Ramp(.08f,.58f,.48f*exposure+.54f*(1-up.y)+.31f*sun-.41f*wet);
            float pool=Ramp(.21f,.72f,.63f*wet+.47f*flush+.28f*lee-.31f*exposure);
            float bench=Ramp(.24f,.78f,.52f*pine+.39f*patch+.24f*mineral-.19f*pool);
            float woodland=Mathf.Clamp01(.47f+.42f*region+.33f*(patch-.5f)+.18f*sun-.23f*pool);
            // Substrate changes the cohort as well as the growth spacing.
            // The same exposed rock can hold a fir remnant above low forks,
            // or a thin wind line with a single old larch over the ride.
            float family=RootDraw(parent??seed,138);
            float inherited=Mathf.Lerp(family,RootDraw(seed,10),.39f+.35f*low);
            float crest=Ramp(.17f,.85f,.63f*bench+.47f*woodland+.18f*top-.28f*margin);
            float grove=.14f+.51f*crest+.22f*leader-.24f*pool;
            float gallery=.04f+.17f*leader+.55f*mineral*bench-.21f*low;
            float krummholz=.87f-.48f*mineral+.24f*bench-.27f*margin+.12f*low;
            float spires=middle*grove+hollow*gallery+headland*krummholz;
            // Stand age and shape diverge within the very same shade
            // field. Leave mature forks between fir groups. Within an
            // opening let the outer young shoots see past taller trees.
            float release=Ramp(.22f,.84f,.64f*sun+.39f*margin+.31f*well.magnitude-.24f*backing);
            float old=Ramp(.36f,.84f,.58f*age+.36f*leader+.22f*top-.28f*cover);
            float veteranFir=Ramp(.23f,.77f,.67f*pine+.39f*patch+.22f*exposure-.20f*wet);
            spires=Mathf.Clamp(.59f*spires+.35f*veteranFir+.10f*top-.18f*release,.12f,.68f);
            // The exposed shoulder retains local fir spires. On its lee,
            // let the root group develop the two distinct island habits.
            float upper=Mathf.Max(0,rim);
            float lower=Mathf.Max(0,-rim)*(1-.64f*cover);
            float forked=Mathf.Max(upper,lower);
            spires*=1-forked*(1-.37f*wind);
            // At exposed breaks keep old veterans above a low, layered
            // fringe. In a sheltered gallery taller forks span the interior.
            float ride=Ramp(.2f,.86f,.34f*gap+.51f*margin+.46f*woodland+.26f*sun);
            float coppice=(1-leader)*Mathf.Max(ride*(.40f+.60f*headland),
                hollow*(.39f+.61f*mineral)*(.36f+.64f*pressure));
            float shelterTree=hollow*(1-mineral)*(.55f+.45f*leader);
            float yaw=Pick(0,360);
            float taper=Mathf.Lerp(Pick(.71f,1.01f),.97f,.53f*backing);
            float width=diameter*Pick(.92f,1.12f)*(1-.10f*pressure-.12f*low);
            // Windward grass fingers alternate surviving old arms with a
            // lower lee thicket. The exposed side yields to the wind, not
            // the entire grove. Shade and exposure never both prune a tree.
            float leeSide=Ramp(-.68f,.72f,Vector2.Dot(-light,drift)+.33f*backing);
            float swept=wind*(1-.72f*leeSide)*(1-.63f*leader);
            // Separate near ties at the largest survey radius. The
            // strongest stem leads its shelf. Beneath it, a shared
            // windward sweep breaks into lower groups towards the fern bed.
            bool grouped=companion!=Vector2.zero;
            var tier=ShelterTier(grouped,standard==seed,relative,density,sun,lee,exposure,pressure);
            // The local champion on a stony lip breaks up the green roof.
            // In the lee, a second generation of low spreading forks grows
            // below the old leader. Preserve open forks on the stream edge.
            float crestTree=tier.Leader*Ramp(.30f,.76f,.59f*bench+.34f*exposure+
                .30f*mineral+.31f*woodland-.24f*pool);
            float breakTree=tier.Under*Ramp(.13f,.81f,.49f*pool+.46f*lee+.29f*density);
            spires=Mathf.Lerp(spires,.87f,crestTree*(1-forked));
            spires=Mathf.Lerp(spires,.09f,breakTree*(1-wind));
            float line=!grouped ? old : standard==seed ? 1 : .46f*Ramp(.55f,1,relative);
            float stand=RootDraw(standard??seed,183);
            float sweepBed=Ramp(.19f,.81f,.48f*stand+.34f*headland+.36f*gap+.22f*wind);
            float elder=Mathf.Max(upper,line*Ramp(.13f,.66f,age+.21f*lee-.27f*cover));
            float banked=Ramp(.21f,.82f,.63f*pressure+.41f*backing+.33f*cover);
            float second=(1-line)*(.54f+.46f*banked)*(1-.65f*lower);
            // A low crown carries the wind out over exposed rock. Sheltered
            // stems spend more growth on the clear bole beneath the fork.
            // Do not stunt the same recruit once for every competing stress.
            float prune=Mathf.Max(Mathf.Max(.38f*swept,.35f*coppice),
                Mathf.Max(.23f*low,.29f*release*(1-old)))*(1-elder);
            float lift=elder*(1-wind);
            width*=(1-.56f*prune)*(.99f+.07f*shelterTree-.12f*second);
            // The previous second-storey squeeze already accounts for
            // crowding. Replace its effect where the light well is stronger
            // instead of compounding losses on small covered trunks.
            float young=tier.Under*(1-.72f*upper);
            float opening=tier.Window*(1-.78f*forked);
            float overstory=Mathf.Max(tier.Leader,upper);
            float retained=1-Mathf.Max(.22f*young+.26f*opening,(.23f+.18f*sweepBed)*second);
            float stature=(1-prune)*retained*(1+.22f*overstory*(1-.74f*wind));
            width*=1-.27f*opening-.13f*young*(1-backing);
            // Lower branches run across the contour, leaving the descending
            // face open to light and the root plates visible from below.
            var contourArm=new Vector2(-down.y,down.x);
            if(Vector2.Dot(contourArm,drift-companion)<0) contourArm=-contourArm;
            float acrossSlope=Ramp(.07f,.34f,contourArm.magnitude)*young;
            if(acrossSlope>0) contourArm.Normalize();
            Vector3 Root(float span,float flare=RidgeMap.FlareMmPerMetre) => exterior ?
                foot-Vector3.up*(.065f+.035f*span*(1-up.y)) : SeatTree(map,x,y,foot,span,flare);

            // Both sides of a ride once bent towards the same patch of
            // sky. Let the upper arms follow the lip instead. Turn them
            // away from the actual next trunk, with exposed limbs swept
            // downwind. Keep the original opening for the ground flora.
            var window=Vector2.ClampMagnitude(light+well*.42f,1);
            var tangent=new Vector2(-window.y,window.x);
            if (Vector2.Dot(tangent,drift*wind-companion)<0) tangent=-tangent;
            float slot=Ramp(.17f,.74f,window.magnitude)*(.53f+.47f*margin);
            float edgeRun=slot*(.54f+.46f*elder);
            var run=Vector2.Lerp(window,tangent,edgeRun);
            if (grouped)
            {
                // Spread the lower arms around the trunk next door. The
                // whole group shares its sweep, but the nearest real stem
                // decides which cheek of the gap each tree can occupy.
                var wing=new Vector2(companion.y,-companion.x);
                if (Vector2.Dot(wing,window+drift*(.18f+.56f*sweepBed))<0) wing=-wing;
                var side=wing*(.58f+.29f*sweepBed)-companion*.38f;
                run=Vector2.Lerp(run,side,(1-.66f*elder)*(.32f+.48f*banked));
            }
            run=Vector2.Lerp(run,contourArm,.79f*acrossSlope);
            var reachWind=drift*(.22f*wind+.08f*swept);
            var (corridor,bearing,aisle)=space.Corridor(run+reachWind);
            float turnWeight=Mathf.Max(aisle,space.Bond);
            if (inherited>spires)
            {
                // The two island masters retain their individual outlines.
                // Gaps favour the low spreading fork. The tallest, older
                // tree grows over the cut, never out of another tree.
                float fork=RootDraw(seed,9);
                float spread=.17f+.39f*margin+.17f*wet+.36f*headland-.18f*pressure+
                    .31f*shelterTree-.24f*mineral*backing;
                bool spreading=up.y>.86f && fork<spread-.36f*old*(1-headland);
                int form=spreading ? 1 : leader>.4f || fork<.63f+.21f*hollow ? 2 : 0;
                if (upper>.33f || tier.Leader>.6f && exposure<.56f) form=2;
                else if ((lower>.46f || breakTree>.48f) && up.y>.86f) form=1;
                var (name,_,_)=RidgeEast.TreeDesign(form);
                var frame=RidgeScale.Default.Get(name);
                // Habitat changes crown scale and bearing, with both native
                // parts remaining on one socket. The lateral branches are
                // the actual canopy between the taller conifer groups.
                width*=1+.17f*shoulder+.21f*leader+.16f*hollow-.14f*swept+.09f*old*backing;
                float height=diameter*stature*Pick(.94f,1.12f)*
                    (form==2 ? 1.14f+.26f*leader : form==1 ? .98f+.15f*leader : 1.31f);
                height*=(1+.13f*old-.15f*low)*(1+.24f*lift);
                if (forked>0)
                {
                    // Open-grown arms spread across the line of the stand.
                    // Recover the mature fork at its native proportions
                    // before shaping its lateral reach. Keep a low second
                    // storey under the high branch instead of a flat hedge.
                    float span=Mathf.Min(diameter*1.53f,8.55f+.82f*fork);
                    float fan=Mathf.Min(diameter*1.18f,5.38f+.58f*fork);
                    width=Mathf.Max(width,upper*span+lower*fan);
                    height=Mathf.Max(height,upper*span*(.91f+.18f*patch)+
                        lower*fan*(.68f+.19f*patch));
                    float sweep=RootDraw(seed,171)<.5f ? 1 : -1;
                    var flank=new Vector2(-companion.y,companion.x);
                    if (light.sqrMagnitude>.02f) sweep=Vector2.Dot(light,flank)<0 ? -1 : 1;
                    light=Vector2.Lerp(light,flank*(.82f*sweep)-.21f*companion,.72f*forked);
                    taper=Mathf.Lerp(taper,.84f+.13f*fork,forked);
                }
                width=Mathf.Min(width,15.6f);
                height=Mathf.Min(height,15.5f);
                // A broad crown above a slender storey of successors.
                // Leave the upper tree's long axis and the lower rim
                // pair intact. Thin only the cross-ride spread of the fan.
                taper*=1-.07f*pressure;
                // A low fork on a tilted bed must still clear the uphill
                // shoulder. Do not press the lowest bough into the grade.
                float clearance=.50f+1.42f*(1-up.y);
                height=Mathf.Max(height,width*clearance);
                // Keep the native root and its paired fork together as
                // one leaning tree. Vary the crosswind span, never a
                // separately transformed fan of free-floating foliage.
                var original=new Vector3(width/frame.WidthM,height/frame.HeightM,width*taper/frame.DepthM);
                // Island 03 reaches along +Z, Island 01 along -X. Compress
                // the opposite axis before applying the native lean limit.
                float cross=1-.23f*edgeRun*(1-.65f*lower);
                if (form==1) original.x*=cross;
                else original.z*=cross;
                float maturity=Mathf.Max(Mathf.Lerp(age,leader,backing),upper+.58f*lower);
                var direction=Vector2.Lerp(light,run,Mathf.Max(slot,.86f*second)*(1-.51f*forked));
                direction=Vector2.Lerp(direction,corridor,turnWeight);
                var (size,armReach)=BroadleafHabit(form,original,seed,maturity,
                    patch,gap,wet,exposure,direction,down);
                // Stop new lateral growth at the surveyed diameter.
                // A high old tier and its lower companions form a broken roof.
                float branchRatio=form==1 ? .96f : form==2 ? .83f : .71f;
                float breadth=branchRatio+.19f*sweepBed+.21f*second+.09f*lower;
                float depth=.68f+.16f*backing+.10f*lee+.06f*stand;
                float spanLimit=Mathf.Max(frame.WidthM,frame.DepthM);
                size=CrownProfile(size,Mathf.Min(breadth,frame.HeightM/(spanLimit*clearance)),
                    depth,diameter/spanLimit);
                size=space.Fit(size,form==1,aisle,elder,spanLimit*clearance/frame.HeightM,false);
                armReach=Vector2.ClampMagnitude(armReach+reachWind,
                    Mathf.Min(.30f,.44f*size.y/Mathf.Max(size.x,size.z)));
                string leaf=name+"Leaf";
                float strength=Mathf.Clamp01(armReach.magnitude*4);
                if (strength>.10f)
                {
                    // Follow the actual, off-centre forks of each kit.
                    var arm=Vector3.Scale(ValleyTerrain.PlantEnvelope(leaf).Shape.center,size);
                    float aim=Mathf.Atan2(armReach.x,armReach.y)-Mathf.Atan2(arm.x,arm.z);
                    yaw=Mathf.LerpAngle(yaw,aim*Mathf.Rad2Deg,Mathf.Max(.68f*strength,.87f*edgeRun));
                }
                // Reach along the native fork, positive Z on Island 03
                // and negative X on Island 01. Keep both halves together.
                if (turnWeight>0) yaw=Mathf.LerpAngle(yaw,bearing+(form==1 ? 0 : 90),turnWeight);
                if(acrossSlope>0)
                {
                    float facing=Mathf.Atan2(contourArm.x,contourArm.y)*Mathf.Rad2Deg;
                    yaw=Mathf.LerpAngle(yaw,facing+(form==1 ? 0 : 90),acrossSlope*(1-space.Bond));
                }
                var bole=Vector3.Lerp(Vector3.up,up,.07f+.09f*(1-age))+
                    new Vector3(armReach.x,0,armReach.y);
                if(!exterior) bole=TidalLeader(map,x,y,radius,bole);
                var turn=Quaternion.FromToRotation(Vector3.up,bole)*Quaternion.Euler(0,yaw,0);
                var pose=Matrix4x4.TRS(Root(width,Flare(form)),turn,size);
                plants.AddStand(name+"Wood",pose);
                plants.AddStand(leaf,pose);
            }
            else
            {
                // Old spires survive above the windfall. Larches are
                // grouped in the damp lee and break across the prevailing
                // wind. Younger firs pioneer the exposed stone.
                float fork=RootDraw(seed,12);
                bool spire=leader>.36f && fork<.44f+.32f*top+.23f*hollow+.30f*mineral-.69f*wind;
                bool trailing=up.y>.82f && fork<.24f+.42f*lee+.62f*wind+.14f*low-.23f*mineral;
                // Below the dominant spire, adjacent larches take the
                // sheltered shoulder together. One existing root per tree.
                bool leeGroup=grouped && line<.5f && up.y>.90f &&
                    .46f*stand+.43f*lee+.27f*wet+.26f*second-.27f*mineral>.77f;
                string key=crestTree>.48f || spire && !leeGroup && young<.56f ? "Fir" :
                    trailing || leeGroup || young>.68f && wet>.48f ? "LarchWide" : "FirWide";
                // Reach beyond the adjacent broadleaf silhouette. Only the
                // surviving upper stems get the full height of a local stand.
                float height=diameter*stature*Pick(.94f,1.08f)*
                    Mathf.Lerp(1.41f,2.04f,leader)*(1+.10f*backing-.18f*wind);
                width*=key=="Fir" ? .87f+.14f*top : 1.07f+.18f*wind;
                height*=1-.19f*wind*(1-leader)-.09f*margin*(1-top);
                // Only emergent firs break through the hardwood canopy.
                // A group never grows a uniform wall of high leaders.
                float emergent=old*Mathf.Lerp(.28f,1,line)*
                    Ramp(.25f,.75f,.63f*veteranFir+.43f*family);
                height=Mathf.Min(21.5f,height*(.76f+.33f*emergent+.08f*patch)*(1+.09f*lift));
                width*=.86f+.14f*old;
                // Keep the leading spire narrow enough to read against the
                // neighbouring lower larch from a command camera.
                if(key=="Fir") width*=1-.16f*crestTree;
                // Keep lower branches across the contour on inclined beds.
                // Lean inward-facing recruits towards the surviving light
                // between actual stems, leaving a broken interior skyline.
                float slant=Ramp(.018f,.15f,1-up.y)*(1-.74f*leader);
                var direction=Vector2.Lerp(run,drift,Ramp(.08f,.53f,wind)*(key=="LarchWide" ? 1 : .48f));
                var reach=Vector2.ClampMagnitude(down,.53f)*.13f+
                    direction*(.19f-.11f*leader+.06f*low);
                reach=Vector2.ClampMagnitude(reach+reachWind+drift*(.08f*swept),.34f);
                var axis=Vector3.Lerp(Vector3.up,up,.08f+.16f*low)+
                    new Vector3(reach.x,0,reach.y);
                taper*=1-.15f*edgeRun*(1-slant);
                taper=Mathf.Lerp(taper,.65f,slant);
                if (direction.sqrMagnitude>.035f)
                {
                    float gapYaw=Mathf.Atan2(direction.x,direction.y)*Mathf.Rad2Deg;
                    // Larch's upper branches bend toward local +X,+Z. Aim
                    // the whole master, keeping its trunk and whorls intact.
                    if (key=="LarchWide") gapYaw-=Mathf.Atan2(1,.34f*taper)*Mathf.Rad2Deg;
                    else if (Mathf.Abs(Mathf.DeltaAngle(yaw,gapYaw))>90) gapYaw+=180;
                    yaw=Mathf.LerpAngle(yaw,gapYaw,Mathf.Min(.84f,direction.magnitude*(1-.31f*leader)));
                }
                if (slant>0)
                {
                    float contour=Mathf.Atan2(up.x,up.z)*Mathf.Rad2Deg;
                    if (Mathf.Abs(Mathf.DeltaAngle(yaw,contour))>90) contour+=180;
                    yaw=Mathf.LerpAngle(yaw,contour,slant);
                }
                var size=ConiferSize(key,ref width,height,taper,pressure,shoulder);
                // On a slope the retained contour bearing takes priority.
                float slotTurn=turnWeight*(1-slant);
                if (slotTurn>0)
                {
                    bearing-=90;
                    if (Mathf.Abs(Mathf.DeltaAngle(yaw,bearing))>90) bearing+=180;
                    yaw=Mathf.LerpAngle(yaw,bearing,slotTurn);
                }
                size=space.Fit(size,false,aisle*(1-slant),elder,.52f,key=="Fir");
                if(!exterior) axis=TidalLeader(map,x,y,radius,axis);
                var turn=Quaternion.FromToRotation(Vector3.up,axis)*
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
                float release=map.WoodlandExposure(x,y)*.001f;
                rise*=1+.19f*release-.21f*Mathf.Abs(release)*clearing;
                taper*=1-.20f*release;
                var original=new Vector3(breadth,rise,breadth*taper);
                var (size,reach)=BroadleafHabit(form,original,seed,age,patch,clearing,wet,exposed,light,down);
                // Pitch the fork about the first horizontal axis. That axis
                // also seeds the removable bed, so keep its bits untouched.
                var pose=Matrix4x4.TRS(foot,turn,original);
                var fore=turn*Vector3.forward;
                var stem=turn*Vector3.up;
                // Continue the broken edge into removable stands. Keep
                // the first horizontal axis and the light through the
                // ride. Only shorten boughs growing across it. Where
                // another crown already dominates, stagger their heights.
                float across=Ramp(.09f,.62f,Mathf.Abs(fore.x*light.x+fore.z*light.y));
                float overtopped=leader ? 0 : 1-Ramp(.78f,1.42f,gap/radius);
                float storey=1-.22f*overtopped*Ramp(.72f,1.18f,size.y/breadth);
                size.z*=1-.25f*across;
                size.y*=storey;
                // Pitch around the existing bed axis. The old fork keeps
                // headroom while the overtopped group spreads beneath it.
                size=CrownProfile(new Vector3(breadth,size.y,size.z),
                    .78f+.17f*clearing+.21f*overtopped,.82f-.17f*across,breadth);
                float bend=(fore.x*reach.x+fore.z*reach.y)*storey*(1-.70f*across);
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
                float width=crown*native.SourceWidth*.001f;
                float height=rise*native.SourceHeight*.001f;
                float taper=Pick(.74f,1.08f);
                float regional=map.WoodlandExposure(x,y)*.001f;
                width*=1-.18f*regional-.23f*Mathf.Abs(regional)*clearing;
                height*=1+.14f*regional-.24f*Mathf.Abs(regional)*clearing;
                var size=ConiferSize(key,ref width,height,taper,shade,clearing);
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
                    RootBed(leaves,map,home,new Vector2(m.m00,m.m20).normalized,m,canopy[i].Radius);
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

            // Keep the fallen bole, exposed roots and litter on the removable
            // stand. Reject flooded ground and occupied living crown centres.
            bool Windthrow(Vector3 foot,int x,int y,float room,float angle,float length)
            {
                var along=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                length=Mathf.Min(length,room/1.23f);
                if (length<1.46f) return false;
                var basePoint=new Vector2(foot.x,foot.z);
                for (int i=1;i<=8;i++)
                    if (Shade(basePoint+along*(length*i*.125f),out _)>.85f) return false;
                if (!FallenFork(map,leaves,x,y,along*(length*.5f),along,length,false)) return false;
                WindfallBed(x,y,length,along,unchecked(x*83+y*239+climate),Floor);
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
                    float lift=Mathf.Lerp(1.73f,.73f,shade)*Mathf.Lerp(.69f,1,Mathf.Clamp01(hollow));
                    size.y*=lift;
                    size=ConiferHabit(key,size,shade,Mathf.Clamp01(hollow));
                    float radius=tree.Radius*size.x;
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
                // A cuttable thicket holds a woody skirt between boles.
                // Interleave taller fern knots and shorter amber sedges
                // inside the true supporting lobes. These plants all
                // retire with the stand, unlike the passable outer grass.
                float knot=Ramp(.15f,.77f,.61f*flush+.52f*hollow+.29f*shade);
                if (key=="NurseryGreen")
                {
                    // Keep the full rooted colony for slope, room and
                    // admission. Only its above-ground growth varies.
                    size*=1.21f+1.66f*vigor+.49f*knot;
                    size.y*=Mathf.Lerp(.71f,1.51f,knot)*(1-.22f*shade);
                }
                else if (key=="StrandSedge")
                {
                    size*=1.13f+.91f*vigor;
                    size.y*=1-.46f*knot;
                }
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
            (int X,int Y,int Width,int Depth) lot,Vector2 belt,Matrix4x4 m,float radius)
        {
            const string key="NurseryGreen";
            var herb=ValleyTerrain.PlantEnvelope(key,map.Scale);
            int cx=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
            int cy=map.MainY-Mathf.RoundToInt(1000*m.m23);
            int seed=unchecked(cx*101+cy*53);
            var draw=new System.Random(seed);
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            float start=Mathf.Atan2(belt.y,belt.x)+Range(-1.4f,1.4f);
            float sweep=Range(1.48f,3.76f);
            float reach=Range(.63f,1.11f);
            int sprouts=Mathf.CeilToInt(reach*sweep/.42f);
            // Reuse one of the removable bed's own fern sockets. Hold the
            // full tilted plate inside this lobe, including its wind margin.
            float roomAtBole=ValleyTerrain.GrowingRoom(lot,cx-lot.X,lot.Y-cy);
            var ray=Vector2.zero;
            // Both padded native levels fit within 1.44 times the run at
            // maximum tilt, rise and width. Leave a little soil beyond.
            float plateRoom=Mathf.Min(.64f*radius,roomAtBole/1.6f);
            if (plateRoom>=MinButtress)
            {
                var light=Opening(map,cx,cy);
                var normal=ValleyTerrain.StandUp(map,cx,cy,RidgeMap.ReliefPitch);
                var fall=new Vector2(normal.x,normal.z);
                float edge=Ramp(.06f,.47f,fall.magnitude+.74f*light.magnitude);
                if (RootDraw(seed,179)<.17f+.61f*edge)
                {
                    int bank=cx<RidgeLayout.OriginX ? 0 : 1;
                    ray=Buttress(map,leaves,cx,cy,light+fall*1.7f+belt*.14f,plateRoom,seed,
                        ForestFlush(map.Dress(bank),(Vector3)m.GetColumn(3)));
                }
            }
            if (ray!=Vector2.zero) sprouts--;
            for (int j=0;j<=sprouts;j++)
            {
                float t=(j+.5f)/(sprouts+1);
                float angle=start+sweep*t+Range(-.13f,.13f);
                float d=reach*Range(.65f,1.24f);
                var delta=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*d;
                if (ray!=Vector2.zero)
                {
                    var skirt=new Vector2(-ray.y,ray.x);
                    delta=ray*(.13f+.94f*t)+skirt*(.24f+.24f*d+.12f*Mathf.Sin(angle));
                }
                int x=cx+Mathf.RoundToInt(1000*delta.x);
                int y=cy-Mathf.RoundToInt(1000*delta.y);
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
