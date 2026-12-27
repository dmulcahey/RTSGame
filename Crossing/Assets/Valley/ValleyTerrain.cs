#nullable enable
using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

namespace Crossing
{
    // The channel follows the inside seam. Only the stone outcrops support
    // walkers on the outcrops. Tree crowns do not affect elevation.
    internal static partial class ValleyTerrain
    {
        private const float Extent = 6200;
        private const float Bank = RidgeMap.ThirdHalf*.001f;
        private const int TileDepth = 50, GridPitch = RidgeMap.ReliefPitch / 1000, TerraceBlend = 36;
        private const int WestEdge = 88, SouthEdge = -48, NorthEdge = 68;

        // Reserve the dry shoulders of every permitted alignment before the
        // survey arrives. The full steel width includes the outer service pipes.
        internal const float PermitBed = -.89f;
        internal static bool PermitCut(float z, float margin = 0, RidgeMap? survey = null)
        {
            const float steel = RidgeMap.BridgeHalfWidth*.001f;
            if (survey != null && survey.Wilds)
            {
                if (survey.FreeBanks)
                {
                    // Cut the full dry shore before either seat has a job.
                    // The other level is built by the surveyed shelf below.
                    // Include the row bracketing an odd-metre end, as on
                    // the upper shelf. The two-metre lattice must not taper
                    // into the last metre of a legal landing.
                    var lower = survey.BridgeShores[1];
                    return z + margin >= (survey.MainY-lower.Max)*.001f - GridPitch*.5f &&
                           z - margin <= (survey.MainY-lower.Min)*.001f + GridPitch*.5f;
                }
                bool Covers((int Min, int Max) band) =>
                    z + margin >= (survey.MainY - band.Max)*.001f - steel &&
                    z - margin <= (survey.MainY - band.Min)*.001f + steel;
                // The high permit belongs to the surveyed shelf. Do not cut
                // a second, sea-level landing into its original channel.
                if (Covers(survey.BridgeBand(RidgeMap.SouthSite)) ||
                    Covers(survey.BridgeBand(2))) return true;
            }
            return z + margin >= RidgeMap.MinGapMetres * .5f - steel &&
                   z - margin <= RidgeMap.MaxGapMetres + steel;
        }

        public readonly struct Outcrop
        {
            public readonly string Name;
            public readonly ValleyMesh Stone;
            public readonly ValleyMesh Canopy;

            public Outcrop(string name, ValleyMesh stone, ValleyMesh canopy)
            {
                Name = name;
                Stone = stone;
                Canopy = canopy;
            }
        }

        private readonly struct Site
        {
            public readonly string Name;
            public readonly float X, Z, Width, Depth, Height;
            public readonly int Trees;
            public Site(string name, float x, float z, float width, float depth, float height, int trees)
            {
                Name = name;
                X = x;
                Z = z;
                Width = width;
                Depth = depth;
                Height = height;
                Trees = trees;
            }
        }

        // Leave the east exit, reserve lanes and both approaches clear.
        // Layer the two flanks at different depths beyond the relay.
        private static readonly Site[] Sites =
        {
            new Site("West spur", -50, -19.6f, 6.1f, 4.5f, 3.1f, 5),
            new Site("Broken shelf", -25, -20.2f, 8.1f, 3.8f, 2.2f, 4),
            new Site("East cut", 18, -18.1f, 5.6f, 4.2f, 2.5f, 3),
            new Site("Fir stand", 46, -20.5f, 10, 5.5f, 3.5f, 7),
            new Site("Drift", -54, 12.3f, 6.5f, 4.4f, 2.6f, 5),
            new Site("Old scar", 56, 11, 5.6f, 5.5f, 2, 4),
            new Site("Northwest bluff", -36, 42, 18.2f, 8.4f, 6.3f, 14),
            new Site("Switchback", 24.5f, 42, 10.5f, 7.7f, 4.2f, 9),
            new Site("West moraine", -105, 44, 25, 34, 14, 17),
            new Site("East moraine", 97, -32, 19, 31, 10, 15),
            new Site("Cutting", 76, 14, 11, 6, 4.3f, 8),
            new Site("Fir hollow", 57, 51, 21, 13, 12, 24),
            new Site("Relay shoulder", 97, 63, 24, 25, 17, 35),
            new Site("Upper valley", 60, 107, 43, 42, 31, 24),
            new Site("Talus", 118, 2, 15, 19, 14, 21),
            new Site("East divide", 164, 49, 39, 85, 37, 29),
            new Site("North saddle", 135, 119, 56, 43, 42, 14)
        };

        // Only the sites vary. Reuse the outcrop and canopy builders from
        // the bridge approach inside the survey's inflated obstacle footprint.
        // The lasting break and the observed spall meet on this cut face.
        internal static float StumpHeight(float height) => Mathf.Clamp(height * .083f, .26f, .54f);

        public static Outcrop Approach(RidgeMap map, int seat, int index)
        {
            var centre=map.Cover(seat,index);
            int seed=map.Dress(seat)+index*7517;
            var site=new Site($"Bank {seat} | cut {index}",(centre.X-RidgeLayout.OriginX)*.001f,
                (map.MainY-centre.Y)*.001f,(centre.Width-1150)*.00082f,(centre.Depth-1150)*.00084f,
                2.4f+Mathf.Abs(seed%17)*.092f,5+Mathf.Abs(seed%7));
            // Older maps also lose the complete conifer when its screen is
            // cut. Only the rock and low root flare remain on either survey.
            var crop=new Landscape(new ValleyMesh(),seed,true).Ridge(site,linkedTrees:true);
            crop.Stone.ConformToShelf(map);
            crop.Canopy.ConformToShelf(map);
            return crop;
        }

        // Permanent rock and woodland, unlike the removable canopy of the
        // lower valley. The ground picker still uses the continuous grade.
        public static Outcrop UpperCuts(RidgeMap map, int seat)
        {
            var canopy = new ValleyMesh();
            var land = new Landscape(canopy, 6839 + 367 * seat + map.Dress(seat), true);
            for (int i = 0; i < map.GroveCount; i++)
            {
                var g = map.Grove(seat, i);
                var p = new Vector3(g.X - RidgeLayout.OriginX, map.Grade(g.X,g.Y), map.MainY - g.Y) * .001f;
                land.Cut(p, (g.Width - RidgeLayout.Clearance) * .001f,
                           (g.Depth - RidgeLayout.Clearance) * .001f);
            }
            return new Outcrop($"Upper valley | bank {seat}", land.Rock, canopy);
        }

        // The paired meshes keep their authored scale and LOD pivots.
        internal static void Crown(ValleyMesh wood, ValleyMesh leaves, Vector3 foot,
                                  int type, float height, float angle, float spread)
        {
            var (name, original, _) = RidgeEast.TreeDesign(type);
            var pose = Matrix4x4.TRS(foot,Quaternion.Euler(0,angle,0),
                new Vector3(spread,1,spread)*(height/original));
            wood.AddStand(name+"Wood",pose);
            leaves.AddStand(name+"Leaf",pose);
        }

        // The same seeded wet hollows that tint open meadow polygons inform
        // the planted clusters. Coordinates are local metres, never seat intel.
        private static float Hollow(int seed, float x, float z) =>
            Mathf.PerlinNoise(87 + (seed % 173) + .033f*x + .019f*z,
                              42 + (seed % 257) + .044f*z - .028f*x);

        private static float SlopeMoisture(int seed,float x,float z,float descent) =>
            Mathf.Lerp(Hollow(seed,x,z),.74f,.46f*descent);

        private const float DrilledDepth=2f, RowMargin=1.65f, BarleyMaturity=.38f;
        private static float CropHeight(float maturity) => .29f+.32f*maturity;
        private static float CropSpread(bool grain) => grain ? .93f : .68f;

        // A patch owns eight by eight existing holdings on one bank, numbered
        // outwards and northwards from the survey grid origin, in millimetres.
        private const int HoldingPitch=4200, VergeSpan=8*HoldingPitch;

        // Without a patch emit the full original survey. A patch emits only
        // its low field groups, keeping the outer holding fixed on every edge.
        // Seed zero returns that exact contribution for replacement. Other
        // layers and any roots crossing the border keep their original poses.
        public static ValleyMesh Verges(RidgeMap map, byte[] roads, int width, int south, Habitat habitat,
            (int Bank,int Column,int Row,int Seed)? patch=null)
        {
            int origin=RidgeLayout.SouthY-map.Bottom;
            int limit=map.NorthEnd+(map.Coastal ? RidgeCoast.Slope : 0);
            if (patch is { } area)
            {
                if (!map.Wilds || !map.Frontier)
                    throw new System.ArgumentException("This survey has no seeded field groups.",nameof(map));
                if ((uint)area.Bank>=RidgeMap.Banks ||
                    (uint)area.Column>(map.LandMargin-map.NearEdge-1)/VergeSpan ||
                    (uint)area.Row>(limit-origin-1)/VergeSpan)
                    throw new System.ArgumentOutOfRangeException(nameof(patch));
                // Discard mutable occupation, damage and seat knowledge.
                map=map.FreePlacement ? map.Survey.WithSites(System.Array.Empty<RidgeSite>()) : map.Survey;
            }
            var leaves = new ValleyMesh();
            bool headlands=map.FreePlacement && map.WorldScale;
            if (!map.Frontier && !headlands) return leaves;
            for (int bank = 0; bank < RidgeMap.Banks; bank++)
            {
                if (patch.HasValue && bank!=patch.Value.Bank) continue;
                var random = new Random(5779 + bank * 419 + map.Dress(bank));
                int sign = bank == 0 ? -1 : 1;
                // Reserve both ends for both civilizations, even if the
                // viewer has yet to learn where a workshop will operate.
                (int X,int Y) inner = map.FreePlacement ? default : new CampusReport { Radial=RidgeMap.BayInner }.Ore(map,bank);
                (int X,int Y) outer = map.FreePlacement ? default : new CampusReport { Radial=RidgeMap.BayOuter }.Ore(map,bank);
                // Cache the public footprints once per bank. Reconstructing
                // every site and grove for each individual root is expensive.
                var clear = new List<(int X,int Y,int Width,int Depth)>();
                var holdings = new List<Vector2>();
                if (map.Wilds || headlands)
                {
                    for (int i=0;!map.FreePlacement && i<RidgeLayout.PadCount;i++)
                    {
                        if (RidgeLayout.Owner(i)!=bank) continue;
                        var pad=map.Pad(i);
                        clear.Add((pad.X,pad.Y,7100,7100));
                        if (RidgeLayout.Structure(i)!=Hull.Tower)
                            holdings.Add(new Vector2(pad.X-RidgeLayout.OriginX,map.MainY-pad.Y)*.001f);
                    }
                    for (int i=0;i<map.CoverCount;i++) clear.Add(map.Cover(bank,i));
                }
                int lowerOnly=clear.Count;
                for (int i=map.Wilds || headlands ? 0 : RidgeLayout.SiteCount;i<map.DrySites;i++)
                {
                    var site=map.Site(i);
                    int across=map.Wilds ? RidgeLayout.PadHalfX+3*RidgeLayout.Clearance : 8500;
                    int along=map.Wilds ? RidgeLayout.NodeHalfZ+3*RidgeLayout.Clearance : 8500;
                    clear.Add((site.X,site.Y,across,along));
                }
                for (int i=0;i<map.WorkyardCount;i++)
                {
                    var lot=map.Workyard(bank,i);
                    clear.Add((lot.X,lot.Y,lot.Width+1800,lot.Depth+1800));
                    holdings.Add(new Vector2(lot.X-RidgeLayout.OriginX,map.MainY-lot.Y)*.001f);
                }
                for (int i=0;i<map.GroveCount;i++)
                {
                    int buffer=map.Wilds ? GroveApron : 0;
                    foreach (var g in map.GroveBodies(bank,i))
                        clear.Add((g.X,g.Y,g.Width+buffer,g.Depth+buffer));
                }
                if(map.Coast is { } coast)
                    foreach(var rock in coast.Rocks)
                        clear.Add(((rock.L+rock.R)/2,(rock.T+rock.B)/2,
                            (rock.R-rock.L)/2+2*RidgeLayout.Clearance,
                            (rock.B-rock.T)/2+2*RidgeLayout.Clearance));
                bool WorkFace(int x, int y)
                {
                    if (!map.FreePlacement && (Mathf.Abs(x - inner.X) < 6000 || Mathf.Abs(x - outer.X) < 6000))
                        if (y <= RidgeLayout.SouthY - map.Spine && y >= Mathf.Min(inner.Y,outer.Y) - 5000)
                            return true;
                    for (int i=y>=RidgeLayout.MinY ? 0 : lowerOnly;i<clear.Count;i++)
                    {
                        var c=clear[i];
                        if (Mathf.Abs(x-c.X)<c.Width && Mathf.Abs(y-c.Y)<c.Depth) return true;
                    }
                    return false;
                }
                int gateA=map.GateRadius(0), gateB=map.GateRadius(1);
                int GateDistance(int r) => Mathf.Min(Mathf.Abs(r-gateA),Mathf.Abs(r-gateB));
                int climate = map.Dress(bank);
                var plan = new FieldPlan(map,bank,habitat);
                float Road(int x,int z)
                {
                    if (!map.Estuary) return roads[width*(south+Mathf.FloorToInt(z*.002f))
                        + width/2 + Mathf.FloorToInt(x*.002f)] * (8f/255);
                    // Match the bilinear R8 survey at the actual stem, including
                    // bends and junctions. A nearest-cell lookup jumps by .5 m.
                    float u=width*.5f+x*.002f-.5f,v=south+z*.002f-.5f;
                    int col=Mathf.FloorToInt(u),row=Mathf.FloorToInt(v);
                    if ((uint)col>=width-1 || (uint)row>=roads.Length/width-1) return 0;
                    int k=row*width+col;
                    // A completely reserved texel remains closed even on
                    // the edge of an abrupt no-plant mask.
                    if (roads[width*(south+Mathf.FloorToInt(z*.002f))+
                        width/2+Mathf.FloorToInt(x*.002f)]==0) return 0;
                    return Mathf.Lerp(Mathf.Lerp(roads[k],roads[k+1],u-col),
                        Mathf.Lerp(roads[k+width],roads[k+width+1],u-col),v-row)*(8f/255);
                }
                float RoadReserve(int x,int z,float original)
                {
                    if (!map.Estuary || Mathf.Abs(x)<RidgeLayout.Neck) return original;
                    return ServiceRoadHalfWidth(map,x*.001f,z*.001f)+GroveApron*.001f+.5f;
                }

                if (headlands && !patch.HasValue)
                {
                    bool Available(int x,int y)
                    {
                        int dx=x-RidgeLayout.OriginX,z=map.MainY-y;
                        return OpenField(sign*dx,RidgeLayout.SouthY-y,false) &&
                            Road(dx,z)>=RoadReserve(dx,z,4) && !WorkFace(x,y);
                    }
                    PlantHeadlands(map,bank,leaves,plan,Available);
                    PlantThickets(map,bank,leaves,plan,Available,Road);
                }
                if (!map.Frontier) continue;
                // Preserve the original shelf scatter on older surveys. On
                // Wilds the same shoulders are part of the field pass below.
                if (!map.Wilds)
                {
                    for (int n = RidgeMap.ShelfEntry + 2000; n <= map.NorthEnd - 2000; n += 1500)
                    for (int r = map.NearEdge + 2000; r <= map.FarEdge - 2000; r += 1500)
                    {
                        if (!map.FreePlacement && (Mathf.Abs(n-map.Spine) <= RidgeMap.BayWidth/2 + 2000 ||
                            Mathf.Abs(n-RidgeMap.Street) <= RidgeMap.StreetWidth/2 + 2000)) continue;
                        int x = sign*r + random.Next(-640,641), z = n - map.Station + random.Next(-640,641);
                        int texel = width * (south + Mathf.FloorToInt(z*.002f)) + width/2 + Mathf.FloorToInt(x*.002f);
                        float shoulder = roads[texel] * (8f/255);
                        if (shoulder < 3.35f || shoulder > 6.8f) continue;
                        float pocket = Mathf.PerlinNoise(67 + x*.00012f,13 + z*.000074f);
                        if (pocket < .49f || random.NextDouble() > .38 ||
                            WorkFace(RidgeLayout.OriginX+x, map.MainY-z)) continue;
                        float h = .21f + .33f*pocket;
                        var p = new Vector3(x, RidgeMap.ShelfRise, z)*.001f - Vector3.up*(.04f*h);
                        leaves.AddStand(random.Next(11)==0 ? "NurseryBloom" : "NurseryGreen",
                            Matrix4x4.TRS(p,Quaternion.Euler(0,random.Next(360),0),Vector3.one*h));
                    }
                    continue;
                }

                // CU-W01 and CU-U01. Full, low banks of flowers interrupt
                // shorter swards. All possible yards get the same attention,
                // even on an empty bank. Distance never follows a camera.
                bool OpenField(int r, int n,bool descent)
                {
                    // Low scrub ends before the level dock apron. Leave the
                    // full service depth dry and clear on lateral shores too.
                    if(descent)
                    {
                        const int apron=RidgeCoast.ServiceDistance+2*RidgeLayout.Clearance;
                        return n>=map.NorthEnd && n<=limit && r>=map.NearEdge+1000 &&
                            map.Coast!.Dry(RidgeLayout.OriginX+sign*r,RidgeLayout.SouthY-n,apron,apron);
                    }
                    if (n > map.NorthEnd-1000 || n < RidgeLayout.SouthY-map.Bottom+1000) return false;
                    if (n < RidgeMap.OldNorth)
                        return r < map.LandMargin-1000 && (r >= RidgeLayout.Neck ||
                            (r > map.NearEdge+500 && !map.Blocked(RidgeLayout.OriginX+sign*r,RidgeLayout.SouthY-n)));
                    if (n < RidgeMap.ShelfEntry) return GateDistance(r) <= RidgeMap.GateHalf-1000;
                    // The old shelf edge is a service waypoint. On estuary
                    // boards the surveyed roads and woods continue to the
                    // lateral return. Retain the dock and working aprons.
                    if (map.Estuary && r>map.FarEdge-1000)
                    {
                        const int apron=RidgeCoast.ServiceDistance+2*RidgeLayout.Clearance;
                        return r<map.LandMargin-1000 &&
                            map.Coast!.Dry(RidgeLayout.OriginX+sign*r,RidgeLayout.SouthY-n,apron,apron);
                    }
                    return r >= map.NearEdge+1000 && r <= map.FarEdge-1000 &&
                        (map.FreePlacement || (Mathf.Abs(n-map.Spine) >= RidgeMap.BayWidth/2+2000 &&
                        Mathf.Abs(n-RidgeMap.Street) >= RidgeMap.StreetWidth/2+2000));
                }
                // Each small holding has its own draw. Broken lines turn
                // with the verge. Paired crop rows follow the parcel's long
                // axis. Taper to scattered pockets away from working ground.
                const int pitch=HoldingPitch;
                bool meadow=LayeredGrowth(map);
                int firstN=origin, firstR=map.NearEdge;
                int lastN=limit, radialEnd=map.LandMargin, seed=0;
                if (patch is { } region)
                {
                    firstN+=region.Row*VergeSpan;
                    firstR+=region.Column*VergeSpan;
                    // Clip partial tiles before removing the fixed border.
                    lastN=Mathf.Min(lastN,firstN+VergeSpan)-pitch;
                    radialEnd=Mathf.Min(radialEnd,firstR+VergeSpan)-pitch;
                    firstN+=pitch;
                    firstR+=pitch;
                    seed=region.Seed;
                }
                for (int n=firstN+pitch/2; n<lastN; n+=pitch)
                for (int r=firstR+pitch/2; r<radialEnd; r+=pitch)
                {
                    var drift=new Random(unchecked((6947 + climate*731 + n*577 + r*3517)^seed));
                    int centre=r+drift.Next(-1440,1441), north=n+drift.Next(-1440,1441);
                    bool descent=n>=map.NorthEnd;
                    if (!OpenField(centre,north,descent)) continue;
                    int x=sign*centre, z=north-map.Station;
                    float road=Road(x,z);
                    if (road<RoadReserve(x,z,3.45f)) continue;
                    var p=new Vector2(x,z)*.001f;
                    float rim=plan.Sample(p.x,p.y,out byte crop,out float cultivated);
                    bool verge=road<5.5f, hedge=verge || (!descent && rim<1.95f);
                    bool drilled=!descent && !hedge && cultivated>DrilledDepth;
                    float gate=Mathf.Max(GateDistance(centre),
                        Mathf.Max(RidgeMap.OldNorth-north,north-RidgeMap.ShelfEntry))*.001f;
                    float closest=gate*gate;
                    foreach (var yard in holdings) closest=Mathf.Min(closest,(yard-p).sqrMagnitude);
                    float tended=1-Smooth(18*18,39*39,closest);
                    float moisture=descent ? SlopeMoisture(climate,p.x,p.y,
                        (north-map.NorthEnd)/(float)RidgeCoast.Slope) : plan.Growth(p.x,p.y);
                    float chance=hedge ? .42f : drilled ? .095f :
                        descent ? Mathf.Lerp(.08f,.42f,Smooth(.39f,.67f,moisture)) : .15f;
                    bool rough=meadow && !descent && !verge && !drilled;
                    if (rough) chance=Mathf.Lerp(.08f,.66f,Smooth(.22f,.68f,moisture));
                    // A group shares its catchment with adjacent holdings.
                    // Broad, continuous runs form in the hollows. Dry spurs
                    // carry broken stubble rather than the same random tufts.
                    float colony=0;
                    if (map.Estuary)
                    {
                        float shelter=Hollow(climate,p.x*.43f,p.y*.43f);
                        colony=Smooth(.32f,.68f,.57f*moisture+.43f*shelter);
                        chance=drilled ? Mathf.Lerp(.1f,.51f,colony) :
                            Mathf.Lerp(verge ? .21f : .13f,.89f,colony);
                    }
                    if (drift.NextDouble()>Mathf.Lerp(chance,.96f,tended)*(.72f+.50f*moisture)) continue;

                    // Use the field's surveyed long axis for drilled crops.
                    // The undrilled verge still turns with the wet margin.
                    float skew=.08f+moisture*.16f;
                    var axis=crop<128 ? new Vector2(-skew,1) : new Vector2(1,skew);
                    if (rough)
                    {
                        // Outside the service verge, loose fans follow the
                        // moisture contours across neighbouring holdings.
                        // No line of vegetation outlines a property cut.
                        var contour=new Vector2(plan.Growth(p.x,p.y-1)-plan.Growth(p.x,p.y+1),
                            plan.Growth(p.x+1,p.y)-plan.Growth(p.x-1,p.y));
                        if (contour.sqrMagnitude>.0001f) axis=contour;
                        hedge=false;
                    }
                    else if (hedge)
                    {
                        float Edge(int u,int v) => verge ? Road(u,v) : plan.Sample(u*.001f,v*.001f,out _,out _);
                        var tangent=new Vector2(Edge(x,z-500)-Edge(x,z+500),Edge(x+500,z)-Edge(x-500,z));
                        if (tangent.sqrMagnitude>.01f) axis=tangent;
                    }
                    else if(descent)
                    {
                        float turn=(float)drift.NextDouble()*Mathf.PI;
                        axis=new Vector2(Mathf.Cos(turn),Mathf.Sin(turn));
                    }
                    axis.Normalize();
                    Vector2 across=new Vector2(-axis.y,axis.x);
                    float maturity=Maturity(crop);
                    bool grain=drilled && maturity>BarleyMaturity;
                    int rows=drilled ? drift.Next(2,5) : 1;
                    int stems=drilled ? drift.Next(5,9) : hedge ? drift.Next(6,10) : drift.Next(5,9);
                    float pitchAlong=drilled ? drift.Next(510,734) : hedge ? 590 : 480;
                    float high=drilled ? CropHeight(maturity) : hedge ? .6f : .34f+.14f*moisture;
                    bool flowers=!drilled && drift.NextDouble()<.16f+.69f*moisture;
                    if (map.Estuary && !drilled)
                    {
                        // One species dominates a run. A second takes over
                        // the loose ends and the dry flank of the contour.
                        high=.42f+.42f*colony;
                        flowers&=drift.NextDouble()<.22;
                        stems=drift.Next(6,10)+Mathf.RoundToInt(5*colony);
                    }
                    float mix=map.Estuary ? (float)drift.NextDouble() : 0;
                    for (int row=0;row<rows;row++)
                    for (int i=0;i<stems;i++)
                    {
                        float along=(i-(stems-1)*.5f)*pitchAlong+drift.Next(-124,125);
                        Vector2 offset;
                        if (drilled)
                        {
                            // Match the raised centre of the painted row.
                            // Less vigorous plants leave breaks at either end.
                            bool end=i==0 || i==stems-1;
                            if (drift.NextDouble()<(end ? .34f : .09f)) continue;
                            offset=(plan.Plant(p,crop,maturity,row-rows/2,along*.001f,
                                drift.Next(-82,83)*.001f)-p)*1000;
                        }
                        else
                        {
                            float side=hedge ? drift.Next(-315,316) : drift.Next(-830,831);
                            offset=axis*along+across*side;
                        }
                        int px=x+Mathf.RoundToInt(offset.x), pz=z+Mathf.RoundToInt(offset.y);
                        if (!OpenField(sign*px,pz+map.Station,descent) ||
                            Road(px,pz)<RoadReserve(px,pz,3.65f)) continue;
                        int wx=RidgeLayout.OriginX+px, wy=map.MainY-pz;
                        if (WorkFace(wx,wy)) continue;
                        if (drilled)
                        {
                            plan.Sample(px*.001f,pz*.001f,out byte lot,out float depth);
                            if (lot!=crop || depth<RowMargin) continue;
                        }
                        // Keep only the low, rooted native plants in open
                        // movement space. Re-evaluate the grade at every foot.
                        var root=new Vector3(px,map.Grade(wx,wy)-26,pz)*.001f;
                        // Keep the surveyed roots and draw order. A taller
                        // flowering heart gives way to a lower dry fringe.
                        float height=high*drift.Next(76,105)*.01f;
                        float widthScale=(hedge ? 1.24f : 1)*drift.Next(83,122)*.01f;
                        bool bloom=flowers && drift.Next(3)!=0;
                        if (!drilled)
                        {
                            float edge=Mathf.Abs(i*2f/(stems-1)-1);
                            float core=1-Smooth(.22f,1,edge);
                            height*=Mathf.Lerp(.56f,1,core)*Mathf.Lerp(1,.82f,maturity);
                            widthScale*=Mathf.Lerp(.73f,1,core);
                            bloom&=edge < .82f-.42f*maturity+.17f*moisture;
                        }
                        else
                        {
                            float strength=drift.Next(69,121)*.01f;
                            height*=strength;
                            widthScale*=strength*CropSpread(grain);
                        }
                        var scale=new Vector3(widthScale,height,widthScale*.87f);
                        // A group can straddle the boundary. Consume its last
                        // draw before filtering to retain every later root.
                        int yaw=drift.Next(360);
                        if (patch.HasValue && (sign*px<firstR || sign*px>=radialEnd ||
                            pz+map.Station<firstN || pz+map.Station>=lastN)) continue;
                        string key=grain ? "FieldBarley" : bloom ? "NurseryBloom" : "NurseryGreen";
                        if (map.Estuary)
                        {
                            if (!drilled && !bloom)
                            {
                                float edge=Mathf.Abs(2f*i/(stems-1)-1);
                                float fern=.09f+.59f*colony-.42f*edge;
                                if (mix>fern) key=moisture<.34f && !verge ? "FieldBarley" : "StrandSedge";
                            }
                            GroundCover(map,leaves,key,root,wx,wy,yaw,scale,colony);
                        }
                        else leaves.AddStand(key,Matrix4x4.TRS(root,Quaternion.Euler(0,yaw,0),scale));
                    }
                }
            }
            if (!patch.HasValue && map.Wilds && map.WorldScale && map.FreePlacement) PlantMargins(map,leaves);
            return leaves;
        }

