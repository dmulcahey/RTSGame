#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        internal const float ReturnCrown = 3.69f;
        // Strand herbs and saplings use the same root bed, in survey mm.
        private const int RiparianSink = 44;
        private const int ReturnSink = 290;
        // The low strand has a smaller fringe. Observed buildings and
        // standing trees reserve the full reach of one meadow tussock.
        private const int StrandApron=750;
        internal const int GroveApron=1430; // Millimetres including inclination and wind.

        private static int Dune(RidgeCoast coast,int apron)
        {
            int dune=coast.ShelfTop-RidgeCoast.Slope;
            foreach (var seam in coast.Seams) dune=Mathf.Min(dune,seam.Y-apron);
            return dune;
        }

        // Only woods within one side slope of the windward return,
        // with at least a full service depth of bare ground before the
        // existing beach growth. Two lot lengths is the maximum sheltered
        // fetch. Only low headland growth can use a shorter shelf.
        // Keep the public footprint after felling and the full service
        // depth for route discovery, woodlot dressing and taller stands.
        internal static int WindwardReach(RidgeMap map,(int X,int Y,int Width,int Depth) lot,
            bool includeShort=false)
        {
            var coast=map.Coast;
            if (lot.Y+lot.Depth>=coast.ShelfTop) return 0;
            int radius=Mathf.Abs(lot.X-RidgeLayout.OriginX)+lot.Width;
            if (radius>=coast.SideStart || coast.SideStart-radius>coast.SideEnd-coast.SideStart) return 0;
            int apron=RidgePier.For(map.Scale).ServiceDistance+Mathf.CeilToInt(1000*StrandRadius);
            int gap=lot.Y-lot.Depth-Dune(coast,apron);
            int minimum=includeShort ? 0 : Mathf.Max(apron,2*lot.Depth);
            return gap>minimum && gap<=4*lot.Depth ? gap : 0;
        }

        internal static Vector3 StandUp(RidgeMap map,int x,int y,int r)
        {
            return new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
        }

        // A steep patch needs a shelf wide enough to hold soil at the
        // root. Compare both sides of the fall line in survey millimetres.
        // A uniformly inclined rock face and a convex lip retain no bed.
        private static bool RootShelf(RidgeMap map,int x,int y,int radius,Vector3 up)
        {
            if (up.y>=.86f) return true;
            var fall=new Vector2(up.x,-up.z).normalized*radius;
            int dx=Mathf.RoundToInt(fall.x),dy=Mathf.RoundToInt(fall.y);
            int grade=map.Grade(x,y);
            int drop=grade-map.Grade(x+dx,y+dy);
            if (drop>.54f*radius) return false;
            int rise=map.Grade(x-dx,y-dy)-grade;
            if (rise-drop<.24f*radius) return false;
            int rim=Mathf.Min(map.Grade(x-dy,y+dx),map.Grade(x+dy,y-dx));
            return grade-rim<=.54f*radius;
        }

        // Read the public catchment once at the seed source. Use actual
        // channel and sea water rather than assuming a straight bank.
        // Converging slopes hold more moisture than an exposed shoulder.
        internal static (float Wet,float Exposure,Vector2 Down) WoodClimate(RidgeMap map,int bank,int x,int y)
        {
            const int sample=RidgeMap.ReliefPitch;
            int left=map.Grade(x-sample,y),right=map.Grade(x+sample,y);
            int near=map.Grade(x,y+sample),far=map.Grade(x,y-sample);
            var down=new Vector2(left-right,near-far)/(2*sample);
            float bowl=(left+right+near+far-4*map.Grade(x,y))/(float)sample;
            float slope=Mathf.Clamp01(3*down.magnitude);
            float shore=0;
            bool Water(int u,int v)=>map.RiverWet(u,v) ||
                (map.SurveyedDrainage(v) && v>map.ShelfTop && Mathf.Abs(u-RidgeLayout.OriginX)<map.LandMargin
                    ? map.Grade(u,v)<=RidgeCoast.Water : map.Coast.Wet(u,v));
            for (int r=sample;r<=RidgeCoast.Slope;r*=2)
                if (Water(x-r,y) || Water(x+r,y) || Water(x,y-r) || Water(x,y+r))
                {
                    shore=1-.75f*r/RidgeCoast.Slope;
                    break;
                }
            float hollow=Hollow(map.Dress(bank),(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
            float wet=Mathf.Clamp01(hollow+.37f*shore+.63f*bowl-.19f*slope);
            return (wet,Mathf.Clamp01(slope+.47f*shore-bowl),down);
        }

        // A wet ledge collects tall sedges at its foot, a continuous swath
        // of ferns on the seep and lower broken cushions over the dry ribs.
        // Share the bedding strike with the rocks, including on the return
        // shore outside the field texture. No per-tile random reset.
        private static float Seep(RidgeMap map,Vector3 root,float shelter,float slope,out float bar)
        {
            var rock=map.Geology;
            float s=rock.East*root.x+rock.North*root.z+rock.Along;
            float t=rock.North*root.x-rock.East*root.z+rock.Across;
            float bend=Mathf.PerlinNoise(81+.057f*s,13+.134f*t);
            bar=Smooth(.22f,.78f,Mathf.PerlinNoise(54+.126f*s,93+.43f*t+1.87f*bend));
            float low=1-Smooth(.57f,5.4f,root.y-ValleyFall.Water);
            return Smooth(.36f,1.02f,.46f*shelter+.52f*bend+.19f*bar+.34f*low-.69f*slope);
        }

        // Reshape a surviving socket only. These two native ground kits
        // share the same three LOD thresholds. Preserve the projected span,
        // including when a low spreading fern takes a tussock's place.
        private static void Undergrowth(RidgeMap map,Vector3 root,Vector3 up,float shelter,
            bool field,ref string key,ref Vector3 size)
        {
            if (key is not ("NurseryGreen" or "StrandSedge")) return;
            var native=PlantEnvelope(key,map.Scale);
            float peak=Mathf.Max(size.x,Mathf.Max(size.y,size.z));
            float extent=Mathf.Max(native.Shape.size.x,native.Shape.size.y)*peak;
            float spread=native.Radius*Mathf.Max(size.x,size.z);
            float rise=native.Rise*size.y;
            float seep=Seep(map,root,shelter,1-up.y,out float bar);
            float edge=root.y-ValleyFall.Water;
            // The lowest rooted ledge carries sedge. A deep stand of
            // reeds needs a broad moist pocket, even beside the water.
            float bank=Smooth(.24f,.78f,.58f*seep+.42f*bar);
            bool rush=edge<.13f+.29f*bank;
            // Mature fronds follow the sheltered side of a mineral seam.
            // The outer side dries into ribbons of smaller sedge. Use the
            // same seep on both sides of parcel and planting boundaries.
            float collector=Smooth(.28f,.78f,.55f*seep+.42f*bar+.32f*shelter-.11f);
            bool fern=!rush && (key=="NurseryGreen" ? seep+.34f*bar+.22f*collector>.23f :
                collector>.53f && seep>.42f && edge>.44f);
            string species=fern ? "NurseryGreen" : "StrandSedge";
            var plant=species==key ? native : PlantEnvelope(species,map.Scale);
            float limit=extent/Mathf.Max(plant.Shape.size.x,plant.Shape.size.y);
            float mass=Mathf.Clamp01(.08f+.53f*seep+.25f*bar+.18f*rise);
            // Lift the inner fans above the fine grass, leaving an open
            // mineral side and a low shoulder. Do not enlarge the slot.
            float head=fern ? Mathf.Lerp(.39f,field ? .94f : 1.34f,Mathf.Max(mass,collector)) :
                rush ? .29f+.82f*bank : Mathf.Lerp(.29f,.78f,mass);
            float height=Mathf.Min(limit,Mathf.Max(rise,head)/plant.Rise);
            float width=Mathf.Min(limit,spread/plant.Radius);
            float taper=Mathf.Lerp(Mathf.Min(1,size.z/size.x),fern ? .98f : .82f,mass);
            if (rush)
            {
                height*=.55f+.45f*bank;
                width*=.64f+.36f*bank;
            }
            var next=new Vector3(width,height,width*taper);
            if (field) next*=FringeFit(plant.Radius*width,plant.Rise*height,up);
            // Use the surviving species, including sedge sockets colonised
            // by ferns. Never multiply the fitted crown by the seep again.
            if (fern) next=RidgeGrove.FernCrown(map,root,plant.Shape,next,
                Mathf.Lerp(.68f*seep+.32f*shelter,1,collector*.73f));
            key=species;
            size=next;
        }

        // Measure the broad side of each rosette. The three native kits
        // have very different widths at the same height. Fit close to the
        // ground on rock and let sheltered fans rise above their neighbours.
        internal static void WildFan(RidgeMap map,ValleyMesh plants,string key,int x,int y,
            int grade,float vigor,float shade,float habit,float taper,float yaw,float shelter,bool meadow,
            float cushion=0)
        {
            var kit=PlantEnvelope(key,map.Scale);
            bool sedge=key=="StrandSedge",bloom=key=="NurseryBloom";
            float width=sedge ? Mathf.Lerp(.49f,1.14f,vigor) :
                bloom ? Mathf.Lerp(.69f,1.39f,vigor) : Mathf.Lerp(.74f,1.94f,vigor);
            float rise=sedge ? Mathf.Lerp(.22f,.64f,vigor) :
                bloom ? Mathf.Lerp(.32f,.62f,vigor) : Mathf.Lerp(.26f,.57f,vigor);
            // Against exposed roots and windfall, one flank shelters a
            // high arch of bracken. The lateral runners stay low, even
            // where a whole stand has healthy foliage. Keep the final
            // slope and rooted envelope tests on this complete crown.
            if (!meadow && !bloom)
            {
                float knot=Smooth(.26f,.83f,.54f*shelter+.35f*cushion+.28f*shade);
                float crest=Smooth(.54f,1.34f,habit)*knot;
                if (!sedge)
                {
                    taper=Mathf.Lerp(taper,.94f,knot);
                    width=Mathf.Lerp(.86f*width,1.94f,knot);
                    rise=Mathf.Lerp(.83f*rise,.57f,crest);
                }
                else
                {
                    // A tuft of last season's grass on the dry shoulder
                    // is taller and narrower than one inside the stand.
                    width*=.68f+.32f*knot;
                    rise*=1-.42f*knot;
                }
            }
            // Overlapping hummocks hold their silhouette behind the
            // blades. Fit the entire expanded spray to its ground below.
            width*=1+cushion*(sedge ? .68f : .31f);
            rise*=1+.71f*cushion;
            if (meadow)
            {
                // In the open, a common rootstock spreads sideways instead
                // of growing a column of stems. Leave the wet reeds tall.
                float mat=cushion*(1-.54f*shade);
                width=Mathf.Lerp(width,sedge ? 1.45f : 1.98f,mat);
                taper=Mathf.Lerp(taper,.98f,mat);
                rise=Mathf.Lerp(rise,sedge ? .46f : .57f,mat);
            }
            int radius=Mathf.RoundToInt(310*width);
            var up=StandUp(map,x,y,radius);
            if (up.y<.65f || !RootShelf(map,x,y,radius,up)) return;
            // Native fans have their own buried stalks. Do not flatten the
            // entire spray into its fixed root recess on a slope. Follow the
            // bed closely enough for the uphill leaves to clear the ground.
            float support=Smooth(.68f,1,up.y);
            width*=Mathf.Lerp(.53f,1,support);
            rise*=Mathf.Lerp(.71f,1,support)*habit*(sedge ? 1-.23f*shade : .88f+.12f*shade);
            int sink=meadow ? RiparianSink : 35;
            rise=Mathf.Max(rise,sink*.001f+(sedge ? .16f : .25f)+.12f*vigor);
            up=Vector3.Lerp(Vector3.up,up,sedge ? .65f : .93f).normalized;
            float scale=width/kit.Shape.size.x;
            var size=new Vector3(scale,rise/kit.Rise,scale*taper);
            if (meadow) size*=FringeFit(kit.Radius*scale,rise,up);
            var root=RidgeField.World(x,y,map.Station);
            root.y=(grade-sink)*.001f;
            // The open runner already chose its species from the public
            // soil. Do not reclassify its fans by the coastal seep and
            // shrink them again as though they were woodland seedlings.
            if (!meadow || root.y-ValleyFall.Water<.86f || shade>.55f)
                Undergrowth(map,root,up,shelter,meadow,ref key,ref size);
            var pose=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
            plants.AddStand(key,Matrix4x4.TRS(root,pose,size));
        }

        // The canopy lattice goes to zero in bright grassland. Seed can
        // still collect downslope of the last wood and along a crease in
        // the valley. Read a longer catchment than the individual root
        // bed so neighbouring colonies share a rim and a sheltered toe.
        private static (float Toe,float Edge,float Wash,Vector2 Woodward,float Rim)
            SeedBankProfile(RidgeMap map,int x,int y)
        {
            const int reach=8*RidgeMap.ReliefPitch;
            int h=map.Grade(x,y);
            int west=map.Grade(x-reach,y),east=map.Grade(x+reach,y);
            int south=map.Grade(x,y+reach),north=map.Grade(x,y-reach);
            int rise=Mathf.Max(Mathf.Min(west,east),Mathf.Min(south,north))-h;
            float bowl=(west+east+south+north-4*h)/(4f*reach);
            float toe=Smooth(-.035f,.089f,bowl+.43f*Mathf.Max(0,rise)/reach);
            int w=map.WoodlandDensity(x-reach,y),e=map.WoodlandDensity(x+reach,y);
            int s=map.WoodlandDensity(x,y+reach),n=map.WoodlandDensity(x,y-reach);
            int cover=Mathf.Max(Mathf.Max(w,e),Mathf.Max(s,n));
            int here=map.WoodlandDensity(x,y);
            float edge=Smooth(80,710,cover)*(1-Smooth(170,660,here));
            // Read both flanks. A narrow notch in the wood can carry a
            // high arch even when its own bed is in full sun. Solitary
            // fingers thin earlier and isolated meadow stays open.
            int flank=Mathf.Max(Mathf.Min(w,e),Mathf.Min(s,n));
            float rim=Smooth(115,650,cover+.48f*flank)*(1-Smooth(298,644,here));
            float wash=1-Smooth(650,6100,h-RidgeCoast.Water);
            return (toe,edge,wash,new Vector2(e-w,n-s)*.001f,rim);
        }

        // These bounds accelerate the exact sweep for one immutable layer.
        // Reusing them after a disclosure, seek or viewer switch could skip
        // a newly visible lane. An equal survey alone cannot prove a match.
        internal sealed class LoadingFaces
        {
            private readonly RidgeMap ground;
            private readonly RectInt[] boxes;
            internal RectInt this[int id]=>boxes[id];
            internal LoadingFaces(RidgeMap map)
            {
                ground=map;
                boxes=IndexFaces(map);
            }
            internal void Validate(RidgeMap map)
            {
                if(!ReferenceEquals(ground,map) && !ValleyScene.SameSurvey(ground,map))
                    throw new System.InvalidOperationException("Loading bounds belong to another deposit layer.");
            }
        }

        internal static LoadingFaces LoadingBounds(RidgeMap map)=>new LoadingFaces(map);

        // The caller has already checked this viewer's deposit. Find the
        // matching public proposal by node, never a private home assignment.
        private static bool LoadingPad(RidgeMap map,int node,out int pad)
        {
            foreach(int offered in map.Homelands)
                if(RidgeLayout.HomeNode(offered)==node)
                {
                    pad=offered;
                    return true;
                }
            pad=-1;
            return false;
        }

        // Index the outer extents once while sowing a bank. A moved fan
        // usually misses every working face. Only nearby roots need the
        // exact lane sweep. Include all suggested receivers of known veins.
        private static RectInt[] IndexFaces(RidgeMap map)
        {
            int reach=GroveApron+map.Scale.Wall(Hull.Worker);
            var boxes=new RectInt[map.DrySites];
            for(int id=0;id<boxes.Length;id++)
            {
                if(map.CoastNode(id) || !map.TrySite(id,out var ore)) continue;
                var size=map.Scale.DryOre(ore.Type);
                int rx=size.HalfX,ry=size.HalfY;
                for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                {
                    var p=map.PickupAt(id,slot);
                    rx=Mathf.Max(rx,Mathf.Abs(p.X-ore.X));
                    ry=Mathf.Max(ry,Mathf.Abs(p.Y-ore.Y)+2*RidgeLayout.Clearance);
                }
                if(ore.Type==0 && LoadingPad(map,id,out int pad))
                {
                    for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                    {
                        var p=map.DeliveryAt(pad,slot,map.NorthFace(pad,id));
                        rx=Mathf.Max(rx,Mathf.Abs(p.X-ore.X));
                        ry=Mathf.Max(ry,Mathf.Abs(p.Y-ore.Y));
                    }
                }
                rx+=reach;
                ry+=reach;
                boxes[id]=new RectInt(ore.X-rx,ore.Y-ry,2*rx+1,2*ry+1);
            }
            return boxes;
        }

        // Protect disclosed loading faces even when the seam runs dry.
        // Only the known geometry and suggested pads affect this sweep.
        // Occupied buildings are applied separately. Survey mm.
        internal static bool OpenSeam(RidgeMap map,int x,int y,int skirt,LoadingFaces? bounds=null)
        {
            bounds?.Validate(map);
            int clearance=skirt+map.Scale.Wall(Hull.Worker);
            long limit=(long)clearance*clearance;
            for(int id=0;id<map.DrySites;id++)
            {
                if(bounds!=null && skirt<=GroveApron && !bounds[id].Contains(new Vector2Int(x,y))) continue;
                if(map.CoastNode(id) || !map.TrySite(id,out var ore)) continue;
                var size=map.Scale.DryOre(ore.Type);
                if(System.Math.Abs(x-ore.X)<=size.HalfX+skirt &&
                   System.Math.Abs(y-ore.Y)<=size.HalfY+skirt) return false;
                var centre=map.PickupAt(id,RidgeLayout.SlotCount/2);
                // The crew can stand two clearances out from the surveyed
                // sockets. Project onto that apron with rounded shoulders.
                int facing=System.Math.Sign(centre.Y-ore.Y);
                int run=facing*(y-centre.Y);
                if(run< -clearance) continue;
                var first=map.PickupAt(id,0);
                var last=map.PickupAt(id,RidgeLayout.SlotCount-1);
                int toe=System.Math.Clamp(run,0,2*RidgeLayout.Clearance)*facing;
                if(RidgeFleet.SegmentDistanceSquared(x,y,first.X,first.Y+toe,last.X,last.Y+toe)<=limit)
                    return false;
                if(ore.Type!=0) continue;
                // A staggered receiver can lie beyond the pickup row.
                // Sweep its diagonal lanes, leaving the outside shoulders.
                if(LoadingPad(map,id,out int pad))
                {
                    bool north=map.NorthFace(pad,id);
                    var door=map.DeliveryAt(pad,RidgeLayout.SlotCount/2,north);
                    if(run>System.Math.Abs(door.Y-centre.Y)+clearance) continue;
                    for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                    {
                        var load=map.PickupAt(id,slot);
                        var unload=map.DeliveryAt(pad,slot,north);
                        if(RidgeFleet.SegmentDistanceSquared(x,y,load.X,load.Y,unload.X,unload.Y)<=limit)
                            return false;
                    }
                }
            }
            return true;
        }

        // Millimetres. A staggered home can put one end of the haul well
        // inside the width of its receiver. Follow the OUTSIDE of the bend
        // from each outer pickup to the far shoulder of the surveyed pad.
        // Either socket order has to produce the same physical shoulder.
        internal static (int X,int Y) RimShoulder(RidgeSite pad,(int X,int Y) first,
            (int X,int Y) last,int side,float phase,int reach)
        {
            int toe=side<0 ? Mathf.Min(first.X,last.X) : Mathf.Max(first.X,last.X);
            int face=System.Math.Sign(pad.Y-first.Y);
            int start=first.Y-face*RidgeMap.ReliefPitch;
            int x=toe+Mathf.RoundToInt((pad.X+side*pad.HalfX-toe)*Smooth(0,.67f,phase));
            int y=start+Mathf.RoundToInt((pad.Y+face*pad.HalfY-start)*phase);
            return (x+side*reach,y);
        }

        private static IEnumerable<(int X,int Y,int DX,int DY,int Seed,RidgeSite? Home)> SeamRims(RidgeMap map)
        {
            var claimed=new List<(int X,int Y)>();
            const int step=RidgeMap.ReliefPitch;
            for(int id=0;id<map.DrySites;id++)
            {
                if(map.CoastNode(id) || !map.TrySite(id,out var ore)) continue;
                var mouth=map.PickupAt(id,0);
                var last=map.PickupAt(id,RidgeLayout.SlotCount-1);
                RidgeSite? home=null;
                if(ore.Type==0 && LoadingPad(map,id,out int key))
                {
                    var p=map.Pad(key);
                    home=new RidgeSite(key,-1,Hull.Base,p.X,p.Y,scale:map.Scale);
                }
                int span=System.Math.Abs(mouth.X-ore.X)*2;
                int facing=System.Math.Sign(mouth.Y-ore.Y);
                uint seed=unchecked((uint)(ore.X*397^ore.Y*31^map.Dress(ore.X<RidgeLayout.OriginX ? 0 : 1)));
                for(int side=-1;side<=1;side+=2)
                {
                    uint mark=PlantMix(seed,side);
                    if(ore.Type!=0 && (mark&1)==0) continue;
                    var draw=new System.Random((int)(mark>>1));
                    double best=double.NegativeInfinity;
                    (int X,int Y,int DX,int DY,int Seed) rib=default;
                    for(int k=0;k<7;k++)
                    {
                        int x,y;
                        if(home is RidgeSite pad)
                        {
                            float phase=(k+(float)draw.NextDouble())/7;
                            (x,y)=RimShoulder(pad,mouth,last,side,phase,draw.Next(2*step,5*step));
                            if(pad.Distance(x,y)<2*step+map.Scale.Wall(Hull.Worker)) continue;
                        }
                        else
                        {
                            x=ore.X+side*(span+draw.Next(3*step,7*step));
                            y=mouth.Y+facing*draw.Next(2*step,10*step);
                        }
                        if(System.Math.Abs(x-RidgeLayout.OriginX)>=map.LandMargin-step ||
                            y<=map.ShelfTop+step || y>=map.Bottom-step ||
                            !map.Coast.Dry(x,y,step,step) || map.RiverWet(x,y) ||
                            map.Grade(x,y)<=RidgeCoast.Water+step/2 ||
                            !OpenSeam(map,x,y,step*2)) continue;
                        bool close=false;
                        foreach(var other in claimed)
                        {
                            long u=x-other.X,v=y-other.Y;
                            if(u*u+v*v<16L*step*step) { close=true; break; }
                        }
                        if(close) continue;
                        int west=map.Grade(x-step,y),east=map.Grade(x+step,y);
                        int south=map.Grade(x,y+step),north=map.Grade(x,y-step);
                        int dx=south-north,dy=west-east;
                        double fold=(west+east+south+north-4*map.Grade(x,y))/(double)step;
                        double grade=System.Math.Sqrt((double)dx*dx+(double)dy*dy)/(2*step);
                        if(grade>.38) continue;
                        double vein=map.Geology.Mineral((x-RidgeLayout.OriginX)*.001,(map.MainY-y)*.001);
                        double rank=grade+.21*vein+.41*fold-.0005*map.WoodlandDensity(x,y);
                        if(home.HasValue)
                        {
                            // Crooks in the wooded edge and small hollows
                            // hold a broad crown. Leave bare spurs for scree.
                            if(StandUp(map,x,y,530).y<.88f) continue;
                            var bank=SeedBankProfile(map,x,y);
                            var climate=WoodClimate(map,x<RidgeLayout.OriginX ? 0 : 1,x,y);
                            rank+=.55*climate.Wet+.34*bank.Edge+.21*bank.Rim-.43*climate.Exposure;
                        }
                        if(rank<=best) continue;
                        best=rank;
                        rib=(x,y,dx,dy,(int)(mark>>1));
                    }
                    if(double.IsNegativeInfinity(best)) continue;
                    claimed.Add((rib.X,rib.Y));
                    yield return (rib.X,rib.Y,rib.DX,rib.DY,rib.Seed,home);
                }
            }
        }

        // A grass and scree margin can survive where a full tree cannot.
        // Follow one exposed fold on each flank, inside the crown setback.
        // A shaded flank keeps its existing woody floor. No private choice
        // of HQ, stock, route or unit ever enters this survey.
        private static bool MarginSocket(RidgeMap map,in RidgeSite pad,in RidgePlanting.TreePlate plate,int x,int y)
        {
            float side=(Mathf.Abs(x-pad.X)-pad.HalfX)*.001f;
            float along=Mathf.Abs(y-pad.Y)*.001f;
            return pad.Distance(x,y)>=GroveApron && plate.MusterGap(side,along)>=GroveApron*.001f &&
                CatchmentGround(map,x,y) && OpenSeam(map,x,y,GroveApron);
        }

        private static IEnumerable<(int X,int Y,int Seed,float Heart,RidgeSite? Home,Vector2 Run,float Scree)>
            SettlementMargins(RidgeMap map)
        {
            const int step=RidgeMap.ReliefPitch;
            for(int id=0;id<map.DrySites;id++)
            {
                if(!map.TrySite(id,out var ore) || ore.Type!=0 || !LoadingPad(map,id,out int key)) continue;
                var centre=map.Pad(key);
                var pad=new RidgeSite(key,-1,Hull.Base,centre.X,centre.Y,scale:map.Scale);
                var plate=new RidgePlanting.TreePlate(map,pad);
                uint origin=unchecked((uint)(ore.X*397^ore.Y*31^map.Dress(ore.X<RidgeLayout.OriginX ? 0 : 1)));
                for(int side=-1;side<=1;side+=2)
                {
                    var draw=new System.Random((int)(PlantMix(origin,side*step)>>1));
                    float best=float.NegativeInfinity;
                    (int X,int Y,int Seed,float Heart,RidgeSite? Home,Vector2 Run,float Scree) bed=default;
                    // Probe both ends of the work face. On a level bench
                    // follow bedrock strike. On a hillside follow the break
                    // of slope, then spill downslope into the receiving grass.
                    for(int k=0;k<4;k++)
                    {
                        int x=pad.X+side*(pad.HalfX+draw.Next(GroveApron,2*step));
                        int y=pad.Y+(k%2==0 ? 1 : -1)*draw.Next(pad.HalfY/2,pad.HalfY+GroveApron);
                        if(pad.Distance(x,y)>=2*step || !MarginSocket(map,pad,plate,x,y) ||
                            StandUp(map,x,y,GroveApron).y<.86f || !RidgeGrove.FlowerBed(map,x,y)) continue;
                        float light=.001f*map.MeadowLight(x,y);
                        float open=light*(1-.001f*map.WoodlandDensity(x,y));
                        var climate=WoodClimate(map,x<RidgeLayout.OriginX ? 0 : 1,x,y);
                        var fall=climate.Down;
                        var axis=new Vector2(map.Geology.East,map.Geology.North);
                        var contour=new Vector2(fall.y,-fall.x);
                        if(Vector2.Dot(axis,contour)<0) contour=-contour;
                        axis=(axis+contour*4).normalized;
                        if(axis.x*side<0) axis=-axis;
                        var run=(axis+fall+new Vector2(side,0)).normalized;
                        if(run==Vector2.zero) continue;
                        // Stop at a wet edge, a steep shelf or a loading lane.
                        // The material and plants receive the same tip.
                        var tip=Vector2.zero;
                        for(int j=1;j<=4;j++)
                        {
                            int u=x+Mathf.RoundToInt(run.x*(j*step));
                            int v=y-Mathf.RoundToInt(run.y*(j*step));
                            if(!MarginSocket(map,pad,plate,u,v) || StandUp(map,u,v,GroveApron).y<.86f) break;
                            if(j>=2) tip=new Vector2(u-x,y-v);
                        }
                        if(tip==Vector2.zero) continue;
                        var profile=SeedBankProfile(map,x,y);
                        float quality=open*(tip.magnitude/step+profile.Toe+profile.Rim);
                        if(quality<=best) continue;
                        best=quality;
                        float seam=(float)map.Geology.Mineral((x-RidgeLayout.OriginX)*.001,(map.MainY-y)*.001);
                        float scree=Mathf.Clamp01(.5f*(seam+climate.Exposure+open-climate.Wet));
                        float heart=Mathf.Lerp(.35f,.72f,Mathf.Max(profile.Toe,climate.Wet));
                        bed=(x,y,draw.Next(),heart,pad,tip*.001f,scree);
                    }
                    if(!float.IsNegativeInfinity(best)) yield return bed;
                }
            }
        }

        // One disclosed contour for both the litter mask and its rooted cover.
        // A dry rib breaks up the near edge. Its sheltered tongue continues
        // into the wood; a working apron or a wet hollow can stop it short.
        // Positions are survey mm. Run is a displacement in world metres.
        internal static IEnumerable<(int X,int Y,int Seed,float Heart,RidgeSite? Home,Vector2 Run,float Scree)>
            SeamBeds(RidgeMap map)
        {
            foreach(var layer in SeamLayers(map)) yield return layer.Bed;
        }

        // A low, exposed bed never becomes a source of tree sockets. Keep
        // the established woodland and its random draws in their own order.
        private static IEnumerable<((int X,int Y,int Seed,float Heart,RidgeSite? Home,Vector2 Run,float Scree) Bed,
            bool Margin)> SeamLayers(RidgeMap map)
        {
            if(!map.FreePlacement) yield break;
            map=map.DepositGround();
            foreach(var (x,y,dx,dy,seed,home) in SeamRims(map))
            {
                var draw=new System.Random(seed);
                var rock=map.Geology;
                var axis=new Vector2(dx,-dy);
                if (axis.sqrMagnitude<1) axis=new Vector2(rock.East,rock.North);
                axis.Normalize();
                if((seed&1)==0) axis=-axis;
                var wood=Vector2.zero;
                if(home is RidgeSite receiver)
                {
                    wood=SeedBankProfile(map,x,y).Woodward;
                    var bend=new Vector2(receiver.Y-y,receiver.X-x).normalized;
                    if(Vector2.Dot(axis,bend)<0) bend=-bend;
                    axis=(axis+.83f*bend).normalized;
                    if(Vector2.Dot(axis,wood)<0) axis=-axis;
                    axis=(axis+.67f*wood).normalized;
                }
                var across=new Vector2(-axis.y,axis.x);
                for(int i=-1;i<3;i++)
                {
                    int stride=i==0 ? 0 : home.HasValue ? draw.Next(3290,4860) : draw.Next(2380,3650);
                    var delta=i==0 ? Vector2.zero : axis*(i*stride)+across*draw.Next(-1930,1830);
                    int u=x+Mathf.RoundToInt(delta.x),v=y-Mathf.RoundToInt(delta.y);
                    if(!CatchmentGround(map,u,v) || !OpenSeam(map,u,v,GroveApron)) continue;
                    int key=draw.Next();
                    float heart=i==0 ? 1 : i==1 ? .79f : .47f;
                    var run=Vector2.zero;
                    float scree=0;
                    if(home is RidgeSite pad)
                    {
                        if(pad.Distance(u,v)<GroveApron) continue;
                        var bed=WoodClimate(map,u<RidgeLayout.OriginX ? 0 : 1,u,v);
                        float lode=(float)rock.Mineral((u-RidgeLayout.OriginX)*.001,(map.MainY-v)*.001);
                        float sun=.001f*map.MeadowLight(u,v);
                        scree=Smooth(.25f,.91f,.45f*lode+.32f*(1-bed.Wet)+.38f*bed.Exposure+.17f*sun);
                        var fall=bed.Down.normalized;
                        var dir=(i<0 ? -axis : axis)+fall*(.29f+.63f*scree)+wood*.43f;
                        // The outside shoots can reach much farther than
                        // the root flare. Test the middle and end before
                        // painting their soil. Test each real fan again.
                        run=dir.normalized*(2.4f+4.1f*(1-heart)+.001f*(key%1660));
                        for(int j=1;j<=2;j++)
                        {
                            int a=u+Mathf.RoundToInt(run.x*(500*j)),b=v-Mathf.RoundToInt(run.y*(500*j));
                            if(pad.Distance(a,b)>=GroveApron && CatchmentGround(map,a,b) &&
                                OpenSeam(map,a,b,GroveApron)) continue;
                            run=j==1 ? Vector2.zero : .5f*run;
                            break;
                        }
                    }
                    yield return ((u,v,key,heart,home,run,scree),false);
                }
            }
            foreach(var bed in SettlementMargins(map)) yield return (bed,true);
        }

        private static void SeamThickets(RidgeMap map,ValleyMesh leaves)
        {
            var beds=SeamLayers(map);
            map=map.DepositGround();
            foreach(var layerBed in beds)
            {
                var (x,y,seed,heart,home,run,scree)=layerBed.Bed;
                bool margin=layerBed.Margin;
                var draw=new System.Random(seed);
                float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)draw.NextDouble());
                var (wet,exposure,down)=WoodClimate(map,x<RidgeLayout.OriginX ? 0 : 1,x,y);
                float shelter=Mathf.Clamp01(.24f+.54f*wet+.32f*heart-.18f*exposure);
                var fall=down.sqrMagnitude>.0001f ? down.normalized :
                    new Vector2(map.Geology.East,map.Geology.North);
                var along=new Vector2(fall.y,-fall.x);
                // Only decorative kits, never invent a standing timber
                // obstruction. Their existing paired root is retired by
                // RidgePlanting.Brush if the viewer reports a real wall.
                const int crown=2*RidgeMap.ReliefPitch;
                if(!margin && (!home.HasValue || home.Value.Distance(x,y)>=crown) && OpenSeam(map,x,y,crown))
                {
                    if(heart==1)
                    {
                        var fan=fall;
                        if(home is RidgeSite pad)
                        {
                            var outwards=new Vector2(x-pad.X,pad.Y-y).normalized;
                            fan=(outwards+fall*.74f+run.normalized*.39f).normalized;
                        }
                        if(RidgeGrove.PoolTree(map,leaves,x,y,fan,shelter,Pick(.69f,1),Pick(-59,59))
                            && home.HasValue)
                        {
                            // One real, crossfall-tested buttress, starting
                            // on the same root as both halves of the tree.
                            var arm=(fall+.64f*fan).normalized;
                            float length=1.65f+.53f*shelter;
                            RidgeGrove.FallenFork(map,leaves,x,y,arm*(length*.5f),arm,length,true,shelter);
                        }
                    }
                    else
                    {
                        float age=Pick(.52f,.89f),taper=Pick(.72f,1),turn=Pick(0,360);
                        float head=heart*Pick(.42f,.87f);
                        if(home.HasValue)
                            head=Mathf.Lerp(head,heart*(.36f+.45f*shelter+.26f*(1-scree)),.78f);
                        RidgeGrove.NurseTree(map,leaves,x,y,shelter,age,heart,taper,turn,head);
                    }
                }
                // Opening shoulders share the same tongues as the ground
                // material. At remote seams a young shoot follows the lee.
                Vector2 tail=run;
                float tailWet=wet,tailExposure=exposure;
                if(run.sqrMagnitude>0)
                {
                    int u=x+Mathf.RoundToInt(1000*run.x),v=y-Mathf.RoundToInt(1000*run.y);
                    var end=WoodClimate(map,u<RidgeLayout.OriginX ? 0 : 1,u,v);
                    tailWet=end.Wet;
                    tailExposure=end.Exposure;
                    if(Vector2.Dot(along,run)<0) along=-along;
                }
                else if(!home.HasValue && heart<1)
                {
                    var rock=map.Geology;
                    var strike=new Vector2(rock.East,rock.North);
                    if(Vector2.Dot(strike,along)<0) strike=-strike;
                    var sweep=(along+strike*.61f).normalized;
                    float best=float.NegativeInfinity;
                    for(int side=-1;side<=1;side+=2)
                    {
                        float length=3.7f+2.8f*(1-heart)+.001f*(PlantMix((uint)seed,side)%2400);
                        var d=sweep*(side*length)+fall*(.74f+2.41f*exposure);
                        int u=x+Mathf.RoundToInt(1000*d.x),v=y-Mathf.RoundToInt(1000*d.y);
                        if(!CatchmentGround(map,u,v) || !OpenSeam(map,u,v,GroveApron)) continue;
                        var site=WoodClimate(map,u<RidgeLayout.OriginX ? 0 : 1,u,v);
                        float light=map.MeadowLight(u,v)*.001f;
                        float quality=.53f*site.Wet+.34f*light*(1-light)+.24f*light-.48f*site.Exposure;
                        if(quality<=best) continue;
                        best=quality;
                        tail=d;
                        tailWet=site.Wet;
                        tailExposure=site.Exposure;
                    }
                }
                int count=Mathf.RoundToInt(10+11*heart);
                // Below the last viable tree, expose the uphill mineral
                // lip. Along its downhill side the same meadow fans spread
                // sideways into two hummocks with an open saddle between.
                var receiver=margin ? new RidgePlanting.TreePlate(map,home.GetValueOrDefault()) : default;
                var across=new Vector2(-run.y,run.x).normalized;
                if(Vector2.Dot(across,fall)<0) across=-across;
                for(int i=0;i<count;i++)
                {
                    float t=2*(i+Pick(.1f,.9f))/count-1;
                    float pocket=1-t*t;
                    float bed=Pick(-1.43f,1.92f)*(.63f+.62f*pocket);
                    var d=along*(t*(2.16f+heart))+fall*(bed+.51f*Mathf.Sin(t*4));
                    float outlying=tail.sqrMagnitude>0 ? Smooth(heart==1 ? .12f : -.36f,.46f,t) : 0;
                    if(margin)
                    {
                        float fraction=.5f*(1+t);
                        float bank=Mathf.Sin(fraction*2*Mathf.PI);
                        pocket=bank*bank;
                        outlying=fraction;
                        bed*=.24f+.47f*pocket;
                        d=run*fraction+across*(bed+.61f*bank);
                    }
                    else if(outlying>0)
                    {
                        // Leave a few small shoots between the parent and
                        // the outer cushion. Regain stature at its heart.
                        float tip=1-((t-.59f)*(t-.59f)*4);
                        pocket=Mathf.Lerp(pocket,Mathf.Clamp01(tip),outlying);
                        d=Vector2.Lerp(d,tail+along*((t-.59f)*5.2f)+fall*(bed*.61f),outlying);
                    }
                    int u=x+Mathf.RoundToInt(1000*d.x),v=y-Mathf.RoundToInt(1000*d.y);
                    if(margin)
                    {
                        if(!MarginSocket(map,home.GetValueOrDefault(),receiver,u,v)) continue;
                    }
                    else if((home.HasValue && home.Value.Distance(u,v)<GroveApron) ||
                        !CatchmentGround(map,u,v) || !OpenSeam(map,u,v,GroveApron)) continue;
                    float yaw=Pick(0,360);
                    // A broken line of scree on the exposed side fades
                    // into rushes, then the damp fern bed under the fork.
                    bool seam=margin ? bed<-.36f*(1-scree) : home.HasValue ? t<-.72f+.47f*scree &&
                        Mathf.Abs(bed+.5f+.72f*Mathf.Sin(t*5))<.43f+.87f*scree : bed<-.74f;
                    if(seam && SettledChips(map,leaves,u,v,Pick(.41f,.73f),yaw,Pick(.65f,1))) continue;
                    int grade=map.Grade(u,v);
                    float shade=.001f*map.WoodlandDensity(u,v);
                    if(!margin) shade=Mathf.Max(shade,heart*pocket*.8f*(1-outlying));
                    float sun=map.MeadowLight(u,v)*.001f;
                    float soilWet=Mathf.Lerp(wet,tailWet,outlying);
                    float wind=Mathf.Lerp(exposure,tailExposure,outlying);
                    var layer=RidgeGrove.Understory(shade,sun,soilWet,wind,pocket,(grade-RidgeCoast.Water)*.001f);
                    bool bloom=bed<0 && t>.23f && layer.Blossom>.26f && (seed&2)!=0;
                    string key=bloom ? "NurseryBloom" : layer.Rush>.21f || bed<-.48f ||
                        pocket+.53f*soilWet+.48f*layer.Bracken<.71f+.64f*wind*outlying ? "StrandSedge" : "NurseryGreen";
                    float vigor=Mathf.Clamp01(.29f+.41f*pocket+.27f*heart+Pick(-.21f,.23f));
                    if(margin)
                    {
                        bool flowering=layer.Blossom>.26f && pocket>.64f && bed>.31f && (seed&2)!=0;
                        key=flowering ? "NurseryBloom" : layer.Bracken>layer.Rush && soilWet>wind ?
                            "NurseryGreen" : "StrandSedge";
                    }
                    WildFan(map,leaves,key,u,v,grade,vigor,shade,.63f+.53f*pocket,
                        Pick(.62f,.96f),yaw,Mathf.Lerp(shelter,soilWet,outlying),
                        meadow:true,cushion:pocket*Mathf.Lerp(heart,1,outlying));
                }
            }
        }

        // The same clonal bed reaches beyond a canopy break. Run down
        // one side of the clearing, then double back towards its last
        // woody stem. Leave the middle to the short sward. These arcs
        // follow the local fold, never a seed cell centre or a road grid.
        private static Vector2 MeadowRunner(float t,float phase,float seed,Vector2 along,
            Vector2 across,float opening,float sunward)
        {
            float bend=Mathf.Sin(phase+2.4f*t);
            float spur=(1-t*t)*(1.39f+2.16f*seed);
            return opening*(along*(t*(1.17f+.92f*seed))+
                across*(.77f*bend+sunward*spur));
        }

        // A break between two substrates carries the low plants. A rut
        // or a bare rock can shelter a rim, but is never the root bed.
        // Compare the public baked soil across a fold, in the same linear
        // channels used by ValleySurface and the procedural blade field.
        internal static bool MarginBed(Color centre,Color outer,float light)
        {
            float contrast=Mathf.Abs(outer.r-centre.r)+Mathf.Abs(outer.b-centre.b)+
                .48f*Mathf.Abs(outer.g-centre.g);
            float shelter=outer.a-centre.a+.54f*(centre.b-outer.b);
            float fringe=4*light*(1-light);
            return outer.a>.31f && outer.b<.78f && shelter>-.08f &&
                contrast+.36f*fringe+.55f*shelter>.31f;
        }

        // One fall line feeds several interlocking stands. The broad fern
        // heart, wet grass and sunlit seed fringe must each carry a shape
        // across the landscape even at the last authored level of detail.
        private static void SowMeadow(RidgeMap map,int bank,ValleyMesh leaves,FieldPlan plan,
            (int Bank,int Column,int Row,int Seed)? patch=null)
        {
            // A low-plant repaint must resolve exactly which sockets
            // the surveyed wood claimed without reissuing the timber.
            var deadwood=patch.HasValue ? new ValleyMesh() : leaves;
            // One public population, never resown by a patch repaint.
            if(bank==0 && !patch.HasValue) SeamThickets(map,leaves);
            var lanes=map.FreePlacement ? LoadingBounds(map) : null;
            int sign=bank==0 ? -1 : 1, climate=map.Dress(bank);
            int soilClimate=climate; // Repainting a patch never moves the public soil.
            // Four irregular groups per field tile. The shader carries
            // the continuous sward between the instanced flowering drifts.
            const int pitch=VergeSpan/2,half=pitch/2;
            int north=RidgeLayout.SouthY-map.Top;
            int rowBase=RidgeLayout.SouthY-map.Bottom,finish=north;
            int inner=RidgeMap.ReliefShoe,outer=map.Margin;
            if (patch is { } area)
            {
                rowBase+=area.Row*VergeSpan;
                inner+=area.Column*VergeSpan;
                finish=Mathf.Min(map.NorthEnd,rowBase+VergeSpan);
                outer=Mathf.Min(map.LandMargin,inner+VergeSpan);
                climate=unchecked(climate+area.Seed*104729);
            }
            // Extend the innermost tile inwards on the same seed lattice.
            // The first cell is clipped at the meridian. Its shoots may
            // cross it freely and every outlying patch keeps its addresses.
            int first=inner+half;
            if (inner==RidgeMap.ReliefShoe) first-=(inner+pitch-1)/pitch*pitch;
            for (int n=rowBase+half;n<finish+half;n+=pitch)
            for (int r=first;r<outer+half;r+=pitch)
            {
                var draw=new System.Random(unchecked(climate*379+n*71+r*1031));
                float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)draw.NextDouble());
                // Keep the last inland cell reproducible by its patch owner.
                // Past it the same lattice continues across the northern
                // and side returns. Follow the dry bed to the actual water.
                bool coast=n-half>=map.NorthEnd || r-half>=map.LandMargin;
                int right=coast ? map.Margin : map.LandMargin;
                int top=coast ? north : map.NorthEnd;
                int x=RidgeLayout.OriginX+sign*(r+draw.Next(Mathf.Max(-r,-half),Mathf.Min(half,right-r)));
                int y=RidgeLayout.SouthY-n+draw.Next(Mathf.Max(-half,n-top+1),half);
                if (!coast && r<inner && !map.SurveyedDrainage(y)) continue;
                if (coast && map.Coast.Wet(x,y)) continue;
                bool Bed(int u,int v)
                {
                    int radial=Mathf.Abs(u-RidgeLayout.OriginX);
                    if (!coast || radial<map.LandMargin && v>map.ShelfTop)
                        return CatchmentGround(map,u,v);
                    return radial<map.Margin && v>map.Top && v<map.Bottom &&
                        !map.RiverWet(u,v) && map.Grade(u,v)>RidgeCoast.Water+RiparianSink;
                }
                var p=new Vector2(x-RidgeLayout.OriginX,map.MainY-y)*.001f;
                float sun=map.MeadowLight(x,y)*.001f;
                var soil=plan.Profile(p);
                var normal=StandUp(map,x,y,2*RidgeMap.ReliefPitch);
                float basin=Hollow(climate,p.x*.37f,p.y*.37f);
                float humid=Smooth(.31f,.64f,.53f*soil.r+.47f*basin);
                float exposure=Mathf.Clamp01(.58f*soil.b+2.1f*(1-normal.y));
                // On a terrace follow the larger basin's sweep. Turn along
                // the actual contours on the shoulders of the raised ground.
                float angle=normal.y>.994f ? basin*3.4f+sign*.4f : Mathf.Atan2(-normal.x,normal.z);
                angle+=Pick(-.43f,.43f);
                var along=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                // Neighbouring stems run together in colonies. Wet tongues
                // are broad and low, exposed spurs grow compact cushions and
                // open grassland throws flowers in long, broken drifts.
                float wash=Smooth(.14f,.74f,soil.g+.26f*soil.r);
                float damp=Mathf.Clamp01(.51f*humid+.32f*wash+.32f*basin-.21f*exposure);
                var (toe,edge,low,woodward,rim)=SeedBankProfile(map,x,y);
                float canopy=map.WoodlandDensity(x,y)*.001f;
                var floor=RidgeGrove.Understory(canopy,sun,damp,exposure,basin,
                    (map.Grade(x,y)-RidgeCoast.Water)*.001f);
                float fold=Hollow(climate,p.x*.62f+12,p.y*.62f-29);
                float shelter=Mathf.Clamp01(.46f*damp+.34f*toe+.24f*edge+.29f*low+.14f*fold);
                float age=Smooth(.19f,.78f,.61f*fold+.24f*basin+.28f*toe+.12f*edge-.13f*exposure);
                // Follow long broken mineral contacts into the meadow.
                // Convex spurs keep low heather, wet notches carry a
                // succession of recruits away from the established wood.
                float seam=1-Smooth(.04f,.26f,Mathf.Abs((float)map.Geology.Mineral(p.x,p.y)-
                    (.48f+.33f*(fold-.5f))));
                float rib=Smooth(.20f,.76f,.56f*seam+.39f*fold+.38f*low+.41f*edge+.45f*toe-.15f*exposure);
                float thicket=Smooth(.33f,.84f,.43f*toe+.46f*edge+.33f*low+.32f*seam+.34f*fold)*
                    (1-Smooth(.26f,.78f,map.WoodlandDensity(x,y)*.001f));
                // One succession front spans several field tiles. Tie it
                // to real stands and raised benches. Between these arms
                // keep fans instead of evenly peppering the plain with fir.
                float front=Hollow(climate,.21f*p.x-31,.21f*p.y+57);
                float bench=Smooth(5700,14100,map.Grade(x,y))*Smooth(.81f,.96f,normal.y);
                float arm=rim*Smooth(.28f,.73f,.52f*front+.26f*fold+.30f*bench+.24f*toe+.10f*seam);
                float stand=Smooth(.35f,.77f,.48f*front+.34f*rib+.34f*edge+.32f*low+.23f*toe);
                thicket=Mathf.Max(arm,thicket*stand);
                if (Vector2.Dot(along,woodward)<0) woodward=-woodward;
                along=(along+woodward*(1.6f*arm)).normalized;
                var across=new Vector2(-along.y,along.x);
                // Let the same field drifts follow a low seep back into
                // the woods, crossing the end of the bank colonies.
                bool backwater=!coast && map.TidalBank(x,y,pitch,pitch);
                float bow=Pick(-2.7f,2.7f);
                float phase=Pick(-Mathf.PI,Mathf.PI);
                float reach=Pick(3.8f,6.3f)+2.2f*sun+rib*4.3f+5.7f*arm;
                float breadth=Pick(1.24f,2.35f)+sun*1.12f+rib*1.8f+2.1f*arm;
                float pulse=Pick(.72f,1.31f);
                bool flowering=Pick(0,1)<.22f+.48f*sun+.21f*wash;
                int shoots=Mathf.RoundToInt((14+21*sun)*pulse);
                int groups=Mathf.Max(2,Mathf.RoundToInt(shoots*Pick(.13f,.21f)));
                int parent=Mathf.FloorToInt(groups*(.22f+.56f*Mathf.Clamp01(fold)));
                float opening=Smooth(.21f,.79f,sun+.49f*low)*(1-canopy)*(1-.74f*arm);
                int ledgeX=x,ledgeY=y;
                for (int j=0;j<groups;j++)
                {
                    int count=(j+1)*shoots/groups-j*shoots/groups;
                    float t=2*(j+Pick(.19f,.81f))/groups-1;
                    float turn=phase+4.1f*t;
                    float side=bow*t*t+1.43f*Mathf.Sin(turn)+breadth*Pick(-.67f,.74f);
                    var pivot=along*(reach*t)+across*side;
                    var run=(along+across*((2*bow*t+5.86f*Mathf.Cos(turn))/reach+Pick(-.48f,.48f))).normalized;
                    var cross=new Vector2(-run.y,run.x);
                    float length=Pick(.32f,.49f)*count;
                    float twist=Pick(-.81f,.96f);
                    float drift=Pick(.7f,1.26f);
                    float start=Pick(0,360);
                    float pocket=Hollow(climate,(p.x+pivot.x)*2.4f,(p.y+pivot.y)*2.4f);
                    float growth=Smooth(.18f,.76f,pocket+.18f*wash-.09f*exposure);
                    bool flush=flowering && growth>.36f && Pick(0,1)<.65f;
                    float clump=Smooth(.25f,.71f,.39f*growth+.51f*rib+.21f*age-.22f*t*t);
                    // Let neighbouring stands share an asymmetric sweep.
                    // Ferns follow the broad drip line. Flower beds spread
                    // in short scallops across its sunlit side. Open grass
                    // keeps the longer narrow seed trails between the two.
                    float standEdge=Mathf.Max(floor.Bracken,.68f*floor.Rush);
                    float fan=Mathf.Max(standEdge,flush ? floor.Blossom : 0);
                    float curl=twist+.73f*(pocket-.5f);
                    // One flank of the bed faces the opening. Trace that
                    // flank across adjacent groups rather than choosing a
                    // new flower or fern for each consecutive plant.
                    float sunward=Vector2.Dot(cross,woodward)>0 ? -1 : 1;
                    float verge=Smooth(.29f,.71f,.42f*rim+.31f*seam+.34f*growth+
                        .27f*age+.22f*toe-.16f*exposure);
                    float colony=Smooth(.26f,.74f,.53f*fold+.31f*pocket+.21f*wash-
                        .21f*exposure+.17f*toe);
                    // Exchange a single fan near a colony's heart for a
                    // woody stem. Keep the seeded socket count, the light
                    // gaps between drifts and a ragged leading edge.
                    float seed=(PlantMix(unchecked((uint)(climate+n*71+r*1031)),j)>>8)*(1f/16777216);
                    float cohort=arm*(1-Smooth(0,2.6f,Mathf.Abs(j-parent)));
                    int recruit=seed<Mathf.Max(1.72f*cohort,thicket*(.36f+.62f*clump)) ? count/2 : -1;
                    var runner=MeadowRunner(t,phase,seed,along,across,opening,sunward);
                    var root=p+pivot+runner;
                    var soilHere=plan.Profile(root);
                    // The seed and its woody recruits stay on the original
                    // bed. Send the other rosettes across the contour to
                    // catch a change in soil or the edge of a canopy. Move
                    // the whole clump before choosing its species, never
                    // individual leaves after placing roots. The signed
                    // arms alternate so a hollow can feed both shoulders.
                    bool shifted=false;
                    if(!coast && recruit<0 && j!=parent && low<.54f)
                    {
                        float wing=((j+parent)&1)==0 ? -1 : 1;
                        var offset=across*(wing*(3.4f+4.5f*seed))+along*(2.8f*t);
                        var target=root+offset;
                        int mx=RidgeLayout.OriginX+Mathf.RoundToInt(1000*target.x);
                        int my=map.MainY-Mathf.RoundToInt(1000*target.y);
                        if(Bed(mx,my) && map.Grade(mx,my)>RidgeCoast.Water+RiparianSink+RidgeMap.ReliefPitch)
                        {
                            var alternate=plan.Profile(target);
                            if(MarginBed(soilHere,alternate,map.MeadowLight(mx,my)*.001f))
                            {
                                shifted=true;
                                runner+=offset;
                                root=target;
                                soilHere=alternate;
                            }
                        }
                    }
                    float wet=Smooth(.18f,.73f,.62f*soilHere.r+.38f*soilHere.g+.23f*toe);
                    float rock=Smooth(.28f,.77f,.54f*soilHere.b+.39f*seam+.32f*exposure+.22f*low);
                    // Distinct colonies share a ridge of retained fines.
                    // Extend the arms of the rosette bed toward its neighbours
                    // while keeping exposed ribs and wet banks uncongested.
                    float hold=Smooth(.13f,.65f,.61f*soilHere.r+.39f*soilHere.g-.18f*soilHere.b);
                    float heath=opening*(1-low)*(.42f+.58f*hold);
                    float fringeSeed=Smooth(.23f,.69f,.54f*growth+.36f*seed+.28f*fold-.18f*rock);
                    // Evaluate the original, public sky at the same
                    // physical anchor that supplies the soil. A visible
                    // clearance is a viewer operation on these sockets.
                    int baseX=RidgeLayout.OriginX+Mathf.RoundToInt(1000*root.x);
                    int baseY=map.MainY-Mathf.RoundToInt(1000*root.y);
                    var roof=map.Survey.Overhead(baseX,baseY);
                    // Growth contains the depression of the public
                    // tread. A dry rock's naturally thin cover alone
                    // must never be mistaken for a well-used track.
                    float wear=Smooth(.10f,.39f,Mathf.Min(soilHere.r,hold)-soilHere.a);
                    float moistureRun=Smooth(.51f,.81f,soilHere.g+.17f*toe+.31f*low);
                    float bankLight=map.MeadowLight(baseX,baseY)*.001f;
                    float bankCover=map.WoodlandDensity(baseX,baseY)*.001f;
                    // Water held in a high pasture is available to the
                    // roots. It is not an outlet scouring the whole bed.
                    // Keep the scoured bank, scree, duff and worn access.
                    float pasture=roof==RidgeMap.Canopy.Open ? MeadowSky(bankLight,bankCover,
                        (map.Grade(baseX,baseY)-RidgeCoast.Water)*.001f) : 0;
                    pasture*=(1-Smooth(.32f,.73f,exposure))*(1-Smooth(.01f,.20f,wear));
                    moistureRun*=1-pasture*(1-rock);
                    var bedLayer=RidgeGrove.GroundLayer(roof,bankCover,bankLight,wet,
                        rock,exposure,colony,verge,wear,moistureRun);
                    float mantle=bedLayer.Bank;
                    float split=bedLayer.Wash;
                    float pleat=Smooth(.18f,.83f,.45f*seed+.64f*colony+.28f*pocket);
                    // A clump straddles the transition from green grass
                    // to old straw. The dry flank follows the break in
                    // the ground colour across successive seed groups.
                    float hay=0,skirt=0;
                    if (pasture>0)
                    {
                        float ribAtRoot=MeadowFold(soilClimate,root.x,root.y,
                            Hollow(soilClimate,root.x,root.y)-.5f);
                        hay=Smooth(.21f,.76f,.59f*(1-ribAtRoot)+.41f*(1-wet)+.21f*rock);
                        skirt=4*hay*(1-hay);
                    }
                    // One bent centreline carries both ranks of a fern
                    // bank. The older fans shelter the inside of the
                    // turn. New runners and flowers reach towards light.
                    var spine=(run+woodward*(.51f*(.33f+.67f*pleat))).normalized;
                    if (spine.sqrMagnitude<.01f) spine=run;
                    var flank=new Vector2(-spine.y,spine.x);
                    int lip=seed<.5f ? 1 : count-2;
                    // A windfall catches sediment and light just inside
                    // the opening. Sample the full length and both cheeks
                    // with the same native trunk fitter as the seed trees.
                    // The split root and bole each cost one existing fan.
                    float retention=Smooth(.24f,.74f,.49f*hold+.39f*colony+.31f*toe+
                        .26f*bankCover-.29f*rock-.41f*wear);
                    float spanM=1.18f+.31f*count;
                    bool snag=false,seedling=false,heel=false;
                    int spent=0;
                    var knee=Vector2.zero;
                    bool tuft=flush && fringeSeed>.36f && wet>.22f && rock<.74f;
                    for (int i=0;i<count;i++)
                    {
                        float u=2*(i+Pick(.11f,.89f))/count-1;
                        float heart=1-u*u;
                        float sweep=twist*u*u+.37f*Mathf.Sin(5*u+turn);
                        float scatter=drift*Pick(-.57f,.57f);
                        float armSide=(i%2==0 ? 1 : -1)*(.22f+.53f*heart);
                        float fanSide=curl*heart+armSide+scatter*.55f;
                        float span=u*length*(1+.18f*standEdge)+fan*.29f*armSide;
                        var delta=pivot+run*span+cross*Mathf.Lerp(sweep+scatter,fanSide,fan);
                        int dx=x+Mathf.RoundToInt(delta.x*1000),dy=y-Mathf.RoundToInt(delta.y*1000);
                        if (!Bed(dx,dy)) continue;
                        float light=map.MeadowLight(dx,dy)*.001f;
                        float shade=map.WoodlandDensity(dx,dy)*.001f;
                        float vigor=Mathf.Clamp01(.19f+.35f*heart+.47f*growth+
                            Pick(-.17f,.21f)-.11f*exposure);
                        if (vigor<.25f) continue;
                        int grade=map.Grade(dx,dy);
                        float seep=backwater ? 1-Smooth(1100,5400,grade-RidgeCoast.Water) : 0;
                        float moist=damp+.42f*shade-.26f*light+.54f*seep+.31f*clump;
                        var layer=RidgeGrove.Understory(shade,light,damp,exposure,pocket,
                            (grade-RidgeCoast.Water)*.001f);
                        bool outside=sunward*armSide>0;
                        bool openEdge=outside && verge>.41f && colony>.33f;
                        bool bloom=(flush || openEdge) && heart>.16f && layer.Blossom>.26f &&
                            exposure<.72f && (heart<.87f || outside);
                        float nest=verge*colony*heart*(outside ? .38f : 1);
                        moist+=nest*.51f;
                        bool fern=moist+Pick(-.14f,.16f)+.21f*layer.Bracken>.55f+.37f*layer.Rush &&
                            (heart>.21f || shade>.57f);
                        string key=bloom ? "NurseryBloom" : fern ? "NurseryGreen" : "StrandSedge";
                        float habit=Mathf.Lerp(.52f,1,heart)*Mathf.Lerp(.62f,1,growth);
                        if (fern && !bloom)
                            habit*=1+Mathf.Max(.48f*cohort,.42f*layer.Bracken)*heart+.49f*nest;
                        if (bloom) habit=Mathf.Max(habit,.66f+.34f*heart);
                        if (seep>0)
                        {
                            vigor=Mathf.Clamp01(vigor+.31f*seep);
                            habit+=seep*(fern && !bloom ? .72f : .43f)*(.52f+.48f*heart);
                        }
                        float taper=Pick(.73f,1),yaw=start+Pick(-108,108);
                        float heartwood=Mathf.Clamp01(.48f*clump+.39f*growth+.24f*heart-.22f*t*t);
                        if (i==recruit && RidgeGrove.NurseTree(map,patch.HasValue ? null : leaves,dx,dy,
                            shelter,age,heartwood,taper,yaw,cohort*(1-Smooth(.31f,.67f,shade))))
                        {
                            seedling=true;
                            knee=new Vector2(dx-x,y-dy)*.001f;
                            continue;
                        }
                        // Resolve after all seeded draws. Altering a poor
                        // root bed cannot shuffle the next woody recruit.
                        if (spent>0) { spent--; continue; }
                        if (i==0 && j==parent && recruit<0 && count>=5 && !coast &&
                            roof!=RidgeMap.Canopy.Open && retention>.28f && split<.38f && wear<.13f &&
                            Bed(baseX,baseY) && soilHere.a>.49f)
                        {
                            int prior=deadwood.Plants?.Count??0;
                            snag=RidgeGrove.FallenFork(map,deadwood,baseX,baseY,Vector2.zero,spine,
                                Mathf.Min(4.27f,1.53f+.38f*count),false,retention);
                            if (snag)
                            {
                                spent=deadwood.Plants!.Count-prior-1;
                                continue;
                            }
                        }
                        if (seedling && !coast && !heel && retention>.36f && wear<.12f &&
                            count>=5 && i==recruit+1 && heartwood>.42f)
                        {
                            // Keep the exposed root attached to the
                            // actual surviving stem, never the planned one.
                            var ray=(spine*.81f-flank*sunward*(.24f+.43f*pleat)).normalized;
                            float lengthM=1.25f+.84f*heartwood;
                            heel=RidgeGrove.FallenFork(map,deadwood,x+Mathf.RoundToInt(knee.x*1000),
                                y-Mathf.RoundToInt(knee.y*1000),ray*(.5f*lengthM+.03f),ray,
                                lengthM,true,retention);
                            if (heel) continue;
                        }
                        if (layer.Blossom>.5f && !bloom && !fern && growth<.38f && heart<.49f) continue;
                        // Bend the two ranks along the lee of a fallen
                        // trunk or back against a young tree. Stagger their
                        // tips into the grass rather than a row of dots.
                        float cushion=clump*heart;
                        float bend=snag ? .14f*scatter : (.21f+pleat)*u*u+.29f*scatter;
                        float rank=outside ? .37f+.39f*heart : -.22f-.38f*heart;
                        var bedOrigin=seedling ? knee : pivot+runner;
                        float reachM=snag ? .88f*spanM : spanM*(.63f+.23f*rock+.24f*heath);
                        // Retain the stem, root and mineral sockets. In a
                        // sunny opening the same number of low fans spreads
                        // outwards from a crown instead of two planted ranks.
                        // Moist ground supports broad islands. A mature dry
                        // run narrows and breaks out into satellite tufts.
                        float bunch=snag || seedling ? 0 : pasture;
                        if (bunch>0)
                        {
                            reachM*=1-bunch*(.27f+.34f*heart);
                            rank*=1-bunch*(.42f+.19f*skirt);
                            bend=Mathf.Lerp(bend,twist*.53f*u*u+.29f*scatter,bunch);
                        }
                        var arc=bedOrigin+spine*(u*reachM+.27f*scatter)+
                            flank*(sunward*(bend+rank)+.21f*twist*u);
                        float colonyMass=snag || seedling ? 1 :
                            Mathf.Clamp01(.48f+.54f*retention+.23f*mantle-.19f*split);
                        var shoot=Vector2.Lerp(runner,arc-delta,colonyMass);
                        if (bunch>0 && (j!=parent || i!=lip && i!=count/2))
                        {
                            // Golden-angle spacing in metres around the
                            // surviving heart. The seed is stable under
                            // repaint. No new draws from the woody population.
                            float angleRad=phase+6.2831853f*seed+2.3999632f*i+.69f*scatter;
                            float radiusM=Mathf.Sqrt(Mathf.Abs(u))*(.73f+.58f*wet+.51f*seed);
                            float spreadM=radiusM*Mathf.Cos(angleRad)+.48f*hay*u;
                            float curlM=radiusM*Mathf.Sin(angleRad)*(1-.43f*hay);
                            float spur=hay*(outside ? .83f : -.32f)*(1-heart);
                            var island=bedOrigin+spine*spreadM+flank*(curlM+sunward*spur);
                            shoot=Vector2.Lerp(shoot,island-delta,bunch);
                        }
                        int sx=Mathf.RoundToInt(shoot.x*1000),sy=-Mathf.RoundToInt(shoot.y*1000);
                        bool move=(sx!=0 || sy!=0) && Bed(dx+sx,dy+sy);
                        if(shifted && !move) continue;
                        if (move)
                        {
                            dx+=sx;
                            dy+=sy;
                            if(shifted && lanes!=null && !OpenSeam(map,dx,dy,GroveApron,lanes)) continue;
                            grade=map.Grade(dx,dy);
                            light=map.MeadowLight(dx,dy)*.001f;
                            shade=map.WoodlandDensity(dx,dy)*.001f;
                            seep=1-Smooth(1100,5400,grade-RidgeCoast.Water);
                            layer=RidgeGrove.Understory(shade,light,wet,rock,pocket,
                                (grade-RidgeCoast.Water)*.001f);
                            float moisture=Mathf.Max(seep,wet);
                            float mat=opening*(.44f+.56f*heart)*(.63f+.37f*growth);
                            // A sheltered face carries bracken, the
                            // exposed shoulder carries amber reed grass.
                            // Flower colour belongs to a run of siblings.
                            moist=Mathf.Clamp01(.41f*moist+.52f*moisture+.26f*shade+.23f*mat);
                            bool flowers=tuft && !snag && !seedling && layer.Blossom>.26f &&
                                heart>.26f && (outside || u>.14f);
                            float grove=snag || heel ? .96f : seedling ? .72f : retention;
                            float nurse=grove*(outside ? .39f : 1);
                            bool leafy=layer.Rush<.53f && split<.66f &&
                                moist+.34f*nurse+.18f*layer.Bracken+.13f*heart>.64f+.27f*rock;
                            key=flowers ? "NurseryBloom" : leafy ? "NurseryGreen" : "StrandSedge";
                            float crown=heart*(.41f+.59f*nurse);
                            vigor=Mathf.Max(vigor,.24f+.62f*crown+.14f*mat);
                            habit=Mathf.Lerp(habit,.58f+.39f*heart+.48f*nurse,colonyMass);
                            cushion=Mathf.Max(cushion,Mathf.Max(crown,mat*heart));
                            // One broken mineral run per exposed nursery,
                            // exchanging a fringe socket for the uphill
                            // chip. The larger slab shares the same bed.
                            if (j==parent && i==lip && rock>.46f &&
                                SettledChips(map,leaves,dx,dy,.41f+.22f*rock,yaw,taper)) continue;
                            if (j==parent && i==count/2) { ledgeX=dx; ledgeY=dy; }
                        }
                        // Keep a few damp islands under the roof. Elsewhere
                        // expose the bark, fallen wood and the scanned soil.
                        // The high-water toe switches to sedge then bare
                        // mud and chips. No extra terrain or herb layers.
                        float rootBed=Smooth(.30f,.77f,.49f*heart+.42f*hold+.31f*pleat);
                        float exposed=Mathf.Max(split,bedLayer.Duff*(1-.42f*rootBed));
                        if (snag || heel) exposed*=outside ? .68f : .23f;
                        float survivor=(PlantMix(unchecked((uint)(climate+n*71+r*1031)),
                            901+j*73+i)>>8)*(1f/16777216);
                        if (survivor<exposed*(.96f-.26f*heart)) continue;
                        if (mantle>.12f)
                        {
                            float shoulder=mantle*(outside ? .37f : 1);
                            bool flower=tuft && !seedling && !snag && outside &&
                                layer.Blossom>.26f && heart>.32f;
                            key=flower ? "NurseryBloom" : layer.Rush>.58f || split>.52f ?
                                "StrandSedge" : "NurseryGreen";
                            vigor=Mathf.Lerp(vigor,.70f+.30f*heart,mantle);
                            habit=Mathf.Lerp(habit,.73f+shoulder*(.69f+.62f*heart),mantle);
                            cushion=Mathf.Max(cushion,mantle*(.69f+.31f*heart));
                            taper=Mathf.Lerp(taper,.75f+.18f*pleat,mantle);
                            yaw=Mathf.LerpAngle(yaw,Mathf.Atan2(spine.x,spine.y)*Mathf.Rad2Deg+
                                (outside ? 180 : 0)+53f*scatter,mantle);
                        }
                        if (bedLayer.Duff>.6f && key=="NurseryBloom") key="NurseryGreen";
                        // Give each tussock a high straw heart, damp fans
                        // below the fold and a scalloped edge of flowers.
                        // The base and the final socket must both suit
                        // meadow. Never extend a clump into a shaded bank.
                        float sward=bunch<=0 ? 0 : Mathf.Min(bunch,MeadowSky(light,shade,
                            (grade-RidgeCoast.Water)*.001f))*(1-exposed);
                        if (sward>0)
                        {
                            // A squared taper keeps neighbouring stems at
                            // different heights below the patrol envelope.
                            float tuftHeart=Mathf.Clamp01(heart*heart+.19f*scatter);
                            float seedHead=Mathf.Clamp01(.36f*skirt+.32f*hay+.53f*tuftHeart);
                            if (sward>.34f)
                            {
                                bool petals=outside && flowering && skirt>.54f &&
                                    seed<.58f && layer.Blossom>.26f && heart>.18f;
                                bool frond=hay<(outside ? .19f : .57f) && wet>.35f;
                                key=petals ? "NurseryBloom" : frond ? "NurseryGreen" : "StrandSedge";
                            }
                            vigor=Mathf.Lerp(vigor,.48f+.52f*seedHead,sward);
                            cushion=Mathf.Lerp(cushion,.21f+.79f*seedHead,sward);
                            habit=Mathf.Lerp(habit,.51f+tuftHeart*(.72f+.32f*hay+.16f*seed)+.14f*skirt,sward);
                            float bearing=Mathf.Atan2(spine.x,spine.y)*Mathf.Rad2Deg;
                            yaw=Mathf.LerpAngle(yaw,bearing+(outside ? 67 : -67)+
                                59*u+83*scatter,sward);
                        }
                        habit*=1-.58f*exposed;
                        WildFan(map,leaves,key,dx,dy,grade,vigor,shade,habit,
                            taper,yaw,Mathf.Clamp01(.66f*moist+.34f*layer.Bracken),
                            meadow:true,cushion:cushion);
                    }
                }
                if (Pick(0,1)<.25f+.52f*soil.b && Bed(ledgeX,ledgeY))
                    SettledChips(map,leaves,ledgeX,ledgeY,Pick(.42f,.76f),Pick(0,360),Pick(.61f,.96f));
            }
        }

        // The exposed lip of the same embedded stones extends beneath
        // the woodland. Keep the whole cluster seated at every native tier.
        internal static bool SettledChips(RidgeMap map,ValleyMesh leaves,int x,int y,
            float scale,float yaw,float taper)
        {
            int grade=map.Grade(x,y);
            int gap=Mathf.CeilToInt(1000*scale*PlantRadius("BeachcombOre",map.Scale));
            var socket=StandUp(map,x,y,gap);
            for (int a=-1;a<=1;a++)
            for (int b=-1;b<=1;b++)
            {
                float lift=map.Grade(x+a*gap,y+b*gap)-grade;
                float distance=socket.y*lift+gap*(socket.x*a-socket.z*b);
                if (Mathf.Abs(distance)>RiparianSink*.51f) return false;
            }
            var foot=RidgeField.World(x,y,map.Station);
            // The highest detached chip begins below .387 local Y at
            // every native tier. Sink it along the actual bed normal,
            // including the allowed cross-slope deviation.
            // With the tallest detached foot at .3861 and a summit at
            // .5757, the former compression left only 7 mm of the small
            // gravel exposed. Keep the bed and the lateral spread, with
            // enough body above the seat to show the broken faces.
            float thickness=scale*1.24f;
            foot.y=grade*.001f;
            // A loose gravel fan lies across the toe of a slope. Jointed
            // shelves expose a longer, narrow flake along the parent bed.
            // The search radius already allowed a circular socket, so
            // changing the taper and spin keeps all three levels inside.
            var rock=map.Geology;
            float joint=Lithology(map,foot);
            float seep=Seep(map,foot,0,1-socket.y,out float bar);
            float tongue=Smooth(.17f,.77f,.58f*joint+.48f*bar+.16f*(1-seep));
            float bearing=Mathf.Atan2(-rock.North,rock.East);
            float cross=Mathf.Atan2(socket.x,socket.z);
            float slope=Smooth(.002f,.084f,1-socket.y);
            float twist=.5f*Mathf.Atan2(Mathf.Sin(2*(cross-bearing)),Mathf.Cos(2*(cross-bearing)));
            // The longer local extent points along Z. Turn it toward
            // strike and let only the loose debris rotate across it.
            yaw=90+Mathf.Rad2Deg*(bearing+twist*slope*(1-tongue))+
                (yaw-180)*Mathf.Lerp(.29f,.064f,tongue);
            float width=scale*Mathf.Lerp(.84f+.16f*taper,.42f+.21f*taper,tongue);
            foot-=socket*(.387f*thickness+.00051f*RiparianSink);
            var spin=Quaternion.FromToRotation(Vector3.up,socket)*Quaternion.Euler(0,yaw,0);
            leaves.AddStand("BeachcombOre",Matrix4x4.TRS(foot,spin,
                new Vector3(width,thickness,scale)));
            return true;
        }

        // The lower channel keeps its own bank mesh. Farther inland,
        // dry land can now run through the middle of the old course.
        private static bool CatchmentGround(RidgeMap map,int x,int y)
        {
            int r=Mathf.Abs(x-RidgeLayout.OriginX);
            return r<map.LandMargin && y>map.ShelfTop && y<map.Bottom &&
                (r>=RidgeMap.ReliefShoe || map.SurveyedDrainage(y)) &&
                map.Grade(x,y)>RidgeCoast.Water+RiparianSink && !map.RiverWet(x,y);
        }

        // The low stratum is passable. Keep the whole tilted spray, across
        // all its LODs and a gust, inside the public verge and below a patrol.
        // Primary field groups and skirts share the same clearance contract.
        private static float FringeFit(float radius,float rise,Vector3 up)
        {
            float tilt=new Vector2(up.x,up.z).magnitude;
            float fit=Mathf.Min(1,(GroveApron*.001f-RidgePlanting.WindMargin)/(radius+rise*tilt));
            return Mathf.Min(fit,MeadowRise/(rise+radius*tilt));
        }

        private static void GroundCover(RidgeMap map,ValleyMesh leaves,string key,Vector3 root,
            int yaw,Vector3 size,float shelter,Vector3 up)
        {
            size=MeadowCrown(key,size,shelter);
            var plant=PlantEnvelope(key,map.Scale);
            float radius=plant.Radius*Mathf.Max(size.x,size.z),rise=plant.Rise*size.y;
            float fit=FringeFit(radius,rise,up);
            if (fit*rise<.15f) return;
            size*=fit;
            Undergrowth(map,root,up,shelter,true,ref key,ref size);
            var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
            leaves.AddStand(key,Matrix4x4.TRS(root,turn,size));
        }

        // Reuse the very same mineral exposure as the dry grade. Keep
        // settled gravel on the low shelf and let short growth occupy the
        // seams. Never grow through the main ridge. Fit a tilted spray to
        // its approved ground reserve, then check its final vertical span.
        private static bool FitsOutcrop(RidgeMap map,RidgeCoast coast,string key,int x,int y,int gap,
            ref Vector3 size,ref Vector3? normal)
        {
            if (!ForeshoreSlate(map,coast,x,y,out float slate)) return true;
            if (slate>=CapeSlate || key=="BeachcombOre") return false;
            var envelope=PlantEnvelope(key,map.Scale);
            float radius=envelope.Radius*Mathf.Max(size.x,size.z),top=envelope.Rise*size.y;
            var up=normal ?? StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*radius)));
            float slope=new Vector2(up.x,up.z).magnitude;
            float room=gap*.001f-RidgePlanting.WindMargin;
            float gain=Mathf.Min(1,room/(radius+top*slope));
            if (gain<=0 || (top*up.y+radius*slope)*gain>MeadowRise*(1-Smooth(0,CapeSlate,slate)))
                return false;
            size*=gain;
            normal=up;
            return true;
        }

        // The recessed side of a pair of lots catches blades against the
        // projecting shoulder. Drier strips reveal knots of embedded shingle.
        // This is an old woodland bed. Felling, new orders and the current
        // camera never select the sites. The strand owns all live cutouts.
        private static void WoodlandLitter(RidgeMap survey,RidgeCoast coast,int apron,
            System.Action<string,int,int,int,Vector3,Vector2?,bool> plant)
        {
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var lot in survey.GroveBodies(bank,i))
            {
                int run=WindwardReach(survey,lot,includeShort:true);
                if (run<1000*StrandRadius) continue;
                var (side,seam,first,length)=RidgeGrove.SharedEdge(survey,lot);
                int lip=lot.Y-lot.Depth;
                if (side==0 || lip!=first) continue;
                int climate=survey.Dress(bank);
                var drift=new System.Random(unchecked(climate*119+seam*67+side*length));
                float Draw(float low,float high)=>Mathf.Lerp(low,high,(float)drift.NextDouble());
                float width=lot.Width*.002f;
                float fetch=Mathf.Min(run,lot.Depth)*.001f;
                // A staggered pair joins the inside corner. Tail groups
                // spread along the lip and become sparser in open ground.
                int fans=Mathf.CeilToInt((width+fetch)/StrandRadius);
                for (int j=0;j<fans;j++)
                {
                    float across=j<2 ? Draw(.48f,1.01f) : Draw(.06f,.96f)*width;
                    float land=j<2 ? (.64f+j)*Draw(.91f,1.16f) : Draw(.37f,fetch);
                    int x=seam+side*Mathf.RoundToInt(1000*across);
                    int y=lip-Mathf.RoundToInt(1000*land);
                    var foot=RidgeField.World(x,y,survey.Station);
                    float wet=Mathf.Clamp01(Hollow(climate,foot.x,foot.z));
                    float shade=1-Mathf.SmoothStep(0,1,land/fetch);
                    int dx=survey.Grade(x-400,y)-survey.Grade(x+400,y);
                    int dz=survey.Grade(x,y+400)-survey.Grade(x,y-400);
                    // Sweep across an incline. On the settled shelf let
                    // each fan turn independently with the recessed edge.
                    float turn=Mathf.Atan2(dx,-dz)+Draw(-.7f,.7f);
                    if (Mathf.Abs(dx)+Mathf.Abs(dz)<20) turn=Draw(-Mathf.PI,Mathf.PI);
                    var axis=new Vector2(Mathf.Cos(turn),Mathf.Sin(turn));
                    var off=new Vector2(-axis.y,axis.x);
                    float span=Draw(.51f,1.37f)*(.65f+.54f*shade);
                    float spread=Draw(.16f,.47f);
                    int count=Mathf.CeilToInt((1.6f+shade)*span*6);
                    for (int k=0;k<count;k++)
                    {
                        float t=Draw(-1,1),mass=1-t*t;
                        var shift=axis*(t*span)+off*((Draw(-1,1)+side*.68f*mass)*spread);
                        int u=x+Mathf.RoundToInt(1000*shift.x);
                        int v=y+Mathf.RoundToInt(1000*shift.y);
                        if (!coast.Dry(u,v,apron,apron)) continue;
                        bool stone=Draw(0,1)>.28f+.32f*wet+.19f*shade;
                        float radius=stone ? Draw(.107f,.19f) : Draw(.52f,1.02f);
                        // At all native levels the highest detached foot
                        // starts below 0.387 local Y. Keep more shingle
                        // embedded on a curved slope than on settled flats.
                        float rise=stone ? (coast.Grade(u,v)==RidgeCoast.BankHeight
                            ? Draw(.103f,.107f) : Draw(.089f,.096f)) : Draw(.106f,.174f);
                        float slim=Draw(.37f,.82f);
                        var size=new Vector3(radius,rise,radius*slim);
                        int yaw=Mathf.RoundToInt(-Mathf.Rad2Deg*turn+Draw(-58,58));
                        plant(stone ? "BeachcombOre" : "StrandSedge",u,v,yaw,size,null,false);
                    }
                }
            }
        }

        // The crest and the standing wood share a ground flora. Fit
        // dimensions in metres to the authored native levels: one unit of
        // fern is twice as wide as a sedge. A broken clonal run changes
        // habit down the slope, without repeating a single rosette at
        // matching intervals. Only the woodlot can support woody regrowth.
        internal static void Copse(RidgeMap map,int x,int y,float shelter,bool woody,
            System.Action<string,int,int,int,Vector3> place)
        {
            int climate=map.Dress(x<RidgeLayout.OriginX ? 0 : 1);
            var seed=new System.Random(unchecked(x*127+y*319+climate));
            float Draw(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)seed.NextDouble());
            float moss=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f));
            var tilt=StandUp(map,x,y,RidgeMap.ReliefPitch/2);
            float turn=Mathf.Atan2(-tilt.x,tilt.z);
            if (tilt.y>.997f) turn=Draw(-Mathf.PI,Mathf.PI);
            float angle=turn+Draw(-.64f,.64f)+(seed.Next(2)==0 ? 0 : Mathf.PI);
            var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
            var cross=new Vector2(-axis.y,axis.x);
            float bend=Draw(-.83f,.69f),reach=Draw(1.41f,2.63f),width=Draw(.44f,1.09f);
            float wet=Mathf.Clamp01(.51f*moss+.49f*shelter);
            bool brush=woody && Draw(.12f,.77f)<wet;
            if (brush && map.MeadowLight(x,y)>=500) brush=false;
            bool open=Draw(.21f,.97f)>wet;
            float drift=Draw(-.5f,.5f);
            // The sheltered edge is a nursery. Run the stems up the
            // contour, giving each room towards the adjacent opening,
            // with the fern bank on the other side of their shared arc.
            float lee=Vector2.Dot(cross,new Vector2(tilt.x,tilt.z))<0 ? -1 : 1;
            int stems=brush ? seed.Next(2,5) : 0;
            int shoots=Mathf.CeilToInt((4+3*wet)*reach*width)+5;
            for (int i=-stems;i<shoots;i++)
            {
                bool tree=i<0;
                float t=tree ? (i+Draw(.1f,.9f))/stems+.64f : 2*(i+Draw(.09f,.91f))/shoots-1;
                float across=Draw(-1,1)*(tree ? .39f : 1-.55f*t*t);
                float heart=1-t*t;
                float curve=bend*t*t+drift*t;
                if (woody)
                {
                    float rank=tree ? -.53f : (i&1)==0 ? .75f : .14f;
                    float sweep=lee*(rank+.42f*heart)+.19f*Mathf.Sin(4*t+drift);
                    across=.48f*across+sweep;
                    curve+=.38f*lee*t;
                }
                var p=axis*(reach*t)+cross*(width*across+curve);
                int u=x+Mathf.RoundToInt(p.x*1000),v=y-Mathf.RoundToInt(p.y*1000);
                float vigor=Mathf.Clamp01(.93f-.63f*t*t-.27f*across*across+Draw(-.24f,.17f));
                string key;
                float radius,height;
                if (tree)
                {
                    key=Draw(0,1)<.32f+.53f*wet ? "FirWide" : "LarchWide";
                    float leader=Smooth(.11f,.84f,heart)*Smooth(.19f,.67f,wet);
                    height=(.64f+1.51f*vigor)*Draw(.61f,1.13f)*(.82f+.18f*leader);
                    radius=height*Draw(.41f,.67f);
                }
                else
                {
                    // Warm narrow blades on the dry shoulder. Low
                    // overlapping fronds in the damp centre, with accents
                    // confined to the sunlit ends of a few runs.
                    float mix=Draw(0,1);
                    bool blades=open ? mix>.28f : mix>.26f+.49f*vigor;
                    key=blades ? (open && mix>.74f ? "FieldBarley" : "StrandSedge") :
                        mix<.09f && open && t>.27f ? "NurseryBloom" : "NurseryGreen";
                    radius=(.19f+.41f*vigor)*Draw(.68f,1.08f);
                    height=(.21f+.43f*vigor)*Draw(.69f,1.19f);
                    if (blades) radius*=.74f;
                    else height*=.78f;
                    if (woody)
                    {
                        // The highland stand calls here at its own drip
                        // line. Fern lobes overlap in the lee, leaving
                        // the forest floor open between the runners.
                        float clump=Mathf.Clamp01(.36f+.36f*Mathf.Sin(5*t+drift)+.34f*wet+
                            .19f*heart+.21f*lee*across);
                        bool rosette=clump>.45f && (wet>.4f || vigor>.46f);
                        key=rosette ? "NurseryGreen" :
                            clump>.36f && open && mix>.86f ? "NurseryBloom" : "StrandSedge";
                        radius*=rosette ? 1.44f+.58f*clump : .68f+.49f*clump;
                        height*=rosette ? 1.03f+.39f*clump : .34f+.48f*clump;
                    }
                }
                var native=PlantEnvelope(key,map.Scale);
                float broad=radius/native.Radius;
                var size=new Vector3(broad,height/native.Rise,broad*Draw(.58f,.98f));
                place(key,u,v,seed.Next(360),size);
            }
        }

        // Wind-pruned fir and larch take root between the exposed sheets.
        // The public capes define these pockets, including the approach to
        // an unbuilt shore. Live clearances still belong to ObserveStrand.
        private static void ForelandThickets(RidgeMap map,RidgeCoast coast,int apron,
            System.Action<string,int,int,int,Vector3> low,
            System.Func<string,int,int,int,Vector3,int,bool> leader)
        {
            var roots=new List<(Vector2 Foot,int Gap)>();
            var understory=new List<(string Key,int X,int Y,int Yaw,Vector3 Size,int Gap)>();
            bool Spaced(Vector2 foot,int gap,bool high)
            {
                foreach (var root in roots)
                {
                    float apart=(high ? .45f : .39f)*(gap+root.Gap);
                    if ((foot-root.Foot).sqrMagnitude<apart*apart) return false;
                }
                return true;
            }
            int lip=coast.ShelfTop-RidgeCoast.Slope;
            const int half=RidgeMap.ReliefPitch/2;
            foreach (var peak in coast.OutcropPeaks)
            {
                int climate=map.Dress(peak.X<RidgeLayout.OriginX ? 0 : 1);
                var seed=new System.Random(unchecked(peak.X*139+peak.Y*673+climate*389));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                int relief=coast.RockRise(peak.X,peak.Y);
                float shelter=1-Smooth(2*RidgeCoast.DryLength,4*RidgeCoast.DryLength,lip-peak.Y);
                int side=seed.Next(2)==0 ? 1 : -1;
                // Distribute pockets across the saddle as well as the two
                // summits. The broader outer bluff supports a deeper stand.
                // Both sides thin out where the grade dies or the rock shows.
                int reach=Mathf.Min(RidgeCoast.DryLength,2*relief+half);
                bool bluff=coast.SideStart-Mathf.Abs(peak.X-RidgeLayout.OriginX)<RidgeCoast.DockHalf;
                int groups=Mathf.CeilToInt(2*reach/(bluff ? half : 1000*StrandRadius));
                for (int group=0;group<groups;group++)
                {
                    int cx=peak.X+side*Mathf.RoundToInt(relief*Draw(.14f,1.12f));
                    float alongBed=(group+Draw(.06f,.94f))/groups;
                    int cy=peak.Y+Mathf.RoundToInt((2*alongBed-1)*reach);
                    side=-side;
                    var up=StandUp(map,cx,cy,half);
                    var slope=new Vector2(up.x,up.z);
                    var down=slope.sqrMagnitude<.01f ? Vector2.right : slope.normalized;
                    var along=new Vector2(down.y,-down.x);
                    float span=Draw(1.85f,3.65f);
                    float vigor=Draw(.70f,1.15f)*(.69f+.31f*shelter);
                    float bow=Draw(-.9f,.9f),phase=Draw(0,2*Mathf.PI);
                    int shoots=Mathf.CeilToInt(10*span);
                    bool led=false;
                    for (int j=0;j<shoots;j++)
                    {
                        float angle=phase+j*2.399963f+Draw(-.32f,.32f);
                        float r=Mathf.Sqrt((j+Draw(.06f,.94f))/shoots);
                        var p=along*(span*r*Mathf.Cos(angle))+
                            down*(Draw(1.1f,2.15f)*r*Mathf.Sin(angle)+bow*r*r);
                        int x=cx+Mathf.RoundToInt(p.x*1000),y=cy-Mathf.RoundToInt(p.y*1000);
                        float age=vigor*(1-.62f*r*r)*Draw(.81f,1.17f);
                        float tint=Draw(0,1),breadth=Draw(.86f,1.22f),slim=Draw(.72f,1);
                        int yaw=seed.Next(360);
                        if (y>lip || Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) continue;
                        float wet=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,
                            (map.MainY-y)*.001f));
                        bool young=j>=12;
                        if (young)
                        {
                            if (coast.RockRise(x,y)<=0 && coast.RockRise(x-half,y)<=0 &&
                                coast.RockRise(x+half,y)<=0) continue;
                            string herb=tint<.47f+.36f*wet ? "NurseryGreen" :
                                tint>.93f ? "NurseryBloom" : "StrandSedge";
                            float wide=(.48f+age)*breadth;
                            float top=(.22f+.72f*age)*(.82f+.34f*wet);
                            low(herb,x,y,yaw,new Vector3(wide,top,wide*slim));
                            // The dense core can lie entirely on bare rock.
                            // Probe the surrounding spray for young trees
                            // on the bluff side draining into the saddle.
                            // Stay off the inner fold and the flat approach.
                            if (!bluff || coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX)>=RidgeCoast.DockHalf)
                                continue;
                            int step=x<RidgeLayout.OriginX ? half : -half;
                            if (coast.RockRise(x-step,y)<=coast.RockRise(x+step,y)) continue;
                        }
                        if (!ForeshoreSlate(map,coast,x,y,out float slate) || slate>=CapeSlate) continue;
                        // A rejected first seed used to dwarf the whole patch.
                        // Let another lead. Only a deep root on the outside
                        // shoulder can reach the catalogue height. Keep its
                        // whole crown inside that strip, clear of the service
                        // depth and inside the existing observed tree cut.
                        int edge=coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX);
                        int room=Mathf.Min(edge,RidgeCoast.DockHalf-edge);
                        int lift=coast.RockRise(x,y);
                        // A shallow toe can carry herbs but a rigid stem
                        // there can occupy an approaching chassis. Require
                        // the inner bank to support the root plate over a
                        // full clearance, without consulting live actors.
                        if (lift<=ReturnSink) continue;
                        if (edge>=RidgeCoast.DockHalf)
                        {
                            const int spanMM=RidgeLayout.Clearance;
                            if (coast.RockRise(x-spanMM,y)<=2*ReturnSink ||
                                coast.RockRise(x+spanMM,y)<=2*ReturnSink ||
                                coast.RockRise(x,y-spanMM)<=2*ReturnSink ||
                                coast.RockRise(x,y+spanMM)<=2*ReturnSink) continue;
                        }
                        bool deep=room>1000*StrandRadius && lift>2*ReturnSink;
                        bool high=!young && (!led || deep && age>.6f);
                        bool mature=deep && high;
                        string key=tint<.28f+.32f*wet ? "FirWide" : "LarchWide";
                        var envelope=PlantEnvelope(key,map.Scale);
                        float topHeight=mature ? map.Scale.Get(key).HeightM : 4*MeadowRise;
                        // The rising inner fold already occupies the sightline.
                        // Give the taller shoots to its hollows, not its crest.
                        if (edge>=RidgeCoast.DockHalf)
                            topHeight=Mathf.Max(2*MeadowRise,topHeight-.001f*lift);
                        // Open-grown shoots reach farther than the
                        // compressed lower tier under mature branches.
                        float vigorAtFoot=young ? Mathf.Min(1,.46f+.54f*age) : .31f+.46f*age;
                        float tall=topHeight*(high ? Mathf.Min(1,.53f+.59f*age) : vigorAtFoot);
                        if (!mature) tall=Mathf.Max(tall,MeadowRise+.001f*ReturnSink);
                        float radius=mature ? Mathf.Min(ReturnCrown,room*.001f) : StrandRadius;
                        float width=Mathf.Min((radius-RidgePlanting.WindMargin)/envelope.Radius,
                            tall*breadth*(high ? 1.17f : young ? 1.36f : 1.67f));
                        int gap=Mathf.CeilToInt(1000*(width*envelope.Radius+RidgePlanting.WindMargin));
                        if (mature)
                        {
                            int dry=RidgePier.For(map.Scale).ServiceDistance+gap;
                            if (!coast.Dry(x,y,dry,dry)) continue;
                        }
                        int socket=Mathf.CeilToInt(30*width);
                        int rim=socket+Mathf.CeilToInt(1000*RidgePlanting.WindMargin);
                        if (coast.RockRise(x-rim,y)<=0 || coast.RockRise(x+rim,y)<=0 ||
                            coast.RockRise(x,y-rim)<=0 || coast.RockRise(x,y+rim)<=0) continue;
                        var foot=new Vector2(x,y);
                        if (!Spaced(foot,gap,high)) continue;
                        bool fits=true;
                        int grade=map.Grade(x,y);
                        for (int i=-1;fits && i<=1;i++)
                        for (int k=-1;fits && k<=1;k++)
                        {
                            if (i==0 && k==0) continue;
                            int a=x+i*socket,b=y+k*socket;
                            fits=Mathf.Abs(map.Grade(a,b)-grade)<=ReturnSink &&
                                ForeshoreSlate(map,coast,a,b,out float collar) && collar<CapeSlate;
                        }
                        var size=new Vector3(width,tall/envelope.Rise,width*slim);
                        if (!fits) continue;
                        if (young)
                        {
                            // Resolve these after every established root.
                            // Filling a gap must never displace a leader.
                            understory.Add((key,x,y,yaw,size,gap));
                            continue;
                        }
                        if (!leader(key,x,y,yaw,size,gap)) continue;
                        roots.Add((foot,gap));
                        if (high) Copse(map,x,y,.87f,false,Seam);
                        led=true;
                        // Leaf mould gathers against the uphill side of a
                        // rooted stem. Follow its contour onto the shoulder.
                        // Use a separate seed so the same leaders and gaps
                        // survive every rejection. The existing low path
                        // rejects exposed slate, reservations and oversize
                        // crowns and takes the contact normal at each foot.
                        var bed=new System.Random(unchecked(x*613+y*47+climate));
                        float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)bed.NextDouble());
                        float spread=gap*.001f;
                        int runners=8+Mathf.CeilToInt(3*spread);
                        var tangent=along*(bed.Next(2)==0 ? -1 : 1);
                        var drift=Vector2.zero;
                        for (int h=0;h<runners;h++)
                        {
                            // Follow the local contour, including reversals at
                            // a saddle. The first two fans straddle the trunk.
                            int a=x+Mathf.RoundToInt(1000*drift.x);
                            int b=y-Mathf.RoundToInt(1000*drift.y);
                            var tilt=StandUp(map,a,b,half);
                            var fall=new Vector2(tilt.x,tilt.z);
                            fall=fall.sqrMagnitude<.01f ? down : fall.normalized;
                            var seam=new Vector2(fall.y,-fall.x);
                            tangent=Vector2.Dot(seam,tangent)<0 ? -seam : seam;
                            float reachAtFoot=(h+Pick(.1f,.9f))/runners;
                            if (h>1) drift+=tangent*Pick(.12f,.28f);
                            var delta=drift+tangent*(h%2==0 ? -.18f : .21f)-
                                fall*(h<2 ? Pick(-.13f,.13f) : Pick(-.47f,.58f));
                            int u=x+Mathf.RoundToInt(1000*delta.x),v=y-Mathf.RoundToInt(1000*delta.y);
                            float mass=(1-.51f*reachAtFoot)*Pick(.88f,1.16f);
                            string runner=Pick(0,1)<.42f+.38f*wet ? "NurseryGreen" : "StrandSedge";
                            float widthAtFoot=mass*Pick(.86f,1.56f);
                            var spray=new Vector3(widthAtFoot,(.62f+.33f*wet)*mass,widthAtFoot*Pick(.67f,1));
                            int turn=bed.Next(360);
                            if (v>lip || Mathf.Abs(u-RidgeLayout.OriginX)>=coast.SideStart ||
                                coast.RockRise(u,v)<=0 || !coast.Dry(u,v,apron,apron)) continue;
                            low(runner,u,v,turn,spray);
                        }
                    }
                }
            }
            void Seam(string key,int x,int y,int yaw,Vector3 size)
            {
                if (y<=lip && Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart &&
                    coast.RockRise(x,y)>0 && coast.Dry(x,y,apron,apron)) low(key,x,y,yaw,size);
            }
            foreach (var (key,x,y,yaw,size,gap) in understory)
            {
                var foot=new Vector2(x,y);
                if (!Spaced(foot,gap,false) || !leader(key,x,y,yaw,size,gap)) continue;
                roots.Add((foot,gap));
                // Trail shorter runners in either direction along the
                // actual contour. The same slate, lane and grade checks
                // apply even when only the far side remains exposed.
                var up=StandUp(map,x,y,half);
                var seam=new Vector2(up.z,-up.x).normalized;
                if (seam.sqrMagnitude==0) continue;
                var seed=new System.Random(unchecked(x*613+y*47));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                for (int i=0;i<5;i++)
                {
                    float distance=(i%2==0 ? 1 : -1)*(.15f+i*.14f)*Draw(.81f,1.17f);
                    int u=x+Mathf.RoundToInt(1000*distance*seam.x);
                    int v=y-Mathf.RoundToInt(1000*distance*seam.y);
                    float width=Draw(.89f,1.57f)*(1-.12f*i);
                    string herb=i<2 ? "NurseryGreen" : "StrandSedge";
                    var spray=new Vector3(width,width*Draw(.47f,.77f),width*Draw(.62f,.94f));
                    int turn=seed.Next(360);
                    if (v<=lip && Mathf.Abs(u-RidgeLayout.OriginX)<coast.SideStart &&
                        coast.RockRise(u,v)>0 && coast.Dry(u,v,apron,apron)) low(herb,u,v,turn,spray);
                }
            }
        }

        // The lee between the old cape and the newer bluff was an empty
        // strip. Grow from the two actual outer crests towards the woods,
        // in drifts of related trees. A branch crosses the survey seam
        // only on deep soil. The two stone faces retain their own pockets.
        private static void ForelandShelter(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
            System.Action<string,int,int,int,Vector3> low,
            System.Func<string,int,int,int,Vector3,int,bool> leader)
        {
            const int lipDepth=RidgeCoast.DockHalf;
            int lip=coast.ShelfTop-RidgeCoast.Slope;
            int service=RidgePier.For(map.Scale).ServiceDistance;
            var roots=new List<(Vector2 Foot,float Gap)>();
            // Respect trees already rooted by the timber, shore and
            // escarpment passes. Only the two ends of this shelf can meet.
            if (plants.Plants is { } prior)
                foreach (var (name,pose) in prior)
                {
                    if (name is not ("FirWide" or "LarchWide")) continue;
                    if (Mathf.Abs(Mathf.Abs(pose.m03)*1000-coast.SideStart)>2*lipDepth ||
                        Mathf.Abs(map.MainY-pose.m23*1000-lip)>RidgeCoast.Slope) continue;
                    var foot=new Vector2(RidgeLayout.OriginX+pose.m03*1000,map.MainY-pose.m23*1000);
                    var scale=pose.lossyScale;
                    float radius=PlantRadius(name,map.Scale)*Mathf.Max(scale.x,scale.z);
                    roots.Add((foot,1000*(radius+RidgePlanting.WindMargin)));
                }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1,corner=RidgeLayout.OriginX+sign*coast.SideStart;
                int near=int.MinValue,far=int.MaxValue;
                foreach (var peak in coast.OutcropPeaks)
                {
                    if (Mathf.Abs(peak.X-corner)>=lipDepth) continue;
                    near=Mathf.Max(near,peak.Y);
                    far=Mathf.Min(far,peak.Y);
                }
                if (near<=far) continue;
                var spur=coast.SpurPeak(bank);
                var top=new Vector2((spur.X-RidgeLayout.OriginX)*.001f,(map.MainY-spur.Y)*.001f);
                int climate=map.Dress(bank);
                // Tilt the older mass into the wood, split at the col
                // and send a shorter tongue downhill. The hollow between
                // the groups opens towards the water. Units are survey mm.
                int span=near-far;
                Clump(lip+span, -lipDepth/3, span, .94f);
                Clump(lip, lipDepth/5, span, 1);
                Clump(near, -lipDepth/6, span*3/4, .95f);
                Clump((near+far)/2, lipDepth/2, span, 1);
                Clump(far, -lipDepth/5, span*2/3, .84f);
                Clump(far-span, -lipDepth/4, span*2/3, .79f);

                void Clump(int cy,int offset,int reach,float age)
                {
                    var rng=new System.Random(unchecked(climate*389+cy*113+offset*457));
                    float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)rng.NextDouble());
                    float twist=Draw(-.72f,.72f),bow=Draw(-.45f,.45f);
                    float bearing=Draw(0,2*Mathf.PI);
                    float leading=Draw(.35f,.93f);
                    int shots=Mathf.CeilToInt(reach*.003f);
                    for (int j=0;j<shots;j++)
                    {
                        float angle=bearing+2.399963f*j+Draw(-.27f,.27f);
                        float r=Mathf.Sqrt((j+Draw(.1f,.9f))/shots);
                        float t=r*Mathf.Cos(angle),cross=r*Mathf.Sin(angle);
                        float taper=Mathf.Clamp01(1-.76f*r*r+.18f*t);
                        int x=corner+sign*(offset+Mathf.RoundToInt(reach*
                            (twist*t+bow*t*t+cross*(.51f+.21f*t))));
                        int y=cy+Mathf.RoundToInt(reach*t*.84f);
                        float maturity=age*taper*Draw(.85f,1.33f);
                        float species=Draw(0,1),spread=Draw(1.16f,1.64f),slim=Draw(.71f,1);
                        int yaw=rng.Next(360);
                        float wet=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f));
                        string key=species<leading+.23f*(wet-.5f) ? "LarchWide" : "FirWide";
                        var envelope=PlantEnvelope(key,map.Scale);
                        float height=map.Scale.Get(key).HeightM*Mathf.Clamp(.12f+maturity,.26f,1);
                        float width=Mathf.Min((ReturnCrown-RidgePlanting.WindMargin)/envelope.Radius,
                            height*spread);
                        int gap=Mathf.CeilToInt(1000*(width*envelope.Radius+RidgePlanting.WindMargin));
                        int outward=sign*(x-corner);
                        if (outward-gap< -lipDepth || outward+gap>lipDepth ||
                            !coast.Dry(x,y,service+gap,service+gap)) continue;
                        // Leave the saddle open on the outer side of the
                        // last fold. Only the sheltered lip extends farther.
                        if (y<far-RidgeCoast.DryLength/2 &&
                            (outward+gap>0 || outward-gap< -RidgeCoast.DryLength)) continue;
                        var foot=new Vector2(x,y);
                        bool clear=true;
                        foreach (var root in roots)
                        {
                            float distance=(.30f+.10f*taper)*(root.Gap+gap);
                            if ((root.Foot-foot).sqrMagnitude<distance*distance) { clear=false;break; }
                        }
                        if (!clear) continue;
                        int socket=Mathf.CeilToInt(30*width);
                        int h=map.Grade(x,y);
                        for (int i=-1;i<=1 && clear;i++)
                        for (int k=-1;k<=1 && clear;k++)
                        {
                            int u=x+i*socket,v=y+k*socket;
                            if (Mathf.Abs(h-map.Grade(u,v))>ReturnSink) { clear=false;break; }
                            if (coast.RockRise(u,v)<=0) continue;
                            // Keep the bare ribs and their changing silhouette.
                            // Established thickets own the face on the inside.
                            if (sign*(u-corner)<=0 || CapeSpine((u-RidgeLayout.OriginX)*.001f,
                                    (map.MainY-v)*.001f,top)>=CapeSlate) clear=false;
                        }
                        if (!clear || !leader(key,x,y,yaw,new Vector3(width,height/envelope.Rise,width*slim),gap))
                            continue;
                        roots.Add((foot,gap));

                        // Younger shoulders get a mixed contour run
                        // instead of the same collar of large ferns.
                        // Use the whole public clearance here too.
                        void Collar(string name,int u,int v,int turn,Vector3 size)
                        {
                            int dry=service+Mathf.CeilToInt(1000*StrandRadius);
                            if (!coast.Dry(u,v,dry,dry)) return;
                            if (sign*(u-corner)>0 && coast.RockRise(u,v)>0 &&
                                CapeSpine((u-RidgeLayout.OriginX)*.001f,(map.MainY-v)*.001f,top)>=CapeSlate)
                                return;
                            low(name,u,v,turn,size);
                        }
                        Copse(map,x,y,gap/(1000*ReturnCrown),false,Collar);
                    }
                }
            }
        }


        // On both banks, cohorts spread along shallow folds and break at
        // the dry lip. Use the same public moisture field as the ground.
        // Shorter plants never grow beyond their already fitted envelope.
        internal static float CoastalGrowth(int climate,Vector3 foot,string key,float shade,float slope)
        {
            float wet=Mathf.Clamp01(Hollow(climate,foot.x,foot.z));
            float across=.32f*foot.x+.13f*foot.z;
            float along=.21f*foot.z-.08f*foot.x;
            float shelter=Mathf.PerlinNoise(63+across+2.3f*wet,19+along);
            float tips=Mathf.PerlinNoise(32+1.94f*along,87+1.51f*across);
            float mass=Smooth(.26f,.73f,shelter*.67f+tips*.33f+.16f*(wet-.5f)+.11f*shade-.13f*slope);
            // A few broad mature fans amongst low runners. Dry stems
            // remain prominent in knots instead of drawing a continuous
            // yellow contour along every break in the grass.
            float age=Smooth(.18f,.83f,tips);
            // The native blades have already been fitted to the slope
            // and the clear route. Keep contiguous beds at full spread in
            // damp folds, with isolated shoots restricted to the dry gaps.
            float gain=.39f+.44f*mass+.17f*age;
            if (key is "NurseryGreen" or "StrandSedge")
                gain=Mathf.Lerp(gain,1,Smooth(.25f,.77f,mass+.18f*wet+.13f*shade));
            if (key=="FieldBarley") gain*=.54f+.46f*Smooth(.37f,.81f,shelter);
            if (key=="NurseryBloom") gain=.51f+.46f*mass;
            return gain;
        }


        // CU-N01 / FS-N01. A wooded shelf sheds short fans of emergent
        // growth onto bare silt. The trees and windfalls belong to the
        // standing lot. These low plants are independent, occupy only dry
        // public land and use the strand's observed building suppression.
        private static void WoodlandFringe(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
            List<(int X,int Y,int Width,int Depth)> reserve,int apron)
        {
            var survey=map.Survey;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for (int i=0;i<survey.GroveCount;i++)
                    foreach (var body in survey.GroveBodies(bank,i)) reserve.Add(body);
            }
            RidgeGrove.WindwardBelt(map,coast,apron,PlantOnSlope);
            WoodlandLitter(survey,coast,apron,PlantOnSlope);
            ForelandThickets(map,coast,apron,YoungCover,YoungTree);
            ForelandShelter(map,coast,plants,YoungCover,YoungTree);
            // The inland meadow ends before the outer return. Let short
            // seed beds trail down the landward side of the working strip.
            // No installed berth or observer enters their seed. Use the same
            // occupancy and service clearing as the rest of the strand.
            {
                void Shoulder(string key,int x,int y,int yaw,Vector3 size)
                {
                    if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+StrandApron ||
                        y<coast.ShelfTop || !coast.Dry(x,y,apron,apron)) return;
                    RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.66f,meadow:true);
                }
                // Grow from the actual public canopy on the side slopes.
                // The detached tips face downhill and trail beyond the drip
                // line. Use a fixed prefix so the low growth cannot reseed
                // itself. Harvestable timber and surveyed openings stay free.
                if (plants.Plants is { } trees)
                {
                    int count=trees.Count;
                    for (int i=0;i<count;i++)
                    {
                        var (key,pose)=trees[i];
                        if (key is not ("FirWide" or "LarchWide")) continue;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(pose.m03*1000);
                        int y=map.MainY-Mathf.RoundToInt(pose.m23*1000);
                        if (y<coast.ShelfTop || Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) continue;
                        int bank=x<RidgeLayout.OriginX ? 0 : 1;
                        var (wet,wind,fall)=WoodClimate(map,bank,x,y);
                        float shade=Mathf.Clamp01(.48f+.63f*wet-.38f*wind);
                        Copse(map,x,y,shade,false,Shoulder);
                        if (shade<.45f || fall.sqrMagnitude<.0001f) continue;
                        var drip=fall.normalized*(1000*PlantRadius(key,map.Scale)*pose.lossyScale.x);
                        Copse(map,x+Mathf.RoundToInt(drip.x),y-Mathf.RoundToInt(drip.y),shade,false,Shoulder);
                    }
                }
                foreach (var edge in coast.Shores)
                {
                    if (Mathf.Abs(edge.X-RidgeLayout.OriginX)<coast.SideStart &&
                        Mathf.Abs(edge.At(edge.Length).X-RidgeLayout.OriginX)<coast.SideStart) continue;
                    var fringe=new System.Random(unchecked(edge.X*4177+edge.Y*1327+map.Dress(0)));
                    for (int at=fringe.Next(HoldingPitch);at<edge.Length;at+=fringe.Next(HoldingPitch/2,HoldingPitch))
                    {
                        var (u,v)=edge.At(at).At(-apron-fringe.Next(2*HoldingPitch));
                        if (v<coast.ShelfTop || !coast.Dry(u,v,apron,apron)) continue;
                        float wet=Hollow(map.Dress(u<RidgeLayout.OriginX ? 0 : 1),
                            (u-RidgeLayout.OriginX)*.001f,(map.MainY-v)*.001f);
                        if (fringe.NextDouble()<wet+.19f) Copse(map,u,v,wet,false,Shoulder);
                    }
                }
            }

            // Fit the whole low spray to the soil remaining in a joint.
            // Leave the shallowest seams and bare stone exposed.
            void YoungCover(string key,int x,int y,int yaw,Vector3 size)
            {
                float depth=1;
                if (ForeshoreSlate(map,coast,x,y,out float slate))
                    depth-=Smooth(0,CapeSlate,slate);
                if (depth>.22f) RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*depth);
            }

            bool Reserved(int x,int y,int gap)
            {
                foreach (var area in reserve)
                    if (Mathf.Abs(x-area.X)<area.Width+gap && Mathf.Abs(y-area.Y)<area.Depth+gap) return true;
                return false;
            }
            bool YoungTree(string key,int x,int y,int yaw,Vector3 size,int gap)
            {
                if (Reserved(x,y,gap)) return false;
                Set(key,x,y,yaw,size,ReturnSink,null);
                return true;
            }
            void Grounded(string key,int x,int y,int yaw,Vector3 size,int gap,
                int sink=RiparianSink,Vector3? normal=null)
            {
                if (Reserved(x,y,gap) || !FitsOutcrop(map,coast,key,x,y,gap,ref size,ref normal)) return;
                if (key is ("NurseryGreen" or "StrandSedge" or "FieldBarley" or "NurseryBloom"))
                {
                    // Taper the new growth off beyond the two paired
                    // shoulders and their adjoining woods.
                    int inward=coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX);
                    float band=1-Smooth(3*RidgeCoast.DockHalf,4*RidgeCoast.DockHalf,Mathf.Abs(inward));
                    if (band>0)
                    {
                        var p=RidgeField.World(x,y,map.Station);
                        int seed=map.Dress(x<RidgeLayout.OriginX ? 0 : 1);
                        float slope=normal is { } up ? 1-up.y : 0;
                        float shade=Smooth(0,RidgeMap.ReliefPitch,coast.RockRise(x,y));
                        float gain=Mathf.Lerp(1,CoastalGrowth(seed,p,key,shade,slope),band);
                        // Wind-pruned tufts spread farther than they rise.
                        // Keep the root mat continuous across a bare patch.
                        float width=Mathf.Sqrt(gain);
                        size=Vector3.Scale(size,new Vector3(width,gain,width));
                        if (key=="NurseryGreen")
                        {
                            float radius=PlantRadius(key,map.Scale)*Mathf.Max(size.x,size.z);
                            float bound=.58f+.18f*shade;
                            if (radius>bound) size*=Mathf.Lerp(1,bound/radius,band);
                        }
                    }
                }
                Set(key,x,y,yaw,size,sink,normal);
            }
            void Set(string key,int x,int y,int yaw,Vector3 size,int sink,Vector3? normal)
            {
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=(map.Grade(x,y)-sink)*.001f;
                var turn=Quaternion.Euler(0,yaw,0);
                if (normal is { } up) turn=Quaternion.FromToRotation(Vector3.up,up)*turn;
                plants.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
            // Grade over the plant's actual radius. Keep the tilted
            // foliage and full gust inside the original strand envelope.
            void PlantOnSlope(string key,int x,int y,int yaw,Vector3 size,Vector2? summit,bool pocket=false) =>
                RootOnSlope(key,x,y,yaw,size,summit,pocket,MeadowRise);
            void RootOnSlope(string key,int x,int y,int yaw,Vector3 size,Vector2? summit,bool pocket,
                float ceiling,bool meadow=false)
            {
                var envelope=PlantEnvelope(key);
                int r=Mathf.Max(1,Mathf.RoundToInt(500*size.x*envelope.Radius));
                var up=StandUp(map,x,y,r);
                float sin=new Vector2(up.x,up.z).magnitude;
                float radius=envelope.Radius*size.x,top=envelope.Rise*size.y;
                // Low runners may trail over the worn edge. Even with a
                // full gust, leave the inner half of an observed drive clear.
                float reach=meadow ? Mathf.Min(StrandRadius,RidgeSettlements.DriveHalfWidth*.5f) : StrandRadius;
                float gain=Mathf.Min(1,Mathf.Min(ceiling/(top+radius*sin),
                    (reach-RidgePlanting.WindMargin)/(radius+top*sin)));
                int gap=Mathf.CeilToInt(1000*((radius+top*sin)*gain+RidgePlanting.WindMargin));
                if (meadow)
                {
                    // Keep the complete tilted crown and a strand of dry
                    // soil. The public meadow cannot know which loading
                    // edge was built. ObserveStrand owns the additional cut.
                    int dry=gap+Mathf.CeilToInt(1000*StrandRadius);
                    if (!coast.Dry(x,y,dry,dry)) return;
                }
                if (summit is { } peak)
                {
                    if (!ReturnRoom(x,y,gap,pocket) || pocket && sin>.33f) return;
                    if (coast.RockRise(x,y)>0 && CapeSpine((x-RidgeLayout.OriginX)*.001f,
                            (map.MainY-y)*.001f,peak)>=CapeSlate) return;
                }
                Grounded(key,x,y,yaw,size*gain,gap,RiparianSink,up);
            }
            // Low stolons join the larger shoots of one colony. Follow
            // a bent spine and grow an offset tongue on the sheltered
            // side, with exposed soil between colonies. Keep this stream
            // independent of the original seedlings and their clipping.
            void Mat(int cx,int cy,Vector2 axis,float span,float vigor,bool tidal,int lip,int run,
                bool pockets=false,bool inland=false)
            {
                var buds=new System.Random(unchecked(cx*41+cy*109+map.Dress(cx<RidgeLayout.OriginX ? 0 : 1)));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)buds.NextDouble());
                var normal=new Vector2(-axis.y,axis.x);
                float bend=Range(-.48f,.48f);
                float phase=Range(-Mathf.PI,Mathf.PI);
                float peak=Range(-.38f,.38f);
                float side=buds.Next(2)==0 ? -1 : 1;
                const string key="NurseryGreen";
                float radius=PlantRadius(key);
                // Overlap the authored fans at the heart, tapering out to
                // individual pairs. The returning bank keeps its dry lip.
                int steps=Mathf.CeilToInt(span*2/.48f);
                for (int n=0;n<=steps;n++)
                {
                    float t=2f*(n+Range(-.21f,.21f))/steps-1;
                    float mass=Mathf.Clamp01(1-Mathf.Abs(t-peak)*.88f);
                    float width=span*(bend*(1-t*t)+.14f*Mathf.Sin(4*t+phase));
                    int layers=Mathf.Abs(t-peak)<.53f ? 2 : 1;
                    for (int j=0;j<layers;j++)
                    {
                        float away=width+Range(-.19f,.19f)+side*j*Range(.35f,.68f);
                        float along=span*t+.22f*j;
                        // The dry shelf carries long stands. Rain collects
                        // in broken hollows at each tidal return, where
                        // parallel runners looked like planted rows.
                        if (tidal)
                        {
                            float reach=span*Mathf.Sqrt(Mathf.Clamp01(.5f*(1+t)));
                            float angle=phase+2.399963f*(n+.08f*j)+.26f*Mathf.Sin(3*t+phase);
                            along=reach*Mathf.Cos(angle)+.33f*span*bend;
                            away=.73f*reach*Mathf.Sin(angle)+.71f*away;
                        }
                        if (pockets)
                        {
                            // Broken colonies with a dense centre and
                            // detached runners on one side. The two age
                            // groups share the root zone but not its axis.
                            float point=phase+2.399963f*(n+j*.44f);
                            float r=Mathf.Sqrt(Range(0,1));
                            float lobe=t<peak-.44f ? -.62f : t>peak+.37f ? .71f : peak;
                            along=span*(lobe+.51f*r*Mathf.Cos(point));
                            away=span*(bend*(1-2*lobe*lobe)+.47f*r*Mathf.Sin(point));
                            mass=Mathf.Clamp01(1.17f-.72f*r*r-.39f*Mathf.Abs(lobe));
                        }
                        var offset=axis*along+normal*away;
                        int x=cx+Mathf.RoundToInt(1000*offset.x),y=cy+Mathf.RoundToInt(1000*offset.y);
                        float age=mass*vigor*Range(.71f,1);
                        float wide=Mathf.Min((StrandRadius-RidgePlanting.WindMargin)/radius,
                            (.57f+.72f*age)*Range(.83f,1.18f));
                        float rise=(.19f+.31f*age)*Range(.81f,1.16f);
                        int yaw=buds.Next(360);
                        var size=MeadowCrown(key,new Vector3(wide,rise,wide*Range(.62f,.96f)),age);
                        if (inland)
                        {
                            TerracePlant(key,x,y,yaw,size,age);
                            continue;
                        }
                        int gap=Mathf.CeilToInt(1000*(radius*size.x+RidgePlanting.WindMargin));
                        if (tidal)
                        {
                            if (!ReturnRoom(x,y,gap)) continue;
                        }
                        else if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                        Grounded(key,x,y,yaw,size,gap);
                    }
                }
            }
            // Keep the main beds two strand radii from the water at full
            // gust. Sheltered pockets can reach the last radius of soil.
            bool ReturnRoom(int x,int y,int gap,bool pocket=false)
            {
                int dry=gap+Mathf.CeilToInt((pocket ? 1000 : 2000)*StrandRadius);
                return Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart+gap && coast.Dry(x,y,dry,dry);
            }
            // Wind carries seed along the exposed lip. Each bent run
            // breaks into short hummocks of its own age, with soft sedge
            // and broad leaves under the taller heads. Keep the public
            // seed field independent of the observed service bend.
            void SeedBank(int cx,int cy,Vector2 arm,float bow,float width,float ripe,
                Vector2? summit,int lip=0,int run=0,bool meadow=false,bool inland=false)
            {
                var patch=new System.Random(unchecked(cx*83+cy*349));
                float Range(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)patch.NextDouble());
                var across=new Vector2(-arm.y,arm.x).normalized;
                float phase=Range(-2.8f,2.8f);
                int clumps=Mathf.CeilToInt(arm.magnitude*2.1f);
                for (int i=0;i<clumps;i++)
                {
                    float t=(2*(i+Range(.08f,.92f))/clumps)-1;
                    float mass=Mathf.Clamp01(.66f-.3f*t*t+.32f*Mathf.Sin(7*t+phase)+Range(-.18f,.18f));
                    if (mass<.17f) continue;
                    float spur=bow*(1-t*t)+width*(Range(-.51f,.51f)+.29f*Mathf.Sin(11*t+phase));
                    var centre=arm*t+across*spur;
                    float reach=width*(.33f+.75f*mass);
                    float gold=ripe+Range(-.31f,.22f);
                    float turn=Range(-.85f,.85f);
                    int buds=Mathf.CeilToInt(6.5f*reach*reach+4);
                    for (int j=0;j<buds;j++)
                    {
                        float a=j*2.399963f+Range(-.36f,.36f);
                        float r=Mathf.Sqrt((j+Range(.02f,.97f))/buds);
                        var offset=centre+new Vector2(Mathf.Cos(a),Mathf.Sin(a)+turn*Mathf.Cos(a))*(r*reach);
                        int x=cx+Mathf.RoundToInt(1000*offset.x);
                        int y=cy-Mathf.RoundToInt(1000*offset.y);
                        float age=Mathf.Clamp01(.22f+.74f*mass-.43f*r*r+Range(-.12f,.18f));
                        float pick=Range(0,1);
                        string key=pick<gold && age>.24f ? "FieldBarley" :
                            pick>.92f && mass>.7f ? "NurseryBloom" :
                            pick>.76f ? "NurseryGreen" : "StrandSedge";
                        // Leave a broken, ripe centre among bent blades and
                        // damp green fans. Preserve the original independent
                        // draws and check the chosen native plant below.
                        if (!summit.HasValue && key=="FieldBarley")
                        {
                            float wet=Hollow(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),
                                (x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                            float ripeness=mass*(1-r*r)+.23f*(.5f-wet)+.31f*turn;
                            if (ripeness<.49f) key=wet>.51f && pick>.31f ? "NurseryGreen" : "StrandSedge";
                        }
                        if (inland)
                        {
                            // Keep mature seed heads on the exposed tips
                            // only. A run in a damp hollow spreads through
                            // fronds, a dry shelf breaks into short tussocks.
                            if (key=="FieldBarley")
                                key=ripe<.35f || age>.67f ? "NurseryGreen" : "StrandSedge";
                            if (age>.36f && r<.68f && gold<.39f && turn>.31f)
                                key="NurseryBloom";
                        }
                        float wide=(.63f+.89f*age)*Range(.76f,1.18f);
                        float tall=(.2f+1.01f*age)*Range(.7f,1.26f);
                        // Exposed heads bow lower than the upright bank.
                        // Keep the spreading base before fitting the crown.
                        if (meadow) tall*=.56f;
                        var size=MeadowCrown(key,new Vector3(wide,tall,wide*Range(.6f,.95f)),age);
                        int yaw=patch.Next(360);
                        if (inland)
                        {
                            TerracePlant(key,x,y,yaw,size,age);
                            continue;
                        }
                        if (meadow)
                        {
                            if (y>coast.ShelfTop-RidgeCoast.Slope ||
                                Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart) continue;
                            RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                            continue;
                        }
                        if (!summit.HasValue && (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron))) continue;
                        PlantOnSlope(key,x,y,yaw,size,summit);
                    }
                }
            }
            // Continue the same overlapping fern mats and bent seed beds
            // around inland springs, sloping banks and mountain shoulders.
            // Root each native fan in its own triangle, not a coastal lip.
            void TerracePlant(string key,int x,int y,int yaw,Vector3 size,float age)
            {
                if (!CatchmentGround(map,x,y)) return;
                const int radius=360;
                var up=StandUp(map,x,y,radius);
                if (!RootShelf(map,x,y,radius,up)) return;
                float fold=1-up.y;
                var p=RidgeField.World(x,y,map.Station);
                float gain=CoastalGrowth(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),p,key,age,fold);
                float spread=Mathf.Sqrt(gain)*Mathf.Lerp(.61f,1.24f,up.y);
                size=Vector3.Scale(size,new Vector3(spread,gain,spread));
                var plant=PlantEnvelope(key,map.Scale);
                size.y=Mathf.Min(size.y,(key=="NurseryGreen" ? .57f : .39f)/plant.Rise);
                if (key=="StrandSedge")
                    up=Vector3.Lerp(up,Vector3.up,.37f).normalized;
                p.y=(map.Grade(x,y)-RiparianSink)*.001f;
                Undergrowth(map,p,up,gain,true,ref key,ref size);
                Set(key,x,y,yaw,size,RiparianSink,up);
            }
            {
                // The shore's windward and lee sides can lie several metres
                // apart. Carry a second, higher fringe onto damp shelves,
                // opening it into pockets of warm grasses on exposed rock.
                const int step=RidgeMap.ReliefPitch*9,runout=RidgeMap.ReliefPitch*3;
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                for (int n=map.ShelfTop;n<map.Bottom;n+=step)
                for (int r=RidgeMap.ReliefShoe%step;r<map.LandMargin;r+=step)
                {
                    int climate=map.Dress(bank);
                    var draw=new System.Random(unchecked(climate*1337+n*17+r*89));
                    float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                    int x=RidgeLayout.OriginX+(bank==0 ? -1 : 1)*(r+draw.Next(step));
                    int y=n+draw.Next(step);
                    if (!CatchmentGround(map,x,y)) continue;
                    int grade=map.Grade(x,y);
                    var up=StandUp(map,x,y,runout);
                    var fall=new Vector2(up.x,-up.z).normalized;
                    if (fall==Vector2.zero) continue;
                    int dx=Mathf.RoundToInt(fall.x*runout),dy=Mathf.RoundToInt(fall.y*runout);
                    int below=map.Grade(x+dx,y+dy),above=map.Grade(x-dx,y-dy);
                    bool wet=below<=RidgeCoast.Water || grade<RidgeCoast.Water+RidgeMap.ReliefPitch;
                    float seam=Smooth(.08f,.68f,Mathf.Abs(above+below-2*grade)/(float)runout);
                    float hollow=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                    float banked=Smooth(.06f,.37f,(above-below)/(2f*runout));
                    float vigor=Mathf.Clamp01(.69f*hollow+.41f*seam+(wet ? .45f : .18f*banked));
                    float shade=1-map.MeadowLight(x,y)*.001f;
                    if (!wet && Range(0,1)>(.23f+.61f*seam)*banked*(.47f+.53f*shade)) continue;
                    var tangent=new Vector2(-fall.y,fall.x);
                    var axis=(tangent+fall*Range(-.42f,.42f)).normalized;
                    float span=Range(2.19f,4.74f);
                    Mat(x,y,axis,span,vigor,false,0,0,pockets:seam>.48f,inland:true);
                    var flank=axis*(span*Range(-1.1f,1.1f))-fall*Range(.58f,2.49f);
                    int u=x+Mathf.RoundToInt(1000*flank.x),v=y+Mathf.RoundToInt(1000*flank.y);
                    // Mat follows survey Y. SeedBank measures in world Z.
                    SeedBank(u,v,new Vector2(axis.x,-axis.y)*Range(2.71f,5.61f),
                        Range(-1.94f,1.94f),Range(.83f,1.58f),.76f-.61f*vigor,null,inland:true);
                    if (vigor>.71f)
                        Mat(u,v,tangent,span*.83f,vigor,false,0,0,pockets:true,inland:true);
                }
            }
            // A short spray across a ridge left isolated tufts at the foot
            // and a bare strip between the trees and the gravel. Let seed
            // collect in overlapping runs along the actual break of slope.
            // Trace each root on its own cross section, so a run can wind
            // around a projecting rib or split at an opening in the bank.
            foreach (var peak in coast.OutcropPeaks)
            {
                var seed=new System.Random(unchecked(peak.X*131+peak.Y*239));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                int rise=coast.RockRise(peak.X,peak.Y);
                int outward=peak.X<RidgeLayout.OriginX ? -1 : 1;
                int climate=map.Dress(outward<0 ? 0 : 1);
                int edge=coast.SideStart-Mathf.Abs(peak.X-RidgeLayout.OriginX);
                int side=edge<RidgeCoast.DockHalf ? -outward : outward;
                const int step=RidgeMap.ReliefPitch/4;
                int length=Mathf.Min(2*rise+step,RidgeCoast.DryLength);
                int groups=Mathf.CeilToInt(length/(1000*StrandRadius));
                for (int i=0;i<groups;i++)
                {
                    int cy=peak.Y+Mathf.RoundToInt(length*(2*(i+Draw(.1f,.9f))/groups-1));
                    float span=Draw(1.7f,3.32f),bend=Draw(-.92f,.87f);
                    float spread=Draw(.58f,1.45f),sweep=Draw(.13f,.69f);
                    float cohort=Draw(-.28f,.33f);
                    int buds=Mathf.CeilToInt(span*(7+3*spread));
                    for (int j=0;j<buds;j++)
                    {
                        float t=2*(j+Draw(.08f,.92f))/buds-1;
                        float scatter=Draw(-1,1);
                        float gap=sweep+bend*t*t+spread*scatter*(1-.57f*t*t);
                        float age=(1-.67f*t*t)*(1-.32f*scatter*scatter)*Draw(.8f,1.28f);
                        float mix=Draw(0,1),broad=Draw(.77f,1.28f),slim=Draw(.48f,.94f);
                        int yaw=seed.Next(360);
                        int y=cy+Mathf.RoundToInt(1000*span*t),x=peak.X;
                        if (y>coast.ShelfTop-RidgeCoast.Slope || coast.RockRise(x,y)<=0) continue;
                        while (Mathf.Abs(x-peak.X)<RidgeCoast.DockHalf &&
                            coast.RockRise(x+side*step,y)>0) x+=side*step;
                        x+=side*Mathf.RoundToInt(1000*gap);
                        if (Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart || !coast.Dry(x,y,apron,apron)) continue;
                        float wet=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                        // Broad leaves cluster against damp stone. The long
                        // tips break into lower narrow blades and seed heads
                        // on the dry side. No built drive enters the sampler.
                        float shade=1-Smooth(0,StrandRadius,gap);
                        string key=mix<.19f+.35f*shade+.28f*wet+cohort ? "NurseryGreen" :
                            mix>.94f && age>.71f ? "NurseryBloom" : "StrandSedge";
                        float width=(.55f+1.13f*age)*broad;
                        float height=(.3f+.81f*age)*(.68f+.38f*shade);
                        var size=new Vector3(width,height,width*slim);
                        if (coast.RockRise(x,y)>0) YoungCover(key,x,y,yaw,size);
                        else
                        {
                            size.y*=.54f;
                            RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                        }
                    }
                }
            }

            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var lot in survey.GroveBodies(bank,i))
            {
                int run=WindwardReach(map,lot);
                if (run==0) continue;
                int climate=map.Dress(bank);
                var draw=new System.Random(unchecked(climate*751+lot.X*59+lot.Y*31));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                int lip=lot.Y-lot.Depth;
                var contact=RidgeGrove.SharedEdge(map,lot);
                bool joined=contact.Length>0;
                void Knot(float lateral,float down,float span,float vigor,float angle)
                {
                    int cx=lot.X+Mathf.RoundToInt(1000*lateral);
                    int cy=lip-Mathf.RoundToInt(1000*down);
                    float wet=Hollow(climate,(cx-RidgeLayout.OriginX)*.001f,(map.MainY-cy)*.001f);
                    var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                    var cross=new Vector2(-axis.y,axis.x);
                    float start=Range(0,2*Mathf.PI);
                    bool bloom=draw.NextDouble()<.32f*wet && vigor>.68f;
                    int count=Mathf.CeilToInt(2.3f*span*span);
                    for (int j=0;j<count;j++)
                    {
                        float a=start+2.399963f*j+Range(-.38f,.38f);
                        float r=Mathf.Sqrt((j+Range(.04f,.91f))/count);
                        float dx=r*Mathf.Cos(a), dz=r*Mathf.Sin(a);
                        var delta=span*(axis*(1.28f*dx)+cross*(.72f*dz+.39f*dx*dx));
                        int x=cx+Mathf.RoundToInt(1000*delta.x);
                        int y=cy-Mathf.RoundToInt(1000*delta.y);
                        float heart=vigor*(1-.82f*r*r);
                        string key=bloom && r<.54f && dx>-.29f ? "NurseryBloom" :
                            dz>.53f || (heart<.16f && dx<-.21f) ? "StrandSedge" : "NurseryGreen";
                        float tall=(.13f+heart*(.78f+.49f*wet))*Range(.72f,1.23f);
                        float width=(.38f+heart)*Range(.87f,1.46f);
                        int yaw=draw.Next(360);
                        float taper=Range(.66f,1);
                        if (joined)
                        {
                            // Open one side to the rain, let established
                            // plants broaden on the opposite shoulder.
                            float vigour=Mathf.Clamp01(.58f+.55f*dx-.34f*dz);
                            tall*=Mathf.Lerp(.62f,1.14f,vigour);
                            width*=Mathf.Lerp(.72f,1.13f,vigour);
                        }
                        if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                        width=Mathf.Min(width,(StrandRadius-RidgePlanting.WindMargin)/PlantRadius(key));
                        var size=MeadowCrown(key,new Vector3(width,tall,width*taper),heart);
                        int gap=Mathf.CeilToInt(1000*(PlantRadius(key)*size.x+RidgePlanting.WindMargin));
                        Grounded(key,x,y,yaw,size,gap);
                    }
                    Mat(cx,cy,new Vector2(axis.x,-axis.y),span,vigor,false,lip,run,joined);
                }
                if (joined)
                {
                    // Separate low ground seeded from the surveyed
                    // shoulder. Its roots and lifetime never depend on a
                    // tree still standing or a private construction site.
                    // Run both sides of the outside corner into the
                    // gravel, leaving the service throat open.
                    var edge=new System.Random(unchecked(lot.X*257+lot.Y*71+map.Dress(bank)));
                    float Roll(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)edge.NextDouble());
                    void Rim(string key,int x,int y,int yaw,Vector3 size)
                    {
                        if (Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) return;
                        RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                    }
                    int lateral=Mathf.CeilToInt(lot.Depth*.002f/1.85f);
                    int seaward=Mathf.CeilToInt(lot.Width*.002f/1.85f);
                    for (int slot=0;slot<lateral+seaward;slot++)
                    {
                        float dist=Roll(.49f,2.85f);
                        float t=slot<lateral ? (slot+Roll(.1f,.9f))/lateral :
                            (slot-lateral+Roll(.1f,.9f))/seaward;
                        int x=lot.X+contact.Side*(slot<lateral ? lot.Width+Mathf.RoundToInt(1000*dist) :
                            Mathf.RoundToInt(lot.Width*(1-2*t)));
                        int y=slot<lateral ? lot.Y+Mathf.RoundToInt(lot.Depth*(1-2*t)) :
                            lip-Mathf.RoundToInt(1000*dist);
                        Copse(map,x,y,.83f-.21f*dist,false,Rim);
                    }
                }

                // A few tongues emerge directly from the lip between
                // existing root collars and the first open-ground colonies.
                float half=lot.Width*.001f;
                if (joined)
                {
                    // Spread from the shared outcrop into two unequal
                    // thickets. One reaches beyond the projecting roots.
                    // The other opens around the lee of the older trees.
                    // Both survive a cut and know nothing of a live dock.
                    bool projecting=contact.First>lip;
                    float toward=contact.Side;
                    float angle=toward*Range(.36f,.97f);
                    float along=projecting ? 1.31f : .94f;
                    float inside=projecting ? 1.04f : 1.91f;
                    float finger=(contact.Seam-lot.X)*.001f+toward*inside;
                    Knot(finger,along,2.81f,.95f,angle);
                    Knot(finger+toward*2.93f,along+.86f,2.13f,.86f,angle-1.28f);
                    float bankEdge=toward*half*Range(.29f,.69f);
                    Knot(bankEdge,Range(1.04f,2.86f),3.62f,.94f,-angle);
                    Knot(bankEdge-toward*1.64f,Range(4.2f,6.34f),2.77f,.65f,angle+.8f);
                    // The projecting point and the returning cove shelter
                    // different sides of the passage. Leave an open break
                    // beside the shared rock, even after timber is cut.
                    int bend=lot.X+contact.Side*lot.Width/6;
                    SeedBank(bend,lip-6100,new Vector2(toward*1.79f,3.88f),
                        -toward*1.15f,1.54f,.51f,null,lip,run);
                    SeedBank(contact.Seam+contact.Side*930,lip-3460,
                        new Vector2(toward*1.26f,2.77f),-toward*.71f,1.16f,.66f,null,lip,run);
                    SeedBank(lot.X+contact.Side*lot.Width/2,lip-run/2,
                        new Vector2(toward*2.63f,4.34f),toward*.95f,1.71f,.32f,null,lip,run);
                    // The grasses at the hem are low, independent of the
                    // standing wood. Seed broken tufts across the fall line,
                    // away from the open turn, on the public surface only.
                    var seeds=new System.Random(unchecked(lot.X*59+lot.Y*53+climate));
                    float Throw(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)seeds.NextDouble());
                    for (int group=0;group<5;group++)
                    {
                        float drift=group==0 ? finger : group==1 ? toward*.81f*half : half*Throw(-.72f,.67f);
                        float bed=group<2 ? Throw(1.38f,2.36f) : Throw(.87f,3.22f);
                        float arm=Throw(-1.22f,1.22f);
                        var across=new Vector2(Mathf.Cos(arm),Mathf.Sin(arm));
                        var upSlope=new Vector2(-across.y,across.x);
                        float sweep=Throw(1.23f,2.83f);
                        int shoots=seeds.Next(14,28);
                        for (int j=0;j<shoots;j++)
                        {
                            float t=Throw(-1,1);
                            float alongBank=sweep*t;
                            float scatter=Throw(-.76f,.76f)+.57f*t*t;
                            var delta=across*alongBank+upSlope*scatter;
                            int x=lot.X+Mathf.RoundToInt(1000*(drift+delta.x));
                            int y=lip-Mathf.RoundToInt(1000*(bed+delta.y));
                            if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                            float age=Mathf.Clamp01(Throw(.72f,1.1f)-.49f*t*t);
                            string key=group==2 && Mathf.Abs(t)<.43f ? "NurseryBloom" :
                                j%4==0 ? "NurseryGreen" : "StrandSedge";
                            float wide=(.46f+.91f*age)*Throw(.68f,1.22f);
                            float tall=(.32f+.51f*age)*Throw(.57f,1.19f);
                            var size=MeadowCrown(key,new Vector3(wide,tall,wide*Throw(.56f,.93f)),age);
                            PlantOnSlope(key,x,y,seeds.Next(360),size,null);
                        }
                    }
                    // Follow the natural bedding. A secondary spray breaks
                    // away from the main leaves instead of tracing a line
                    // parallel to the woodlot's straight survey edge.
                    for (int k=0;k<3;k++)
                    {
                        float offset=k==0 ? finger : k==1 ? bankEdge : toward*half*Range(.07f,.43f);
                        int x=lot.X+Mathf.RoundToInt(1000*offset);
                        int y=lip-Mathf.RoundToInt(1000*(k==2 ? Range(4.3f,7.1f) : Range(.94f,1.84f)));
                        var axis=new Vector2(toward*Range(.18f,.94f),Range(-1f,-.33f)).normalized;
                        Mat(x,y,axis,Range(2.15f,3.53f),.87f,false,lip,run,true);
                        Mat(x+Mathf.RoundToInt(1000*axis.x*1.8f),y-1440,
                            new Vector2(-axis.y,axis.x),Range(1.31f,2.18f),.63f,false,lip,run,true);
                    }
                }
                else
                {
                    var tongues=new System.Random(unchecked(lot.X*17+lot.Y*53+climate));
                    for (int k=-1;k<=1;k++)
                    {
                        float drift=2*(float)tongues.NextDouble()-1;
                        int x=lot.X+Mathf.RoundToInt(1000*half*(k*.61f+.23f*drift));
                        Mat(x,lip-2600,new Vector2(drift,1).normalized,2.55f,.89f,false,lip,run);
                    }
                    for (int k=0;k<4;k++)
                        Knot(half*Range(-.94f,.94f),Range(1.15f,5.55f),Range(2.27f,3.35f),Range(.74f,1),Range(-.91f,.91f));
                }
                for (int k=0;k<4;k++)
                {
                    float t=(k+Range(.05f,.95f))*.25f;
                    float down=Mathf.Lerp(4,run*.001f-1,t);
                    float lateral=half*Range(-1.16f,1.16f);
                    if (joined && k==0) lateral=Mathf.Lerp(lateral,-contact.Side*half,.68f);
                    float span=Range(2.27f,3.45f);
                    float angle=Range(0,2*Mathf.PI);
                    float vigor=Range(.68f,1)*(1-.34f*t);
                    Knot(lateral,down,span,vigor,angle);
                    float reach=span*Range(1.08f,1.92f);
                    Knot(lateral+Mathf.Cos(angle)*reach,down+Mathf.Sin(angle)*reach,
                        span*Range(.46f,.84f),vigor*Range(.52f,.93f),angle+Range(-1.2f,1.2f));
                }
            }
            // The risen point has two distinct flanks. The higher stand is
            // on the outer bench. The broken windward edge hugs the first
            // dry shoulder above the strand. Never seed from an actor,
            // discovered object, camera or constructed pier.
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var peak=coast.SpurPeak(bank);
                var summit=new Vector2((peak.X-RidgeLayout.OriginX)*.001f,(map.MainY-peak.Y)*.001f);
                int sign=bank==0 ? -1 : 1;
                int half=Mathf.Abs(peak.X-RidgeLayout.OriginX)-coast.SideStart;
                int climate=map.Dress(bank);
                var cones=new System.Random(unchecked(climate*409+peak.X));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)cones.NextDouble());
                int service=RidgePier.For(map.Scale).ServiceDistance;
                int edge=peak.Y-apron;
                while (edge<peak.Y+apron && !coast.Dry(peak.X,edge,apron,apron)) edge+=500;
                if (edge>=peak.Y+apron) continue;

                // Old, spreading pines shelter younger spires below the
                // crest. Leave the approach below the crest open.
                // Use the same wind and observed clearing allowance as
                // the return forest, including the entire service strip.
                var sockets=new List<Vector2>();
                void Pine(float outwards,float inland,float rise)
                {
                    int x=peak.X+sign*Mathf.RoundToInt(half*outwards);
                    int y=edge+Mathf.RoundToInt(1000*inland);
                    string key=cones.Next(5)==0 ? "LarchWide" : "FirWide";
                    float radius=PlantRadius(key,map.Scale);
                    float width=Mathf.Min((ReturnCrown-RidgePlanting.WindMargin)/radius,
                        rise*Range(1.06f,1.54f));
                    int gap=Mathf.CeilToInt(1000*(width*radius+RidgePlanting.WindMargin));
                    int dry=Mathf.Max(apron,service+gap);
                    var size=new Vector3(width,rise,width*Range(.76f,1));
                    int yaw=cones.Next(360);
                    if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+gap ||
                        !coast.Dry(x,y,dry,dry)) return;
                    // Keep the whole socket on the bench even at the
                    // steepest breaks, using the real height field.
                    int grade=map.Grade(x,y);
                    int socket=Mathf.CeilToInt(30*width);
                    for (int i=-1;i<=1;i++)
                    for (int j=-1;j<=1;j++)
                        if (Mathf.Abs(grade-map.Grade(x+i*socket,y+j*socket))>ReturnSink) return;
                    var foot=new Vector2(x,y);
                    foreach (var pos in sockets)
                        if ((pos-foot).sqrMagnitude<700*700) return;
                    sockets.Add(foot);
                    Grounded(key,x,y,yaw,size,gap,ReturnSink);
                }
                for (int i=0;i<13;i++)
                {
                    float t=(i+Range(.12f,.88f))/13;
                    float across=.39f+.56f*t+.043f*Mathf.Sin(8.9f*t);
                    float back=Range(3.4f,8.3f)+3.7f*Mathf.Sin(4.3f*t);
                    float rise=Range(3.2f,8.8f)*(1-.42f*t);
                    Pine(across,back,rise);
                }
                // Keep the entire saddle between the quay and crest
                // open. An isolated tall bole here cuts across the
                // approach even when it clears the dry service apron.

                // Continue the woodland floor out across the open shelf.
                // The dune ends the deeper woodland tongues, not the
                // low meadow. Wind rows break over ridges and close in
                // hollows on both sides of the public return. No dock
                // position enters the seed field. ObserveStrand clears
                // the actual occupied footing and its bent service lane.
                const int pitch=HoldingPitch/2;
                int reach=coast.SideEnd-coast.SideStart;
                int inlandEdge=coast.ShelfTop-RidgeCoast.Slope/2;
                int front=edge-2*apron;
                for (int row=inlandEdge;row>front;row-=pitch)
                {
                    var drift=new System.Random(unchecked(row*439+climate*1697));
                    for (int column=-reach;column<reach;column+=pitch)
                    {
                        // A clipped root cannot resample another cell.
                        int radial=coast.SideStart+column+drift.Next(pitch);
                        int cx=RidgeLayout.OriginX+sign*radial;
                        int cy=row-drift.Next(pitch);
                        int seed=drift.Next();
                        if (!coast.Dry(cx,cy,pitch,pitch)) continue;
                        int h=survey.Grade(cx,cy);
                        int l=survey.Grade(cx-pitch/2,cy),r=survey.Grade(cx+pitch/2,cy);
                        int a=survey.Grade(cx,cy+pitch/2),b=survey.Grade(cx,cy-pitch/2);
                        var rise=new Vector2(r-l,b-a)/pitch;
                        float slope=rise.magnitude;
                        float pool=Mathf.Clamp((l+r+a+b-4*h)/(.4f*pitch),-1,1);
                        float x=(cx-RidgeLayout.OriginX)*.001f,z=(map.MainY-cy)*.001f;
                        float hollow=Hollow(climate,x,z);
                        float wet=Mathf.Clamp01(hollow+.31f*pool-.48f*slope);
                        // Long, torn fingers of leaf and sedge follow the
                        // bedding. Bend the shorter runs around each rise.
                        float along=(radial-coast.SideStart)*.001f;
                        float seam=Mathf.PerlinNoise(41+.064f*along+.039f*z,
                            93+.17f*z-.073f*along+2.7f*hollow);
                        float border=Mathf.Min(reach-Mathf.Abs(radial-coast.SideStart),
                            Mathf.Min(inlandEdge-cy,cy-front));
                        float mass=Smooth(.28f,.69f,.64f*seam+.36f*wet+.12f*pool)
                            *Smooth(0,apron,border)*(1-Smooth(.32f,.68f,slope));
                        // The tall windward belt stops at the dune.
                        // Broken fans of low sedge, tawny heads and
                        // flowers spread into the gaps on its seaward
                        // side. Use the cell's own seed and the same
                        // ground moisture as the soil. A rejected root
                        // cannot move its neighbours or the older shoots.
                        bool fan=cy<=coast.ShelfTop-RidgeCoast.Slope && radial<coast.SideStart &&
                            seed%6==0 && slope<.68f;
                        if (mass<.13f && !fan) continue;
                        var axis=new Vector2(sign*RidgeCoast.RockStrike,1+3*(hollow-.5f)).normalized;
                        var contour=new Vector2(rise.y,-rise.x).normalized;
                        if (Vector2.Dot(contour,axis)<0) contour=-contour;
                        axis=Vector2.Lerp(axis,contour,Smooth(.025f,.24f,slope)).normalized;
                        var cross=new Vector2(-axis.y,axis.x);
                        if (fan)
                        {
                            // Spread along the contour, turn downhill
                            // in dry gaps and leave the wet toes green.
                            float plume=Mathf.Clamp01(.42f*wet+.58f*(1-mass));
                            float sweep=(seam-.5f)*(1.8f-1.2f*slope);
                            SeedBank(cx,cy,axis*(1.8f+1.7f*plume)+cross*sweep,
                                .93f*(2*hollow-1),.71f+.75f*plume,1-wet,null,meadow:true);
                            if (mass<.13f) continue;
                        }
                        var shoots=new System.Random(seed);
                        float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)shoots.NextDouble());
                        float bend=Pick(-.95f,.95f);
                        float length=Pick(1.3f,2.4f);
                        float bloom=Pick(0,1);
                        int count=Mathf.CeilToInt(mass*Pick(4,9));
                        for (int j=0;j<count;j++)
                        {
                            float t=2*(j+Pick(.04f,.96f))/count-1;
                            float across=bend*t*t+Pick(-.58f,.58f)*mass;
                            var d=axis*(length*t)+cross*across;
                            int u=cx+Mathf.RoundToInt(1000*d.x);
                            int v=cy-Mathf.RoundToInt(1000*d.y);
                            bool outer=Mathf.Abs(u-RidgeLayout.OriginX)>coast.SideStart;
                            if (!outer && !coast.Dry(u,v,apron,apron)) continue;
                            float age=mass*(1-.71f*t*t)*Pick(.71f,1);
                            float mix=Pick(0,1);
                            string key=bloom<.21f && age>.38f && wet>.36f ? "NurseryBloom" :
                                mix>.69f && wet<.48f ? "FieldBarley" :
                                mix>.42f && wet>.43f ? "StrandSedge" : "NurseryGreen";
                            float width=(.72f+age)*Pick(.71f,1.16f);
                            float height=(.13f+.4f*age)*Pick(.76f,1.09f);
                            var size=MeadowCrown(key,new Vector3(width,height,width*Pick(.54f,.95f)),age);
                            // The open crossing stays below half a patrol even
                            // with a broad tuft tilted towards the camera.
                            RootOnSlope(key,u,v,shoots.Next(360),size,outer ? summit : null,
                                false,MeadowRise*.5f);
                        }
                    }
                }
                // Follow the exposed outer ridge, the two lee folds
                // and finally the low opening beside the quay. The
                // reach is relative to the real headland, with full
                // wind clearance from the wet cuts at every station.
                void Verge(float outwards,float down,float dx,float dz,float bow,float width,float ripe)
                {
                    int x=peak.X+sign*Mathf.RoundToInt(half*outwards);
                    int y=edge-Mathf.RoundToInt(1000*down);
                    SeedBank(x,y,new Vector2(sign*dx,dz),sign*bow,width,ripe,summit);
                    // Gather in sheltered seams on either side of the
                    // weathered lip. Keep the rock and the launch open.
                    for (int i=-1;i<=1;i++)
                    {
                        int u=x+i*Mathf.RoundToInt(500*sign*dx);
                        int v=y-i*Mathf.RoundToInt(500*dz);
                        Copse(map,u,v,.68f,false,Pocket);
                    }
                }
                void Pocket(string key,int x,int y,int yaw,Vector3 size)
                {
                    if (coast.RockRise(x,y)>0)
                        RootOnSlope(key,x,y,yaw,size,summit,true,MeadowRise*.5f);
                }
                Verge(.09f,8.75f,-4.9f,2.18f,1.28f,2.1f,.55f);
                Verge(-.29f,7.3f,-2.14f,4.55f,.73f,1.58f,.36f);
                Verge(-.49f,11.45f,-3.7f,-.64f,.83f,1.77f,.63f);
                Verge(-.73f,6.1f,-1.75f,3.93f,-.84f,1.91f,.33f);
                Verge(-.13f,2.55f,2.71f,2.92f,.95f,1.46f,.61f);
                // The public apron is interrupted by oblique clefts.
                // Follow the inward normals of those return faces only,
                // well beyond the working strip. Wind-pruned tufts can
                // take hold on small shelves between the tide and a
                // raised bed. Keep a full dry root and gust allowance.
                foreach (var cut in coast.Cuts)
                {
                    if (cut.Region!=bank || Mathf.Max(cut.Y,cut.EndY)>=coast.BaseY) continue;
                    int r0=Mathf.Abs(cut.X-RidgeLayout.OriginX)-coast.SideStart;
                    int r1=Mathf.Abs(cut.EndX-RidgeLayout.OriginX)-coast.SideStart;
                    if (Mathf.Max(r0,r1)<=service || Mathf.Min(r0,r1)>half*2) continue;
                    var along=new Vector2(cut.EndX-cut.X,cut.EndY-cut.Y);
                    var tangent=along.normalized;
                    if (Mathf.Abs(tangent.y)<.15f) continue;
                    var inland=new Vector2(-tangent.y,tangent.x);
                    var roots=new System.Random(unchecked(cut.X*283+cut.Y*113+climate));
                    float Sprout(float a,float b)=>Mathf.Lerp(a,b,(float)roots.NextDouble());
                    var centre=new Vector2(cut.X,cut.Y)+along*Sprout(.31f,.72f);
                    float depth=Sprout(2.35f,3.29f);
                    float spread=Mathf.Min(2.5f,along.magnitude*.00067f);
                    float bias=Sprout(-.77f,.77f);
                    int count=Mathf.CeilToInt(spread*16);
                    for (int i=0;i<count;i++)
                    {
                        float t=Sprout(-1,1);
                        float lee=depth+bias*t+Sprout(-.87f,.87f)+.71f*t*t;
                        var p=centre+1000*(t*spread*tangent+lee*inland);
                        int x=Mathf.RoundToInt(p.x),y=Mathf.RoundToInt(p.y);
                        int radius=Mathf.Abs(x-RidgeLayout.OriginX)-coast.SideStart;
                        if (radius<apron || radius>2*half || coast.RockRise(x,y+service/2)<=0) continue;
                        float wet=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                        float age=Mathf.Clamp01((.33f+.7f*wet)*(1-.74f*t*t)*Sprout(.64f,1.08f));
                        float mix=Sprout(0,1);
                        string key=mix<.3f && age>.29f ? "FieldBarley" :
                            mix>.84f ? "NurseryBloom" : mix>.55f ? "NurseryGreen" : "StrandSedge";
                        float wide=(.43f+.92f*age)*Sprout(.72f,1.13f);
                        float tall=(.18f+.59f*age)*Sprout(.73f,1.08f);
                        var size=MeadowCrown(key,new Vector3(wide,tall,wide*Sprout(.59f,.93f)),age);
                        PlantOnSlope(key,x,y,roots.Next(360),size,summit,true);
                    }
                }
            }
        }

        // CU-N01 and FS-N01. Small wind-pruned colonies run inland from the
        // broken shore. Only the surveyed woodlots carry a continuous canopy.
        internal static void Riparian(RidgeMap map,RidgeCoast coast,ValleyMesh plants)
        {
            PlantShore(map,coast,plants);
            TidalMeadows(map,plants);
            CoastalReeds(map,coast,plants);
        }

        // A bank supports one succession from silt into the grass above.
        // Read the measured shelf and the same folded bed as ValleyStrata.
        // The water shader follows the same lenses at the surface. A high
        // bench takes the short, scoured side of a broken reed colony.
        private readonly struct MarshBed
        {
            internal readonly float Hold,Spur,Wind,Runout,Trap,Scour;
            internal MarshBed(RidgeMap map,Vector3 site,Vector2 inland,float shelter,float shelf,bool pool)
            {
                var rock=map.Geology;
                float s=site.x*rock.East+site.z*rock.North+rock.Along;
                float t=site.x*rock.North-site.z*rock.East+rock.Across;
                float fold=ShoreFold(s,t);
                float ribs=RidgeGrove.StudyAt(site,2);
                Wind=RidgeGrove.StudyAt(site,3);
                // Keep in register with RidgeMarsh.SiltTongue. The two
                // scales cross the bank instead of tracing a contour.
                float bar=Mathf.Sin(.31f*s+.149f*t+1.67f*fold+1.82f*Wind+.70f*ribs);
                float curl=Mathf.Sin(.27f*t-.43f*s+1.62f*bar-.74f*Wind);
                float fines=.48f*bar+.37f*curl-.15f*fold;
                // RidgeMarsh.MarshSorting registers the same exposed
                // gravel run, backwater and sheltered trap on either
                // side of the public waterline.
                float rill=Mathf.Sin(.64f*s-.29f*t-2.36f*fines+.78f*Mathf.Sin(.29f*t+.24f*s));
                float spur=Mathf.Sin(.23f*s+.43f*t+1.69f*rill+.64f*fines);
                Scour=Smooth(.06f,.91f,.51f-.51f*fines+.21f*spur+.44f*Wind);
                Trap=Smooth(.12f,.85f,.49f+.63f*fines-.22f*rill-.38f*Wind);
                Runout=Smooth(.09f,.89f,.29f+.51f*Scour+.31f*rill+.18f*spur-.23f*Trap);
                var wind=ValleySea.Bearing;
                float head=-inland.x*wind.x+inland.y*wind.y;
                float aspect=.5f-.5f*head;
                float settle=.40f+.26f*(shelter-.52f)+.21f*(shelf-.71f)+.40f*fines+
                    .12f*aspect-.09f*Wind-.06f*ribs+(pool ? .055f : 0);
                Hold=Smooth(.34f,.74f,settle+.11f*Trap-.12f*Runout);
                Spur=Mathf.Clamp01(.47f+.36f*curl-.23f*bar+.16f*fold-.30f*Wind);
            }
        }

        // Grow oblique rhizomes from each surviving nucleus on the
        // public flooded shelf. An older crown fans inland. Short,
        // wind-bent shoots lead the thinner runners across the water.
        private static void ReedBed(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 inland,float shelter,float shelf,int seed,bool pool,MarshBed bed)
        {
            if(shelter<.32f || shelf<.31f || inland.sqrMagnitude<.85f)return;
            var along=new Vector2(-inland.y,inland.x);
            var draw=new System.Random(unchecked(seed*173+x*1019+y*47));
            float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            // Read the same shoulder and outlet as the fractured bank.
            // Align the tail of the fan with the downhill side of the cut.
            var site=RidgeField.World(x,y,map.Station);
            var tangent=new Vector3(along.x,0,-along.y);
            var up=StandUp(map,x,y,RidgeMap.ReliefPitch/2);
            float slope=new Vector2(up.x,up.z).magnitude/Mathf.Max(.28f,up.y);
            var cut=new Breakline(map,site,tangent,slope);
            // Successive 2 m crossings share the same backwater. Keep
            // heads concentrated in the protected half of a bend, with
            // the exposed arm given back to gravel and isolated runners.
            float hollow=Hollow(seed,site.x,site.z);
            float refuge=Smooth(.25f,.74f,.47f*shelter+.34f*bed.Trap+.19f*hollow-
                .24f*bed.Runout+.13f*cut.Gully);
            float hold=bed.Hold*(1-.42f*cut.Ribs*bed.Runout);
            float scoured=bed.Scour;
            float stock=hold*refuge;
            if(stock<.18f || Pick(0,1)>stock*(pool ? .88f : .71f))
            {
                // Do not confine the lag to a single exposed contour. Start
                // below a crumbling shoulder and lose the smaller ends in
                // half a metre of water. Every individual socket must fit.
                float deposit=bed.Runout*(.51f+.39f*cut.Ribs)+.23f*cut.Gully;
                if(deposit<.17f || Pick(0,1)>.23f+.62f*deposit)return;
                float side=Pick(-1130,1130);
                float skew=cut.Side*Pick(760,2760);
                int chips=3+Mathf.FloorToInt(3*Mathf.Clamp01(deposit));
                for(int j=0;j<chips;j++)
                {
                    float t=(j+Pick(.07f,.93f))/chips;
                    float toe=Mathf.Lerp(640,1970,bed.Runout);
                    float cross=toe*(1-2*t)+Pick(-210,210);
                    var delta=inland*cross+along*(side+skew*(t*t-.25f)+Pick(-460,460));
                    int px=x+Mathf.RoundToInt(delta.x),py=y+Mathf.RoundToInt(delta.y);
                    if(Mathf.Abs(px-RidgeLayout.OriginX)>=map.LandMargin ||
                        py<=map.ShelfTop || py>=map.Bottom)continue;
                    int lift=map.Grade(px,py)-RidgeCoast.Water;
                    if(lift>840 || lift< -530 ||
                        !(CatchmentGround(map,px,py) || map.TributaryWet(px,py)))continue;
                    float scale=Pick(.53f,.86f)*(1-.43f*t);
                    float spin=Pick(0,360),narrow=Pick(.47f,.86f);
                    // Find the largest supported size without flattening
                    // the terrain or adding an unsupported secondary stone.
                    if(!SettledChips(map,plants,px,py,scale,spin,narrow))
                        SettledChips(map,plants,px,py,.58f*scale,spin,narrow);
                }
                return;
            }
            var kit=PlantEnvelope("CommonReed",map.Scale);
            float yaw=Mathf.Atan2(along.y,along.x)*Mathf.Rad2Deg;
            var wind=ValleySea.Bearing;
            var drift=new Vector2(-wind.x,wind.y);
            float turnOut=drift.x*along.x+drift.y*along.y;
            float spur=bed.Spur;
            float island=Smooth(.48f,.92f,spur-.24f*bed.Wind+.18f*(shelter-.5f)+.24f*cut.Gully);
            float spray=Smooth(.16f,.78f,bed.Runout+.19f*cut.Ribs);
            // Follow the measured submerged shelf out from each nucleus.
            // Sheltered spurs detach into tuft islands. The broader rooted
            // part of a fan tapers into a bent point along the wind.
            float reach=0;
            for(int probe=310;probe<=5140;probe+=460)
            {
                var point=inland*probe;
                int a=x-Mathf.RoundToInt(point.x),b=y-Mathf.RoundToInt(point.y);
                if(Mathf.Abs(a-RidgeLayout.OriginX)>=map.LandMargin ||
                    b<=map.ShelfTop || b>=map.Bottom || !map.TributaryWet(a,b) ||
                    RidgeCoast.Water-map.Grade(a,b)>860)break;
                reach=probe+210;
            }
            if(reach<=0)return;
            // Space the mature tuft and a separate, much younger
            // satellite on the same rhizome. A shallow apron allows
            // the rhizome to hook across the current. A narrow shelf
            // forces it along the bank. The gap between tufts stays wet.
            float room=Smooth(550,3650,reach);
            island*=room;
            float bow=.52f*turnOut+cut.Side*(.49f+.32f*island)+Pick(-.32f,.32f);
            float offset=Pick(-710,710);
            float neck=Pick(.17f,.32f)+.27f*island;
            float leading=Pick(.63f,.88f)+.08f*island;
            float eye=Pick(.74f,1.18f);
            int count=3+Mathf.FloorToInt(hold*Pick(2,6)*(1-.42f*scoured));
            for(int i=0;i<count;i++)
            {
                bool runner=i%3==2;
                float ring=i==0 || i==2 ? 0 : Pick(.45f,1);
                float angle=i*2.399963f+eye;
                float rank=runner ? leading : neck;
                float crown=rank+ring*Mathf.Sin(angle)*(.13f+.08f*room);
                float run=reach*Mathf.Clamp(crown,.10f,.97f);
                float arm=runner ? cut.Side*(620+1150*island)+bow*run*.61f : bow*run*.29f;
                float spread=(runner ? 570 : 970)*eye*(.76f+.24f*refuge);
                float lateral=offset+arm+ring*spread*Mathf.Cos(angle);
                var delta=along*lateral-inland*run;
                int u=x+Mathf.RoundToInt(delta.x),v=y+Mathf.RoundToInt(delta.y);
                if(Mathf.Abs(u-RidgeLayout.OriginX)>=map.LandMargin ||
                    v<=map.ShelfTop || v>=map.Bottom || !map.TributaryWet(u,v))continue;
                int depth=RidgeCoast.Water-map.Grade(u,v);
                if(depth<45 || depth>860)continue;
                var normal=StandUp(map,u,v,460);
                if(normal.y<.821f)continue;
                // Preserve the mature Tevy silhouette at the heart.
                // Keep short shoots low, but leave their heads over
                // the measured water and their sockets in the bed.
                float age=(runner ? .19f+.31f*island : .63f+.37f*hold)*(1-.65f*ring);
                float height=Pick(.91f,1.09f)*(.34f+.82f*age)*(1-.21f*spray);
                height=Mathf.Max(height,(depth+RiparianSink+410)*.001f/kit.Rise);
                float width=Pick(.76f,1.07f)*(.44f+.68f*age);
                var lean=inland*(.055f+.14f*rank)+drift*(.19f+.082f*bed.Wind)+
                    along*(.18f*ring*Mathf.Cos(angle)+.16f*rank*bow+Pick(-.05f,.05f));
                var axis=new Vector3(-lean.x,1,lean.y).normalized;
                width=Mathf.Min(width,(ReturnCrown-RidgePlanting.WindMargin-
                    kit.Rise*height*lean.magnitude)/kit.Radius);
                if(width<=0)continue;
                var root=RidgeField.World(u,v,map.Station);
                root.y=(RidgeCoast.Water-depth-RiparianSink)*.001f;
                var size=new Vector3(width,height,width*Pick(.69f,.95f));
                var turn=Quaternion.FromToRotation(Vector3.up,axis)*
                    Quaternion.Euler(0,yaw+Pick(-44,44)+angle*Mathf.Rad2Deg,0);
                plants.AddStand("CommonReed",Matrix4x4.TRS(root,turn,size));
            }
        }

        // Keep compact shoots on the dry, salt-facing shore. No tall
        // inland plume or submerged root may enter the hull reserve.
        private static void SaltReeds(RidgeMap map,ValleyMesh plants,int x,int y,
            Vector2 inland,float shelter,float soft,int seed,RidgeCoast coast)
        {
            if(shelter<.32f || soft<.33f || inland.sqrMagnitude<.85f)return;
            var site=RidgeField.World(x,y,map.Station);
            var bed=new MarshBed(map,site,inland,shelter,soft,false);
            if(bed.Hold<.25f)return;
            var along=new Vector2(-inland.y,inland.x);
            float wet=Hollow(seed,site.x,site.z);
            float bend=Hollow(seed,2.8f*site.x+7*wet,2.8f*site.z-3*wet);
            // Shared bends collect silt for several metres. Separate long
            // leeward fingers from broken upright scallops. The centre of
            // the range is the ordinary stand, with no study state required.
            float body=bed.Hold*Smooth(.26f,.73f,.38f*shelter+.36f*soft+.15f*wet+.11f*bend);
            if(body<=0)return;
            float fingers=bed.Spur;
            var draw=new System.Random(unchecked(seed*173+x*1019+y*47));
            float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            float roll=Pick(0,1);
            if(roll>.16f+.51f*body)return;
            var kit=PlantEnvelope("CommonReed",map.Scale);
            int count=2+Mathf.FloorToInt(body*Pick(1.9f,5.2f));
            float yaw=Mathf.Atan2(along.y,along.x)*Mathf.Rad2Deg;
            float offset=Pick(-720,720),curl=Pick(-.95f,.95f);
            float spread=Pick(730,1640)*(.61f+body)*(1-.48f*fingers);
            float crown=Pick(390,720)+360*body;
            int Grade(int a,int b)=>coast.DryGrade(a,b);
            for(int i=0;i<count;i++)
            {
                // Drier dwarf rosettes trail up the sheltered arm of
                // the hook. The salt-facing point stays sparse and low.
                float ring=i==0 ? 0 : Pick(.44f,1);
                float angle=i*2.399963f+bend;
                float heart=(1-.74f*ring)*body;
                float across=crown*(1+.61f*ring*Mathf.Sin(angle));
                float lateral=offset+spread*ring*Mathf.Cos(angle)+curl*across;
                var step=inland*across+along*lateral;
                int u=x+Mathf.RoundToInt(step.x),v=y+Mathf.RoundToInt(step.y);
                if(!coast.Dry(u,v,210,210))continue;
                int grade=Grade(u,v);
                int height=grade-RidgeCoast.Water;
                if(height>370 || height<0)continue;
                int wx=u-Mathf.RoundToInt(inland.x*(across+550));
                int wy=v-Mathf.RoundToInt(inland.y*(across+550));
                if(!coast.Wet(wx,wy))continue;
                const int radius=470;
                int left=Grade(u-radius,v),right=Grade(u+radius,v);
                int near=Grade(u,v-radius),far=Grade(u,v+radius);
                int high=Mathf.Max(Mathf.Max(left,right),Mathf.Max(near,far));
                int low=Mathf.Min(Mathf.Min(left,right),Mathf.Min(near,far));
                if(high-grade>288 || grade-low>205)continue;
                float rise=MeadowRise*(.30f+.70f*heart)*Pick(.81f,1);
                float width=Mathf.Min(.60f*rise,(across+TalusReach)*.001f-RidgePlanting.WindMargin);
                if(width<=0)continue;
                var root=RidgeField.World(u,v,map.Station);
                root.y=(grade-RiparianSink)*.001f;
                float scale=width/kit.Radius;
                var size=new Vector3(scale,rise/kit.Rise,scale*Pick(.61f,.96f));
                var turn=Quaternion.Euler(0,yaw+Pick(-51,51)+(i%2)*180,0);
                plants.AddStand("CommonReed",Matrix4x4.TRS(root,turn,size));
            }
        }

        private static void CoastalReeds(RidgeMap map,RidgeCoast coast,ValleyMesh plants)
        {
            // Follow the actual cut as well as the working coastline. The
            // offshore direction is the same one used by the mineral shelf.
            void Patch(int ax,int ay,int bx,int by,Vector3 sea)
            {
                float span=new Vector2(bx-ax,by-ay).magnitude;
                int count=Mathf.FloorToInt(span/(1.5f*RidgeMap.ReliefPitch));
                for(int i=0;i<count;i++)
                {
                    float t=(i+.5f)/count;
                    int x=ax+Mathf.RoundToInt(t*(bx-ax)),y=ay+Mathf.RoundToInt(t*(by-ay));
                    int grade=coast.DryGrade(x,y);
                    if(grade<RidgeCoast.Water || grade>RidgeCoast.Water+450)continue;
                    var site=RidgeField.World(x,y,map.Station);
                    site.y=grade*.001f;
                    float sand=ValleySea.Sediment(site.x,site.z);
                    float room=span*.001f*Mathf.Min(t,1-t);
                    var cut=new TidalFace(site,room,sand);
                    var shelf=new StrandShelf(map,coast,site,sea,room,sand,cut);
                    if(shelf.Stone>.41f || shelf.Crag>.09f)continue;
                    float lee=.72f*cut.Bay+.28f*(1-shelf.Reef);
                    SaltReeds(map,plants,x,y,new Vector2(-sea.x,sea.z),lee,
                        (.32f+.68f*sand)*(1-shelf.Stone),map.Dress(site.x<0 ? 0 : 1),coast);
                }
            }
            foreach(var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                Patch(edge.X,edge.Y,end.X,end.Y,new Vector3(edge.DX,0,-edge.DY));
            }
            foreach(var cut in coast.Cuts)
                Patch(cut.X,cut.Y,cut.EndX,cut.EndY,new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X).normalized);
        }

        // Public inland shore. Follow the water plane through the actual
        // survey triangles, including the closing ends of pools and the
        // outside bends of diagonal arms. A fork shares its flooded nodes.
        private static void TidalMeadows(RidgeMap map,ValleyMesh plants)
        {
            const int pitch=RidgeMap.ReliefPitch,water=RidgeCoast.Water;
            var seen=new HashSet<(int,int)>();
            var saplings=new List<Vector2>();
            foreach (var arm in map.Tributaries)
            {
                int x=arm.X;
                bool axial=Mathf.Abs(x-RidgeLayout.OriginX)<RidgeMap.ReliefShoe;
                int climate=map.Dress(x<RidgeLayout.OriginX ? 0 : 1);
                bool pool=arm.Group>=RidgeMap.PondGroup;
                // A turning reach may revisit the same X many times. Walk
                // each interval separately, including its closing end.
                // Only flooded samples can originate a bank crossing.
                int y=map.MainY+(arm.Low-map.MainY)/pitch*pitch;
                if (y<arm.Low) y+=pitch;
                for (;y<=arm.High;y+=pitch)
                {
                    if ((axial || arm.Group==RidgeMap.MainReach) && !map.SurveyedDrainage(y)) continue;
                    if (!seen.Add((x,y)) || !map.TributaryWet(x,y)) continue;
                    int depth=water-map.Grade(x,y);
                    if (depth<=0) continue;
                    Edge(x,y,pitch,0,depth,climate,pool);
                    Edge(x,y,-pitch,0,depth,climate,pool);
                    Edge(x,y,0,pitch,depth,climate,pool);
                    Edge(x,y,0,-pitch,depth,climate,pool);
                }
            }

            void Edge(int x,int y,int dx,int dy,int depth,int seed,bool pool)
            {
                int lift=map.Grade(x+dx,y+dy)-water;
                if (lift<0) return;
                float t=depth/(float)(depth+lift);
                int u=x+Mathf.RoundToInt(dx*t),v=y+Mathf.RoundToInt(dy*t);
                var up=StandUp(map,u,v,pitch/2);
                // World Z runs opposite survey Y. Walk back towards the
                // bank along the uphill normal, then bend along its contour.
                var rise=new Vector2(-up.x,up.z).normalized;
                if (rise.x*dx+rise.y*dy<=0) rise=new Vector2(dx,dy)/pitch;
                // Near a diagonal, two neighbouring sample axes can
                // address virtually the same root. Seed the bank on its
                // dominant normal only. Use the X axis at a tie.
                if((dx!=0)!=(Mathf.Abs(rise.x)>=Mathf.Abs(rise.y)))return;
                var along=new Vector2(-rise.y,rise.x);
                // A shelf with a gentle lead-in collects a deep swath of
                // tall ferns. Steep cuts carry a low crescent at their foot.
                // Bend and wetness persist across neighbouring edge samples.
                float shelf=Smooth(.72f,.986f,up.y);
                float lee=SiltShelf(u,v,rise,along);
                var bed=new MarshBed(map,RidgeField.World(u,v,map.Station),rise,lee,shelf,pool);
                ReedBed(map,plants,u,v,rise,lee,shelf,seed,pool,bed);
                float east=(u-RidgeLayout.OriginX)*.001f,north=(map.MainY-v)*.001f;
                // Long sheltered islands with smaller tongues on the silt.
                // Give the quiet margins of pools a broader growing season.
                float wet=Hollow(seed,east,north);
                float bend=Hollow(seed,2.8f*east+7*wet,2.8f*north-3*wet);
                if (pool)
                {
                    QuietBank(u,v,up,rise,along,lee,seed,wet,bend,bed);
                    return;
                }
                // An unbroken wet contour is not a reed bed. Gather
                // growth on shallow inside shelves and allow the full
                // reach of exposed outer banks to wash clean.
                float pocket=Smooth(.22f,.77f,.53f*wet+.47f*bend);
                if (pocket<=0) return;
                var draw=new System.Random(unchecked(seed*47+u*173+v*1031));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                float channel=Hollow(seed,1.63f*east-9*bend,1.63f*north+13*wet);
                float flow=Smooth(.29f,.72f,.60f*channel+.40f*wet);
                float cover=Smooth(.26f,.77f,.51f*pocket+.32f*lee+.17f*flow);
                var marginGrowth=RidgeGrove.Understory(map.WoodlandDensity(u,v)*.001f,
                    map.MeadowLight(u,v)*.001f,.52f*lee+.48f*wet,1-shelf,channel,0);
                // The same strand alternates between low wind-scoured
                // openings, tall rushes and tangled woodland landings.
                float bankLife=Mathf.Max(marginGrowth.Bracken,marginGrowth.Rush);
                float mass=cover*(.49f+.51f*shelf)*(.58f+.42f*bankLife)*(.31f+.69f*bed.Hold);
                if(Pick(.03f,.75f)>mass)return;
                float reach=Mathf.Lerp(1260,3860,.52f*shelf+.27f*lee+.21f*flow);
                float lean=Pick(-.35f,.35f)+1.19f*(bend-.5f);
                float span=Pick(1080,2370)*(.67f+.33f*lee);
                // The foot of a swath wanders inland where silt is
                // scoured out. Keep an actual gap, rather than scaling
                // the same tall rushes down all along the waterline.
                float margin=1920*bed.Runout+(1-bed.Hold)*(820+1810*bed.Spur)+(1-lee)*(380+1180*(1-pocket))+
                    (1-marginGrowth.Rush)*(260+540*(1-flow));
                int fans=Mathf.CeilToInt(7*mass);
                float yaw=Mathf.Atan2(along.y,along.x)*Mathf.Rad2Deg;
                for (int i=0;i<fans;i++)
                {
                    // Wind the colony across the slope in staggered ranks. The
                    // swell reaches inland, tapering back to the shore at
                    // either end. Each stem still takes exactly one slot.
                    float a=2*(i+Pick(.08f,.92f))/fans-1;
                    float curve=1-a*a;
                    float heart=mass*(.52f+.48f*curve);
                    float band=Mathf.Repeat(i*.618034f+bend+Pick(-.11f,.11f),1);
                    float inset=margin+Pick(132,403)+reach*(.31f+.69f*curve)*band*band;
                    var offset=rise*inset+along*(span*a+lean*inset);
                    int px=u+Mathf.RoundToInt(offset.x),py=v+Mathf.RoundToInt(offset.y);
                    // A tight curve can put the outer rank back on the
                    // water. Use the actual freeboard to separate rushes
                    // from the fern and flowering fringe.
                    if (px<=RidgeLayout.OriginX-map.LandMargin || px>=RidgeLayout.OriginX+map.LandMargin ||
                        py<=map.ShelfTop || py>=map.Bottom) continue;
                    float level=map.Grade(px,py)-water;
                    if(level<320 && bed.Hold<.47f) continue;
                    bool reeds=bed.Hold>.54f && (level<95+365*lee*flow*marginGrowth.Rush ||
                        band<.21f && marginGrowth.Rush>.65f && level<750);
                    bool bloom=!reeds && band>.51f && channel>.52f && draw.Next(7)==0 &&
                        RidgeGrove.FlowerBed(map,px,py);
                    string key=reeds ? "StrandSedge" : bloom ? "NurseryBloom" : "NurseryGreen";
                    float body=.59f+.41f*heart+.16f*flow;
                    float radius=(reeds ? .69f : bloom ? .73f : 1.24f)*body*Pick(.77f,1.21f);
                    float height=(reeds ? .78f+.83f*lee*curve : bloom ? 1.07f : 1.22f)*body*Pick(.66f,1.24f);
                    var native=PlantEnvelope(key,map.Scale);
                    float wide=radius/native.Radius;
                    int turn=Mathf.RoundToInt(yaw+Pick(-63,63))+(i%2)*180;
                    Plant(key,px,py,turn,new Vector3(wide,height/native.Rise,wide*Pick(.69f,1)),heart);
                }
                // Broken thickets flank the wider beds. Reuse the native
                // saplings and layered runners of the woodland margin.
                if (mass>.46f && Pick(0,1)<mass*.47f)
                {
                    var crest=rise*(reach*Pick(.69f,1.16f))+along*Pick(-1490,1490);
                    Copse(map,u+Mathf.RoundToInt(crest.x),v+Mathf.RoundToInt(crest.y),mass,true,
                        (key,px,py,yaw,size)=>Plant(key,px,py,yaw,size,mass));
                }
            }

            // Measure the shelf and bend at a common distance on both
            // sides of a river or pool. A shallow inside bank retains
            // silt. A deep outside channel keeps its stone visible.
            float SiltShelf(int u,int v,Vector2 rise,Vector2 along)
            {
                int Level(Vector2 delta)=>map.Grade(u+Mathf.RoundToInt(delta.x),
                    v+Mathf.RoundToInt(delta.y))-water;
                float shoal=1-Smooth(490,1690,-Level(-rise*pitch));
                float terrace=1-Smooth(920,2730,Level(rise*(2*pitch)));
                float hook=Smooth(-910,1250,.5f*(Level(along*(2*pitch))+Level(-along*(2*pitch))));
                return Mathf.Clamp01(.35f*shoal+.28f*terrace+.37f*hook);
            }

            void QuietBank(int u,int v,Vector3 up,Vector2 rise,Vector2 along,float lee,int seed,float wet,float bend,MarshBed bed)
            {
                // The sheltered side of the measured strike accumulates
                // fines, just as in HeathFold. Survey Y opposes world Z.
                var frame=map.Geology;
                float aspect=rise.x*frame.East-rise.y*frame.North;
                float wetland=Smooth(.36f,.69f,.38f*wet+.36f*lee+.22f*bend+.13f*aspect);
                var bank=RidgeGrove.Understory(map.WoodlandDensity(u,v)*.001f,
                    map.MeadowLight(u,v)*.001f,lee,1-up.y,bend,0);
                var draw=new System.Random(unchecked(seed*47+u*173+v*1031));
                float Pick(float low,float high)=>Mathf.Lerp(low,high,(float)draw.NextDouble());
                if (wetland<Pick(.02f,.29f))
                {
                    if (Pick(0,1)<.25f)
                    {
                        var rock=rise*Pick(550,1760);
                        int x=u+Mathf.RoundToInt(rock.x),y=v+Mathf.RoundToInt(rock.y);
                        if (CatchmentGround(map,x,y))
                            SettledChips(map,plants,x,y,Pick(.34f,.59f),Pick(0,360),Pick(.57f,.98f));
                    }
                    return;
                }
                // Keep the pond's original fan allowance. Reinvest the
                // separate copse in a generation of spreading shore trees
                // and smaller dry recruits behind the reed bed.
                // The fans follow the same tongues as the tall reed.
                // Recede uphill in the gaps and leave the wet mud exposed.
                float spread=Pick(1220,2290)*(1-.38f*bed.Spur);
                float apron=2090*bed.Runout+(1-bed.Hold)*(1260+2260*bed.Spur);
                float reach=860+wetland*(1470+2360*lee);
                float bendAlong=1.52f*(bend-.5f)+.81f*(bed.Trap-.5f);
                int fans=Mathf.CeilToInt(9*wetland);
                float yaw=Mathf.Atan2(along.y,along.x)*Mathf.Rad2Deg;
                for (int i=0;i<fans;i++)
                {
                    float t=2*(i+Pick(.08f,.92f))/fans-1;
                    float heart=wetland*(1-.63f*t*t);
                    float rank=Mathf.Repeat(i*.618034f+bend+Pick(-.13f,.13f),1);
                    float inset=apron+Pick(160,390)+reach*rank*(1-.52f*t*t);
                    var p=rise*inset+along*(t*spread+bendAlong*inset);
                    int x=u+Mathf.RoundToInt(p.x),y=v+Mathf.RoundToInt(p.y);
                    if (!CatchmentGround(map,x,y)) continue;
                    int grade=map.Grade(x,y);
                    float freeboard=grade-water;
                    if (freeboard<210+360*(1-bed.Hold) && bed.Hold<.49f) continue;
                    bool rush=bed.Hold>.54f && (freeboard<140+630*lee*bank.Rush ||
                        rank<.54f && wetland>.61f && bank.Rush>.56f && freeboard<880);
                    bool bloom=!rush && freeboard>450 && bend>.45f && draw.Next(8)==0 &&
                        RidgeGrove.FlowerBed(map,x,y);
                    string key=rush ? "StrandSedge" : bloom ? "NurseryBloom" : "NurseryGreen";
                    float radius=(rush ? .93f : 1.22f)*(.63f+.43f*heart)*Pick(.76f,1.16f);
                    int spreadMm=Mathf.RoundToInt(440*radius);
                    var normal=StandUp(map,x,y,spreadMm);
                    if (normal.y<.76f || !RootShelf(map,x,y,spreadMm,normal)) continue;
                    // Flexible sedges rise upright from the wet sand. Fit
                    // their mature envelope once, keeping both the public
                    // apron and the stock patrol's height on tilted ground.
                    normal=Vector3.Lerp(Vector3.up,normal,rush ? .17f : .71f).normalized;
                    float height=MeadowRise*(rush ? .34f+.33f*bank.Rush+.33f*heart :
                        .46f+.42f*heart)*Pick(.79f,1.07f);
                    var kit=PlantEnvelope(key,map.Scale);
                    float wide=radius/kit.Radius;
                    var size=new Vector3(wide,height/kit.Rise,wide*Pick(.66f,1))*FringeFit(radius,height,normal);
                    var root=RidgeField.World(x,y,map.Station);
                    root.y=(grade-RiparianSink)*.001f;
                    if (key=="NurseryGreen") size=RidgeGrove.FernCrown(map,root,kit.Shape,
                        size,.67f*bank.Bracken+.33f*heart);
                    var pose=Quaternion.FromToRotation(Vector3.up,normal)*
                        Quaternion.Euler(0,yaw+Pick(-69,69)+(i%2)*180,0);
                    plants.AddStand(key,Matrix4x4.TRS(root,pose,size));
                }
                if (wetland<.45f || Pick(0,1)>.28f*wetland) return;
                var back=rise*Pick(2350,4830)+along*Pick(-1520,1520);
                int sx=u+Mathf.RoundToInt(back.x),sy=v+Mathf.RoundToInt(back.y);
                if (!CatchmentGround(map,sx,sy)) return;
                var site=new Vector2(sx,sy);
                foreach (var tree in saplings)
                    if ((site-tree).sqrMagnitude<5200f*5200) return;
                if (!RidgeGrove.PoolTree(map,plants,sx,sy,new Vector2(-rise.x,rise.y),
                    lee,wetland,Pick(-43,43))) return;
                saplings.Add(site);
                var recruit=back+along*Pick(1740,2880)+rise*Pick(-920,1060);
                int ax=u+Mathf.RoundToInt(recruit.x),ay=v+Mathf.RoundToInt(recruit.y);
                if (bend>.46f && CatchmentGround(map,ax,ay))
                    RidgeGrove.NurseTree(map,plants,ax,ay,lee,.48f*wetland,bend,Pick(.72f,.96f),Pick(0,360));
            }

            void Plant(string key,int x,int y,int yaw,Vector3 size,float vigor)
            {
                // A fan can bend across a narrow inlet. Check each root,
                // keeping only the dry side of the surveyed water line.
                if (!CatchmentGround(map,x,y) || !map.TidalBank(x,y,2*pitch,2*pitch)) return;
                int grade=map.Grade(x,y);
                var native=PlantEnvelope(key,map.Scale);
                float spread=native.Radius*Mathf.Max(size.x,size.z);
                var normal=StandUp(map,x,y,Mathf.Clamp(Mathf.RoundToInt(600*spread),240,740));
                if (normal.y<.47f) return;
                // Fronds trail down the face. Narrow reeds turn back towards
                // the light, and woody stems stand up on the upper benches.
                bool tree=key is "FirWide" or "LarchWide";
                if (tree)
                {
                    if (normal.y<.73f) return;
                    normal=Vector3.up;
                }
                else
                {
                    // Raise the short central fans of a colony together.
                    // The leaf kits have roots below the pivot at every LOD,
                    // so only a shallow collar is needed in the silt.
                    bool fern=key=="NurseryGreen";
                    float rise=native.Rise*size.y;
                    float crown=(fern ? .47f : .31f)+vigor*(fern ? .53f : .47f);
                    float growth=Mathf.Clamp(crown/rise,1,2.27f);
                    float width=Mathf.Sqrt(growth);
                    size=new Vector3(size.x*width,size.y*growth,size.z*width);
                    if (key=="StrandSedge") normal=Vector3.Lerp(normal,Vector3.up,.28f).normalized;
                }
                var root=RidgeField.World(x,y,map.Station);
                root.y=(grade-(tree ? RiparianSink : RiparianSink/2))*.001f;
                GroundCover(map,plants,key,root,yaw,size,vigor,normal);
            }
        }

        internal static void PlantShore(RidgeMap map,RidgeCoast coast,ValleyMesh plants)
        {
            int gap=Mathf.CeilToInt(StrandRadius*1000);
            int apron=RidgePier.For(map.Scale).ServiceDistance+gap;
            int dune=Dune(coast,apron);
            // Reserve the whole public lot, including where a clearing can
            // open later. Stay seaward of the surveyed seams.
            bool Outer(int radial,int y)=>radial>=coast.SideStart+gap || y<=dune;
            var reserve=new List<(int X,int Y,int Width,int Depth)>();
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.Survey.GroveCount;i++)
            foreach (var g in map.Survey.GroveBodies(bank,i))
            {
                if(Outer(Mathf.Abs(g.X-RidgeLayout.OriginX)+g.Width+gap,g.Y-g.Depth-gap))
                    reserve.Add(g);
            }
            // A gap in the scrub itself marks a working face. Reserve
            // only positions that this viewer has actually learned.
            for(int i=0;i<map.DrySites;i++)
            {
                if (!map.CoastNode(i) || !map.TrySite(i,out var ore)) continue;
                var size=map.Scale.DryOre(ore.Type);
                reserve.Add((ore.X,ore.Y,size.Width/2+3300,size.Depth/2+3300));
            }
            foreach(var r in coast.Rocks)
                reserve.Add(((r.L+r.R)/2,(r.T+r.B)/2,(r.R-r.L)/2,(r.B-r.T)/2));

            // Bound every posed crown at all LODs by the same wind and
            // visible-occupancy envelope as the low plants at the waterline.
            float Limit(string key)=>(StrandRadius-RidgePlanting.WindMargin)/PlantRadius(key,map.Scale);
            float green=Limit("NurseryGreen"),bloom=Limit("NurseryBloom"),sedge=Limit("StrandSedge");
            float fir=Limit("FirWide"),larch=Limit("LarchWide");
            int seed=unchecked(map.Dress(0)*2347+map.Dress(1)*953+4261);
            var sites=new System.Random(seed);
            float Skew(float width)=>width*(2*(float)sites.NextDouble()-1);
            void Drift(int x,int y,Vector2 axis,bool inland)
            {
                // A clipped plant or resized pier cannot resample the coast.
                var draw=new System.Random(unchecked(seed+73*x+43*y));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                var normal=new Vector2(-axis.y,axis.x);
                var p=RidgeField.World(x,y,map.Station);
                float wet=Hollow(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),p.x,p.z);
                float bow=Range(-2.9f,2.9f),pitch=Range(2.2f,3.9f);
                int knots=inland ? draw.Next(4,8) : draw.Next(2,5);
                int peak=draw.Next(1,knots);
                bool flowers=draw.NextDouble()<.21f+.56f*wet;
                for(int k=0;k<knots;k++)
                {
                    float t=2f*k/(knots-1)-1;
                    var centre=axis*(t*.5f*pitch*(knots-1))+normal*(bow*(1-t*t)+Range(-.94f,.94f));
                    float strength=k==peak ? 1 : Range(.34f,.84f);
                    float span=(1.1f+1.93f*strength)*(inland ? 1 : .85f);
                    float angle=Range(0,2*Mathf.PI);
                    int count=Mathf.CeilToInt(2.2f*span*span);
                    for(int j=0;j<count;j++)
                    {
                        float turn=angle+j*2.399963f+Range(-.24f,.24f);
                        float radius=Mathf.Sqrt((j+Range(.05f,.97f))/count);
                        float side=radius*Mathf.Sin(turn);
                        var delta=centre+span*(axis*(radius*Mathf.Cos(turn))+normal*(side*.81f));
                        int u=x+Mathf.RoundToInt(delta.x*1000),v=y+Mathf.RoundToInt(delta.y*1000);
                        if(!Outer(Mathf.Abs(u-RidgeLayout.OriginX),v) || !coast.Dry(u,v,gap,gap)) continue;
                        bool taken=false;
                        foreach(var lot in reserve)
                            if(Mathf.Abs(u-lot.X)<=lot.Width+gap && Mathf.Abs(v-lot.Y)<=lot.Depth+gap)
                            { taken=true;break; }
                        if(taken) continue;

                        // One young leader and occasional smaller companions.
                        // Keep the beach and the entire service depth low.
                        bool sapling=j==0 && (k==peak || draw.Next(6)==0) && coast.Dry(u,v,apron,apron);
                        bool reed=!inland && side<-.22f && wet>.42f;
                        bool flower=flowers && side>.26f && k!=peak;
                        var (key,limit)=sapling ? wet>.5f ? ("FirWide",fir) : ("LarchWide",larch)
                            : reed ? ("StrandSedge",sedge) : flower ? ("NurseryBloom",bloom) : ("NurseryGreen",green);
                        float heart=strength*(1-.68f*radius*radius);
                        float height=sapling ? Range(2.9f,4.8f)*strength : (.34f+heart*(1.15f+.48f*wet))*Range(.78f,1.12f);
                        float width=Mathf.Min(limit,sapling ? height*Range(.96f,1.32f) : (.46f+heart)*Range(1.22f,1.81f));
                        var root=RidgeField.World(u,v,map.Station);
                        root.y=(map.Grade(u,v)-RiparianSink)*.001f;
                        var turnY=Quaternion.Euler(0,draw.Next(360),0);
                        var size=new Vector3(width,height,width*Range(.72f,1));
                        if (!sapling) size=MeadowCrown(key,size,heart);
                        Vector3? bearing=null;
                        if (!FitsOutcrop(map,coast,key,u,v,gap,ref size,ref bearing)) continue;
                        if (bearing is { } up) turnY=Quaternion.FromToRotation(Vector3.up,up)*turnY;
                        else if (!sapling) Undergrowth(map,root,Vector3.up,wet,true,ref key,ref size);
                        plants.AddStand(key,Matrix4x4.TRS(root,turnY,size));
                    }
                }
            }

            // Cross the new return slope at a second, larger scale. Let the
            // long drifts break over the toe and trail off towards the tide.
            for(int sign=-1;sign<=1;sign+=2)
            for(int y=coast.Bottom-sites.Next(2700,9200);y>coast.BaseY;y-=sites.Next(8400,17100))
            {
                int r=sites.Next(coast.SideStart+2500,coast.SideEnd+11300);
                Drift(RidgeLayout.OriginX+sign*r,y,new Vector2(sign,Skew(1.37f)).normalized,true);
            }
            for(int x=RidgeLayout.OriginX-coast.SideStart;x<RidgeLayout.OriginX+coast.SideStart;x+=sites.Next(14300,29800))
                Drift(x,coast.BaseY+sites.Next(-15600,9300),new Vector2(Skew(1.6f),1).normalized,true);

            // The first windbreak behind the service beach follows moist
            // contours. Leave the working strand, existing fellable groves
            // and extraction shelves free. These are presentation instances.
            var timber=new System.Random(map.Dress(1)^512311);
            const int cover=(int)(ReturnCrown*1000f+.5f);
            float Cone(float span)=>(float)(timber.NextDouble()*2-1)*span;
            for(int bank=0;bank<2;bank++)
            {
                int sign=2*bank-1;
                int district=map.Dress(bank);
                for(int y=coast.BaseY+timber.Next(9000,24600);y<coast.Bottom-9000;y+=timber.Next(12700,23700))
                {
                    int d=timber.Next(7800,40100);
                    int u=RidgeLayout.OriginX+sign*(coast.SideStart+d);
                    var p=RidgeField.World(u,y,map.Station);
                    float wet=Hollow(district,p.x,p.z);
                    float scale=.86f+.54f*wet;
                    float rise=Cone(4.2f);
                    int count=timber.Next(10,24);
                    float length=timber.Next(9,18);
                    for(int k=0;k<count;k++)
                    {
                        float t=Cone(1);
                        int v=y+Mathf.RoundToInt(1000*length*t);
                        int x=u+Mathf.RoundToInt(1000*(rise*t+Cone(4.2f)+3.8f*t*t));
                        if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+cover ||
                            !coast.Dry(x,v,apron,apron)) continue;
                        bool taken=false;
                        foreach(var lot in reserve)
                            if(Mathf.Abs(x-lot.X)<=lot.Width+cover && Mathf.Abs(v-lot.Y)<=lot.Depth+cover)
                            { taken=true;break; }
                        if(taken) continue;
                        float open=1-.57f*t*t;
                        string tree=timber.Next(5)==0 ? "LarchWide" : "FirWide";
                        float radius=(ReturnCrown-RidgePlanting.WindMargin)/PlantRadius(tree,map.Scale);
                        float height=(7.6f+Cone(2.6f))*scale*open;
                        float width=Mathf.Min(radius,height*(1.33f+Cone(.32f)));
                        var yaw=Quaternion.Euler(0,timber.Next(360),0);
                        var size=new Vector3(width,height,width*(.9f+Cone(.10f)));
                        var root=RidgeField.World(x,v,map.Station);
                        root.y=map.Grade(x,v)*.001f-ReturnSink/1000f;
                        plants.AddStand(tree,Matrix4x4.TRS(root,yaw,size));
                    }
                }
            }

            // Cross the actual corners on an oblique bearing. On islands the
            // longer tails meet in the sheltered interior, leaving bare points.
            foreach(var edge in coast.Shores)
            for(int at=sites.Next(18000);at<edge.Length;at+=sites.Next(12500,26600))
            {
                var (x,y)=edge.At(at).At(-sites.Next(4800,14900));
                var inward=new Vector2(-edge.DX,-edge.DY);
                var across=new Vector2(-edge.DY,edge.DX);
                Drift(x,y,(inward+across*Skew(1.62f)).normalized,false);
            }
            WoodlandFringe(map,coast,plants,reserve,apron);
        }
    }
}
