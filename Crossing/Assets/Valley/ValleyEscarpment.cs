#nullable enable
using UnityEngine;
using Random = System.Random;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Shape the existing terrain lattice before its normal pass. Use only
        // the public survey, never a chosen berth, cleared grove or occupied pad.
        private static void Escarpment(RidgeMap survey, int bank, float[,] heights, ValleyMesh canopy,
            System.Func<int,int,Vector3> vertex, System.Func<int,int,Vector3,Vector3> plant,
            System.Func<float,float,float> clearance, System.Func<float,float,float> fieldEdge)
        {
            int climate = survey.Dress(bank < 0 ? 0 : 1);
            int width = heights.GetLength(0) - 3;
            float near = survey.NearEdge * .001f;
            float toeZ = (RidgeMap.OldNorth-survey.Station)*.001f;
            float Gap(Vector3 p)
            {
                float rim = Mathf.Min(fieldEdge(p.x,p.z),clearance(bank*p.x,p.z));
                float shore = bank*(p.x-RiverX(bank*Bank,p.z));
                return Mathf.Min(rim,Mathf.Min(p.z-toeZ,shore));
            }

            // The long divide runs across the site boundary. Erode gullies
            // into the old uniform skirt, leaving broken shelves between them.
            // Use the existing stone strike and dip in ValleySurface.
            const float apron = 3 * GridPitch;
            float phase = 160 + climate % 151;
            for (int i = -1; i <= width+1; i++)
            for (int j = -1; j <= TileDepth+1; j++)
            {
                Vector3 p = vertex(i,j);
                float r = bank*p.x;
                if (r <= near || p.z <= toeZ+apron) continue;
                float gap = Gap(p);
                if (gap <= apron) continue;
                float strength = Smooth(apron,16,gap) * Smooth(near,near+17,r)
                    * (1-Smooth(290,330,r)) * (1-Smooth(356,400,p.z));
                if (strength <= 0) continue;

                float wet = Hollow(climate,p.x,p.z);
                float fold = Mathf.PerlinNoise(43+phase+p.x*.014f+p.z*.008f,61+p.z*.017f);
                float wash = Smooth(.32f,.72f,fold*.72f+wet*.28f);
                float toe = apron + 17*wash;
                float baseY = RidgeMap.NorthShelf(survey.Station,p.x,p.z);
                float rise = Mathf.Max(0,p.y-baseY);
                float body = Smooth(toe,toe+18,gap);
                float spur = rise*(1-.46f*wash) + (1-wash)*(4+5*wet);
                float climb = Mathf.Min(Mathf.Lerp(.14f*rise,spur,body),gap*(.30f+.12f*wet));
                float y = baseY + climb;
                float bed = Mathf.Repeat((y + .073f*p.z - .112f*p.x)*.161f,1);
                y += (Smooth(.27f,.69f,bed)-bed) * 4.4f * body;

                // Keep the command eye clear at low pitch. Feather back into
                // the original profile where the far grid meets the horizon.
                float limit = baseY + .45f*gap;
                heights[i+1,j+1] = Mathf.Lerp(p.y,Mathf.Min(limit,y),strength);
            }

            // Fir and LarchWide already share the public RidgePlanting batch.
            // Put groups on the lower shoulders of the folds above the near
            // planting. Each stem uses the actual triangle under its own foot.
            Vector3 origin = vertex(0,0);
            var random = new Random(unchecked(107*climate + bank*541 +
                739*Mathf.RoundToInt(origin.x) + 271*Mathf.RoundToInt(origin.z)));
            float Roll() => (float)random.NextDouble();
            // At most 25 extra stems per 80 x 100 m of existing ground.
            int remaining = width*TileDepth*GridPitch*GridPitch/320;
            // Stop at the cap without favouring one end of a tile.
            int samples = 2*remaining;
            for (int i = 0; i < samples && remaining > 0; i++)
            {
                int a = random.Next(1,width), b = random.Next(1,TileDepth);
                Vector3 hollow = vertex(a,b);
                float wet = Mathf.Clamp01(Hollow(climate,hollow.x,hollow.z));
                if (Roll() > Smooth(.26f,.68f,wet)) continue;
                int stems = 2 + random.Next(3);
                for (int k = 0; k < stems && remaining > 0; k++)
                {
                    Vector3 drift = ValleyMesh.Radial(2*Mathf.PI*Roll()) * (.65f + 1.21f*k);
                    int dx = Mathf.RoundToInt(drift.x/GridPitch);
                    int dz = Mathf.RoundToInt(drift.z/GridPitch);
                    int u = a + bank*dx, v = b + dz;
                    if (u < 1 || u >= width || v < 1 || v >= TileDepth) continue;
                    Vector3 p = plant(u,v,drift - GridPitch*new Vector3(dx,0,dz));
                    float gap = Gap(p);
                    if (gap < 19 || gap > 121 || p.y < 1 ||
                        p.z < TileDepth*GridPitch || p.z > 385 ||
                        bank*p.x < near || bank*p.x > 309) continue;
                    // Favour shelves and the lee of a slope. Exposed risers
                    // carry the stone scan with no trunks through the face.
                    float slopeX = vertex(u+1,v).y-vertex(u-1,v).y;
                    float slopeZ = vertex(u,v+1).y-vertex(u,v-1).y;
                    if (slopeX*slopeX+slopeZ*slopeZ > 2.25f*GridPitch*GridPitch) continue;
                    float headroom = .46f*gap + RidgeMap.NorthShelf(survey.Station,p.x,p.z) - p.y;
                    float height = Mathf.Min(.76f*headroom,(6.2f+7.8f*Roll())*(.8f+.42f*wet));
                    if (height < 4.5f) continue;
                    canopy.AddStand(random.Next(7)==0 ? "LarchWide" : "Fir",
                        Matrix4x4.TRS(p-Vector3.up*.16f,Quaternion.Euler(0,360*Roll(),0),Vector3.one*height));
                    remaining--;
                }
            }
        }
    }
}