        // CU-W01. Broken sweeps at the outer shoulders, separate from the
        // small pockets against the paving. Dress every public bay before
        // the starting draw. An independent stream preserves the field rows.
        private static void PlantHeadlands(RidgeMap map,int seat,ValleyMesh leaves,
            FieldPlan plan,System.Func<int,int,bool> available)
        {
            int climate=map.Dress(seat);
            var shape=new Random(unchecked(climate*1637+seat));
            void Sweep(int x,int y,int dx,int dy)
            {
                var draw=new Random(shape.Next());
                float Range(float a,float b) => Mathf.Lerp(a,b,(float)draw.NextDouble());
                var axis=new Vector2(dx,dy);
                var normal=new Vector2(-axis.y,axis.x).normalized;
                float bow=Range(-1350,1350), peak=Range(-.42f,.42f);
                int count=Mathf.RoundToInt(axis.magnitude*.009f);
                for(int i=0;i<count;i++)
                {
                    // A deep green shoulder runs out in short fans.
                    // Gather the flowers on a single off-centre crest.
                    float t=2*(i+Range(0,1))/count-1;
                    float heart=1-t*t;
                    float tuft=1-Smooth(.18f,.82f,Mathf.Abs(t-peak));
                    float across=bow*heart+Range(-1,1)*(330+850*heart);
                    int px=x+Mathf.RoundToInt(dx*t+normal.x*across);
                    int py=y+Mathf.RoundToInt(dy*t+normal.y*across);
                    if (!available(px,py)) continue;
                    var root=RidgeField.World(px,py,map.Station);
                    float tall=(.32f+.32f*heart+.22f*tuft)*Range(.78f,1.11f);
                    float spread=tall*Range(1.04f,1.38f);
                    float damp=plan.Growth(root.x,root.z);
                    string key=draw.NextDouble()<tuft*(.39f+.58f*damp) ? "NurseryBloom" : "NurseryGreen";
                    if (map.Wilds)
                    {
                        // A sweep crossing tilled ground fills out the crop
                        // already in the furrow. Keep its age and row pitch.
                        plan.Sample(root.x,root.z,out byte crop,out float depth);
                        if (depth>DrilledDepth)
                        {
                            float age=Maturity(crop);
                            var p=plan.Plant(new Vector2(root.x,root.z),crop,age,0,0,Range(-.08f,.08f));
                            px=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                            py=map.MainY-Mathf.RoundToInt(p.y*1000);
                            plan.Sample(p.x,p.y,out byte lot,out float planted);
                            if (lot!=crop || planted<RowMargin || !available(px,py)) continue;
                            root=RidgeField.World(px,py,map.Station);
                            bool grain=age>BarleyMaturity;
                            key=grain ? "FieldBarley" : "NurseryGreen";
                            tall=CropHeight(age)*(.7f+.51f*heart)*Range(.85f,1.1f);
                            spread*=CropSpread(grain);
                        }
                    }
                    root.y=(map.Grade(px,py)-26)*.001f;
                    var size=new Vector3(spread,tall,spread*.9f);
                    int yaw=draw.Next(360);
                    if (map.Estuary) GroundCover(map,leaves,key,root,px,py,yaw,size,heart);
                    else leaves.AddStand(key,Matrix4x4.TRS(root,Quaternion.Euler(0,yaw,0),size));
                }
            }

            var house=map.Scale.Site(Hull.Base);
            for(int i=0;i<RidgeMap.StartsPerBank;i++)
            {
                int id=RidgeLayout.HomeNode(RidgeLayout.Candidate(seat,i));
                var apron=map.Site(id);
                var pick=map.PickupAt(id,RidgeLayout.SlotCount/2);
                int side=shape.Next(2)==0 ? -1 : 1;
                int flank=house.HalfX+shape.Next(9300,11100);
                Sweep(apron.X+side*flank,pick.Y-house.Depth,side*1700,5300);
                Sweep(apron.X-side*(flank+2200),pick.Y-house.HalfY,side*2400,4100);
                Sweep(apron.X+side*(house.HalfX+5200),apron.Y+shape.Next(-2200,2900),
                    side*4100,-1700);
                Sweep(apron.X-side*(house.HalfX+3000),apron.Y+3200,side*2700,1200);
            }
            for(int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(seat,i);
                int back=lot.Y>map.WorkyardEntrance(seat,i).Y ? 1 : -1;
                int side=shape.Next(2)==0 ? -1 : 1;
                Sweep(lot.X+side*(lot.Width+4100),lot.Y,side*1400,back*4500);
                Sweep(lot.X-side*(lot.Width+5600),lot.Y+back*3200,side*2100,back*3200);
                Sweep(lot.X+side*lot.Width/3,lot.Y+back*(lot.Depth+3900),4900,back*800);
            }
        }

        // Open ground has a lower, wind-pruned rim around a sheltered heart.
        // Use the shorter stock patrol as a public art reference, independent
        // of the occupying side, live units, player or camera. The plants are
        // authored at different heights, so compare their full LOD envelopes.
        private static readonly float MeadowRise = Mathf.Min(
            RidgeScale.For(Side.Custodians,Hull.Patrol).HeightM,
            RidgeScale.For(Side.FarShore,Hull.Patrol).HeightM);

        // Limit planted cover by tactical height on both the relief survey
        // and the ordinary coastal map. The public slope still owns roots.
        internal static bool LayeredGrowth(RidgeMap map) => map.Relief || BankSurface(map);

        internal static Vector3 MeadowCrown(string key,Vector3 size,float shelter)
        {
            float rise=PlantEnvelope(key).Rise*size.y;
            float room=MeadowRise*(.5f+.5f*shelter);
            if (rise+rise<=room) return size;
            // Roll off above half height without clipping the tops to a
            // single plane. Taper area with height to avoid flattened fans.
            float ratio=room/(rise+rise);
            float gain=ratio*(2-ratio);
            float span=Mathf.Sqrt(gain);
            return new Vector3(size.x*span,size.y*gain,size.z*span);
        }

        // A second scale of planting. Little overlapping crowns make a
        // legible mass at command distance, with breaks between runs. Use
        // only ground cover that recedes under a visible building. Trunks
        // and standing timber remain the responsibility of the woodlots.
        private static void PlantThickets(RidgeMap map,int seat,ValleyMesh leaves,FieldPlan plan,
            System.Func<int,int,bool> available,System.Func<int,int,float> road)
        {
            bool meadow=LayeredGrowth(map);
            int climate=map.Dress(seat), sign=seat==0 ? -1 : 1;
            var house=map.Scale.Site(Hull.Base);
            var bays=new Vector2[RidgeMap.StartsPerBank];
            float bayWidth=house.HalfX+9500, bayDepth=house.Depth;
            Vector2 Local(int x,int y) => new Vector2(x-RidgeLayout.OriginX,map.MainY-y)*.001f;
            for (int i=0;i<bays.Length;i++)
            {
                int id=RidgeLayout.HomeNode(RidgeLayout.Candidate(seat,i));
                var pick=map.PickupAt(id,RidgeLayout.SlotCount/2);
                bays[i]=Local(pick.X,pick.Y-house.Depth);
            }

            // Keep the service strip and both flanks open at every possible
            // start. Stop short of the channel and both lips of the ascent.
            bool Inland(int x,int z)
            {
                int north=z+map.Station;
                // In the estuary the public land, gate and road masks above
                // already resolve the actual crossing and feeder shoulders.
                if (!map.Estuary && (sign*x<29000 ||
                    (north>RidgeMap.OldNorth-2000 && north<RidgeMap.ShelfEntry+2000)))
                    return false;
                foreach (var p in bays)
                {
                    float dx=(x-p.x*1000)/bayWidth, dz=(z-p.y*1000)/bayDepth;
                    if (dx*dx+dz*dz<1) return false;
                }
                return available(RidgeLayout.OriginX+x,map.MainY-z);
            }

            void Drift(Vector2 centre,Vector2 axis,Random draw,bool hedge)
            {
                float Range(float a,float b) => Mathf.Lerp(a,b,(float)draw.NextDouble());
                var side=new Vector2(-axis.y,axis.x);
                float bow=Range(-2.3f,2.3f), step=Range(3.1f,4.7f);
                int knots=draw.Next(3,6), high=draw.Next(1,knots-1);
                for (int k=0;k<knots;k++)
                {
                    float t=2f*k/(knots-1)-1;
                    float sweep=bow*(1-t*t)+Range(-.9f,.9f);
                    var heart=centre+axis*(t*(knots-1)*step*.5f)+side*sweep;
                    float wet=plan.Growth(heart.x,heart.y);
                    float radius=k==high ? Range(2.6f,3.4f) : Range(1.45f,2.62f);
                    float height=(k==high ? 1.72f : Range(.89f,1.36f))*(.82f+.41f*wet);
                    bool flower=draw.NextDouble()<.24f+.65f*wet;
                    float turn=Range(0,2*Mathf.PI);
                    int count=Mathf.CeilToInt(radius*radius*(hedge ? 1.95f : 2.45f));
                    for (int j=0;j<count;j++)
                    {
                        // Rounded clumps away from the road. A tighter
                        // shoulder and brighter outer shoots along its edge.
                        float angle=turn+2.399963f*j+Range(-.16f,.16f);
                        float r=Mathf.Sqrt((j+Range(.05f,.92f))/count);
                        float across=r*Mathf.Sin(angle);
                        var point=heart+radius*(axis*(r*Mathf.Cos(angle))+side*(across*(hedge ? .56f : 1)));
                        int x=Mathf.RoundToInt(point.x*1000), z=Mathf.RoundToInt(point.y*1000);
                        if (!Inland(x,z)) continue;
                        float strength=1-Smooth(.25f,1,r);
                        float tall=height*(.49f+.56f*strength)*Range(.82f,1.1f);
                        float spread=(1.16f+.88f*strength)*Range(.82f,1.13f);
                        string key=flower && across>.08f ? "NurseryBloom" :
                            wet>.58f && across<-.34f ? "StrandSedge" : "NurseryGreen";
                        if (map.Wilds)
                        {
                            plan.Sample(point.x,point.y,out byte crop,out float depth);
                            if (depth>DrilledDepth)
                            {
                                // The same group becomes a flush of the
                                // standing crop on crossing a drilled lot.
                                float age=Maturity(crop);
                                var p=plan.Plant(point,crop,age,0,0,Range(-.08f,.08f));
                                x=Mathf.RoundToInt(p.x*1000);
                                z=Mathf.RoundToInt(p.y*1000);
                                plan.Sample(p.x,p.y,out byte lot,out float planted);
                                if (lot!=crop || planted<RowMargin || !Inland(x,z)) continue;
                                bool grain=age>BarleyMaturity;
                                key=grain ? "FieldBarley" : "NurseryGreen";
                                tall=CropHeight(age)*(1.04f+.58f*strength)*Range(.86f,1.08f);
                                spread*=CropSpread(grain);
                            }
                        }
                        int grade=map.Grade(RidgeLayout.OriginX+x,map.MainY-z);
                        var root=new Vector3(x,grade-26,z)*.001f;
                        var size=new Vector3(spread,tall,spread*.88f);
                        if (map.Estuary)
                        {
                            GroundCover(map,leaves,key,root,RidgeLayout.OriginX+x,map.MainY-z,
                                draw.Next(360),size,strength);
                            continue;
                        }
                        if (meadow) size=MeadowCrown(key,size,strength);
                        leaves.AddStand(key,Matrix4x4.TRS(root,Quaternion.Euler(0,draw.Next(360),0),size));
                    }
                }
            }

            // Find the local bearing from the public mask, including at
            // road bends. Follow parcel cuts and planted rows farther out.
            const int pitch=14500;
            var scatter=new Random(unchecked(climate*2927+seat));
            for (int n=RidgeLayout.SouthY-map.Bottom+pitch/2;n<map.NorthEnd;n+=pitch)
            for (int r=map.NearEdge+pitch/2;r<map.Margin;r+=pitch)
            {
                var draw=new Random(scatter.Next());
                int x=sign*(r+draw.Next(-5500,5501)), z=n-map.Station+draw.Next(-5500,5501);
                if (!Inland(x,z)) continue;
                var p=new Vector2(x,z)*.001f;
                float shoulder=road(x,z);
                bool verge=shoulder<7.9f;
                float wet=plan.Growth(p.x,p.y);
                byte crop=0;
                float depth=0;
                float rim=map.Wilds ? plan.Sample(p.x,p.y,out crop,out depth) : float.PositiveInfinity;
                bool hedge=verge || !meadow && rim<3.2f;
                if (draw.NextDouble()>(hedge ? .93f : .28f+.74f*wet)) continue;
                float angle=Mathf.PI*(wet+(float)draw.NextDouble()*.62f);
                var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                if (hedge)
                {
                    float Edge(int u,int v) => verge ? road(u,v) : plan.Sample(u*.001f,v*.001f,out _,out _);
                    var tangent=new Vector2(Edge(x,z-500)-Edge(x,z+500),Edge(x+500,z)-Edge(x-500,z));
                    if (tangent.sqrMagnitude>.01f)
                    {
                        axis=tangent.normalized;
                        p+=new Vector2(axis.y,-axis.x)*(verge ? 5.8f-shoulder : .7f-rim);
                    }
                }
                else if (depth>DrilledDepth)
                    axis=(plan.Plant(p,crop,Maturity(crop),0,6,0)-p).normalized;
                Drift(p,axis,draw,hedge);
            }

            // Tuck broader groups behind civic paving and alongside the
            // public bays. The existing small sweeps lead into these.
            var border=new Random(unchecked(7723*climate+seat));
            foreach (var bay in bays)
                for (int flank=-1;flank<=1;flank+=2)
                    Drift(bay+new Vector2(flank*(house.HalfX*.001f+border.Next(12,16)),border.Next(-7,8)),
                        new Vector2(flank*.26f,1).normalized,border,false);
            for (int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(seat,i);
                int back=lot.Y>map.WorkyardEntrance(seat,i).Y ? -1 : 1;
                var centre=Local(lot.X,lot.Y);
                for (int flank=-1;flank<=1;flank+=2)
                    Drift(centre+new Vector2(flank*(lot.Width*.001f+6),back*3),
                        new Vector2(flank*.4f,-back).normalized,border,false);
                Drift(centre+new Vector2(border.Next(-5,6),back*(lot.Depth*.001f+5)),Vector2.right,border,true);
            }
            if (map.Estuary) Mantle(map,seat,leaves,plan,Inland,road,bays,bayWidth,bayDepth);
        }

        // The survey leaves a bare band around every working face. Retain
        // the worn approach, but allow small sheltered pockets at the two
        // ends and along the quiet side. Keep these on the same instanced
        // layer as the other low plants. Every candidate gets the same
        // treatment, before a starting draw or a stock report is known.
        private static void PlantMargins(RidgeMap map,ValleyMesh leaves)
        {
            void Border(int x,int y,int across,int depth,int away,int seed,bool court)
            {
                var draw=new Random(seed);
                float Range(float a,float b) => Mathf.Lerp(a,b,(float)draw.NextDouble());
                float h=court ? .43f : .25f;
                void Pocket(int cx,int cy,int outward,bool lengthwise)
                {
                    bool flower=court && draw.Next(3)!=0;
                    int count=draw.Next(5,court ? 14 : 9);
                    float span=Range(.55f,1.15f)*count*114;
                    float bend=Range(-230f,330f);
                    float lift=Range(.72f,1.23f);
                    for(int j=0;j<count;j++)
                    {
                        float t=(j==0) ? 0f : Range(-1f,1f);
                        float heart=1-t*t;
                        int along=Mathf.RoundToInt(span*t);
                        int drift=outward*Mathf.Max(140,draw.Next(170,540)+Mathf.RoundToInt(t*bend));
                        int px=cx+(lengthwise ? along : drift);
                        int py=cy+(lengthwise ? drift : along);
                        var root=RidgeField.World(px,py,map.Station);
                        root.y=(map.Grade(px,py)-18)*.001f;
                        // Taper the entire plant towards a bare edge. A
                        // full-width crown on a short stem flattens the
                        // outer leaves against the ground.
                        float tall=lift*h*(.58f+.48f*heart)*Range(.82f,1.20f);
                        float spread=tall*Range(.95f,1.19f);
                        var size=new Vector3(spread,tall,spread*.91f);
                        bool bloom=flower && heart>.45f && draw.Next(3)!=0;
                        leaves.AddStand(bloom ? "NurseryBloom" : "NurseryGreen",
                            Matrix4x4.TRS(root,Quaternion.Euler(0,draw.Next(360),0),size));
                    }
                }

                for(int end=-1;end<=1;end+=2)
                {
                    int side=x+end*across;
                    float edge=depth*Range(-.1f,.85f);
                    Pocket(side,y+away*Mathf.RoundToInt(edge),end,false);
                    if(court && draw.Next(3)!=0)
                        Pocket(side,y-away*Mathf.RoundToInt(depth*Range(.28f,.75f)),end,false);
                    if(draw.Next(4)==0) continue;
                    int corner=x+end*Mathf.RoundToInt(across*Range(.31f,.94f));
                    Pocket(corner,y+away*depth,away,true);
                }
            }
            for(int id=0;id<map.DrySites;id++)
            {
                var site=map.Site(id);
                if(site.Type!=0) continue;
                var ore=map.Scale.DryOre(site.Type);
                int load=map.PickupAt(id,RidgeLayout.SlotCount/2).Y;
                int seed=unchecked(map.Dress(site.Seat)*1223+id*937);
                Border(site.X,site.Y,ore.HalfX,ore.HalfY,site.Y>load ? 1:-1,seed,false);
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(bank,i);
                int entry=map.WorkyardEntrance(bank,i).Y;
                int seed=unchecked(map.Dress(bank)*293+bank*647+i*1213);
                Border(lot.X,lot.Y,lot.Width,lot.Depth,lot.Y>entry ? 1:-1,seed,true);
            }
        }

        // Carry the surrounding watershed behind the long survey. The
        // channel continues behind the spurs. Sink their skirts below water
        // so the ends of the old straight horizon strip cannot show through.
        public static ValleyMesh Headwaters(bool wilds = false)
        {
            const float edge = (RidgeMap.LongEnd + RidgeMap.MaxStation) * .001f;
            var high = new Landscape(new ValleyMesh(),23717,true);
            // Overlap the tapered end of the real gorge at the 400 m seam.
            // Moraine's grid, including jitter, reaches less than 1.4 radii.
            // Even the nearest skirt stays beyond the longest surveyed bank.
            high.Moraine(wilds ? new Site("West divide",-121, edge+108, 170, 72, 47, 0)
                               : new Site("West divide",-128, edge+131, 132, 86, 47, 0), ValleyFall.Water);
            high.Moraine(wilds ? new Site("River spur",108, edge+134, 202, 92, 58, 0)
                               : new Site("River spur",89, edge+169, 162, 110, 58, 0), ValleyFall.Water);
            high.Moraine(wilds ? new Site("Headwater saddle",-51, edge+181, 267, 124, 72, 0)
                               : new Site("Headwater saddle",-87, edge+238, 194, 132, 72, 0), ValleyFall.Water);
            return high.Rock;
        }

        public static IEnumerable<Outcrop> Outcrops(bool ridge = false)
        {
            for (int i = 0; i < Sites.Length; i++)
            {
                Site site = Sites[i];
                // Ridge housing occupies the former mounds and the approaches
                // need uninterrupted walkable ground. Keep the two flanking spurs.
                if (ridge && site.Name != "Drift" && site.Name != "Old scar") continue;
                if (ridge && site.Name == "Old scar")
                    site = new Site(site.Name, 53, 12, 4, 4, 2, 4);
                var grove = new Landscape(new ValleyMesh(), 7237 + i * 911);
                yield return grove.Ridge(site);
            }
        }

        // CW-W01 terraces and CU-W01 wooded embankments. Each pair gets
        // independent renderer bounds for both the main and reflected view.
        public static IEnumerable<Outcrop> Hinterland(bool districts, bool north, RidgeMap? shelf)
        {
            Outcrop Tile(int side,int column,int row,RidgeMap? profile)
            {
                var land=new Landscape(new ValleyMesh(),21743+side*701+row*31+column*537,true);
                return land.Foothills(side,column,row,districts,profile);
            }
            foreach (int side in new[] { -1, 1 })
            for (int column = 0; column < 3; column++)
            for (int row = -4; row < 4; row++)
            {
                // Select whole tiles including the outer blend and one
                // lattice cell for shared normals. No camera-dependent cut.
                const int step = TileDepth*GridPitch;
                const int shoulder = TerraceBlend+GridPitch;
                const int start = (RidgeMap.OldNorth-RidgeMap.MaxStation)/1000 - shoulder;
                if (row==-1 && column<2) continue;
                bool rear = row==-1;
                if (((row+1)*step > start || rear) != north) continue;
                if (shelf?.Coastal==true && row*step*1000>=shelf.MainY-shelf.ShelfTop) continue;
                yield return Tile(side,column,row,rear && shelf?.Flanks!=true && shelf?.Relief!=true ? null : shelf);
            }
            // A relief survey also owns the inner home tiles. Append them
            // to the reloadable batch without shifting the existing shelf
            // order. Older boards still build their original fixed geometry.
            if (north)
                foreach (int side in new[] { -1, 1 })
                for (int column=0;column<2;column++)
                    yield return Tile(side,column,-1,shelf?.Relief==true ? shelf : null);
        }

        // These grades feed the rendered floor and its picking collider.
        // At a full blend the rated height must survive bit for bit, even
        // when subtracting the natural height would discard low bits.
        internal static float BlendHeight(float natural, float target, float grade) =>
            grade <= 0 ? natural : grade >= 1 ? target :
            (float)(natural + ((double)target - natural) * grade);

        private static float Smooth(float lo, float hi, float value)
        {
            float t = Mathf.Clamp01((value - lo) / (hi - lo));
            return t * t * (3 - 2 * t);
        }

        private static float DistanceToSpan(float z) => Mathf.Min(Mathf.Abs(z), Mathf.Abs(z - 26));

        // Match the inset strips of paving in the material. The verge follows
        // the actual alignments, including the off-center staging and relay pads.
        private static float Verge(float x, float z)
        {
            float east = Mathf.Abs(x);
            float bend = Mathf.Max(0, east - 51);
            float road = DistanceToSpan(z - bend * bend * .0038f) - 4.85f;
            float bypass = Mathf.Max(Mathf.Abs(east - 18.5f) - 3.35f, Mathf.Abs(z - 13) - 13);
            float k = Mathf.Clamp01(.5f + (road - bypass) / 6);
            float merge = Mathf.Lerp(road, bypass, k) - 3 * k * (1 - k);
            float apron = new Vector2(.83f * (x + 25), z + 4).magnitude - 6.4f;
            float depot = new Vector2(x - 32, z + 7).magnitude - 6.5f;
            return Mathf.Min(merge, Mathf.Min(apron, depot));
        }

        private static float Meadow(float x, float z)
        {
            float sweep = Mathf.PerlinNoise(37 + .071f * x, 41 + .069f * z);
            float broad = Mathf.PerlinNoise(54 + .052f * x + sweep * .28f, 18 + .13f * z + sweep);
            float fine = Mathf.PerlinNoise(127 + .35f * x, 83 + .43f * z);
            return Smooth(.28f, .677f, broad * .86f + fine * .14f);
        }

        private static Color32 ApronTint(float x, float z)
        {
            float edge = Verge(x, z);
            float moisture = Meadow(x, z);
            // Lichen and fines collect in slivers between the pavement and
            // exposed granite. This mask modulates the scan in linear space.
            var dry = new Color(.97f, .858f, .77f, 0);
            var moss = new Color(.35f, .673f, .562f, 0);
            var wet = new Color(.47f, .555f, .592f, 0);
            Color soil = Color.Lerp(dry, moss, moisture);
            soil = Color.Lerp(soil, wet, 1 - Smooth(.3f, 4.1f, Mathf.Abs(x) - Bank));
            float occlusion = .71f + .29f * Smooth(-.18f, 1.52f, Mathf.Abs(edge));
            occlusion *= 1 - .21f * moisture * Smooth(.11f, .93f, edge);
            for (int i = 0; i < Sites.Length; i++)
            {
                Site s = Sites[i];
                if (s.Height > 9) continue;
                float dx = (x - s.X) / s.Width, dz = (z - s.Z) / s.Depth;
                occlusion *= .63f + .37f * Smooth(.28f, 1.58f, dx * dx + dz * dz);
            }
            Color tint = Color.Lerp(new Color(1, 1, 1, 0), soil, Smooth(-.41f, .57f, edge)) * occlusion;
            float fade = Mathf.Min(WestEdge - Mathf.Abs(x), Mathf.Min(z - SouthEdge, NorthEdge - z));
            return Color.Lerp(new Color(1, 1, 1, 0), tint, Smooth(0, 9, fade));
        }

        // Continue the folded watershed past the last 2 m survey tile. The
        // fringe is drawn only by Approaches. It has no colliders, orders,
        // interactive foliage or shadows. Leave the estuary open between the headlands.
        // The home coast returns across two grids. Sample the divide at
        // its own pitch even on the finer tile so both share one watertight
        // cross section. Undercut only beyond the surveyed end of the beach.
        private static float TidalReturn(RidgeMap map, float x, float z)
        {
            float end=(map.MainY-map.Bottom)*.001f;
            float fold=Mathf.PerlinNoise(30+x*.036f,61+x*.005f);
            float head=Mathf.PerlinNoise(93+x*.012f,38+x*.009f);
            float ledge=Mathf.Abs(2*fold-1);
            float bed=Mathf.Lerp(end-14,end-39,Mathf.Clamp01(1.07f*head+.23f*(fold-.5f)));
            float Profile(float p)
            {
                float rise=Smooth(-96,bed,p);
                float cut=Smooth(bed-8-11*fold,Mathf.Min(end-3,bed+10+6*head),p);
                float foot=(3+11*head+9*ledge)*rise;
                return Mathf.Lerp(foot,ValleyFall.Water-19,cut);
            }
            float start=8*Mathf.Floor(z*.125f);
            return Mathf.Lerp(Profile(start),Profile(start+8),(z-start)*.125f);
        }

        internal const float DivideReach = 4*TileDepth*GridPitch;
        private static ValleyMesh Divide(float north, RidgeMap? survey, bool reflected,
            ValleyMesh? forest, List<Rect>? skylineSites)
        {
            const float flank = EstuaryFlank/1000f, reach = DivideReach;
            bool tidal = north < Extent;
            float far = tidal ? north + RidgeCoast.Reach/1000f + EstuaryFade : reach;
            var mesh = new ValleyMesh { SmoothSharedVertices = true };

            // Denser on the seams, widely spaced once the folds reach the haze.
            void Beyond(List<float> marks, float edge)
            {
                float span = 6;
                while (edge < Extent)
                {
                    edge = Mathf.Min(Extent,edge+span);
                    marks.Add(edge);
                    // Resolve the profile of the first two ridges seen
                    // against open sky. Widen the strips beyond them.
                    // The near return is shared down to the last sample.
                    // Beyond it, ripple filtering hides the difference.
                    float rate=reflected && edge>505 ? 1.119f : edge<1300 ? 1.024f : 1.082f;
                    span = Mathf.Min(span*rate,280);
                }
            }
            var radii = new List<float> { 0, Bank*.37f, Bank*.72f };
            for (float r=Bank; r<=flank; r+=8) radii.Add(r);
            Beyond(radii,flank);
            var lines = new List<float>();
            Beyond(lines,reach);
            lines.Reverse();
            for (int j=0; j<lines.Count; j++) lines[j] = -lines[j];
            for (float z=-reach; z<Mathf.Min(north,reach); z+=8) lines.Add(z);
            lines.Add(Mathf.Min(north,reach));
            if (tidal)
            {
                // Follow the public flanks beyond both ends of the shelf.
                // The sea and its soundings still own the whole reach.
                for (float z=north+8; z<far; z+=8) lines.Add(z);
                lines.Add(far);
            }
            Beyond(lines,far);

            // The same erosion channels cross both halves. At the far ends
            // the water continues under alternating spurs and a high saddle.
            // Keep those spurs outside the upper and lower terrain seams.
            int Point(float x,float z)
            {
                float r = Mathf.Abs(x);
                float throat = Mathf.Max(-z-reach, z-far);
                float gap = Mathf.Max(r-flank,throat);
                float fold = Mathf.PerlinNoise(34+x*.0039f,71+z*.0037f);
                float along = .83f*x+.54f*z + 77*(fold-.5f);
                float seam = .83f*z-.54f*x;
                float ridge = Mathf.Abs(.91f-2*Mathf.PerlinNoise(57+.0056f*along,16+.0032f*seam));
                float detail = Mathf.PerlinNoise(49+.017f*along,127+.009f*seam);
                // Blunt the knife edge of the divide where the two
                // weathered slopes meet. Vary the outcrop in the direction
                // of the strike, carrying it continuously over tile edges.
                float crown = Mathf.Sqrt(ridge*ridge+.0144f)-.12f;
                float shelf = Mathf.PerlinNoise(29+along*.014f,83+seam*.0067f);
                float shoulder = Mathf.Lerp(.39f,.93f,(1-crown)*(1-crown));
                shoulder *= .79f+.41f*shelf;
                float rise = (1-Mathf.Exp(-gap*.0027f))*198f;
                float bed = Smooth(.22f,.71f,fold)*.67f + .33f*detail;
                float h = Mathf.Min(gap*.31f,rise*(shoulder+.28f*(detail-.44f))*(.30f+.82f*bed));
                h *= Smooth(0,27,gap);
                if (tidal && z>=north-24)
                {
                    // Continue the public grade at the rim. Keep a dry
                    // overlap all the way to the sea mesh's first row.
                    float sea = z-north;
                    float flat = Smooth(-24,0,sea);
                    float grade = Mathf.Lerp(RidgeMap.ShelfRise*.001f,RidgeCoast.BankHeight*.001f,
                        Mathf.Clamp01(sea/(RidgeCoast.Slope*.001f)));
                    float skirt = 1-Smooth(0,76,r-flank);
                    h = Mathf.Lerp(h,grade,flat*skirt);

                    // Set the coastline back in broad, offset coves. The
                    // soundings run out at the edge of the offshore sheet,
                    // but open water continues between the distant ridges.
                    float wave = Mathf.PerlinNoise(31+Mathf.Sign(x)*19,21+sea*.0067f);
                    float inlet = 42+114*wave+66*(bed-.5f);
                    float mouth = Smooth(58,233,sea);
                    float bay = flank + mouth*(EstuaryFade+inlet+sea*.16f);
                    bay += mouth*(.4f+Smooth(150,450,sea))*(88*(shelf-.5f)+32*(detail-.5f));
                    float headland = Smooth(-24,46,r-bay);
                    float drowned = ValleyFall.Water-19;
                    h = Mathf.Lerp(h,Mathf.Lerp(drowned,h,headland),Smooth(72,163,sea));
                }
                else if (throat>=0)
                {
                    float mouth = 1-Smooth(24,232,throat);
                    float bend = 5.5f*Smooth(0,38,throat)*Mathf.Sin(throat*.069f+.003f*z);
                    float bank = 1-Mathf.Clamp01(r/Bank);
                    if (bank>0 && throat<18)
                    {
                        // Start with the nearly vertical lip of the old bank.
                        float narrow = Mathf.Sign(x)*Bank*Mathf.Pow(r/Bank,.065f);
                        x = Mathf.Lerp(narrow,x,Smooth(0,18,throat));
                    }
                    x += bend*bank*mouth;
                    float bowl = Smooth(0,1,bank)*mouth;
                    h *= 1-mouth*(1-Smooth(5,71,r));
                    h -= 17*bowl;
                }
                if (survey?.Flanks==true && r>=flank)
                {
                    // The tidal bed continues beneath an irregular far bank.
                    // All inhabited silhouettes remain behind the public line.
                    float end=(survey.MainY-survey.Bottom)*.001f;
                    float begin=WardBank(survey);
                    float intoSea=Smooth(end-56,end-7,z)*(1-Smooth(far-25,far+55,z));
                    float publicEdge=survey.Margin*.001f;
                    float headland=Smooth(73,182,Mathf.Abs(z));
                    float vein=Mathf.PerlinNoise(41+Mathf.Sign(x)*9+z*.0093f,11+z*.003f);
                    float estuary=Smooth(north-39,north+100,z);
                    float shore=publicEdge+14+19*fold+7*detail+
                        (45+33*estuary)*headland*vein+11*(shelf-.5f);
                    float cut=Smooth(shore-17,shore+18+24*fold,r);
                    float lee=(.5f+headland)*Smooth(0,39,r-publicEdge);
                    float rock=13*ridge+7*(shelf-.5f)+8*(detail-.4f);
                    float cliff=Mathf.Lerp(ValleyFall.Water-16,
                        Mathf.Max(h,1.5f)+rock*lee,cut);
                    h=Mathf.Lerp(h,cliff,intoSea*(1-Smooth(shore+25,shore+98,r)));
                    // The discovered service ward has a fixed public sill,
                    // identical with or without an active observer.
                    float terrace=Smooth(begin-19,begin-3,r)*(1-Smooth(begin+32,begin+57,r))
                        *(1-Smooth(72,119,Mathf.Abs(z)));
                    h=Mathf.Lerp(h,RidgeLayout.Level(begin),terrace);
                }
                // A cirque opens between the coastal settlements. Two
                // eroded spurs come down on either side of the aqueduct.
                // Let the back range catch the light above the river haze.
                float valley = 1-Smooth(83,229,Mathf.Abs(z-30+.12f*(r-540)));
                float pass = Smooth(438,509,r)*(1-Smooth(670,822,r))*valley;
                float outcrop = Mathf.PerlinNoise(13+along*.025f,84+seam*.012f);
                h = Mathf.Lerp(h,Mathf.Min(h,7+16*detail+20*crown+9*shelf),pass);
                float spur=Smooth(68,201,gap)*(1-Smooth(250,480,gap));
                h+=spur*(1-pass)*(.4f+1.22f*crown)*((outcrop-.52f)*22+11*(shelf-.26f));
                float snow=Smooth(430,1200,gap);
                float backbone=Mathf.Abs(2*Mathf.PerlinNoise(121+along*.00193f,82+seam*.00091f)-1);
                float dome=Mathf.PerlinNoise(67+.001f*x,49+.00142f*z);
                // Fold the outer crest along the same strike as the lower
                // outcrops. A chain of narrow secondary ridges cuts the
                // shoulders, then fades beyond the last resolved samples.
                float highPass=Smooth(378,860,gap)*(1-Smooth(1430,2370,gap));
                float tooth=Mathf.Abs(2*detail-1);
                float gully=1-Smooth(.014f,.37f,Mathf.Abs(.97f-2*shelf-.14f*ridge));
                float ridgecap=(.25f+.96f*dome)*(104+415*backbone+142*crown);
                h+=snow*(27+ridgecap);
                h+=highPass*(.24f+Mathf.Min(1.25f,ridgecap*.003f))*
                    (73*(tooth-.24f)+38*(outcrop-.46f)-57*gully*(1-.61f*tooth));
                float erosion=Smooth(8,87,h)*Smooth(56,304,gap);
                h+=erosion*(17*(outcrop-.5f)+8*(detail-.5f));
                if (survey?.Flanks==true && r>=flank && r<flank+60 && z>=-96 && z<0)
                {
                    float end=(survey.MainY-survey.Bottom)*.001f;
                    float join=(1-Smooth(flank+7,flank+60,r))*(1-Smooth(end-2,end+12,z));
                    h=Mathf.Lerp(h,TidalReturn(survey,x,z),join*Smooth(-96,-77,z));
                    if (r==flank) h=TidalReturn(survey,x,z);
                }
                // One public terrace follows the power line on both banks.
                // It crosses the backs of all possible wards whether anyone
                // occupies them or not. Bind to the land, never to a camera.
                float reserve=survey?.Flanks==true ? r-ServiceRoad(survey,z) : 1024;
                float cutting=0;
                if (survey!=null && z>-241 && z<680 && Mathf.Abs(reserve)<118)
                {
                    cutting=ServiceReach(z);
                    float grade=ServiceGrade(survey,z);
                    float approach=1-Smooth(12,35,Mathf.Abs(reserve));
                    float drift=7*(shelf-.4f)+4*(detail-.5f);
                    float farm=(1-Smooth(48,118,Mathf.Abs(reserve)))*cutting;
                    farm*=Smooth(survey.Margin*.001f+58,survey.Margin*.001f+98,r);
                    h=Mathf.Lerp(h,grade+drift,farm*.64f);
                    h=Mathf.Lerp(h,grade,approach*cutting);
                }
                Color wood = Color.Lerp(new Color(.12f,.24f,.16f,0),new Color(.37f,.44f,.25f,0),detail);
                Color shale = Color.Lerp(new Color(.23f,.28f,.31f,0),new Color(.50f,.48f,.44f,0),fold);
                Color tint = Color.Lerp(wood,shale,Smooth(28,112,h+ridge*19));
                tint = Color.Lerp(new Color(.5f,.5f,.5f,0),tint,Smooth(0,38,gap));
                // The same swales carry a dark woodland mask out to
                // the first bare ridges. The main pass adds crowns on dry
                // ground. Reflections keep only the shared woodland mask.
                float woods=Smooth(.32f,.63f,.73f*shelf+.41f*detail-.13f*crown);
                woods*=Smooth(2,10,h)*(1-Smooth(84,168,h))*Smooth(26,81,gap);
                float turnoff=Mathf.Abs(reserve);
                woods*=1-.67f*cutting*(1-Smooth(40,105,turnoff));
                if (survey?.Flanks==true && r<WardBank(survey)+63)
                    woods*=Smooth(57,106,Mathf.Abs(z));
                woods*=Smooth(11,20,turnoff);
                tint=Color.Lerp(tint,new Color(.063f,.122f,.074f,0),.84f*woods);
                if (forest!=null && survey?.Flanks==true && woods>.12f && h>1.6f &&
                    (r>survey.Margin*.001f+14 || throat>22) && r<1450 && Mathf.Abs(z)<1500)
                {
                    float back=Mathf.Max(r-survey.Margin*.001f,throat);
                    float cover=woods*(1-Smooth(610,1070,back));
                    if (cover>.12f)
                        Timber(forest,x,h,z,cover,back,skylineSites);
                }
                return mesh.Add(new Vector3(x,h,z),Vector3.up,tint,
                    new Vector4(woods,detail,reserve,reflected ? -5 : -4));
            }

            // Share one row of indices between adjacent strips. Skip the
            // whole playable rectangle including its two unmodified banks.
            var channel = new int[lines.Count];
            foreach (int side in new[]{-1,1})
            {
                int[] prior = new int[radii.Count], row = new int[radii.Count];
                for (int j=0; j<lines.Count; j++)
                {
                    float z = lines[j];
                    for (int i=0; i<radii.Count; i++)
                    {
                        float x = radii[i];
                        if (x<flank && z> -reach && z<far) continue;
                        row[i] = i==0 && side>0 ? channel[j] : Point(x*side,z);
                        if (i==0) channel[j] = row[i];
                        if (i==0 || j==0 || x<=flank && z> -reach && lines[j-1]<far) continue;
                        if (side>0) mesh.Face(prior[i-1],row[i-1],row[i],prior[i]);
                        else mesh.Face(prior[i-1],prior[i],row[i],row[i-1]);
                    }
                    (prior,row) = (row,prior);
                }
            }
            return mesh;
        }

        // The original off-board ward keeps its own terrace beyond the new
        // sound. The intervening water cannot drive roads through the map.
        // The distribution lines and trees use separate public
        // batches, so they cast no additional local or reflected shadows.
        private static float ServiceReach(float z) =>
            Smooth(-206,-119,z)*(1-Smooth(460,650,z));
        private static float ServiceRoad(RidgeMap map,float z)
        {
            // One arc skirts the ward, a second climbs into the orchards.
            float bend=Smooth(38,188,z)+.89f*Smooth(137,267,z);
            return WardBank(map)+32+56*bend+29*Smooth(31,153,-z)+
                (14*Mathf.Sin(z*.023f)+8*Mathf.Sin(z*.051f))*Smooth(54,134,Mathf.Abs(z));
        }
        private static float ServiceGrade(RidgeMap map,float z) =>
            RidgeLayout.Level(WardBank(map))+16*Smooth(38,170,z)+
                20*Smooth(176,372,z)+11*Smooth(43,188,-z);

        internal static ValleyMesh UtilityLines(RidgeMap map,int side)
        {
            // Span lengths and sag are site dependent. Bake the two feeders,
            // ties and field fences as one small static batch per bank.
            var land=new ValleyMesh();
            const uint pole=0x384142, brace=0x787a6b, cable=0x20211d, ceramic=0x879d98;
            Vector3 Post(float z,float curb) =>
                new Vector3(side*(ServiceRoad(map,z)+curb),ServiceGrade(map,z),z);
            Vector3 up=Vector3.up, across=side*Vector3.right;
            Vector3 previous=default;
            for (int i=0;i<=15;i++)
            {
                float z=-117+36*i;
                Vector3 root=Post(z,6.5f);
                Vector3 top=root+10.6f*up;
                land.Pipe(root-3*up,top+.32f*up,.155f,pole,5);
                land.Beam(top-1.94f*across,top+1.94f*across,.19f,.22f,brace);
                foreach (int bank in new[]{-1,1})
                {
                    Vector3 arm=across*(bank*1.64f), seat=top+arm;
                    land.Beam(seat,top-1.26f*up,.104f,.107f,pole);
                    land.Pipe(seat,seat+.42f*up,.152f,ceramic,5);
                    if (i>0) land.Cable(previous+arm+.42f*up,seat+.42f*up,
                        1.64f+.2f*bank,.047f,cable,5);
                }
                previous=top;
            }
            for (int plot=0;plot<4;plot++)
            {
                for(int i=0;i<=10;i++)
                {
                    var p=Post(51+78*plot+i*5.3f,-5.4f);
                    land.Beam(p-1.76f*up,p+1.37f*up,.16f,.16f,brace);
                    if(i>0)
                    {
                        land.Beam(previous+.96f*up,p+.96f*up,.15f,.165f,pole);
                        land.Beam(previous+.52f*up,p+.52f*up,.11f,.12f,brace);
                    }
                    previous=p;
                }
            }
            return land;
        }
        private static void Timber(ValleyMesh forest,float x,float h,float z,float shade,
            float back,List<Rect>? skylineSites)
        {
            // .647 of the maximum stand height plus wind and scatter.
            const float margin=15;
            if (skylineSites!=null)
                foreach (var lot in skylineSites)
                    if (x>lot.xMin-margin && x<lot.xMax+margin &&
                        z>lot.yMin-margin && z<lot.yMax+margin) return;
            // Stable per lattice point. The silhouette is shared by both
            // tall and compressed stands without a camera-facing quad.
            int seed=unchecked(Mathf.RoundToInt(x*71)*8191 ^ Mathf.RoundToInt(z*73)*16777619);
            uint k=unchecked((uint)seed);
            float Draw()
            {
                k=unchecked(k*1664525u+1013904223u);
                return (k>>8)*(1/16777216f);
            }
            if (Draw()>.21f+.7f*shade) return;
            // The same dry, shaded sites produce single trees in the
            // foreground and one instanced eleven-tree group uphill. The
            // group itself uses the catalogue's three projected tiers.
            if (Draw()<Smooth(63,146,back))
            {
                float leader=7.4f+6.9f*shade+Draw()*4.2f;
                var root=new Vector3(x+2*Draw()-1,h-.05f*leader,z+2*Draw()-1);
                forest.AddStand("UplandCopse",Matrix4x4.TRS(root,
                    Quaternion.Euler(0,360*Draw(),0),Vector3.one*leader));
                return;
            }
            float size=4.9f+8.2f*shade+Draw()*3.6f;
            int count=1+(int)(3.4f*shade*Draw());
            for(int i=0;i<count;i++)
            {
                var p=new Vector3(x-1.6f+3.2f*Draw(),h-1.4f,z-1.3f+2.6f*Draw());
                float height=size*(.58f+.5f*Draw());
                forest.AddStand(Draw()<.17f ? "LarchWide" : "FirWide",
                    Matrix4x4.TRS(p,Quaternion.Euler(0,360*Draw(),0),Vector3.one*height));
            }
        }

        internal static float WardBank(RidgeMap map) => map.Margin*.001f + (map.Flanks ? 48 : 0);
        // The distant service ward across the sound has a fixed terrace.
        // On inland relief maps the gate instead meets the actual home edge.
        internal static float WardHeight(RidgeMap map,int bank,int y) =>
            map.Relief && !map.Flanks ? map.Grade(RidgeLayout.OriginX+(bank==0 ? -map.LandMargin : map.LandMargin),y)*.001f :
            RidgeLayout.Level(map.LandMargin*.001f);

        public static ValleyMesh Aprons(bool ridge = false, float north = Extent, RidgeMap? survey = null,
            bool reflected = false, ValleyMesh? forest = null, List<Rect>? skylineSites = null)
        {
            if (ridge) return Divide(north,survey,reflected,forest,skylineSites);
            var ground = new ValleyMesh();
            foreach (int side in new[] { -1, 1 })
            {
                int stride = NorthEdge - SouthEdge + 1;
                for (int x = (int)Bank; x <= WestEdge; x++)
                {
                    for (int z = SouthEdge; z <= NorthEdge; z++)
                    {
                        int p = ground.Add(new Vector3(side * x, 0, z), Vector3.up, ApronTint(side * x, z));
                        if (x == (int)Bank || z == SouthEdge) continue;
                        int a = p - stride - 1;
                        if (side > 0) ground.Face(a, a + 1, p, p - 1);
                        else ground.Face(a, p - 1, p, a + 1);
                    }
                }
                Plane(ground, side * WestEdge, side * Extent, -Extent, Extent, 0);
                Plane(ground, side * Bank, side * WestEdge, -Extent, SouthEdge, 0);
                Plane(ground, side * Bank, side * WestEdge, NorthEdge, Extent, 0);
            }
            return ground;
        }

        private static void Plane(ValleyMesh mesh, float a, float b, float z0, float z1, float y)
        {
            float left = Mathf.Min(a, b), right = Mathf.Max(a, b);
            mesh.Quad(new Vector3(left, y, z0), new Vector3(left, y, z1),
                      new Vector3(right, y, z1), new Vector3(right, y, z0), 0xffffff);
        }

        // The two upper bridge shoes are immovable. Cut the channel *below*
        // them. A wide sloping point bar gives way to a short, steep cut bank
        // on the opposite side. The centre and width vary independently, with
        // only the outside of the turn constrained by the twenty-metre slot.
        // Cover every station, including the last odd-metre shelf row.
        // Leave the north intake's platform upstream of the lower landing.
        private const float IntakeEnd=(RidgeMap.OldNorth+RidgeMap.MaxStation)*.001f+7;
        private const float UpperStart=(RidgeMap.ShelfEntry-RidgeMap.MaxStation)*.001f-1;
        private const float UpperEnd=(RidgeMap.LongEnd+RidgeMap.MaxStation)*.001f+1;
        internal static float UpperBend(float z) =>
            Smooth(IntakeEnd,UpperStart,z) * (1-Smooth(UpperEnd,394,z));

        private static float Terrace(int side,float z,out float reach)
        {
            float phase=.082f*z+.61f*Mathf.Sin(.046f*z+.94f)+.24f*Mathf.Sin(.147f*z);
            float course=5.23f*Mathf.Sin(phase)+.34f*Mathf.Cos(.212f*z);
            float cut=.51f+.14f*Mathf.Sin(.28f*z)+.08f*Mathf.Cos(.71f*z);
            float half=Mathf.Min(Bank-cut-Mathf.Abs(course),
                5.74f+1.08f*Mathf.Sin(phase*1.68f-.42f)+.49f*Mathf.Cos(.267f*z));
            float spread=Bank-half-side*course;
            // Break the bedrock back from the silty toe. Shore and the actual
            // water-intersection ring both consume the remaining horizontal run.
            float ledge=spread*(.47f+.10f*Mathf.Sin(.321f*z+side)+.06f*Mathf.Cos(.77f*z));
            reach=(spread-ledge)/WetRun;
            return ledge;
        }

        internal const float WetRun=1.21f;

        // CU-W01: rock spits and sheltered pools between the two approaches.
        // The bridges retain their original cross sections. Widen only into
        // the 5 m setback in town. Outside town let the entire channel move.
        // Taper each bank linearly so neighbouring terrain cells never fold.
        public static float RiverX(float x, float z, bool free = false)
        {
            float d = Mathf.Abs(z), r = Mathf.Abs(x);
            if (r >= 65 || d <= 10 || d >= 400) return x;
            float side = Mathf.Clamp(x / Bank, -1, 1);
            float weight=free ? UpperBend(z) : 0;
            float shelf=x;
            if (weight>0)
            {
                float ledge=Terrace(x<0 ? -1 : 1,z,out _);
                shelf-=side*ledge*Mathf.Clamp01((65-r)/(65-Bank));
                if (weight==1) return shelf;
            }
            float far = Smooth(76, 116, d);
            float inlet = Smooth(10, 26, z > 0 ? z - 26 : -z);
            float bay = .5f + .5f * Mathf.Sin(.131f * z + .78f * Mathf.Sin(.058f * z));
            float cove = inlet * (1 - far) * Mathf.Clamp01((15 - r) / 5);
            float valley = far * (1 - Smooth(326, 400, d)) * Mathf.Clamp01((65 - r) / 55);
            float bend = 13 * Mathf.Sin(.041f * z + .54f) + 4 * Mathf.Sin(.089f * z - .38f);
            // CW-W01. The viaduct crosses a broad pool. Ease back just the
            // eastern fold, sharing the exact contour with the bed and water.
            // On 10..65, the far term has slope >= 1-(17+8+12)/55.
            // Its near counterpart is >= 1-(1.34+1.15+1.08)/5.
            float pool = 12 * Smooth(90, 117, z) * (1 - Smooth(122, 152, z)) * Mathf.Max(0, side);
            float edge = x + cove * (1.34f * Mathf.Sin(.091f * z) + side * (1.15f + 1.08f * bay))
                     + valley * (bend + side * (3.2f + 4.8f * bay) + pool);
            return Mathf.Lerp(edge,shelf,weight);
        }

        // One shared join for the current, its bed and both abutments. The
        // surveyed shelf mouth is straight even when the old reach meanders.
        internal const float CoastTaper = RidgeMap.RiverTaper;
        internal static float CoastX(float x,float z,float mouth,bool free=false) =>
            z<=mouth-CoastTaper ? RiverX(x,z,free) : Mathf.Lerp(RiverX(x,z,free),x,Smooth(mouth-CoastTaper,mouth,z));

        // A single lower edge joins the ravine, the exposed wall, the
        // submerged bed and the outer (covered) edge of the water mesh.
        internal static float RiverToe(int side,float z,float mouth,bool free,RidgeMap? survey)
        {
            var edge=survey?.RiverAt(side,z) ?? default;
            if(edge.Blend==1) return edge.Toe;
            return Mathf.Lerp(CoastX(side*Bank,z,mouth,free),edge.Toe,edge.Blend);
        }

        public static ValleyMesh Cliffs(ValleyMesh foliage, bool ridge = false, bool districts = true,
            Outcrop? bankPines = null, Outcrop? innerPines = null, RidgeMap? survey = null)
        {
            var land = new Landscape(foliage, 731, ridge);
            land.Channel(-1, ridge, ridge && districts, bankPines, innerPines, survey);
            land.Channel(1, ridge, ridge && districts, bankPines, innerPines, survey);
            land.Scree(ridge);
            return land.Rock;
        }

        public static float Shore(int side, float z, bool free=false) =>
            RiverX(side * Bank, z,free) - side * WetRun * Landscape.Reach(z, side, true,free);

        // RidgeEast.Embankment: thirteen .2925 m treads at Edge(56),
        // z ±1.985 m. The last tread finishes at .38 - 13*.17 = -1.83.
        internal const float IntakeZ = -56, IntakeHalfWidth = 2.05f, IntakeBed = -2.03f;
        internal static readonly float IntakeHead = RiverX(Bank, IntakeZ) - 1.36f;

        // The riverbank follows the bent stem at each site. Reuse the folded
        // conifer spray for both the outer forks and the hanging inner growth.
        private static void PineSpray(ValleyMesh leaves, Vector3 start, Vector3 reach, Vector3 wing,
                                      float drop, float bias, uint heart, uint tip, bool forks)
        {
            Vector3 Up(float y) => new Vector3(0, y, 0);
            Vector3 tilt = Up(wing.magnitude * (.31f + 2 * bias));
            RidgeGrove.Spray(leaves,start,reach,wing + tilt,drop,heart,tip,.37f,2);
            if (!forks) return;
            for (int s = -1; s <= 1; s += 2)
            {
                // Join the actual middle vertex of the folded spray.
                Vector3 knot = start + reach * .5f - Up(drop * .25f);
                Vector3 twig = reach * (.44f - s * bias) + wing * (s * .87f);
                Vector3 cross = Vector3.Cross(twig,Vector3.up) * .37f + tilt * (.58f * s);
                RidgeGrove.Spray(leaves,knot,twig,cross,drop * (.52f - s * bias),heart,tip,.31f,2);
            }
        }

        private sealed partial class Landscape
        {
            public readonly ValleyMesh Rock;
            private readonly ValleyMesh leaves;
            private readonly Random random;
            private readonly bool grove;
            private readonly Vector3[] baseRing = new Vector3[9];
            private readonly Vector3[] fractured = new Vector3[9];
            private readonly Vector3[] shoulder = new Vector3[9];
            private readonly Vector3[] crown = new Vector3[9];
            private readonly Vector3[] ledge = new Vector3[9];
            private readonly Vector3[] joint = new Vector3[9];
            private readonly Vector3[] overhang = new Vector3[9];
            private readonly float[] opening = new float[9];
            private readonly int[] rimA = new int[9], rimB = new int[9];

            public Landscape(ValleyMesh foliage, int seed, bool grove = false, ValleyMesh? stone = null)
            {
                Rock = stone ?? new ValleyMesh();
                leaves = foliage;
                random = new Random(seed);
                this.grove = grove;
            }

            private float Unit() => (float)random.NextDouble();
            private float Range(float a, float b) => a + Unit() * (b - a);
            private static Vector3 Up(float y) => new Vector3(0, y, 0);
            private static Vector3 Radial(float angle) => ValleyMesh.Radial(angle);
            private static uint Granite(int key) => (key % 6) switch
            {
                0 => 0xc3bbaaU, 1 => 0xaea99dU, 2 => 0x998e80U, 3 => 0x89939aU,
                4 => 0xbcb3a6U, _ => 0xabb0b1U
            };

            private static float Spur(float z, int side)
            {
                float crest = side < 0 ? 15.2f : 10.4f;
                float knuckle = 1 - Smooth(.3f, 6.7f, Mathf.Abs(z - crest));
                float south = 1 - Smooth(1, 8.6f, Mathf.Abs(z + (side < 0 ? 16.4f : 11.7f)));
                float north = 1 - Smooth(1, 10, Mathf.Abs(z - (side < 0 ? 36.3f : 42.1f)));
                return Mathf.Max(knuckle, Mathf.Max(south, north));
            }

            // The banks between landings meet the same bars in the scanned
            // water texture and in the less densely sampled outer current.
            private static float LowerBend(float z) =>
                Smooth(.9f,8.3f,Mathf.Abs(z-50.6f))-Smooth(.6f,7.6f,Mathf.Abs(z+31.8f));

            public static float Reach(float z, int side, bool ridge, bool free=false)
            {
                float weight=free ? UpperBend(z) : 0;
                float apron=0;
                if (weight>0)
                {
                    Terrace(side,z,out apron);
                    if (weight==1) return apron;
                }
                float bend = Mathf.PerlinNoise(28 + side * 7.4f, 24 + z * .118f);
                float tooth = Mathf.PerlinNoise(16 + side * 2.36f, 38 + z * .516f);
                float open = Smooth(5.42f, 8.22f, DistanceToSpan(z));
                float local = open * (1.13f + 1.65f * bend + tooth + 1.52f * Spur(z, side));
                if (!ridge) return local;
                float swing = 1.62f * Mathf.Sin(z * .066f + .62f * Mathf.Sin(z * .119f))
                            + 1.09f * Mathf.Sin(z * .176f);
                float notch = 1.2f * Mathf.Cos(z * .158f + .85f * side);
                float headland = Mathf.Clamp(local * .68f + 1.39f + side * swing + notch, .84f, 6.04f);
                float reach=Mathf.Lerp(local, headland, Smooth(8, 24, Mathf.Abs(z - 13)) * open)
                       * (1 - Smooth(374, 400, Mathf.Abs(z)));
                // Turn below the intake and above the second bridge, between
                // the fixed waterfront fittings. Leave both dry lips alone.
                float offset=side*LowerBend(z);
                if (offset!=0)
                {
                    float run=side*RiverX(side*Bank,z);
                    float radius=offset>0 ? 2.04f+.41f*tooth : 9.14f+.42f*bend;
                    reach=Mathf.Lerp(reach,Mathf.Max(.85f,(run-radius)/WetRun),Mathf.Abs(offset));
                }
                return Mathf.Lerp(reach,apron,weight);
            }

            private static float Lip(float z, int side) =>
                .07f + .47f * Spur(z, side) + .26f * Mathf.PerlinNoise(76 + z * .29f, side + 13.7f);

            private static Color LinearTint(uint paint)
            {
                Color rgb = new Color32((byte)(paint >> 16), (byte)(paint >> 8), (byte)paint, 0);
                return rgb.linear;
            }

            // The material supplies the actual wet response. Iron and algae
            // stain the splash zone. Moss takes hold on sheltered shelves.
            // Use world coordinates so adjacent fragments share the pattern.
            private static Color Weather(Vector3 p, Vector3 normal, Color stone, float light)
            {
                float seep = Mathf.PerlinNoise(37 + .61f * p.x + .26f * p.y, 55 + .72f * p.z - .27f * p.y);
                float above = p.y - ValleyFall.Water;
                if (above < 1.72f)
                {
                    float line = .29f + .96f * seep;
                    float iron = 1 - Smooth(line - .32f, line + .44f, above);
                    stone = Color.Lerp(stone, new Color(.258f, .194f, .118f, 0), iron * .56f);
                }
                float moss = Smooth(.37f, .75f, seep + .16f * normal.y) * Smooth(.48f, 1.52f, above);
                Color lichen = new Color(.26f, .316f, .109f, 0);
                return Color.Lerp(stone, lichen, moss * (.34f + .57f * Mathf.Max(0, normal.y)))
                       * (light * (.78f + .39f * seep));
            }

            // The two opposite banks have exposed beds dipping toward the
            // water. Keep their lower contacts and tuck sedges into the seams
            // of the actual upper cross sections, including the broken tips.
            private static float Shelf(float z, int side)
            {
                float v = z * side;
                float start = side > 0 ? 75 : 72;
                float fringe = Smooth(start, start + 14, v) * (1 - Smooth(137, 163, v));
                return fringe * (.53f + .42f * Mathf.Sin(.21f * v + 1.34f * Mathf.Sin(.31f * z)));
            }

            private void PlantShelf(Vector3[] previous, Vector3[] current, int side, float shelf)
            {
                float v = side * current[0].z;
                if (v < (side > 0 ? 62 : 48) || v > 155) return;
                float run = current[0].z - previous[0].z;
                float density = Mathf.PerlinNoise(4 + side * 2.4f, 34 + v * .086f);
                float growth = side > 0 ? 1.12f : .82f;
                if (side > 0 && v > 103) growth *= .56f;
                for (float t = Range(.02f,.36f); t < run; t += Range(.21f,.48f))
                {
                    if (Unit() > .28f + density) continue;
                    int j = Unit() < .55f ? 1 : 2;
                    Vector3 foot = Vector3.Lerp(previous[j],current[j],t / run) - Up(.085f);
                    float h = growth * Range(.42f, .93f);
                    if (Unit() < .38f) Bush(foot, h * 1.44f, Unit() < .08f);
                    else Sedge(foot, h, Unit() < .35f, 8);
                }
                if (v < 74 || Unit() > .33f + .52f * density) return;
                Vector3 root = Vector3.Lerp(previous[2], current[2], Range(.17f,.82f));
                float rise = Range(.58f,1.07f);
                Slab(root - Up(.61f * rise), Range(1.02f,2.54f), rise,
                    Range(.59f,1.05f), Range(1.21f,1.89f), Granite(random.Next(6)), 7);
                Bush(root + Up(.24f * rise), growth * Range(.42f,1.11f), Unit() < .13f);
                if (shelf > .42f) Sedge(root + Up(.28f * rise), growth * .81f, false, 7);
            }

            // CU-W01. Two interrupted seams follow the cut around the
            // aggregate spit. Anchor them on the real cap and shoulder,
            // above the water intersections and clear of the loading deck.
            private void Spit(Vector3[] previous, Vector3[] current)
            {
                if (current[0].z < -111 || current[0].z > -82) return;
                Vector3 strike = current[0] - previous[0];
                float yaw = Mathf.Atan2(strike.z, strike.x);
                for (int band = 0; band < 2; band++)
                {
                    if (Unit() < (band == 0 ? .18f : .29f)) continue;
                    Vector3 p = Vector3.Lerp(previous[band], current[band], Range(.18f,.83f));
                    float up = band == 0 ? Range(.98f,1.72f) : Range(.72f,1.18f);
                    float span = Range(1.32f,2.91f);
                    Slab(p - Up(up * .58f),span,up,Range(.83f,1.38f),
                        yaw + Range(-.14f,.16f),Granite(random.Next(6)),7);
                    // Use the crest produced by the slab itself. The outer
                    // shoots lean over the drop and the taller leaves stay
                    // in the crevices rather than forming a continuous hedge.
                    for (int k = 0; k < 7; k++)
                    {
                        if (Unit() < .34f) continue;
                        Vector3 foot = Vector3.Lerp(crown[k],crown[(k+1)%7],Range(.15f,.84f)) - Up(.06f);
                        Fern(foot,Range(.37f,.83f),k);
                        if (k == 3 || k == 5) Sedge(foot,Range(.33f,.62f),k == 3,8);
                    }
                }
            }

            // CU-W01. Broad willow patches colonise the head of a gravel
            // bar. Smaller shoots reach down the slips between tilted plates.
            // Anchor to the generated section, clear of all upper girders.
            private void BarGrowth(Vector3[] previous, Vector3[] current, int side)
            {
                float z=current[0].z;
                if (z<IntakeEnd)
                {
                    // The low landings need a full open deck. Even the
                    // tallest tuft here grows from the splash ledge below it.
                    Vector3 foot=Vector3.Lerp(previous[4],current[4],Range(.16f,.84f))-Up(.09f);
                    if (Unit()<.49f) Bush(foot,Range(.74f,1.05f),Unit()<.17f);
                    else Sedge(foot,Range(.56f,.93f),Unit()<.24f,10);
                    return;
                }
                float width=Bank-side*current[4].x;
                if (width<2.1f) return;
                float stand=.5f+.5f*Mathf.Sin(.37f*z+.91f*side+Mathf.Sin(.14f*z));
                if (stand<.19f) return;
                Vector3 along=current[0]-previous[0];
                float yaw=Mathf.Atan2(along.z,along.x);
                float cover=Smooth(2.1f,8,width);
                for (int j=0;j<3;j++)
                {
                    if (Unit()>.43f+.53f*stand) continue;
                    Vector3 root=Vector3.Lerp(previous[j],current[j],Range(.11f,.86f));
                    float rise=Range(.41f,.84f)+.38f*cover;
                    if (j!=1 && Unit()<.55f)
                    {
                        Slab(root-Up(.71f*rise),Range(.83f,1.74f),rise,Range(.44f,.95f),
                            yaw+Range(-.28f,.28f),Granite(random.Next(6)),7);
                        root=crown[3];
                    }
                    float height=Range(.54f,1.05f)+cover*.65f;
                    if (j==2 || stand<.34f) Sedge(root-Up(.08f),height*.86f,Unit()<.31f,10);
                    else Bush(root-Up(.11f),height,Unit()<.16f);
                }
            }

            public void Channel(int side, bool ridge, bool districts, Outcrop? bankPines, Outcrop? innerPines,
                                RidgeMap? survey)
            {
                float mouth=survey?.Coastal==true ? (survey.MainY-survey.ShelfTop)*.001f : float.PositiveInfinity;
                // A stitched bank descends in steps to the waterline. The wave
                // cut, split along the bedding plane and dry cap meander at
                // different wavelengths, leaving pockets of deep blue water.
                if (!ridge)
                    Rock.Box(side * 10.39f, -3.012f, 0, .78f, 6, Extent * 2, 0x847c74);
                else
                    foreach (int end in new[] { -1, 1 })
                    {
                        if (end>0 && mouth<=400) continue;
                        Rock.Box(side * 10.39f, -3, end * (Extent + 400) * .5f, .78f, 6, Extent - 400, 0x847c74);
                    }
                var row = new Vector3[6];
                var last = new Vector3[6];
                // The same two mesh batches, with a separate stream so the
                // new reaches cannot reseed the playable river or its trees.
                var verge = districts ? new Landscape(leaves, 483 + side * 59, true, Rock) : null;
                var spit = districts && side < 0 ? new Landscape(leaves, 7309, true, Rock) : null;
                bool free=survey?.FreeBanks==true;
                var bars=free ? new Landscape(leaves,7183+side*823,true,Rock) : null;
                float Section(float z,out float edge)
                {
                    edge=ridge ? RiverToe(side,z,mouth,free,survey) : side*Bank;
                    var profile=survey?.RiverAt(side,z) ?? default;
                    float run=side*(profile.Toe-profile.Wet)/WetRun;
                    if(profile.Blend==1) return run;
                    float reach=Reach(z,side,ridge,free);
                    float taper=free ? CoastTaper : 6;
                    if(z>mouth-taper) reach*=1-Smooth(mouth-taper,mouth,z);
                    return Mathf.Lerp(reach,run,profile.Blend);
                }
                int[] lower = rimA, upper = rimB;
                Color bedrock = LinearTint(0xaaa59b);
                bool first = true;
                float Pitch(float v) => ridge ? (v >= -76 && v < 76 ? .5f : 2f) :
                    Mathf.Abs(v) < 66 ? Range(.36f, .87f) : Range(1.2f, 3.2f);
                for (float z = ridge ? -400 : -210; ridge ? z <= 400 : z < 210; z += Pitch(z))
                {
                    if (z > mouth) z=mouth;
                    float reach=Section(z,out float toe);
                    float bank=side*toe;
                    float top = Lip(z, side) * Smooth(0, 1.5f, reach);
                    row[0] = new Vector3(side * bank, 0, z);
                    row[1] = new Vector3(side * (bank - .31f * reach), top, z);
                    row[2] = new Vector3(side * (bank - .72f * reach), top - Range(.17f, .57f), z);
                    row[3] = new Vector3(side * (bank - .95f * reach), Range(-1.83f, -.6f), z);
                    row[4] = new Vector3(side * (bank - reach * Range(.83f, 1.12f)), Range(-3.2f, -2.3f), z);
                    row[5] = new Vector3(side * (bank - reach * 1.31f), -4.47f, z);
                    float point=ridge ? side*LowerBend(z) : 0;
                    if (point>0)
                    {
                        // Settle the widened spit into an inclined ledge
                        // before its toe breaks through the foam line.
                        row[3].y=Mathf.Lerp(row[3].y,-2.17f,point);
                        row[4]=Vector3.Lerp(row[4],new Vector3(side*(bank-1.08f*reach),-3.28f,z),point);
                    }
                    float surveyed=survey?.RiverAt(side,z).Blend ?? 0;
                    if (free && z>IntakeEnd || surveyed>0)
                    {
                        // Gravel slopes out into a quiet tail. Cut directly
                        // through mean water at the same lip as the flow mesh.
                        float mix=Mathf.Max(surveyed,free ? UpperBend(z) : 0);
                        float low=Smooth(1,5,reach);
                        row[1].y=Mathf.Lerp(row[1].y,-.33f-1.06f*low,mix);
                        row[2].y=Mathf.Lerp(row[2].y,-1.74f-1.12f*low,mix);
                        row[3].y=Mathf.Lerp(row[3].y,-2.83f-.82f*low,mix);
                        row[4]=Vector3.Lerp(row[4],new Vector3(side*(bank-WetRun*reach),ValleyFall.Water,z),mix);
                        row[5].y-=mix*1.4f;
                    }
                    float shelf = districts ? Shelf(z, side) : 0;
                    if (shelf > 0)
                    {
                        row[1].y -= .81f * shelf;
                        row[2].y = Mathf.Lerp(row[2].y, row[4].y + .59f, shelf);
                        row[3].y = Mathf.Lerp(row[3].y, row[4].y + .17f, shelf);
                    }
                    if (ridge)
                    {
                        // Lower only the dry crest. Keep the paved edge at
                        // zero and the two water-intersection rings unchanged.
                        if (PermitCut(z, 0, survey))
                        {
                            row[1].y = -.66f;
                            row[2].y = PermitBed;
                        }
                        // Take the next half-metre section on each side so
                        // the transition remains outside both stair cheeks.
                        // Keep the backing seam and both wet rings unchanged.
                        if (districts && side > 0 && Mathf.Abs(z - IntakeZ) < IntakeHalfWidth + .5f)
                        {
                            row[1].x = Mathf.Max(row[1].x, IntakeHead + .06f);
                            row[1].y = IntakeBed;
                            row[2].y = IntakeBed - .09f;
                            row[3].y = IntakeBed - .18f;
                        }
                        // Apron vertices and backing fill meet on the same
                        // two-metre seam even where the cliff samples are finer.
                        float start = Mathf.Floor(z * .5f) * 2;
                        row[0].x = z>=mouth ? side*Bank : Mathf.Lerp(RiverToe(side,start,mouth,free,survey),
                            RiverToe(side,start+2,mouth,free,survey), .5f * (z - start));
                        if (!first)
                        {
                            Vector3 a = last[0], b = row[0];
                            if (side < 0) (a, b) = (b, a);
                            Rock.Quad(a, a - Up(6), b - Up(6), b, 0x847c74);
                            // The meandering edge may be landward of a straight
                            // bridge foot. Cap the dry gap at grade, sharing each
                            // interpolated rim edge. Keep wet triangles unchanged.
                            if (survey != null && PermitCut(z, 1, survey))
                            {
                                Vector3 LipAt(Vector3 edge) => PermitCut(edge.z, 0, survey)
                                    ? new Vector3(side * Mathf.Min(Bank, side * edge.x), 0, edge.z) : edge;
                                Vector3 u = LipAt(a), v = LipAt(b);
                                if (survey.FreeBanks)
                                {
                                    // Extend the real pavement UVs around
                                    // the bend instead of a strip of blank
                                    // cliff stone at the end of each deck.
                                    int Top(Vector3 p)
                                    {
                                        var lanes=Routes(p.x,p.z);
                                        return Rock.Add(p,Vector3.up,new Color32(128,128,128,0),
                                            new Vector4(lanes.x,lanes.y,0,-2));
                                    }
                                    if (u != a) Rock.Face(Top(u),Top(b),Top(a));
                                    if (v != b) Rock.Face(Top(u),Top(v),Top(b));
                                }
                                else
                                {
                                    if (u != a) Rock.Triangle(u, b, a, 0x998e80);
                                    if (v != b) Rock.Triangle(u, v, b, 0x998e80);
                                }
                                if (u != a || v != b)
                                    Rock.Quad(u, u + Up(PermitBed), v + Up(PermitBed), v, 0x847c74);
                            }
                        }
                    }
                    // Share the cross-section between adjacent strips. Keep the
                    // original diagonals used to intersect the water plane.
                    for (int j = 0; j < row.Length; j++)
                    {
                        Vector3 down = row[Mathf.Min(j + 1, 5)] - row[Mathf.Max(j - 1, 0)];
                        Vector3 along = first ? Vector3.forward : row[j] - last[j];
                        Vector3 n = Vector3.Cross(down, along).normalized * side;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = j == 0 || j == 3 ? .67f : .87f;
                        upper[j] = Rock.Add(row[j], n, Weather(row[j], n, bedrock, light));
                    }
                    if (!first && reach + Mathf.Abs(last[1].x - last[0].x) > .001f)
                    {
                        for (int j = 0; j < 5; j++)
                        {
                            int a = lower[j], b = lower[j + 1], c = upper[j + 1], d = upper[j];
                            if (side > 0) Rock.Face(a, b, c, d);
                            else Rock.Face(d, c, b, a);
                        }
                        verge?.PlantShelf(last, row, side, shelf);
                        spit?.Spit(last, row);
                        if (point>.46f || (z>UpperStart && z<Mathf.Min(mouth-4,UpperEnd)))
                            bars?.BarGrowth(last,row,side);
                    }
                    first = false;
                    (last, row) = (row, last);
                    (lower, upper) = (upper, lower);
                    if (z>=mouth) break;
                }

                for (float z = -121; z < 130; z += Range(.56f, 1.39f))
                {
                    // Keep the original west/east draw schedule. Changing
                    // which rocks consume a draw upstream would reseed the
                    // opposite bank in the shared crossing wake grid.
                    if (DistanceToSpan(z)<6.1f || Reach(z,side,ridge,free)<.53f) continue;
                    float reach=Section(z,out float edge);
                    float radius = Range(.58f, 1.48f);
                    float high = Lip(z, side);
                    bool quay = districts && side > 0 && z <= -47 && z >= -110;
                    bool cutting = ridge && PermitCut(z, .55f, survey);
                    Vector3 Origin(float depth, float y, float offset = 0)
                    {
                        // Replant along the lowered ledge, preserving the
                        // original stream of random draws for both banks.
                        if (cutting && y > -3) return new Vector3(edge - side * reach * .31f, -.73f, z + offset);
                        float x = edge - side * reach * depth;
                        // The short verge below the pavement must stop at
                        // the stair mouth. Retain its random draws.
                        if (quay && Mathf.Abs(z + offset - IntakeZ) < IntakeHalfWidth + .31f)
                            x = Mathf.Max(x,IntakeHead + .34f);
                        return new Vector3(x, y, z + offset);
                    }
                    // The inhabited Ridge banks have their own courses of
                    // exposed rock. Keep the original fill farther upriver.
                    if (!ridge || Mathf.Abs(z) > 72)
                    {
                        // Free surveys can extend beyond the dressed central
                        // reach. Compress those slabs around the original
                        // waterline as well, leaving their submerged roots.
                        bool landing=survey?.FreeBanks==true && PermitCut(z,radius*2,survey);
                        Slab(Origin(.71f, -3.9f), Mathf.Min(reach * .45f, radius),
                             3.79f + high * Range(.8f, 2.35f), radius * 1.26f, Range(-.26f, .29f),
                             Granite(random.Next(6)), quay: quay, shelf: districts ? Shelf(z,side) : 0,
                             landing: landing);
                        Slab(Origin(1.06f, -4.48f), radius * .86f, Range(.81f, 2.16f), radius,
                             Range(-.64f, .43f), Granite(random.Next(6)));
                    }
                    if (Mathf.Abs(z) > 72) continue;
                    for (int j = 0; !ridge && j < 4; j++)
                    {
                        float size = Range(.25f, 1);
                        Vector3 foot = Origin(Range(1, 1.46f), -4.19f, Range(-.69f, .87f));
                        Slab(foot, size, Range(.46f, 1.21f), size * Range(.65f, 1.19f), Range(-.6f, .76f),
                             Granite(j), 5);
                    }
                    // Keep the growth below the CU-W01 promenade (+.38 m).
                    float growth = quay || cutting ? .16f : 1;
                    for (int j = 0; j < 6; j++)
                    {
                        Vector3 tuft = Origin(Range(.09f, .43f), high * .56f - .08f, Range(-.49f, .49f));
                        Sedge(tuft, growth * Range(.33f, .78f), j % 2 == 0, 7);
                    }
                    if (Unit() < .44f)
                        Bush(Origin(.29f, high * .51f), growth * Range(.35f, 1.15f), Unit() < .28f);
                }

                // Offset the twin headlands instead of mirroring their foliage.
                // The southern trees are deliberately lower than the north.
                float[] roots = side < 0
                    ? new[] { -37.2f, -25.9f, -20.8f, -15.7f, -12.1f, 14.9f, 17.4f, 34.4f, 36.2f, 39.6f }
                    : new[] { -31.1f, -19.8f, -11.3f, -9.6f, 9.8f, 12.8f, 15.3f, 35.8f, 41.3f, 42.9f };
                // Keep the working landings and their sightlines clear. Retain the
                // original height draws so moving a tree cannot reseed the next bank.
                float[] berths = !ridge ? roots : side < 0
                    ? new[] { -37.2f, -25.9f, -20.8f, -31.3f, -34.1f, -41.6f, -43.9f, 48.6f, 51.6f, 56.1f }
                    : new[] { -31.1f, -35.4f, -25.4f, -28.3f, -38.4f, -41.2f, -44.5f, 50.7f, 54.2f, 57.9f };
                for (int tree = 0; tree < roots.Length; tree++)
                {
                    float z = berths[tree];
                    float reach=Section(z,out float edge);
                    float high = Lip(z, side);
                    float h = roots[tree] > 32 ? Range(4.9f, 9.4f) : roots[tree] < -13 ? Range(3.1f, 5.8f) : Range(1.88f, 3.55f);
                    var p = new Vector3(edge - side * reach * .28f, high - .14f, z);
                    // Coppice the lip below the pit stair. Keep both stems
                    // and the same seed sequence on either side of the cut.
                    float rise = ridge && side < 0 && z > 48 ? h * .22f : h;
                    // Reuse the inactive bank batch for the whole displaced
                    // tree. Consume its draws so neither riverbank is reseeded.
                    var hidden = survey != null && PermitCut(z, 3, survey) ? innerPines : null;
                    Pine(p, rise, h > 6 ? 40 : 29, Unit() < .16f, ridge, hidden);
                    if (h > 4) Pine(p + new Vector3(-side * .51f, -.11f, 1.26f), rise * .61f, 17, false, ridge, hidden);
                }
                for (float z = 46; z < 160; z += Range(3, 10))
                {
                    foreach (int sign in new[] { -1, 1 })
                    {
                        float root = ridge && sign > 0 ? 61 + (z - 46) * (99f / 114) : sign * z;
                        // Move the displaced pines into the next unbuilt reach.
                        // Keep every original draw so neither the other bank's
                        // cliff nor its waterline changes with the district.
                        if (districts && side > 0 && root < 0 && root >= -155) root -= 128;
                        if (districts && side < 0 && root > 0) root += 167;
                        if (districts && side < 0 && root < -46 && root >= -161) root -= 134;
                        if (districts && side > 0 && root > 60) root += 139;
                        float reach=Section(root,out float edge);
                        // A few channel pines rise above the future quay lip.
                        // Isolate those crowns and trunks, preserving the exact
                        // random stream and original shoreline on older boards.
                        var pine = new Vector3(edge - side * reach * .31f, -.07f, root);
                        bool upstream = root > (RidgeMap.ShelfEntry-RidgeMap.MaxStation)*.001f - 8;
                        bool behindQuay = upstream && side*pine.x > RidgeMap.ShelfNear*.001f - 6;
                        // The newer inner lane can also cover the remaining
                        // river pines. Its own roots follow the displaced bank.
                        bool dryCut = survey?.FreeBanks == true && PermitCut(root,4,survey);
                        Pine(pine, Range(3.1f, 7.6f), 13, false, ridge,
                            behindQuay ? bankPines : upstream || dryCut ? innerPines : null);
                    }
                }
                var log = new Vector3(side * 8.91f, .4f, side < 0 ? (ridge ? -30 : -13) : 14);
                if (ridge && survey?.FreeBanks == true)
                {
                    float z = (survey.MainY-survey.BridgeShores[1].Max)*.001f - 9;
                    log = new Vector3(RiverX(side*Bank,z) - side*.31f*Reach(z,side,true), Lip(z,side)-.04f,z);
                }
                else if (ridge && side > 0)
                {
                    // Seat the displaced timber on the crest of a dry reach.
                    const float z = -34;
                    log = new Vector3(RiverX(Bank,z) - .31f * Reach(z,side,true), Lip(z,side) - .04f, z);
                }
                Fallen(log, side);
            }

            // Form the original contact rings first. A ring may be reshaped
            // only where every face touching it clears the water plane.
            private void Slab(Vector3 foot, float width, float height, float depth, float yaw,
                              uint paint, int sides = 8, bool quay = false, float shelf = 0, bool landing = false,
                              bool tidal = false)
            {
                Vector3 along = Radial(yaw);
                Vector3 across = new Vector3(-along.z, 0, along.x);
                Vector3 shift = along * (width * Range(-.18f, .14f)) + across * (depth * Range(-.09f, .13f));
                float phase = Range(0, .7f);
                float tilt = Range(-.17f, .22f);
                float crossTilt = Range(-.12f, .12f);
                float rim = Range(.54f, .83f);
                float split = Range(.23f, .51f);
                Vector3 apex = foot + Up(height) + shift;
                bool tall = height >= .52f;
                bool dryBase = true, drySplit = true, dryShoulder = true, dryTop = apex.y > ValleyFall.Water;
                float narrowest = height;
                for (int i = 0; i < sides; i++)
                {
                    float angle = phase + (i + Range(-.16f, .16f)) * 2 * Mathf.PI / sides;
                    float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                    float reach = Range(.83f, 1.03f) / Mathf.Lerp(1, Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)), .63f);
                    Vector3 delta = (along * (x * width) + across * (z * depth)) * reach;
                    float y = height * (x * tilt + z * crossTilt);
                    baseRing[i] = foot + delta * 1.08f - Up(.08f + height * .24f);
                    fractured[i] = foot + delta * Range(.92f, 1.14f) + Up(height * split + y * .34f);
                    shoulder[i] = foot + delta * Range(.79f, .99f) + Up(height * Range(.65f, .88f) + y * .68f)
                                  + shift * .8f;
                    crown[i] = apex + delta * (rim * Range(.78f, 1.04f)) + Up(y);
                    dryBase &= baseRing[i].y > ValleyFall.Water;
                    drySplit &= fractured[i].y > ValleyFall.Water;
                    dryShoulder &= shoulder[i].y > ValleyFall.Water;
                    dryTop &= crown[i].y > ValleyFall.Water;
                    narrowest = Mathf.Min(narrowest, shoulder[i].y - fractured[i].y);
                }
                bool shapeTop = dryShoulder && dryTop;
                bool shapeShoulder = shapeTop && (tall ? drySplit : dryBase);
                // Only cut back dry rings beneath the paved market. The
                // fractured toe still gives Waterline its exact intersections.
                if (quay && shapeShoulder)
                {
                    apex.y = Mathf.Min(.27f, apex.y);
                    for (int i = 0; i < sides; i++)
                    {
                        shoulder[i].y = Mathf.Min(-.07f, shoulder[i].y);
                        crown[i].y = Mathf.Min(.24f, crown[i].y);
                    }
                }
                bool fissure = shapeShoulder && height > 1.38f && Mathf.Abs(foot.z) < 53 &&
                               narrowest > .16f && (phase < .49f || height > 3);
                float smallRadius = Mathf.Min(width, depth);
                // Vary the degree and direction of abrasion. A windward face
                // can retain a steep wall while its lee side crumbles away.
                for (int i = 0; i < sides; i++)
                {
                    Vector3 p = shoulder[i];
                    Vector3 outward = p - foot;
                    outward.y = 0;
                    float grains = Mathf.PerlinNoise(26 + p.x * .96f, 19 + p.z * .83f);
                    float sweep = Vector3.Dot(outward.normalized, along);
                    float wear = Mathf.Clamp01(.09f + grains * .76f + sweep * (.27f - phase));
                    if (shapeShoulder)
                        shoulder[i] -= outward * (.037f + wear * wear * .26f);
                    if (shapeTop)
                    {
                        Vector3 crest = Vector3.Lerp(crown[i], apex, .12f + .52f * wear);
                        crest.y = Mathf.Max(shoulder[i].y + .028f * height,
                                            crest.y - height * (.034f + .154f * wear));
                        crown[i] = crest;
                    }
                    if (!fissure) continue;
                    // Water exploits inclined joints. A thin dark recess under
                    // the broken lip catches a shadow in grazing light.
                    float drift = .21f * Mathf.Sin(.63f * p.z + .47f * p.x) + .19f * (grains - .5f);
                    float bed = .51f + drift;
                    float gap = shoulder[i].y - fractured[i].y;
                    // The river exposes one continuous bedding plane across
                    // neighbouring blocks. Let it run out at the margins.
                    if (foot.y < -3) bed = (-1.48f + 1.34f * drift - fractured[i].y) / gap;
                    opening[i] = Smooth(.19f, .61f, grains) * Smooth(.01f, .26f, Mathf.Min(bed, 1 - bed));
                    bed = Mathf.Clamp(bed, .12f, .89f);
                    float notch = Mathf.Min(.18f, smallRadius * .18f) * opening[i];
                    Vector3 cut = notch * outward.normalized;
                    ledge[i] = Vector3.Lerp(fractured[i], shoulder[i], bed - .075f) + .17f * cut;
                    joint[i] = Vector3.Lerp(fractured[i], shoulder[i], bed) - cut;
                    overhang[i] = Vector3.Lerp(fractured[i], shoulder[i], bed + .058f) + .43f * cut;
                }

                // Compress each exposed outcrop around the water plane. This
                // leaves the original intersection on every edge unchanged.
                if (shelf > 0 || landing)
                {
                    float scale = 1 - .61f * shelf;
                    if (landing)
                    {
                        float peakY=apex.y;
                        for (int i=0; i<sides; i++) peakY=Mathf.Max(peakY,Mathf.Max(shoulder[i].y,crown[i].y));
                        if (peakY > PermitBed) scale=(PermitBed-ValleyFall.Water)/(peakY-ValleyFall.Water);
                    }
                    float Low(float y) => ValleyFall.Water + (y - ValleyFall.Water) * scale;
                    apex.y = Low(apex.y);
                    tilt *= scale;
                    crossTilt *= scale;
                    for (int i = 0; i < sides; i++)
                    {
                        baseRing[i].y = Low(baseRing[i].y);
                        fractured[i].y = Low(fractured[i].y);
                        shoulder[i].y = Low(shoulder[i].y);
                        crown[i].y = Low(crown[i].y);
                    }
                }

                // One vertex per joint around a ring. Blend adjacent slopes
                // using their directions, so a long face doesn't flatten a lip.
                Color tint = LinearTint(paint);
                int[] prior = rimA, next = rimB;
                int Point(Vector3 p,Vector3 n,float light)
                {
                    var color=Weather(p,n,tint,light);
                    if (!tidal) return Rock.Add(p,n,color);
                    // Follow the adjacent wet cut up the rock. A negative
                    // setback denotes rock, never a dry road receiver.
                    return Rock.Add(p,n,Color.Lerp(new Color(.59f,.55f,.47f,0)*light,color,.38f),
                        new Vector4(-1,0,p.y-ValleyFall.Water,21));
                }
                void Ring(Vector3[] points, Vector3[]? below, Vector3[]? above, float exposure)
                {
                    for (int i = 0; i < sides; i++)
                    {
                        Vector3 p = points[i];
                        Vector3 arc = points[(i + 1) % sides] - points[(i + sides - 1) % sides];
                        Vector3 slope = ((above == null ? apex : above[i]) - p).normalized;
                        if (below != null) slope += (p - below[i]).normalized;
                        Vector3 n = Vector3.Cross(slope, arc).normalized;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = points == joint ? Mathf.Lerp(.92f, exposure, opening[i]) : exposure;
                        next[i] = Point(p,n,light);
                    }
                    if (below != null)
                    {
                        for (int i = 0; i < sides; i++)
                        {
                            int j = (i + 1) % sides;
                            Rock.Face(prior[i], next[i], next[j], prior[j]);
                        }
                    }
                    (prior, next) = (next, prior);
                }
                Ring(baseRing, null, tall ? fractured : shoulder, .54f);
                if (tall) Ring(fractured, baseRing, fissure ? ledge : shoulder, .82f);
                if (fissure)
                {
                    Ring(ledge, fractured, joint, .96f);
                    Ring(joint, ledge, overhang, .39f);
                    Ring(overhang, joint, shoulder, .78f);
                }
                Ring(shoulder, fissure ? overhang : tall ? fractured : baseRing, crown, .98f);
                Ring(crown, shoulder, null, 1.05f);
                Vector3 top = (Vector3.up - along * tilt - across * crossTilt).normalized;
                int tip = Point(apex,top,1.09f);
                for (int i = 0; i < sides; i++) Rock.Face(tip, prior[(i + 1) % sides], prior[i]);
            }

            private void Chip(Vector3 p, float radius)
            {
                Vector3 u = Radial(Range(0, 6.28f)) * radius;
                Vector3 v = new Vector3(-u.z, 0, u.x) * Range(.35f, 1);
                Vector3 crest = p + Up(radius * Range(.29f, .72f)) - u * .22f;
                Vector3 a = p + u, b = p + v, c = p - u, d = p - v;
                uint tint = Granite(random.Next(6));
                Rock.Triangle(crest, b, a, tint);
                Rock.Triangle(crest, c, b, tint);
                Rock.Triangle(crest, d, c, tint);
                Rock.Triangle(crest, a, d, tint);
            }

            private void GrassBed(Vector3 center, float length, float width, float height,
                                  float angle, bool dry, int clumps)
            {
                Vector3 along = Radial(angle);
                Vector3 side = new Vector3(-along.z, 0, along.x);
                float bend = Range(-.54f, .54f);
                float phase = Range(0, 6.28f);
                for (int i = 0; i < clumps; i++)
                {
                    // Roots follow a bent swale. Taller, closer growth near
                    // the damp center thins out into broken, short edges.
                    float radius = Mathf.Sqrt((i + .19f) / clumps);
                    float angleInBed = i * 2.39996f + phase;
                    float u = radius * Mathf.Cos(angleInBed);
                    float v = radius * Mathf.Sin(angleInBed);
                    Vector3 p = center + along * (length * u) + side * (width * (v + u * u * bend));
                    if (Mathf.Abs(p.x) < 10.04f || Verge(p.x, p.z) < .093f) continue;
                    float rise = height * Range(.83f, 1.21f) * (1.2f - radius * .61f);
                    Sedge(p, rise, dry, i < 4 ? 6 : 4);
                }
            }

            public void Scree(bool ridge)
            {
                // Ridge vegetation and all road shoulders are baked alongside
                // their own terrain tiles. They never enter the shoreline map.
                if (ridge) return;
                for (int i = 0; i < 913; i++)
                {
                    float x = Range(10.76f, 73) * (i % 2 == 0 ? 1 : -1);
                    float z = Range(-30, 47);
                    float verge = Verge(x, z);
                    if (verge < .28f) continue;
                    float damp = Meadow(x, z);
                    Vector3 root = new Vector3(x, -.021f, z);
                    if (damp + Range(-.21f, .24f) > .44f)
                    {
                        float broad = Range(.53f, 1.05f);
                        float height = Range(.33f, .47f);
                        GrassBed(root, broad * 1.78f, broad * .86f, height, Range(-.47f, .73f),
                                 damp < .46f, 13);
                        if (verge > 1.2f && Unit() < .23f)
                        {
                            bool amber = Unit() < .18f;
                            Bush(root, Range(.31f, .52f), amber);
                            Bush(root + Radial(1.68f) * .53f, Range(.21f, .38f), amber);
                        }
                    }
                    if (verge > 1.1f && Unit() < .23f)
                    {
                        float w = Range(.37f, 1.25f);
                        Slab(new Vector3(x, -.033f, z), w, Range(.089f, .24f), w * Range(.37f, .86f),
                             Range(-.25f, .39f), Granite(i), 6);
                    }
                    if (damp > .48f) continue;
                    for (int j = 0; j < 5; j++)
                    {
                        Vector3 p = new Vector3(x + Range(-1.24f, 1.24f), -.012f, z + Range(-.58f, .58f));
                        if (Mathf.Abs(p.x) > 10 && Verge(p.x, p.z) > -.15f) Chip(p, Range(.054f, .29f));
                    }
                }

                // Concentrate detail along the ditch and leave the traffic
                // lanes exposed. Ballast catches on the outer lip of a drift.
                foreach (int sign in new[] { -1, 1 })
                foreach (int route in new[] { 0, 26 })
                foreach (int side in new[] { -1, 1 })
                {
                    for (float x = 10.6f; x < 86; x += Range(1.31f, 3.72f))
                    {
                        float bend = Mathf.Max(0, x - 51);
                        float z = route + side * Range(5.34f, 6.07f) + bend * bend * .0038f;
                        if (Verge(sign * x, z) < -.12f) continue;
                        var p = new Vector3(sign * x, -.017f, z);
                        GrassBed(p, Range(.83f, 1.97f), Range(.26f, .81f), Range(.29f, .44f),
                                 Range(-.19f, .17f), Meadow(p.x, p.z) < .44f, 11);
                        for (int j = 0; j < 3; j++)
                            Chip(p + Vector3.right * Range(-.63f, .74f), Range(.1f, .247f));
                    }
                }
            }

            // Signed metres from both road centrelines. Pass the same pair to
            // the pavement shader and the cutting / planting code. Keep both
            // spans straight between the tactical limits, then follow separate
            // contours into the two passes instead of looping back.
            // The player and the server already share a horizontal command
            // plane. Leave the outer two-metre cell and its normal halo flat.
            private static float FieldEdge(float x, float z) =>
                Mathf.Min(Mathf.Max(Mathf.Abs(Mathf.Abs(x)-246f) - 24f, Mathf.Abs(z-14)-89),
                    Mathf.Max(Mathf.Abs(x) - .001f * RidgeLayout.FieldHalfWidth,
                    Mathf.Max(.001f * (RidgeLayout.SouthY - RidgeLayout.MaxY) - z - 12,
                        z - 12 - .001f * (RidgeLayout.SouthY - RidgeLayout.MinY))));

            private static Vector2 Routes(float x, float z)
            {
                float d = Mathf.Max(0, Mathf.Abs(x) - 55);
                float transition = Smooth(0, 56, d);
                float south = transition * ((x < 0 ? -.17f : -.28f) * d + 8 * Mathf.Sin(.057f * d));
                float north = transition * ((x < 0 ? .34f : .21f) * d - 7 * Mathf.Sin(.043f * d));
                // Turn the existing two roads back towards the home circuit
                // before they leave the playable strip. Resume the mountain
                // alignment beyond it so the two roads have a destination.
                float approach = Smooth(0, 21, d) * (1 - Smooth(.001f * RidgeLayout.FieldHalfWidth - 55, .001f * RidgeLayout.FieldHalfWidth - 2, d));
                south = Mathf.Lerp(south, .94f * Mathf.Sin(.083f*d), approach);
                north = Mathf.Lerp(north, 1 + .98f * Mathf.Sin(.094f*d), approach);
                return new Vector2(z - south, z - 26 - north);
            }

            private static float RoadGap(Vector2 lanes) => Mathf.Min(Mathf.Abs(lanes.x), Mathf.Abs(lanes.y));

            // Match the harvest bands in ValleySurface. The ground mesh,
            // retaining courses and orchard rows all use these same levels.
            private const float Tier = 2.35f;

            // The two farm tracks bend uphill between the retaining courses.
            // Use the same strip for the ramp, wall openings and grass cover.
            private static float FieldTrack(float x, float z)
            {
                float across = Mathf.Abs(x);
                if (across <= 90 || across >= 143 || x * (z - 13) >= 0) return 0;
                float run = across - 90;
                float turn = x > 0 ? .84f * run + 3.4f * Mathf.Sin(.15f * run)
                                   : .57f * run - 2.8f * Mathf.Sin(.19f * run);
                float edge = Mathf.Abs(Mathf.Abs(z - 13) - 37 - turn);
                return (1 - Smooth(1.25f, 5.5f, edge)) * Smooth(0, 8, run) * (1 - Smooth(37, 53, run));
            }

            // Four different watersheds drain toward the main gorge. Branches
            // join from above the wards. A wide eroded shoulder surrounds a
            // narrower cut whose damp floor continues under the tree line.
            private static float Wash(float x, float z, float warp, float shoulder)
            {
                float a = Mathf.Abs(x);
                float head = z > 13 ? (x < 0 ? 53 : 65) : (x < 0 ? 60 : 51);
                float fall = x < 0 ? .32f : .49f;
                float line = Mathf.Abs(z - 13) - head - a * fall + warp * 17 + (shoulder - .5f) * 5;
                float branch = Mathf.Max(0, a - (x < 0 ? 57 : 73));
                float tributary = Mathf.Abs(line - branch * (.67f + warp * .43f));
                float distance = Mathf.Min(Mathf.Abs(line), tributary * 1.35f);
                return .57f * (1 - Smooth(0, 8, distance)) + .43f * (1 - Smooth(2, 26, distance));
            }

            // Keep the entire occupied shelf planar. The two roads retain
            // their grades beyond it. Stepped parcels sit on opposite flanks
            // while eroded spurs and wooded gullies enclose the other wards.
            private static float Relief(float x, float z, out float farm, out float drain)
            {
                float along = Mathf.Abs(z - 13);
                float across = Mathf.Abs(x);
                float foot = Mathf.Max(across - 68, along - 44);
                farm = drain = 0;
                if (foot <= 0 || across <= Bank) return 0;
                // CU-W01 and CW-W01 look along the water. Widen the floodplain
                // upstream of the workshops so a high shoulder cannot trace
                // the same steep, straight-sided cut all the way to the sky.
                float inland = Smooth(32, 153, foot);
                float bank = Smooth(Bank, 53 + 48 * inland, across);
                float skirt = (1 - Smooth(279, EstuaryFlank*.001f, across)) * (1 - Smooth(340, 400, Mathf.Abs(z)));
                float warp = Mathf.PerlinNoise(87 + x * .012f, 62 + z * .011f) - .5f;
                float u = x + 24 * warp;
                float v = z + 15 * warp;
                float fold = Mathf.PerlinNoise(37 + u * .009f + v * .004f, 59 + v * .014f);
                float crest = 2 * fold - 1;
                float ridge = 1 - crest * crest;
                float swell = Mathf.PerlinNoise(18 + x * .0048f - z * .0021f,
                                               54 + x * .0026f + z * .0054f);
                float shoulder = Mathf.PerlinNoise(23 + u * .039f, 39 + v * .024f);
                float crag = Mathf.PerlinNoise(60 + x * .083f, 65 + z * .069f);
                float gap = RoadGap(Routes(x, z));
                float pass = Smooth(8, 20 + 17 * inland, gap) + Smooth(190, 270, across);
                float wash = Wash(x, z, warp, shoulder);
                drain = wash * Smooth(0, 9, foot) * Smooth(8, 14, gap) * skirt;
                // Only the long folds carry the distant silhouette. Short
                // outcrop detail stays at the scale of the nearer wooded cuts.
                float mass = 9 + 9 * Smooth(2, 77, foot) + 14 * Smooth(29, 208, foot);
                float bare = mass * (.09f + .66f * swell + .28f * ridge);
                bare += (shoulder - .35f) * (5 - 4 * inland);
                bare += (crag - .5f) * Mathf.Min(1.75f, .083f * foot) * (1 - inland);
                float cut = Smooth(0, 17 + 12 * warp, foot);
                float hill = Mathf.Lerp(bare, Mathf.Min(bare, .108f * foot), (.75f - .53f * inland) * wash) * cut;

                // Carry a contour round the shoulder without a right angle
                // at the corners of the level town platform.
                float bend = Mathf.Max(0, 26 - Mathf.Abs(across - along - 24));
                float soil = foot + bend * bend / 104 + warp * 9 + 1.7f * shoulder;
                float cultivated = Smooth(-9, 9, x < 0 ? z - 13 : 13 - z);
                float pasture = Mathf.Lerp(.48f * Smooth(.42f, .69f, fold), 1, cultivated);
                pasture *= Smooth(24, 41, across) * (1 - Smooth(42, 77, foot));
                pasture *= 1 - Smooth(.10f, .72f, wash);
                float benches = soil / 12.6f;
                float riser = Mathf.Floor(benches) + Smooth(.24f, .52f, Mathf.Repeat(benches, 1));
                riser = Mathf.Lerp(riser, benches + .12f, FieldTrack(x,z));
                float terrace = Tier * Mathf.Max(0, riser + .058f * (crag - .45f));
                float h = Mathf.Lerp(hill, terrace * Smooth(0, 10, foot), pasture);
                farm = pasture * Smooth(0, 8, foot) * Smooth(8, 19, gap);
                float grade = .097f * Mathf.Max(0, across - 68) * Smooth(0, 28, foot);
                float lift = Smooth(3, 32, FieldEdge(x,z));
                farm *= lift;
                drain *= lift;
                return lift * bank * skirt * Mathf.Lerp(grade, h, Mathf.Clamp01(pass));
            }

            // The terraces align to the district meshes in world space. Grade
            // the existing lattice (including the normal halo) after RiverX
            // displaces it. Lower landings take precedence at shared edges.
            private static float DistrictGrade(float x, float z, float natural,
                                                ref float farm, ref float drain, out bool occupied)
            {
                occupied = false;
                float across = Mathf.Abs(x);
                const float northApron = 58;
                if (across <= Bank || across > 146 || (z >= -32 && z <= northApron) || Mathf.Abs(z) > 278)
                    return natural;

                float u = Mathf.Sign(x) * RiverX(x, z);
                float v = Mathf.Abs(z);
                float grain = Mathf.PerlinNoise(17 + .048f * u, 62 + .057f * z);
                float taper = .74f + .57f * grain;
                float height = natural;
                float cleared = 0;
                bool built = false;

                // A full grid cell beyond each footing keeps the downhill
                // triangle from lifting a corner. Round the outside of the
                // cut back into the existing ridges and drainage channels.
                void Bench(float left, float right, float start, float end, float level,
                           float width, bool ceiling = false, float toe = 0)
                {
                    float dx = Mathf.Max(0, Mathf.Max(left - u, u - right));
                    float dz = Mathf.Max(0, Mathf.Max(start - v, v - end));
                    float outside = Mathf.Sqrt(dx * dx + dz * dz);
                    float weight = 1 - Smooth(2.3f, 2.3f + width * taper, outside);
                    if (toe > 0 && v < start && outside > 2.3f && u > left && u < right)
                    {
                        // Fold the exposed front in two falls. Vary the shoulder
                        // with the rock grain, keeping the level footing above
                        // and returning to natural grade before the apron.
                        float t = (outside - 2.3f) / (start - 2.3f - toe);
                        float shoulder = .5f + .16f * Mathf.Sin(.34f * u + grain);
                        float fall = .44f * Smooth(0, shoulder + .09f, t)
                                   + .56f * Smooth(shoulder - .09f, 1, t);
                        float face = Smooth(0, 4.6f, Mathf.Min(u - left, right - u));
                        weight = Mathf.Lerp(weight, 1 - fall, face);
                    }
                    height = Mathf.Lerp(height, ceiling ? Mathf.Min(height, level) : level, weight);
                    cleared = Mathf.Max(cleared, weight);
                    built |= dx < 4.6f && dz < 4.6f;
                }

                if (z < 0 && x > 0)
                {
                    // CU-W01. The civic crest overlooks two inhabited tiers.
                    // Open the intervening ravine below the viaduct arches.
                    Bench(40, 78, 155, 215, 20, 36);
                    Bench(29, 46, 158, 204, 20, 18);
                    Bench(42, 58, 63, 115, 6.5f, 14);
                    float under = 1.4f + .112f * Mathf.Max(0, v - 113) + 1.1f * grain
                                  + 13 * Smooth(144, 159, v);
                    Bench(0, 38, 97, 152, under, 1.2f, true);
                    Bench(0, 36, 48, 111, 0, 2);
                    // Let three successive stone lips meet the water below
                    // the needles rather than exposing the face of the pad.
                    if (v > 141 && v < 219 && across < 26)
                    {
                        float toe = across - Bank + (grain - .5f) * 1.8f;
                        float lip = 4 * Smooth(0, 4, toe) + 6 * Smooth(4, 8, toe)
                                  + 10 * Smooth(8, 14, toe);
                        float front = Smooth(141, 156, v) * (1 - Smooth(193, 219, v));
                        height = Mathf.Lerp(height, Mathf.Min(height, lip), front);
                        // The crest is anchored in world metres, the foot in
                        // displaced river coordinates. Round narrow shelves
                        // into the exposed bank between those two boundaries.
                        float face = front * Smooth(153, 164, v) * (1 - Smooth(22, 26.7f, u))
                                   * (1 - Smooth(20, 26, across));
                        float fault = Mathf.PerlinNoise(13 + u * .12f, 61 + v * .101f) - .5f;
                        float recess = Smooth(.47f,.85f,grain) * Smooth(2,8,height);
                        float flank = height - recess * 3.7f + fault * 1.55f;
                        float phase = Mathf.Repeat((flank + 2.8f * (grain - .5f)) / 4.92f, 1);
                        float step = flank + 4.15f * (Smooth(.32f,.72f,phase) - phase);
                        height = Mathf.Lerp(height, Mathf.Clamp(step, 0, 20), face);
                    }
                }
                else if (z < 0)
                {
                    // Isolated works on the opposite spit, surrounded by the
                    // original gullies rather than a second occupied shore.
                    Bench(6, 26, 112, 138, 1, 18);
                    built |= u < 29 && v > 97 && v < 112;
                }
                else if (x < 0)
                {
                    // CW-W01. Set the high garden into the bluff, leaving a
                    // rock riser between it and the two service floors.
                    Bench(39, 73, 112, 144, 15.8f, 22);
                    Bench(44, 81, 74, 105, 9.6f, 14, toe: northApron);
                    Bench(18, 53, 82, 114, 4.5f, 4);
                    Bench(28, 37, 109, 116, 4.5f, 6);
                    Bench(12, 43, 62, 83, 2.6f, 3);
                    // Clear the dray's lower apron and the sloped walk up
                    // from the field gate without burying the final treads.
                    Bench(5, 16.5f, 66, 89, .59f, 3, true);
                    Bench(51, 57, 105, 119, 9.5f + .38f * (v - 105), 4, true);
                    Bench(4, 25, 144, 161, 1.45f, 9, true);
                    Bench(1, 22, 161, 188, 1.45f, 14);
                    Bench(13, 28, 200, 211, 1.84f, 8, true);
                }

                occupied = built;
                farm *= 1 - cleared;
                drain *= 1 - cleared;
                // The cliff cap is the undeformed first column on each bank.
                return Mathf.Lerp(natural, height, Smooth(Bank, Bank + 4, across));
            }

            public Outcrop Foothills(int side, int column, int row, bool districts, RidgeMap? shelfMap)
            {
                int? station = shelfMap?.Station;
                const int Depth = TileDepth, Pitch = GridPitch;
                const int tileWidth=40*Pitch;
                const float returnStart=Bank+2*tileWidth;
                int width = column < 2 ? tileWidth/Pitch : 2*tileWidth/Pitch;
                float X(int i) => side * (Bank + column * tileWidth + Pitch * i);
                // Lines crossing each feeder meet the toe and the crest exactly.
                // Move the closer interior row, preserving tile seams and the
                // original two-metre shore lattice used by the water solver.
                int stationMetres = station.GetValueOrDefault() / 1000;
                bool tidal=shelfMap?.Coastal==true;
                bool relief=shelfMap?.Relief==true;
                float limit=(shelfMap?.LandMargin ?? RidgeLayout.FieldHalfWidth)*.001f;
                float south=(RidgeLayout.SouthY-RidgeLayout.MaxY)*.001f-stationMetres;
                float mouth=tidal ? (shelfMap!.MainY-shelfMap.ShelfTop)*.001f : float.PositiveInfinity;
                // The tidal return replaces the outer hillside, including any
                // dry bank within that cut. Only the coast can plant it.
                float rear=shelfMap?.Flanks==true ? (shelfMap.MainY-shelfMap.Bottom)*.001f : float.PositiveInfinity;
                bool Hillside(float x,float z) => z<=mouth && (z<=rear+.001f || Mathf.Abs(x)<=limit+.001f);
                int gateToe = RidgeMap.OldNorth / 1000 - stationMetres;
                int crest = RidgeMap.ShelfEntry / 1000 - stationMetres;
                float entryA = (shelfMap?.GateRadius(0) ?? RidgeMap.InnerGate)*.001f;
                float entryB = (shelfMap?.GateRadius(1) ?? RidgeMap.OuterGate)*.001f;
                float snapFrom = entryA - RidgeMap.GateHalf*.001f - 6;
                int Line(int z) => (z - 1) % (Depth * Pitch) == 0 ? z + 1 : z - 1;
                float Z(int j, int i = 0)
                {
                    int z = Pitch * (row * Depth + j);
                    if (tidal && z>=mouth && z<mouth+Pitch) return mouth;
                    if (shelfMap?.Flanks==true && column==2 && Mathf.Abs(X(i))>=limit-(relief ? 1 : 6))
                    {
                        int stop=(shelfMap.MainY-shelfMap.Bottom)/1000;
                        if (z==stop-1) return stop;
                    }
                    // The two regular survey rows bracketing each gate
                    // already carry its grade. Preserve the diagonal.
                    if (relief || !station.HasValue || Mathf.Abs(X(i)) < snapFrom)
                        return z;
                    return z == Line(gateToe) ? gateToe : z == Line(crest) ? crest : z;
                }

                float near = (shelfMap?.NearEdge ?? RidgeMap.ShelfNear) * .001f;
                float far = (shelfMap?.Flanks==true ? shelfMap.LandMargin : shelfMap?.FarEdge ?? RidgeMap.ShelfFar) * .001f;
                float end = (shelfMap?.NorthEnd ?? RidgeMap.ShelfEnd) * .001f;
                // The same neutral landing exists before siting, while work
                // is hidden and after a collapse. NorthLip is in Core mm,
                // whereas this lattice is relative to the main bridge.
                bool upper = shelfMap != null && shelfMap.Wilds;
                bool free = shelfMap?.FreeBanks==true;
                float lipStart = 0, lipEnd = 0;
                if (shelfMap != null && upper)
                {
                    var lip = shelfMap.FreeBanks ? shelfMap.BridgeShores[0] : shelfMap.NorthLip;
                    lipStart = (shelfMap.MainY - lip.Max) / 1000f;
                    lipEnd = (shelfMap.MainY - lip.Min) / 1000f;
                }
                float LipGap(float z) => Mathf.Max(lipStart-z,z-lipEnd);
                // Keep the two enclosing rows flat at an odd-metre limit.
                float Landing(float z) => 1 - Smooth(Pitch*.5f,Pitch*5,LipGap(z));
                float BankX(float x, float z)
                {
                    // Both widths have an odd-metre seam. Move only the
                    // closest interior column to meet the tidal apron.
                    if (shelfMap?.Flanks==true && column==2)
                    {
                        float seam=shelfMap.LandMargin*.001f;
                        if (Mathf.Abs(Mathf.Abs(x)-seam-1)<.01f)
                            return x-side*Smooth(-98,-80,z);
                    }
                    float original = CoastX(x,z,mouth,free);
                    if (!station.HasValue || Mathf.Abs(x) >= 65) return original;
                    // Where the channel flares past the public edge, extend
                    // the bank with a short retaining quay. Do not divert the
                    // channel, mutate the current, or move the crossings.
                    float shore = side * CoastX(side * Bank,z,mouth,free);
                    float flare = Mathf.Max(0, shore - (near - 3));
                    float apron = 1 - Smooth(4, 16, Mathf.Max(crest - z, z + stationMetres - end));
                    float shift = flare * apron;
                    if (upper)
                    {
                        // Let a ray at the exact shoe hit inside the terrain
                        // by 2 mm, within the flush plate's 3 mm edge recess.
                        // Foot below continues the new lip into the bed.
                        float shoe = RidgeMap.ThirdHalf*.001f - (z>=mouth ? 0 : .002f);
                        // On the free shelf the full channel remains open
                        // between the two shoes, even around a tight meander.
                        float inset = shelfMap?.FreeBanks==true ? shore-shoe : Mathf.Max(0,shore-shoe);
                        shift = Mathf.Lerp(shift,inset,Landing(z));
                    }
                    float bend = original - side * shift * Mathf.Clamp01((65 - Mathf.Abs(x))/(65 - Bank));
                    if (!relief) return bend;
                    // The meandering waterline and its buried shoe still own
                    // the first vertex. Absorb the entire bend in the flat
                    // collar, leaving the sloping survey on its exact lattice.
                    const float shoeRadius=RidgeMap.ReliefShoe*.001f;
                    float u=Mathf.Clamp01((shoeRadius-Mathf.Abs(x))/(shoeRadius-Bank));
                    float aligned=x+side*(shore-shift-Bank)*u;
                    if (u>0)
                    {
                        var profile=shelfMap!.RiverAt(side,z);
                        float recess=z>=mouth ? 0 : .002f*Landing(z);
                        aligned=Mathf.Lerp(aligned,x+(profile.Dry-side*(Bank+recess))*u,profile.Blend);
                    }
                    float join=Smooth(south-TerraceBlend,south-Pitch,z)*
                        (1-Smooth(end-stationMetres+Pitch,end-stationMetres+TerraceBlend,z));
                    return Mathf.Lerp(bend,aligned,join);
                }
                float PlantClearance(float r, float z)
                {
                    float plot = Mathf.Max(Mathf.Max(near-r,r-far),Mathf.Max(crest-z,z+stationMetres-end));
                    if (relief)
                    {
                        float home=Mathf.Max(r-limit,Mathf.Max(south-z,z-gateToe));
                        plot=Mathf.Min(home,Mathf.Max(r-limit,Mathf.Max(crest-z,z+stationMetres-end)));
                    }
                    else if (shelfMap?.Flanks==true)
                    {
                        // Stop the engineered grade at the rear shore.
                        // The fixed southern tile must meet natural relief.
                        // Preserve one halo on the fixed inner tile. The
                        // compact return lies less than TerraceBlend away.
                        float shore=shelfMap.LandMargin*.001f;
                        float factor=Mathf.Max(1,TerraceBlend/(shore-returnStart-Pitch));
                        plot=Mathf.Min(plot,Mathf.Max((shore-r)*factor,
                            (shelfMap.MainY-shelfMap.Bottom)*.001f-z));
                    }
                    if (upper) plot = Mathf.Min(plot,Mathf.Max(r-near,LipGap(z)));
                    // The unplayable far shoulder no longer continues into
                    // distant hills. No escarpment lift or trees in the sea.
                    if (tidal) plot=Mathf.Min(plot,mouth-z);
                    float gate = Mathf.Min(Mathf.Abs(r - entryA),Mathf.Abs(r - entryB)) - RidgeMap.GateHalf*.001f;
                    return Mathf.Min(plot, Mathf.Max(gate, Mathf.Max(gateToe-z,z-crest)));
                }
                // The Estuary survey owns the full rise between the two
                // feeder roads, including the closed shoulders. Their
                // planting clearance cannot add a second hill to the mesh,
                // its collider, the soil mask or the escarpment pass.
                float Clearance(float r,float z)
                {
                    float gap=PlantClearance(r,z);
                    return shelfMap?.Estuary==true
                        ? Mathf.Min(gap,Mathf.Max(r-limit,Mathf.Max(south-z,z-mouth))) : gap;
                }
                var heights = new float[width + 3, Depth + 3];
                var farms = new float[width + 3, Depth + 3];
                var drains = new float[width + 3, Depth + 3];
                var occupied = new bool[width + 3, Depth + 3];
                for (int i = -1; i <= width + 1; i++)
                for (int j = -1; j <= Depth + 1; j++)
                {
                    int a = i + 1, b = j + 1;
                    float h = Relief(X(i), Z(j,i), out farms[a,b], out drains[a,b]);
                    float x=BankX(X(i),Z(j,i));
                    float shelf=RidgeLayout.Level(x) * (1-Smooth(4,55,FieldEdge(x,Z(j,i))));
                    heights[a,b] = districts ? DistrictGrade(X(i), Z(j,i), h,
                        ref farms[a,b], ref drains[a,b], out occupied[a,b]) : h+shelf;
                    if (station.HasValue)
                    {
                        float r = side * x, z = Z(j,i);
                        // Reserve three terrain cells around each traversable
                        // edge, allowing for the lateral bend of the river grid.
                        float gap = Clearance(r,z);
                        float grade = (1-Smooth(6,TerraceBlend,gap))*(relief ? 1 : Smooth(near-15,near-8,r));
                        // Match the rated shelf to the very edge of the wall.
                        // Both render and picking use these same triangles.
                        if (upper && r < near) grade = Mathf.Max(grade,Landing(z));
                        // Inside the closed feeder, a distant hillside used
                        // to blend through the visible bank. Follow the same
                        // collar as sight rays, then ease back into the fold.
                        if (relief && z>gateToe && z<crest)
                            grade=Mathf.Max(grade,1-Smooth(RidgeMap.ReliefShoe*.001f,near+3*Pitch,r));
                        // The river-side cells do not carry a feeder. Flatten
                        // their last unwalkable row to meet the level site edge.
                        float sampleZ = !relief && r < snapFrom && z >= crest-Pitch ? Mathf.Max(z,crest) : z;
                        heights[a,b] = BlendHeight(heights[a,b], shelfMap!.Terrace(x,sampleZ),grade);
                        // The solid shoulders separating both survey entries
                        // should read as cut hillsides. Keep the full grade up
                        // to and past every legal edge, including the tile seam.
                        if (shelfMap != null && shelfMap.Wilds && !shelfMap.Estuary && z > gateToe && z < crest)
                        {
                            float fold = Hollow(shelfMap.Dress(side<0 ? 0 : 1),x,z);
                            // The same washes that feed the planted bank cut
                            // into its shoulder. Only lower the existing rise.
                            // Preserve the 3 m apron around each public edge.
                            float wash = Mathf.Clamp01(drains[a,b]+Smooth(.45f,.77f,fold));
                            float rise = Smooth(3+3*wash,12+6*wash,Mathf.Min(gap,z-gateToe))
                                       * Smooth(near,near+12,r);
                            heights[a,b] += rise*(2.4f+6.4f*fold)*(1-.34f*wash);
                        }
                        farms[a,b] *= 1-grade;
                        drains[a,b] *= 1-grade;
                        occupied[a,b] = gap < 12;
                        if (tidal && z>=mouth-24)
                        {
                            // The new coast is playable out to the full bank
                            // width. Blend the old, inaccessible flank into the
                            // shelf before handing off to the dry tidal slope.
                            if (!relief) heights[a,b]=BlendHeight(heights[a,b],shelfMap!.Terrace(x,mouth),
                                Smooth(mouth-24,mouth,z));
                            occupied[a,b]=true;
                        }
                    }
                }

                if (shelfMap != null && shelfMap.Wilds)
                    Escarpment(shelfMap, side, heights, leaves, Vertex, Plant, Clearance, FieldEdge);

                if (column==2 && shelfMap?.Flanks==true)
                {
                    // End the hill exactly at the new coastal tile. Roll the
                    // last hinterland row into the sea outside the board. The
                    // existing terraces, homes and entrances remain level.
                    float seam=shelfMap.LandMargin*.001f;
                    float endZ=(shelfMap.MainY-shelfMap.Bottom)*.001f;
                    for (int i=-1;i<=width+1;i++)
                    for (int j=-1;j<=Depth+1;j++)
                    {
                        float z=Z(j,i),x=BankX(X(i),z),r=side*x;
                        if (r<=returnStart+Pitch || r<seam-32 || z<=-100) continue;
                        int a=i+1,b=j+1;
                        float land=shelfMap.Terrace(x,z);
                        float band=Smooth(Mathf.Max(returnStart+Pitch,seam-31),seam-1,r)*Smooth(-98,endZ-8,z);
                        // An eroded draw meets the returning inlet behind
                        // play. Keep the original profile through the last
                        // active row, then widen into a scalloped ravine.
                        float tail=1-Smooth(endZ-21,endZ-2,z);
                        float bankWidth=7;
                        if (tail>0 && r>=seam)
                        {
                            float spur=Mathf.PerlinNoise(23+side*9+z*.043f,34+x*.012f);
                            bankWidth+=tail*(17+33*spur);
                        }
                        float depth=Smooth(seam,seam+bankWidth,r)*Smooth(-100,-76,z);
                        float h=BlendHeight(heights[a,b],land,band);
                        if (r>=seam)
                        {
                            float heel=TidalReturn(shelfMap,x,z);
                            float edge=Smooth(EstuaryFlank*.001f-20,EstuaryFlank*.001f,r);
                            h=BlendHeight(h,heel,Mathf.Max(edge,depth));
                        }
                        // The first sample beyond the cut is used only by
                        // the normal at the inner edge. Sample the adjoining
                        // coast there, not the floor of the hidden ravine.
                        if (r>seam+.001f && r<=seam+2*Pitch && z>endZ+.001f && z<=mouth)
                            h=shelfMap.Coast!.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),
                                shelfMap.MainY-Mathf.RoundToInt(z*1000))*.001f;
                        heights[a,b]=h;
                        if (r>=seam-3) occupied[a,b]=true;
                    }
                }

                // Halo samples on every side give adjacent meshes identical
                // normals, including across the widened, meandering channel.
                for (int i = 0; i <= width; i++)
                for (int j = 0; j <= Depth; j++)
                {
                    float x = X(i), z = Z(j,i), h = heights[i + 1, j + 1];
                    float dx = heights[i + 2, j + 1] - heights[i, j + 1];
                    float dz = heights[i + 1, j + 2] - heights[i + 1, j];
                    float length = side * (BankX(X(i + 1), z) - BankX(X(i - 1), z));
                    float slope = side * dx / Mathf.Max(.01f, length);
                    float shift = BankX(x, Z(j + 1,i)) - BankX(x, Z(j - 1,i));
                    Vector3 n = new Vector3(-slope, 1, (slope * shift - dz) / (Z(j + 1,i) - Z(j - 1,i))).normalized;
                    float grove = Mathf.PerlinNoise(25 + .039f * x, 45 + .049f * z);
                    float recess = Mathf.Clamp01((heights[i + 2,j + 1] + heights[i,j + 1] +
                        heights[i + 1,j + 2] + heights[i + 1,j] - 4 * h) * .14f);
                    var point = new Vector3(BankX(x,z), h, z);
                    Vector2 lanes = Routes(point.x, z);
                    float drain = drains[i + 1,j + 1];
                    float parcel = Mathf.PerlinNoise(62 + .022f*x + .009f*z, 93 + .037f*z);
                    float field = farms[i + 1,j + 1];
                    // End the planted rows on a grass headland before each
                    // retaining lip. Moist hollows separate working parcels.
                    float farm = 0;
                    // Linear RGB .5 leaves the apron transition unchanged.
                    // Carry the same drainage colour into the cut rock below
                    // the soil, with cooler woodland and warm dry shoulders.
                    float margin = Mathf.Max(Mathf.Abs(x) - 70, Mathf.Abs(z - 13) - 45);
                    float fade = Smooth(0, 8, margin) * Smooth(7, 12, RoadGap(lanes));
                    Color soil = Color.Lerp(new Color(.26f,.43f,.29f,0), new Color(.72f,.59f,.38f,0),
                                            Smooth(.24f,.71f, .6f * parcel + .4f * grove));
                    Color stone = Color.Lerp(new Color(.27f,.31f,.34f,0), new Color(.53f,.44f,.32f,0), grove);
                    Color ground = Color.Lerp(stone, soil, Smooth(.57f,.91f,n.y));
                    if (shelfMap != null && shelfMap.Wilds)
                    {
                        float wet = Hollow(shelfMap.Dress(side < 0 ? 0 : 1),point.x,z);
                        float amount = (1-Smooth(2,13,Clearance(point.x*side,z))) * Smooth(.92f,.99f,n.y);
                        Color meadow = Color.Lerp(new Color(.71f,.57f,.35f,0),
                            new Color(.21f,.43f,.32f,0),Smooth(.28f,.71f,wet));
                        ground = Color.Lerp(ground,meadow,amount*.74f);
                    }
                    if (field > 0)
                    {
                        float path = FieldTrack(x,z);
                        float rim = Mathf.Abs(h - Tier * Mathf.Round(h / Tier));
                        float crop = Smooth(.32f,.59f,parcel + .21f * (grove - .5f));
                        farm = field * (.15f + .84f * crop) * (1 - Smooth(.08f,.49f,rim)) * (1 - path);
                        float cut = Smooth(.14f,.64f,rim) * (1 - Smooth(.67f,1.14f,rim));
                        Color verge = Color.Lerp(new Color(.29f,.48f,.22f,0),
                            new Color(.85f,.75f,.41f,0), crop);
                        ground = Color.Lerp(ground,verge,field * Smooth(.72f,.97f,n.y));
                        ground *= 1 - .32f * field * cut;
                        ground = Color.Lerp(ground,new Color(.92f,.74f,.48f,0),field * path * path);
                    }
                    if (districts && side > 0 && x < 36 && z < -150 && z > -225)
                    {
                        // Carry the existing rock strike through the sunny
                        // face. Moist seams below the ledges collect moss.
                        float rock = Smooth(-225,-197,z) * (1 - Smooth(-166,-150,z))
                                   * (1 - Smooth(23,34,point.x)) * Smooth(0,3,h);
                        float joint = Mathf.Repeat((h + .073f*z - .112f*point.x) * .161f,1);
                        float moss = Smooth(.24f,.74f,grove + recess) * Smooth(.44f,.87f,n.y);
                        Color ledge = Color.Lerp(new Color(.34f,.38f,.39f,0),
                            new Color(.21f,.37f,.16f,0),moss);
                        ledge *= .66f + .45f * Smooth(.06f,.44f, joint);
                        ground = Color.Lerp(ground,ledge,rock);
                    }
                    // CW-W01. Below the glasshouses the yard cut interrupts
                    // the field terraces. Dark seams carry the roadside
                    // planting back to the stone behind the uphill walk.
                    if (districts && side < 0 && x > -90 && x < -40 && z > 56 && z < 78)
                    {
                        float bank = GlasshouseCut(point);
                        float seam = StoneSeam(point);
                        ground = Color.Lerp(ground,Color.Lerp(new Color(.32f,.31f,.25f,0),
                            new Color(.13f,.24f,.14f,0),seam),bank);
                        fade = Mathf.Max(fade,bank);
                        farm *= 1 - bank;
                    }
                    ground = Color.Lerp(ground, new Color(.125f,.322f,.285f,0), drain);
                    ground *= 1 - .54f * recess;
                    // The old catchment material remains on the surrounding
                    // slopes. Mark only surveyed ground for the road mask.
                    bool surveyed = station.HasValue && Clearance(point.x * side,z) <= 8;
                    // Keep the level quay on the same continuous surface as
                    // its approach. Switching the top to wall UVs here would
                    // cross both shader cutoffs within one triangle. The wall
                    // keeps its stone tag and the surveyed lip carries the bond.
                    int p = Rock.Add(point, n, Color.Lerp(new Color(.5f,.5f,.5f,0), ground, fade),
                        new Vector4(lanes.x, lanes.y, farm, surveyed ? -2 : -1));
                    if (i == 0 || j == 0 || !Hillside(point.x,z)) continue;
                    int a = p - Depth - 2;
                    // X increases east and wire Y south. The west bank
                    // already splits NW–SE, the east bank runs in reverse.
                    if (relief && side>0) Rock.Face(a + 1, p, p - 1, a);
                    else if (side > 0) Rock.Face(a, a + 1, p, p - 1);
                    else Rock.Face(a, p - 1, p, a + 1);
                }

                // Sample the same diagonal as the terrain triangles. This lets
                // trunks leave the two-metre lattice without hanging above a
                // cultivated step or penetrating the slope uphill.
                Vector3 Vertex(int i, int j) =>
                    new Vector3(BankX(X(i), Z(j,i)), heights[i + 1, j + 1], Z(j,i));
                Vector3 Plant(int i, int j, Vector3 offset)
                {
                    float u = side * offset.x / Pitch, v = offset.z / Pitch;
                    if (u < 0) { i--; u++; }
                    if (v < 0) { j--; v++; }
                    Vector3 a = Vertex(i,j), c = Vertex(i + 1, j + 1);
                    if (relief && side>0)
                    {
                        var se=Vertex(i+1,j);
                        var nw=Vertex(i,j+1);
                        return u+v<=1 ? a*(1-u-v)+se*u+nw*v : c*(u+v-1)+se*(1-v)+nw*(1-u);
                    }
                    Vector3 b = u > v ? Vertex(i + 1, j) : Vertex(i, j + 1);
                    return a * (1 - Mathf.Max(u,v)) + b * Mathf.Abs(u - v) + c * Mathf.Min(u,v);
                }

                if (shelfMap != null && column == 0)
                {
                    // Join the exposed cut to the waterline. Stop at the old
                    // upper seam unless the quay overhangs it, so the original
                    // vertical backing never competes for the same pixels.
                    Vector3 Foot(Vector3 lip,out Vector3 rim)
                    {
                        rim=new Vector3(RiverToe(side,lip.z,mouth,free,shelfMap),0,lip.z);
                        return new Vector3(lip.x,Mathf.Abs(lip.x-rim.x)>.001f ? -6 : 0,lip.z);
                    }
                    for (int j = 0; j < Depth; j++)
                    {
                        Vector3 a = Vertex(0,j), b = Vertex(0,j+1);
                        if (b.z>mouth) break;
                        if (Mathf.Max(a.y,b.y) <= 0) continue;
                        if (side < 0) (a,b) = (b,a);
                        float gap = LipGap((a.z+b.z)*.5f);
                        uint paint = upper && gap < Pitch ? 0x01847c74u : 0x847c74u;
                        Vector3 footA=Foot(a,out var toeA), footB=Foot(b,out var toeB);
                        if (a.y <= 0) Rock.Triangle(a, footB, b, paint);
                        else if (b.y <= 0) Rock.Triangle(a, footA, b, paint);
                        else Rock.Quad(a, footA, footB, b, paint);
                        if (shelfMap.FreeBanks)
                        {
                            // On an inside bend, close the shelf back to
                            // the wet rock below the deck girders. Clip the
                            // join where the two surveyed edges intersect.
                            float da=side*(a.x-toeA.x), db=side*(b.x-toeB.x);
                            // Dip the rock from under the straight bridge shoe
                            // into the irregular bench. Leave the rated edge
                            // and the vertical bearing above PermitBed intact.
                            Vector3 Heel(Vector3 p,float d) => new Vector3(p.x,
                                Mathf.Min(p.y*.61f,d*(.63f+.15f*Mathf.Sin(.34f*p.z+side))),p.z);
                            if (da>0 && db>0)
                                Rock.Quad(Heel(a,da),toeA,toeB,Heel(b,db),0x847c74);
                            else if (da>0 || db>0)
                            {
                                var meeting=Vector3.Lerp(toeA,toeB,da/(da-db));
                                if (da>0) Rock.Triangle(Heel(a,da),toeA,meeting,0x847c74);
                                else Rock.Triangle(meeting,toeB,Heel(b,db),0x847c74);
                            }
                        }

                        // CU-W01 trailing plants take root in damp cracks in
                        // the lip. Leave the full public landing, its blend
                        // and a clear strip inland of every root untouched.
                        if (!upper || gap < 3 || a.y <= 0 || b.y <= 0 ||
                            Mathf.Min(a.z,b.z) < crest || Mathf.Max(a.z,b.z) > end-stationMetres ||
                            Mathf.Max(side*a.x,side*b.x) > near-2) continue;
                        int district = shelfMap.Dress(side < 0 ? 0 : 1);
                        float damp = Hollow(district,(a.x+b.x)*.5f,(a.z+b.z)*.5f);
                        if (damp < .42f) continue;
                        var seam = new Random(unchecked(district*173 + row*7537 + j*739));
                        int clumps = damp > .62f ? 2 : 1;
                        for (int k = 0; k < clumps; k++)
                        {
                            // This segment belongs to the rendered surface.
                            // Interpolate in 3D so a bend cannot detach a root.
                            var root = Vector3.Lerp(a,b,(k + seam.Next(16,85)*.01f)/clumps);
                            float size = seam.Next(63,113)*.01f;
                            var lean = Quaternion.AngleAxis(side*seam.Next(20,49),Vector3.forward);
                            var turn = Quaternion.Euler(0,seam.Next(360),0);
                            var stretch = new Vector3(1.18f,.39f+.53f*damp,1.03f)*size;
                            leaves.AddStand(k == 1 && seam.Next(4) == 0 ? "NurseryBloom" : "NurseryGreen",
                                Matrix4x4.TRS(root-Up(.065f),lean*turn,stretch));
                        }
                    }
                }

                // Out beyond the working ground the hillside shelter belts
                // follow moisture and the lee of each cut. Never put a tall
                // crown inside the surveyed margin, even on a narrowed turn.
                if (shelfMap != null && shelfMap.Frontier)
                {
                    var seed = new Random(2731 + side * 59 + row * 73 + column * 569 +
                        shelfMap.Dress(side < 0 ? 0 : 1));
                    float Draw(float a, float b) => Mathf.Lerp(a,b,(float)seed.NextDouble());
                    for (int i = 1; i < width; i++)
                    for (int j = 1; j < Depth; j++)
                    {
                        var p = Plant(i,j,new Vector3(Draw(-.96f,.96f),0,Draw(-.96f,.96f)));
                        if (p.z>=mouth-12) continue;
                        float gap = PlantClearance(side * p.x, p.z);
                        if (shelfMap.Wilds && gap >= 4.5f && gap < 16 &&
                            p.z > gateToe+5 && p.z < end-stationMetres+9 && p.y > -.1f)
                        {
                            // Paired canopy/wood on the unwalkable shoulder,
                            // rooted by actual mesh barycentrics. Near the
                            // water, the lee of a bend favours broad crowns.
                            float hollow = Hollow(shelfMap.Dress(side<0 ? 0 : 1),p.x,p.z);
                            float edge = Smooth(.31f,.67f,hollow);
                            bool shore = side*p.x < near && p.z > crest;
                            bool shoulder = p.z < crest || gap < 9;
                            if ((shore || shoulder) && Draw(0,1) < edge*.76f)
                            {
                                float spread = Draw(.73f,1.42f);
                                leaves.AddStand(seed.Next(7)==0 ? "NurseryBloom" : "NurseryGreen",
                                    Matrix4x4.TRS(p-Up(.08f),Quaternion.Euler(0,Draw(0,360),0),
                                        new Vector3(1.45f,Draw(.76f,1.2f),1.29f)*spread));
                                if (Draw(0,1) < (shore ? .36f : .19f))
                                {
                                    float ht = Draw(3.5f,7.4f);
                                    Crown(Rock,leaves,p-Up(.12f),shore ? 1 : 0,ht,Draw(0,360),.89f);
                                }
                                continue;
                            }
                        }
                        if (gap < 6 || gap > 42 || p.y < .4f || p.y > 53 || FieldEdge(p.x,p.z) < 6) continue;
                        float fold = Mathf.PerlinNoise(53 + p.x*.044f, 23 + p.z*.038f);
                        float density = Smooth(.36f,.69f,fold) * (1 - Smooth(24,42,gap));
                        if (Draw(0,1) > .29f * density) continue;
                        float h = Draw(3.1f,7.6f) * (.68f + density * .58f);
                        leaves.AddStand(seed.Next(7) == 0 ? "LarchWide" : "Fir",
                            Matrix4x4.TRS(p - Up(.19f),Quaternion.Euler(0,Draw(0,360),0),Vector3.one*h));
                    }
                }

                // Append new geometry only after the shared lattice closes.
                // Draw the near verge before distant scatter, so switching off
                // either district cannot re-seed trees beside the two roads.
                if (column == 0 && (row == 0 || row == -1)) Roadside(side,row,shelfMap);
                for (int i = 1; i <= width; i++)
                for (int j = 1; j <= Depth; j++)
                {
                    float x = X(i), z = Z(j,i);
                    float distance = Mathf.Max(Mathf.Abs(x), Mathf.Abs(z - 13));
                    // CU-W01. Group the broad crowns in the lee of each
                    // cut and let low scrub trail over the bare rock. Keep
                    // the landing and the approaches to the arches clear.
                    if (districts && side > 0 && x <= 24 && z >= -206 && z <= -158
                        && !occupied[i + 1,j + 1])
                    {
                        Vector3 toe = Plant(i,j,Radial(Unit() * 6.28f) * .84f);
                        float pocket = Mathf.PerlinNoise(25 + .039f*x, 45 + .049f*z);
                        if (toe.x < 23.8f && Unit() < .28f + .62f * pocket)
                        {
                            if (z <= -164 && toe.y < 18.3f && pocket > .45f && Unit() < .44f)
                                Broadleaf(toe - Up(.23f), Range(3.68f,6.08f), Unit() < .08f);
                            else Bush(toe - Up(.14f), Range(1.25f,2.66f), Unit() < .08f);
                        }
                        continue;
                    }
                    if (FieldEdge(x,z) < 7 || occupied[i + 1,j + 1] || distance > 267 || Mathf.Abs(x) < 20 ||
                        (Mathf.Abs(x) < 71 && Mathf.Abs(z - 13) < 47)) continue;
                    float h = heights[i + 1,j + 1];
                    float dx = heights[i + 2,j + 1] - heights[i,j + 1];
                    float dz = heights[i + 1,j + 2] - heights[i + 1,j];
                    float slope = Mathf.Sqrt(dx * dx + dz * dz) / (2 * Pitch);
                    Vector3 root = new Vector3(BankX(x,z), h, z);
                    float gap = RoadGap(Routes(root.x, z));
                    if (gap < 9.4f || Mathf.Abs(root.x) < 12) continue;
                    float farm = farms[i + 1,j + 1];
                    float drain = drains[i + 1,j + 1];
                    if (FieldTrack(x,z) > .25f) continue;
                    // The newer, steeper bench runs across the old contour.
                    // Its interrupted courses would leave isolated end caps.
                    bool cut = districts && side < 0 && z >= 56 && z <= 76 &&
                               root.x <= -43 && root.x >= -88;
                    if (!cut && farm > .68f && distance < 128 && gap > 12 && h < 13)
                    {
                        Vector3 a = Vertex(i - 1,j - 1), c = root;
                        TerraceWall(a, Vertex(i - 1,j), c);
                        TerraceWall(a, c, Vertex(i,j - 1));
                    }

                    // A common strike and dip link the exposed lips, matching
                    // the stone grain on the hillside material. Leave intact
                    // runs of bare earth between successive layers.
                    if (slope > .72f && distance < 169 && gap > 13 && farm < .46f)
                    {
                        float bed = Mathf.Repeat((h + z * .073f - x * .112f) * .161f, 1);
                        if (bed < .21f && Unit() < .78f)
                        {
                            float yaw = Mathf.Atan2(side * dx, -dz);
                            float span = Range(1.81f, 4.37f);
                            float size = Range(.71f, 1.54f);
                            Slab(root - Up(.86f * size), span, 1.41f * size, size * .68f,
                                 yaw, Granite(Mathf.FloorToInt(h / 6)), 7);
                            Slab(root + Radial(yaw) * (.37f * span) - Up(.07f * size),
                                 span * .71f, size * .68f, size * .56f, yaw + .09f, 0x938f81, 6);
                        }
                        continue;
                    }
                    if (slope > .82f || h > 49) continue;
                    float shelter = Mathf.PerlinNoise(18 + x*.026f, 79 + z*.021f);
                    if (farm > .58f)
                    {
                        // Plant a pair of orchard rows on alternate levels.
                        // Other parcels retain their long open furrows.
                        int level = Mathf.RoundToInt(h / Tier);
                        if (slope < .15f && (level + (side > 0 ? 1 : 0)) % 2 == 0 &&
                            (i + level) % 2 == 0 && j % 2 == 1 && Unit() < .92f)
                        {
                            Vector3 drift = Radial(x * .73f + z * .51f) * .68f;
                            Orchard(Plant(i,j,drift) - Up(.11f), Range(2.42f, 3.47f));
                        }
                        continue;
                    }

                    // Denser mixed groves at the edge of a wash give way to
                    // occasional scrub at its rocky centre. Preserve open
                    // meadow in sunlit breaks and along both road shoulders.
                    float fringe = Smooth(.11f,.44f,drain) * (1 - Smooth(.59f,.9f,drain));
                    float density = Smooth(.414f,.687f,shelter + .24f * fringe);
                    density *= (1 - Smooth(128,260,distance)) * (1 - .84f * drain * drain);
                    // Retain gaps between upland copses as the lowered outer
                    // slopes enter the planting range. Expose the ridgeline.
                    density *= 1 - .78f * Smooth(82, 145, distance) * Smooth(10, 23, h);
                    float chances = distance < 111 ? .39f : .25f;
                    // Narrow conifers on the opposite back slopes obscure
                    // the shallows in an unbroken stand. Spend fewer roots
                    // there and group spreading trees on the damper folds.
                    bool bottom = distance > 102 && distance < 216 && Mathf.Abs(x) < 84 &&
                                  z * side > 0 && h < 15;
                    if (bottom) chances *= .52f + .19f * density;
                    if (Unit() < density * chances + .004f)
                    {
                        float height = Range(3.63f, 8.84f) * (.64f + density * .53f);
                        Vector3 foot = Plant(i,j,Radial(Unit() * 6.28f) * Range(.19f,.93f)) - Up(.18f);
                        if (bottom && Unit() < .17f + .36f * fringe)
                            Broadleaf(foot,height * .87f,Unit() < .13f);
                        else if (distance < 129 && Unit() < .19f + .41f * fringe)
                            Broadleaf(foot, height * .79f, Unit() < .18f);
                        else Fir(foot, height, shelter < .51f && drain < .32f);
                    }
                    else if (distance < 124 && Unit() < .23f * fringe + .054f * density)
                        Bush(root - Up(.06f), Range(.62f, 1.56f), Unit() < .08f);
                }
                if (row == 0 || row == -1)
                {
                    if (column < 2) PassWalls(side, column, row == -1 ? -1 : 1);
                }
                // Join the exposed ledges to the grassland rather than
                // lining the rim with trees. Root each outcrop and clump on
                // its own ground triangle and keep the works apron open.
                if (districts && column == 0 && row >= -2 && row <= 1)
                for (int j = 0; j < Depth; j++)
                for (int i = 0; i < 13; i++)
                {
                    float z = Z(j), reach = z * side;
                    bool gate = side < 0 && z >= 59 && z <= 78;
                    if (!gate && (reach < (side < 0 ? 49 : 61) || reach > 151)) continue;
                    Vector3 p = Plant(i,j,new Vector3(side * Range(.13f,1.88f),0,Range(.12f,1.87f)));
                    if (gate)
                    {
                        // CW-W01. The path doubles back above the office.
                        // Hold the road width clear and dress its lower face.
                        if (p.x > -34 || p.x < -39.4f || p.z < 69 || p.z > 78) continue;
                        float behind = -.819f * (p.x + 26.45f) + .574f * (p.z - 75.2f);
                        if (behind < 5.6f) continue;
                    }
                    else if (side < 0 && p.z < -110.2f && p.z > -140 && p.x > -28 && p.x < -4) continue;
                    float damp = Mathf.PerlinNoise(7 + p.x * .16f,21 + p.z * .097f);
                    float shelf = gate ? 1 : 1 - Smooth(3,13,i);
                    if (Unit() > shelf * Smooth(.08f,.61f,damp)) continue;
                    float h = side < 0 && reach > 88 ? .72f : 1;
                    if (side > 0 && reach > 103) h = .68f;
                    if (gate || (i < 7 && Unit() < .21f))
                    {
                        float rise = h * Range(.54f,1.28f);
                        Slab(p - Up(.51f * rise), h * Range(.73f,1.84f), rise, .83f * rise,
                            Range(.89f,1.58f), Granite(random.Next(6)), 6);
                        p += Up(.34f * rise);
                    }
                    bool dry = Unit() < (gate ? .41f : .16f);
                    if (Unit() < .63f) Bush(p - Up(.11f), h * Range(.63f,1.66f), dry);
                    else Sedge(p - Up(.08f), h * Range(.52f,1.11f), dry, 8);
                }
                if (districts && column == 0 && side < 0 && (row == -1 || row == -2))
                {
                    // The inland band breaks into outcrops towards the hall.
                    // Leave a clear sightline through the scrub to the belt.
                    for (int j = 0; j < Depth; j++)
                    {
                        float z = Z(j);
                        if (z < -110 || z > -86) continue;
                        int bed = Mathf.RoundToInt(2.7f + 1.65f * Mathf.Sin(.292f * z));
                        for (int i = 0; i < 9; i++)
                        {
                            Vector3 q = Plant(i,j,new Vector3(Range(-1.73f,-.19f),0,Range(.15f,1.88f)));
                            if (i == bed && Unit() < .77f)
                            {
                                Slab(q - Up(.53f),Range(1.45f,2.73f),Range(.82f,1.33f),
                                    Range(.61f,.91f),Range(.64f,1.33f),0x998f7b,7);
                                q = crown[2];
                            }
                            if (i <= 5 || Unit() < .32f)
                            {
                                Fern(q - Up(.07f),Range(.55f,1.18f),j+i);
                                Sedge(q - Up(.06f),Range(.39f,.86f),i%3 == 0,10);
                            }
                            if ((z == -106 && i == 0) || (z == -104 && i == 8) || (z == -94 && i == 4))
                            {
                                Vector3 trunk = q + Up(Range(1.38f,2.16f));
                                RidgeGrove.Limb(Rock,q-Up(.29f),trunk,.102f,.64f,i+37);
                                for (int arm = 0; arm < 4; arm++)
                                {
                                    Vector3 tip = trunk + Radial(arm*2.4f+i)*Range(.43f,1.04f) + Up(Range(.13f,.79f));
                                    RidgeGrove.Limb(Rock,trunk,tip,.061f,.44f,i*7+arm);
                                    RidgeGrove.Crown(leaves,tip,Range(.88f,1.48f),j*11+arm);
                                }
                            }
                        }
                    }
                }
                // Return the planted bank around the exposed southern end
                // of the east promenade. Leave the paving, apartment access
                // and the open strip between the two lines of trees clear.
                if (districts && side > 0 && column == 0 && row == -1)
                for (int j = 26; j <= 32; j++)
                for (int i = 4; i <= 28; i++)
                {
                    Vector3 root = Plant(i,j,new Vector3(Range(.13f,1.87f),0,Range(.13f,1.87f)));
                    bool corner = root.x > 22 && root.x < 38 && root.z > -47 && root.z < -43;
                    float lane = -37.6f + 1.15f * Mathf.Sin(root.x * .42f);
                    if (!corner && (Mathf.Abs(root.z - lane) > 1.38f || Unit() < .31f)) continue;
                    if (corner && root.z > -46.6f && Unit() < .39f)
                    {
                        Slab(root - Up(.37f),Range(.86f,1.41f),.82f,.67f,
                            Range(-.3f,.26f),0x8b8a72,7);
                        root = crown[3];
                    }
                    Fern(root - Up(.08f),Range(.59f,.97f),j+i);
                    if (i % 2 == 0) Bush(root - Up(.12f),Range(.73f,1.29f),false);
                    else Sedge(root - Up(.05f),.45f,true,8);
                }
                // Low strips of willow follow the alluvial folds beyond the
                // viaduct, with open ground between belts and below the rail.
                if (!station.HasValue && column == 0 && side > 0 && row == 1)
                for (int j = 23; j < Depth; j++)
                for (int i = 2; i < 21; i++)
                {
                    Vector3 q = Plant(i,j,new Vector3(Range(.1f,1.86f),0,Range(.1f,1.86f)));
                    if (q.x < 30 || q.x > 60) continue;
                    float strand = Mathf.Sin(.36f * q.x - .21f * q.z + q.y * 1.35f);
                    if (strand < .08f || Unit() > .58f) continue;
                    if (strand > .85f && Unit() < .49f)
                        Slab(q - Up(.6f),Range(1.38f,2.81f),1.08f,.87f,.53f,0x878772,6);
                    else Bush(q - Up(.17f),Range(.84f,2.11f),Unit() < .12f);
                }
                // Use the existing rooted nursery meshes without their pots.
                // A private stream leaves the original woodland layout intact.
                if (column < 2 && (row == -1 || row == 0))
                {
                    var seed = new Random(8261 + 103 * side + 347 * column + 57 * row);
                    float Draw(float lo, float hi) => Mathf.Lerp(lo,hi,(float)seed.NextDouble());
                    Vector3 Ground(float d, float z)
                    {
                        int i = Mathf.FloorToInt((d - Bank - 80 * column) / Pitch);
                        int j = Mathf.FloorToInt(z / Pitch) - row * Depth;
                        return Plant(i,j,new Vector3(side * d - X(i),0,z - Z(j)));
                    }
                    void Sprig(Vector3 p, float h, bool flower)
                    {
                        var scale = new Vector3(Draw(.91f,1.32f),1,Draw(.83f,1.14f)) * h;
                        leaves.AddStand(flower ? "NurseryBloom" : "NurseryGreen",Matrix4x4.TRS(
                            p - Up(.044f*h),Quaternion.Euler(0,Draw(0,360),0),scale));
                    }

                    // Outside the play shelf. Low breaks in the grass soften
                    // the ramp cheeks without crossing either 4 m landing.
                    if (column == 0)
                    for (float d = 21.4f; d < 64; d += Draw(.33f,.77f))
                    {
                        if (Mathf.Abs(d - 43) < 3.4f) continue;
                        float bend = Mathf.Sin(.44f*d + row - side);
                        if (bend + Draw(-.57f,.38f) < -.42f) continue;
                        float z = (row < 0 ? -9 : 35) + .26f*bend + Draw(-.15f,.15f);
                        Sprig(Ground(d,z),Draw(.28f,.49f),side > 0 && seed.Next(5)==0);
                    }

                    // Follow each pass beyond the yard. Leave gaps by the
                    // markers and let the verge run around the wall ends.
                    for (float d = column == 0 ? 57 : 90; d < (column == 0 ? 90 : 118); d += Draw(.73f,1.66f))
                    {
                        Vector2 lanes = Routes(side*d,0);
                        float shoulder = 5.66f - 1.78f * Smooth(56,126,d);
                        for (int strip = 0; strip < 4; strip++)
                        {
                            float centre = strip < 2 ? -lanes.x : -lanes.y;
                            float dir = strip % 2 == 0 ? -1 : 1;
                            bool outer = strip == 0 || strip == 3;
                            if (outer && d < 67) continue;
                            float band = Mathf.Sin(d*.37f + side + strip*2.8f);
                            if (band + Draw(-.43f,.4f) < -.38f) continue;
                            float gap = shoulder + (outer ? Draw(2.05f,3.63f) : Draw(-.23f,1.67f));
                            float z = centre + dir * gap;
                            if (FieldEdge(d,z) < 1 || Mathf.FloorToInt(z/100) != row || RoadGap(Routes(side*d,z)) < 4) continue;
                            Sprig(Ground(d,z),Draw(.37f,.78f) + .37f*Mathf.Max(0,band),seed.Next(11)==0);
                        }
                    }

                    // Only the exposed face between the collector rear and
                    // the west greenhouse. Keep the switchback and its view
                    // across the workshops clear. Root on the real triangles.
                    if (districts && side < 0 && row == 0 && column == 0)
                    for (int j = 29; j < 37; j++)
                    for (int i = 18; i < 38; i++)
                    {
                        Vector3 foot = Plant(i,j,new Vector3(-Draw(.22f,1.8f),0,Draw(.2f,1.8f)));
                        float clump = GlasshouseCut(foot) * (.27f + .73f * StoneSeam(foot));
                        if (clump < Draw(.12f,.75f) || foot.x > -47.4f) continue;
                        float size = Draw(.78f,1.55f) * (.65f + .45f * clump);
                        Sprig(foot,size,false);
                        Vector3 q = Plant(i,j,new Vector3(-Draw(.1f,1.89f),0,Draw(.11f,1.89f)));
                        if (q.x < -47) Sprig(q,size * Draw(.46f,.81f),seed.Next(9)==0);
                        if (foot.x < -51 && foot.z < 69 && clump > .68f && seed.Next(4)==0)
                            leaves.AddStand(seed.Next(4)==0 ? "LarchWide" : "FirWide",
                                Matrix4x4.TRS(foot,Quaternion.Euler(0,Draw(0,360),0),Vector3.one*Draw(2.65f,4.73f)));
                    }
                }
                if (shelfMap?.Flanks==true && column==2 && row==-1)
                {
                    // The ravine continues outside the playable coast. Root
                    // groves on the actual triangles of its broken shoulders.
                    // Nothing here adds a road, obstacle or simulation actor.
                    float seam=shelfMap.LandMargin*.001f;
                    float apronEnd=(shelfMap.MainY-shelfMap.Bottom)*.001f;
                    var seed=new Random(shelfMap.Dress(side<0 ? 0 : 1)+137791);
                    float Draw() => (float)seed.NextDouble();
                    for (int j=2;j<Depth-2;j++)
                    for (int i=3;i<width-2;i++)
                    {
                        float z=Z(j,i);
                        float r=Mathf.Abs(X(i));
                        if (z>=apronEnd-10 || r<seam-35) continue;
                        var p=Plant(i,j,new Vector3(side*Pitch*Draw(),0,Pitch*Draw()));
                        if (p.y<ValleyFall.Water+.32f) continue;
                        float run=Mathf.Abs(Vertex(i+1,j).y-Vertex(i,j).y);
                        float lift=Mathf.Abs(Vertex(i,j+1).y-Vertex(i,j).y);
                        float grade=Mathf.Max(run,lift)/Pitch;
                        float fault=Mathf.PerlinNoise(29+.046f*p.x+.023f*z,31+z*.064f);
                        float wet=1-Smooth(-1,5,p.y);
                        if (grade>1.35f || fault+wet*.18f<.35f) continue;
                        bool crown=grade<.63f && p.y>-1 && Draw()<.38f*fault;
                        if (!crown && Draw()>fault*.92f) continue;
                        float size=crown ? 4.3f+7*Draw() : .42f+1.68f*Draw();
                        string species=crown ? Draw()<.21f ? "LarchWide" : "FirWide"
                            : Draw()<.23f ? "NurseryBloom" : "NurseryGreen";
                        leaves.AddStand(species,Matrix4x4.TRS(p-Up((crown ? .08f : .17f)*size),
                            Quaternion.Euler(0,360*Draw(),0),size*Vector3.one));
                    }
                }
                if (tidal)
                {
                    // Escarpment seeds the original slopes before the side
                    // returns are cut. Clip the actual jittered roots at the
                    // same boundary as their supporting faces. Finish both
                    // batches here so dry neighbours keep every seeded draw
                    // and split wood/leaf stands disappear together.
                    bool Clipped((string key, Matrix4x4 pose) plant) =>
                        !Hillside(plant.pose.m03,plant.pose.m23);
                    leaves.Plants?.RemoveAll(Clipped);
                    Rock.Plants?.RemoveAll(Clipped);
                }
                return new Outcrop($"Watershed {side} {column} {row}", Rock, leaves);
            }

            private static float GlasshouseCut(Vector3 p) =>
                Smooth(56,62,p.z) * (1-Smooth(70,76,p.z)) *
                Smooth(43,50,-p.x) * (1-Smooth(79,88,-p.x));

            private static float StoneSeam(Vector3 p)
            {
                float strike = p.y + .073f*p.z - .112f*p.x;
                float fault = Mathf.PerlinNoise(53 + .14f*p.x,17 + .12f*p.z);
                return Smooth(-.36f,.81f,Mathf.Sin(strike * 1.94f + 3.7f*fault));
            }

            // CW-W01: short lengths of stone revetment follow the exposed
            // terrace fronts. Trace the contour through each actual triangle,
            // so the cap meets its neighbour even across a terrain tile seam.
            private void TerraceWall(Vector3 a, Vector3 b, Vector3 c)
            {
                float low = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                float high = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                int tier = Mathf.FloorToInt((high + .95f) / Tier);
                float datum = tier * Tier - .95f;
                if (tier < 1 || datum <= low || datum >= high || high - low < .12f) return;
                if ((a.y < datum) == (b.y < datum)) (a,c) = (c,a);
                else if ((a.y < datum) == (c.y < datum)) (a,b) = (b,a);
                Vector3 start = Vector3.Lerp(a,b,(datum - a.y) / (b.y - a.y));
                Vector3 end = Vector3.Lerp(a,c,(datum - a.y) / (c.y - a.y));
                if ((end - start).sqrMagnitude < .0004f) return;
                Rock.Beam(start + Up(.33f), end + Up(.33f), .67f, 1.46f, 0x79796d);
                Rock.Beam(start + Up(1.09f), end + Up(1.09f), .75f, .16f, 0xb7b097);
            }

            // CW-W01 stone retaining courses and occasional way markers.
            // The raised outside edge follows the actual grid's road grade.
            // Stop each run at the tile boundary to retain tight draw bounds.
            private void PassWalls(int side, int column, int route)
            {
                int first = column == 0 ? 70 : 90;
                int end = column == 0 ? 90 : 166;
                Vector3 Edge(int d)
                {
                    float x = side * d;
                    Vector2 lines = Routes(x, 0);
                    float z = -(route > 0 ? lines.y : lines.x);
                    float halfWidth = 4.85f - 1.78f * Smooth(56, 126, d);
                    return new Vector3(x, Relief(x, z, out _, out _), z + route * (halfWidth + .81f));
                }
                for (int d = first; d < end; d += 2)
                {
                    Vector3 a = Edge(d), b = Edge(d + 2);
                    if (FieldEdge(a.x,a.z) < 2 || FieldEdge(b.x,b.z) < 2) continue;
                    Vector3 middle = (a + b) * .5f;
                    Vector3 normal = Vector3.forward * route;
                    float behind = Relief(middle.x, middle.z + route * 6, out _, out _);
                    if (behind > middle.y + .95f)
                    {
                        int courses = Mathf.Clamp(Mathf.CeilToInt((behind - middle.y) * .49f),2,6);
                        for (int layer = 0; layer < courses; layer++)
                        {
                            Vector3 offset = Up(.34f * layer) + normal * (.101f * layer + .15f);
                            Rock.Beam(a + offset, b + offset, .87f, .38f, Granite(d + layer));
                        }
                        Vector3 cap = Up(.34f * courses - .1f) + normal * (.101f * courses + .07f);
                        Rock.Beam(a + cap, b + cap, 1.06f, .16f, 0xbab39a);
                    }
                    else
                    {
                        Rock.Beam(a,b,.53f,.44f,0x807f73);
                        Rock.Beam(a + Up(.26f),b + Up(.26f),.57f,.091f,0xbab39a);
                    }
                    if (d % 8 != 0) continue;
                    Vector3 marker = a - normal * .54f;
                    Rock.Pipe(marker - Up(.24f), marker + Up(1.19f), .086f, 0x564e41, 6);
                    Rock.Pipe(marker + Up(.91f), marker + Up(1.08f), .092f, 0x99ffbf52, 6);
                }
            }

            // Ridge-only hillside trees. Keep the old 3 + 21 * 3 random
            // draws even though the branch shapes now live in the assets.
            // Earlier or later draws would move every following root.
            private void Fir(Vector3 root, float height, bool larch)
            {
                float heading = Range(0, 6.28f);
                float phase = Range(0, 6.28f);
                float spread = Range(.14f, .255f);
                for (int k = 0; k < 21; k++)
                {
                    Unit(); // turn
                    Unit(); // size
                    Unit(); // droop
                }

                // Select the nearest crown width with a little variation at
                // the boundaries. Uniform scale preserves trunk proportions.
                float width = spread + .005f * Mathf.Sin(phase + root.z);
                string key = width < .178f ? (larch ? "LarchSlim" : "FirSlim") :
                             width < .217f ? (larch ? "Larch" : "Fir") :
                                             (larch ? "LarchWide" : "FirWide");
                // Radial(heading) turns +X toward +Z, negative yaw in Unity.
                Quaternion yaw = Quaternion.AngleAxis(-heading * Mathf.Rad2Deg, Vector3.up);
                leaves.AddStand(key, Matrix4x4.TRS(root, yaw, Vector3.one * height));
            }

            private void Orchard(Vector3 root, float height)
            {
                // A low pruned fork gives the production trees a distinct
                // silhouette against the wild broadleaf canopy in the gullies.
                Vector3 fork = root + Up(.42f * height);
                Rock.Pipe(root - Up(.23f), fork, .092f, 0x553d2c, 5, .78f, false);
                Vector3 spread = Radial(Range(-.44f,.44f)) * (.21f * height);
                bool amber = Unit() < .13f;
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 crown = fork + side * spread + Up(Range(.12f,.2f) * height);
                    Rock.Pipe(fork, crown, .059f, 0x624935, 5, .64f, false);
                    Bush(crown, height * Range(.33f,.42f), amber);
                }
            }

            private void Broadleaf(Vector3 root, float height, bool amber)
            {
                float angle = Unit() * 6.28f;
                Vector3 fork = root + Up(height * (.39f + .072f * Mathf.Cos(angle))) + Radial(angle) * (height * .075f);
                int seed = Mathf.RoundToInt(113 * root.x + 283 * root.z);
                bool near = Mathf.Abs(root.z - 13) < 78 && Mathf.Abs(root.x) < 81;
                if (near) RidgeGrove.Limb(Rock,root - Up(.53f),fork,height * .027f,.69f,seed);
                else Rock.Pipe(root - Up(.53f), fork, height * .029f, 0x534836, 7, .69f, false);
                float phase = Range(0, 6.28f);
                for (int i = 0; i < 6; i++)
                {
                    Vector3 d = Radial(phase + 2.4f * i);
                    Vector3 end = fork + (d * Range(.14f,.31f) + Up(Range(.14f,.41f))) * height;
                    if (near) RidgeGrove.Limb(Rock,fork,end,height * .014f,.33f,seed * 31 + i);
                    else Rock.Pipe(fork, end, height * .017f, 0x635542, 5, .26f, false);
                    uint heart = amber ? 0x594228u : 0x293721u;
                    for (int j = 0; j < 6; j++)
                    {
                        Vector3 limb = Radial(phase + 2.4f * j + i) * Range(.14f,.27f) + Up(Range(.02f,.19f));
                        Vector3 wing = Vector3.Cross(limb, Vector3.up) * .65f + Up(Range(-.11f,.11f));
                        uint tip = amber ? (j % 2 == 0 ? 0xc79b43u : 0x938231u) :
                            (j % 2 == 0 ? 0x99a343u : 0x6b8640u);
                        RidgeGrove.Spray(leaves,end,limb * height,wing * height,.058f * height,
                            heart,tip,.29f,1);
                        if (near && j % 2 == 0)
                            RidgeGrove.Spray(leaves,end,(limb * .72f + Up(.13f)) * height,
                                wing * (.68f * height),.031f * height,heart,tip,.24f,1);
                    }
                }
            }

            private void Roadside(int side, int row, RidgeMap? survey)
            {
                // Keep the inhabited pads and the navigable shelf empty.
                // Only low broken verge growth fits next to the traffic lanes.
                for (int i = 0; i < 360; i++)
                {
                    float x = Range(10.87f,66);
                    float z = row < 0 ? Range(-9,-5.3f) : Range(5.36f,34.5f);
                    if (x < 46 && z > 4 && z < 22) continue;
                    float gap = DistanceToSpan(z);
                    if (gap < 5.45f || Mathf.Abs(x - 18.5f) < 4.4f ||
                        (Mathf.Abs(x - 43) < 4 && (z < 0 || z > 26))) continue;
                    if ((side < 0 && x < 34 && x > 16 && z < 4) ||
                        (side > 0 && x > 24 && x < 40 && z < 1)) continue;
                    var p = new Vector3(side*x,-.024f,z);
                    if (survey?.Relief==true) p.y+=survey.Terrace(p.x,z);
                    float damp = Meadow(p.x,z);
                    if (damp > .29f)
                        GrassBed(p, 1.26f, .54f, Range(.21f,.42f), Range(-.28f,.28f), damp < .51f, 9);
                    if (gap > 6 && i % 4 == 1)
                        Chip(p, Range(.059f,.19f));
                }
                if (row != 0 || survey?.Wilds==true) return;
                // High, spreading shade trees bracket the town entrances.
                // Leave the playable road deck and both settlements clear.
                for (int k = 0; k < 6; k++)
                {
                    float x = 62 + k * 1.33f;
                    float z = 13 + Mathf.Sin(k * 2.41f + side) * 3.45f;
                    var root = new Vector3(side * x,-.17f,z);
                    if (k % 2 == 0) Broadleaf(root, Range(5.2f,8.6f), k == 0);
                    else Pine(root, Range(4.8f,8.4f), 18, false, true);
                    Bush(root, 1.17f, false);
                }
            }

            // Fit fractured stone to the surveyed half-extents. Keep roots on
            // the dry side of the toe and reuse the hillside tree LODs.
            public void Cut(Vector3 centre, float across, float along)
            {
                float radius = Mathf.Min(across, along);
                float rise = Mathf.Clamp(radius * .85f, 2.1f, 4.2f);
                Slab(centre, .64f * across, rise, .64f * along, 0, Granite(random.Next(6)), 9);
                float angle = Range(0, 6);
                for (int i = 0; i < 12; i++)
                {
                    angle += Range(.39f,.66f);
                    Vector3 arm = Vector3.Scale(Radial(angle), new Vector3(across, 0, along));
                    Slab(centre + arm * .61f, .22f * across, rise * Range(.21f,.74f),
                         .21f * along, 0, Granite(i), 7);
                    float h = Mathf.Min(radius * 1.9f, Range(3.2f,7.5f));
                    string tree = i % 5 == 0 ? "LarchSlim" : "FirSlim";
                    leaves.AddStand(tree, Matrix4x4.TRS(centre + arm * Range(.69f,.82f) - Up(.08f),
                        Quaternion.Euler(0,Range(0,360),0),Vector3.one * h));
                }
            }

            public Outcrop Ridge(Site site, bool linkedTrees = false)
            {
                if (site.Height > 9) return Moraine(site);
                float yaw = Range(-.25f, .21f);
                Vector3 center = new Vector3(site.X, 0, site.Z);
                float width = site.Width, depth = site.Depth;
                Slab(center, width * .51f, site.Height * .58f, depth * .53f, yaw, 0x979990, 9);
                for (int i = 0; i < 8; i++)
                {
                    float offset = (i - 3.5f) * .193f;
                    float ridge = 1 - Mathf.Abs(offset);
                    float height = site.Height * Range(.48f, 1.11f) * ridge;
                    float radius = Range(.17f, .32f) * width;
                    Vector3 foot = center + new Vector3(width * offset, -.073f, depth * Range(-.3f, .28f));
                    Slab(foot, radius, height, depth * Range(.24f, .51f), yaw + Range(-.19f, .21f), Granite(i));
                    float rim = site.Z > 0 ? -1 : 1;
                    Slab(foot + Vector3.forward * (rim * depth * .35f), radius * .76f, height * .49f,
                         depth * .25f, yaw + .29f, Granite(i + 3), 6);
                }
                float angle = Range(0, 6);
                for (int i = 0; i < 38; i++)
                {
                    angle += 2.4f;
                    Vector3 arm = Radial(angle);
                    float distance = Range(.6f, .96f);
                    Vector3 p = center + new Vector3(arm.x * width, 0, arm.z * depth) * distance;
                    float size = site.Height * Range(.074f, .22f);
                    Slab(p, size * 1.41f, size, size * .77f, yaw + Range(-.34f, .5f), Granite(i), 6);
                    if (i % 2 == 0) Bush(p + arm * size, Range(.38f, 1.14f), Unit() < .18f);
                }
                // Allow saplings to press up against a rock wall. Offset the
                // crowns instead of lining evenly spaced trees along a crest.
                for (int i = 0; i < site.Trees; i++)
                {
                    angle += Range(1.1f, 2.94f);
                    Vector3 arm = Radial(angle);
                    float radius = Range(.59f, .99f);
                    Vector3 foot = center + new Vector3(arm.x * width, -.043f, arm.z * depth) * radius;
                    float h = Range(.9f, 1.9f) * Mathf.Min(site.Height, 6.2f);
                    if (linkedTrees)
                    {
                        // The M12 foliage group owns the full tree. Build
                        // its permanent root here, before both batches are
                        // conformed to the shelf. Consume no placement draws.
                        leaves.AddStand(Unit()<.15f ? "LarchSlim" : "Fir",
                            Matrix4x4.TRS(foot,Quaternion.Euler(0,Range(0,360),0),Vector3.one*h));
                        var crown = foot + Up(StumpHeight(h));
                        float bark = Mathf.Clamp(h * .024f, .082f, .14f);
                        RidgeGrove.Limb(Rock, foot - Up(.095f), crown, bark, .68f, i + 37);
                        for (int j = 0; j < 3; j++)
                        {
                            var run = Radial(angle + j * 2.23f);
                            var heel = foot + run * (bark * (2.86f + j * .44f));
                            Rock.Pipe(Vector3.Lerp(foot, crown, .61f - j * .081f), heel,
                                bark * .64f, j == 1 ? 0x5b4130u : 0x71543du, 6, .23f);
                        }
                        // A pale torn heart between two unequal bark teeth.
                        // Both sit inside the live stem before it is felled.
                        Rock.Pipe(crown - Up(.018f), crown + Up(.011f), bark * .59f, 0xca9659, 7, .92f);
                        for (int j = 0; j < 2; j++)
                        {
                            var tooth = arm * (j == 0 ? .49f : -.43f) * bark;
                            Rock.Pipe(crown + tooth - Up(.064f),
                                crown + tooth * 1.22f + Up(bark * (j == 0 ? .88f : .45f)),
                                bark * .26f, j == 0 ? 0x99704au : 0xecba78u, 5, .13f);
                        }
                        continue;
                    }
                    Pine(foot, h, h > 5 ? 36 : 22, Unit() < .15f);
                    if (i % 3 == 1)
                        Pine(foot + Vector3.right * .86f, h * .59f, 15, false);
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            public Outcrop Moraine(Site site, float floor = 0)
            {
                // The low camera sees through two stands to a continuous,
                // broken ridge. Broad folds define its skyline. Shorter
                // erosion channels cut across the faces toward the lowlands.
                float elevation = site.Height;
                float fold = Range(3.2f, 34.2f);
                float Surface(float x, float z)
                {
                    float warp = .31f * (Mathf.PerlinNoise(z * 3 + fold, 25 + x) - .51f);
                    float crest = x + warp + z * .24f;
                    float r = crest * crest + z * z * .78f;
                    float ridge = 1 - Smooth(.012f, 1.04f, r);
                    float high = Mathf.PerlinNoise(25 + crest * 2.78f, 84 + z * 3.21f);
                    float cut = Mathf.Abs(.49f - Mathf.PerlinNoise(fold + 6.1f * crest, 24 + z * 3.7f));
                    return elevation * ridge * (.39f + high * .99f + cut * .48f);
                }
                Vector3 Point(float x, float z) =>
                    new Vector3(site.X + x * site.Width, Surface(x, z) - .29f + floor, site.Z + z * site.Depth);
                Rock.SmoothSharedVertices = true;
                const int Cells = 24;
                const float Step = 2.74f / Cells;
                for (int j = 0; j <= Cells; j++)
                {
                    for (int k = 0; k <= Cells; k++)
                    {
                        float x = (j - Cells * .5f + Range(-.23f, .23f)) * Step;
                        float z = (k - Cells * .5f + Range(-.23f, .23f)) * Step;
                        Vector3 location = Point(x, z);
                        float sky = Mathf.Clamp01(location.y / elevation);
                        Color tint = Color.Lerp(new Color(.139f, .187f, .132f, 0),
                                                new Color(.50f, .463f, .422f, 0), sky);
                        int p = Rock.Add(location, Vector3.up, tint, new Vector4(0,0,0,-1));
                        if (j == 0 || k == 0) continue;
                        int prior = p - Cells - 2;
                        Rock.Face(prior, prior + 1, p, p - 1);
                    }
                }
                // Clumps share a hillside position. A few irregular outliers
                // break the skyline without the repeated spacing of a row.
                for (int i = 0; i < site.Trees; i++)
                {
                    float a = Range(0, 6.28f);
                    float r = Range(.38f, .99f);
                    float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r;
                    float tall = Range(.33f, .71f) * Mathf.Min(18, elevation);
                    for (int j = 0; j < 2; j++)
                    {
                        Vector3 basePoint = Point(x + j * .081f, z + j * .056f);
                        basePoint.y = Mathf.Max(-.21f, basePoint.y - .59f);
                        Pine(basePoint, j == 0 ? tall : tall * .63f, j == 0 ? 14 : 10, Unit() < .106f);
                    }
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            // Pin each fern to a stone edge. The longer outside fronds
            // hang below the upright new growth at the centre of the fan.
            private void Fern(Vector3 root, float height, int seed)
            {
                float twist = seed * 1.31f + root.x * .36f + root.z * .81f;
                for (int k = 0; k < 6; k++)
                {
                    float angle = twist + 2.4f * k;
                    Vector3 dir = Radial(angle);
                    float spread = k < 4 ? .87f : .47f;
                    float pitch = .84f + .19f * Mathf.Cos(angle * 3);
                    Vector3 stem = (dir * spread + Up(pitch)) * height;
                    Vector3 side = (Vector3.Cross(dir,Vector3.up) + Up(.46f * Mathf.Sin(angle)))
                                 * (.21f * height);
                    float sag = height * (k < 4 ? .63f : .13f);
                    uint tip = k < 4 ? 0x687b39u : 0x9eaa45u;
                    RidgeGrove.Spray(leaves,root,stem,side,sag,0x25301c,tip,.17f,1);
                    leaves.Blade(root,root + stem * .5f - Up(sag * .25f),side * .083f,
                        root + stem - Up(sag),0x37411e,tip,.17f);
                }
            }

            private void Sedge(Vector3 p, float height, bool dry, int blades)
            {
                float phase = Unit() * 6.28f;
                bool steps = grove && p.x > 7 && p.x < 15 && p.z > -25 && p.z < -10;
                bool bank = grove && ((p.x < 0 && p.z < -48) || (p.x > 0 && p.z > 60));
                if (steps && phase < 2.8f) Fern(p,height * .76f,blades);
                uint rootColor = dry ? 0x392f21U : 0x1b291cU;
                uint tipColor = dry ? (phase < 3 ? 0xa68b54U : 0x998450U) :
                                      (phase < 3 ? 0x657d49U : 0x89925bU);
                Vector3 lean = Radial(.42f + .33f * Mathf.Sin(.68f * p.z + .53f * p.x));
                for (int i = 0; i < blades; i++)
                {
                    Vector3 dir = Radial(phase + i * 2.39996f);
                    float high = height * Range(.65f, 1.06f);
                    Vector3 root = p + dir * (.16f * height);
                    Vector3 curl = (dir * .63f + lean * .41f) * high;
                    Vector3 tip = root + Up(high * Range(.73f, .99f)) + curl;
                    Vector3 middle = root + Up(high * .46f) + curl * .19f;
                    Vector3 wing = new Vector3(-dir.z, .08f, dir.x) * (height * Range(.063f, .13f));
                    if (steps || bank)
                    {
                        wing *= steps ? .21f : .42f;
                        middle += Up(.19f * high);
                        Vector3 bend = curl + Up(high * .79f);
                        leaves.Blade(root, middle - dir * (.18f * high), wing * .81f,
                            root + bend - dir * (.45f * high), rootColor, tipColor, .36f);
                    }
                    leaves.Blade(root, middle, wing, tip, rootColor, tipColor, .57f);
                }
            }

            private void Bush(Vector3 root, float h, bool amber)
            {
                bool bank = grove && ((root.x < 0 && root.z < -48) || (root.x > 0 && root.z > 60));
                uint shade = amber && !bank ? 0x543021U : 0x263022U;
                float twist = Range(0, 5.6f);
                // Low willow heads are broad at ground level. The center
                // fills in with newer growth and a few wind-bent outer stems.
                for (int branch = 0; branch < 7; branch++)
                {
                    Vector3 arm = Radial(twist + branch * 2.4f);
                    float length = h * (branch < 5 ? Range(.68f, 1.07f) : .51f);
                    Vector3 side = new Vector3(-arm.z, 0, arm.x) * (length * .52f);
                    float high = branch < 5 ? Range(.47f, .76f) : Range(.78f, .98f);
                    Vector3 growth = arm * length + Up(h * high);
                    uint fresh = amber ? (branch % 2 == 0 ? 0xad5f37U : 0xd78943U) :
                                         (branch % 2 == 0 ? 0x728450U : 0x546543U);
                    float roll = Range(-.16f, .16f);
                    if (bank)
                    {
                        if (amber) fresh = branch % 2 == 0 ? 0x8e893eu : 0xb7a048u;
                        Vector3 wing = side * .72f + Up(roll * h);
                        RidgeGrove.Spray(leaves,root,growth,wing,.24f*h,shade,fresh,.25f,1);
                        Vector3 fork = root + growth*.5f - Up(.06f*h);
                        Vector3 shoot = growth*.45f + side*(branch % 2 == 0 ? -.83f : .87f);
                        RidgeGrove.Spray(leaves,fork,shoot,Vector3.Cross(shoot,Vector3.up)*.46f,
                            .18f*h,shade,fresh,.21f,1);
                    }
                    else if (grove)
                        RidgeGrove.Spray(leaves,root,growth,side + Up(roll * h),.19f * h,shade,fresh,.31f,1);
                    else leaves.Bough(root, growth, side, .14f * h, shade, fresh, .31f, roll);
                }
            }

            // A spruce limb has a curved spine, two hanging skirts and an
            // upturned bud. Keep the needle clusters attached to the skirt
            // vertices so the material's wind never opens a gap at the base.
            private void SpruceLimb(Vector3 root, Vector3 reach, Vector3 lateral, float droop,
                                    float bias, Color core, Color shoot, bool fine)
            {
                Vector3 outward = new Vector3(reach.x, 0, reach.z).normalized;
                Vector3 across = lateral.normalized;
                float lift = reach.magnitude * .105f;
                int Point(float u, float v, float fall, float rise, float light)
                {
                    Vector3 p = root + reach * u + lateral * v + Up(lift * rise - droop * fall);
                    Vector3 n = (outward * (.17f + .51f * u) + across * v + Up(.38f + .53f * rise)).normalized;
                    float flex = .37f * (u + .32f * Mathf.Abs(v));
                    return leaves.Add(p, n, Color.Lerp(core, shoot, light), new Vector4(flex, 0, 0, 0));
                }

                int socket = Point(0, 0, 0, 0, 0);
                int neck = Point(.34f, 0, .09f, .83f, .38f);
                int elbow = Point(.71f, bias * .2f, .49f, .34f, .56f);
                int belly = Point(.34f, 0, .49f, -.73f, .08f);
                int low = Point(.71f, bias * .2f, .94f, -.4f, .19f);
                int bud = Point(1.03f, bias * .45f, .58f + bias, .27f, .98f);
                for (int side = -1; side <= 1; side += 2)
                {
                    float drift = bias * side;
                    int back = Point(.14f, side * (.38f + drift), .53f, 0, .28f);
                    int inner = Point(.42f + drift * .51f, side * (.94f + drift),
                                      1.23f + 1.56f * drift, -.24f, .65f);
                    int fork = Point(.48f, side * .37f, .56f + drift, .06f, .47f);
                    int outer = Point(.84f - drift * .66f, side * (.72f - drift),
                                      1.46f - drift * 1.71f, -.32f, .83f);
                    int tip = Point(.84f, side * .23f, .89f, 0, .64f);
                    void Skin(int a, int b, int c, bool underside = false)
                    {
                        if ((side > 0) != underside) leaves.Face(a, b, c);
                        else leaves.Face(c, b, a);
                    }
                    void Fan(int first, int last, bool lower)
                    {
                        Skin(socket, back, first, lower);
                        Skin(back, inner, first, lower);
                        Skin(inner, fork, first, lower);
                        Skin(fork, last, first, lower);
                        Skin(fork, outer, last, lower);
                        Skin(outer, tip, last, lower);
                        Skin(tip, bud, last, lower);
                    }
                    Fan(neck, elbow, false);
                    Fan(belly, low, true);
                    if (!fine) continue;
                    // Narrow, double-sided distal tufts. Root the first tuft a
                    // third of the way along the edge from inner to fork.
                    int split = Point(.44f + drift * .34f, side * (.75f + drift * (2f / 3)),
                                      (3.02f + 4.12f * drift) / 3, -.14f, .59f);
                    int bristle = Point(.69f + drift, side * (.98f - drift * .7f),
                                        1.71f + drift, -.34f, .72f);
                    int spur = Point(1.05f + drift * .36f, side * (.34f + drift),
                                     1.21f - drift, -.53f, .89f);
                    leaves.Face(inner, split, bristle);
                    leaves.Face(bristle, split, inner);
                    leaves.Face(tip, bud, spur);
                    leaves.Face(spur, bud, tip);
                }
            }

            private void Pine(Vector3 basePoint, float height, int branches, bool larch, bool ridge = false,
                              Outcrop? bankPines = null)
            {
                var trunk = bankPines?.Stone ?? Rock;
                var needles = bankPines?.Canopy ?? leaves;
                float twist = Range(0, 6.28f);
                Vector3 lean = Radial(twist) * (height * Range(.021f, .091f));
                Vector3 bend = basePoint + Up(height * .46f) + lean * Range(.14f, .55f);
                Vector3 peak = basePoint + Up(height) + lean;
                Vector3 Axis(float t) => t < .46f ? Vector3.Lerp(basePoint, bend, t / .46f) :
                                                    Vector3.Lerp(bend, peak, (t - .46f) / .54f);
                float bark = height * Range(.011f, .017f);
                trunk.Pipe(basePoint - Up(height * .11f), bend, bark, 0x645244, 6, .61f, false);
                trunk.Pipe(bend, peak, bark * .61f, 0x85715d, 5, .047f, false);

                float width = Range(.213f, .288f);
                float low = Range(.19f, .31f);
                uint heart = larch ? 0x4d3820U : 0x102522U;
                uint deep = larch ? 0x735229U : 0x1d3d31U;
                bool near = branches >= 17 && (ridge || (Mathf.Abs(basePoint.z) < 47 && Mathf.Abs(basePoint.x) < 65));
                bool bank = Mathf.Abs(basePoint.x) < Bank;
                Color shade = LinearTint(heart);
                Color dark = LinearTint(larch ? 0x976835U : 0x355c46U);
                Color light = LinearTint(larch ? 0xc89545U : 0x5a7958U);
                if (!ridge)
                {
                    // Only the older untextured ground needs a solid crown.
                    Vector3 shoulder = Axis(low + .14f);
                    float heartWidth = height * width;
                    needles.Pipe(Axis(low - .08f), shoulder, heartWidth * .135f, heart, 7, 3.2f, false);
                    needles.Pipe(shoulder, peak, heartWidth * .435f, deep, 7, .017f, false);
                }
                else
                {
                    // Keep the original peak above the three drooping tips.
                    Vector3 leader = Axis(.91f);
                    RidgeGrove.Spray(needles, leader, peak - leader,
                        Vector3.Cross(lean.normalized, Vector3.up) * (.022f * height),
                        0, deep, larch ? 0xc9984eU : 0x6f8963U, .41f, 2);
                }
                int count = branches >= 24 ? branches + 9 : branches + 2;
                for (int i = 0; i < count; i++)
                {
                    float level = (i + Range(.14f, .86f)) / count;
                    Vector3 start = Axis(Mathf.Lerp(low, .986f, level));
                    Vector3 arm = Radial(twist + i * 2.39996f + Range(-.33f, .34f));
                    Vector3 side = new Vector3(-arm.z, 0, arm.x);
                    bool detailed = near && level < (bank ? .92f : .72f);
                    float spread = (1 - .88f * level) * (detailed ?
                        .82f + .18f * Smooth(0, .23f, level) : .92f + .08f * Smooth(0, .2f, level));
                    // The upper bank has fewer branch stations. Carry the
                    // lower silhouette through the middle of the crown and
                    // keep the last whorl below the wind-bent leader. Vary
                    // adjacent forks without consuming any placement draws.
                    bool openBank = ridge && branches < 24;
                    if (openBank)
                    {
                        float belt = Smooth(.04f,.36f,level)*(1-Smooth(.64f,.96f,level));
                        float windward = Vector3.Dot(arm,lean.normalized);
                        spread *= 1 + belt*(.45f+.18f*windward);
                    }
                    float length = height * width * spread * Range(.72f, 1.18f);
                    float droop = length * Range(.26f, .51f) * (1 - level * (detailed ? .62f : .52f));
                    Vector3 reach = arm * length + lean * (.08f * spread) + Up(.019f * height * level);
                    float fan = Range(.41f, .6f) * length;
                    float bias = Range(-.154f, .155f);
                    if (ridge)
                    {
                        PineSpray(needles, start, reach, side * fan, droop, bias, heart,
                            larch ? 0xb68942u : (i % 3 == 0 ? 0x718455u : 0x486846u), detailed);

                        // Stagger short, descending fans around the same joint.
                        // Sparse trees need both flanks. Reuse the limb variation
                        // so a change of crown cannot reseed either bank.
                        float radius = height * width * spread * (.58f + bias);
                        float fall = height * (.126f - .071f * level);
                        if (openBank)
                        {
                            radius *= 1.23f;
                            fall *= .78f;
                        }
                        for (int s = 1; s >= (branches < 24 ? -1 : 1); s -= 2)
                        {
                            Vector3 inward = side * (.87f * s) - arm * .5f;
                            Vector3 edge = Vector3.Cross(inward, Vector3.up) * (radius * .81f);
                            Vector3 limb = inward * radius - Up(fall * (.62f + s * bias));
                            if (openBank)
                            {
                                // Break the open triangle between successive
                                // sprays. Keep both ends on a single bough.
                                Vector3 knot = start + reach*.38f - Up(droop*.23f);
                                Vector3 twig = .33f*reach + side*(s*.74f*radius);
                                RidgeGrove.Spray(needles,knot,twig,
                                    Vector3.Cross(twig,Vector3.up)*.46f,fall*.64f,
                                    deep,larch ? 0xb68942u : 0x587750u,.19f,2);
                            }
                            RidgeGrove.Spray(needles, start, limb, edge + Up(radius * bias),
                                fall * .38f, heart, deep, .27f, 2);
                        }
                        continue;
                    }
                    if (detailed)
                    {
                        // A shortened secondary limb leaves a
                        // pocket of sky instead of a solid conical outline.
                        float trim = 1 - .43f * Smooth(.09f, .155f, bias);
                        droop = Mathf.Min(droop, .46f * (start.y - basePoint.y));
                        Color freshGrowth = Color.Lerp(dark, light, .22f + level * .52f + 1.62f * bias);
                        SpruceLimb(start, reach * trim, side * (fan * trim), droop * trim, bias,
                                   shade, freshGrowth, bank && bias < .079f);
                        continue;
                    }
                    uint fresh = larch ? (i % 3 == 0 ? 0x956530U : 0xc89545U) :
                                        (i % 3 == 0 ? 0x58775bU : 0x41654dU);
                    leaves.Bough(start, reach, side * fan, droop, heart, fresh, .38f, bias);
                }
                for (int i = 0; i < 3; i++)
                {
                    Vector3 arm = Radial(i * 2.4f + twist);
                    float radius = height * .044f;
                    if (ridge)
                    {
                        RidgeGrove.Spray(needles, Axis(.88f), arm * radius + Up(height * .131f),
                            Vector3.Cross(arm, Vector3.up) * radius, radius * .52f,
                            deep, larch ? 0xc9984eU : 0x6f8963U, .41f, 2);
                        continue;
                    }
                    leaves.Bough(Axis(.88f), arm * radius + Up(height * .117f),
                                 Vector3.Cross(arm, Vector3.up) * radius, radius * .74f,
                                 deep, larch ? 0xc9984eU : 0x6f8963U, .54f, .11f);
                }
            }

            private void Fallen(Vector3 p, int side)
            {
                Vector3 end = p + new Vector3(-side * 3.25f, -3.47f, 3.66f);
                Rock.Pipe(p, end, .145f, 0x937453, 9, .73f);
                for (int i = 0; i < 7; i++)
                {
                    Vector3 root = Vector3.Lerp(p, end, .11f + i * .13f);
                    Vector3 tip = root + new Vector3(Range(-.52f, .47f), Range(-.12f, .69f), .18f);
                    Rock.Pipe(root, tip, .041f, 0x8f735a, 5, .31f);
                }
            }
        }
    }
}
