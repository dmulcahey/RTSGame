#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Local metres, like the road grid. Crop rows share a contour with
        // the verge planting. Stagger the turning ends within each band so
        // that neighbouring farms don't read as a rectangular street grid.
        private static float Plot(int district, float x, float z, out byte crop)
        {
            int key = district & 255;
            float slope = ((district >> 8) & 31)*.013f - .20f;
            float a = Mathf.PerlinNoise(19 + key + x*.017f, 55 + z*.013f) - .5f;
            float b = Mathf.PerlinNoise(27 + key + z*.022f, 91 + x*.014f) - .5f;
            float depth = 24 + ((district >> 3) & 7);
            float v = z - slope*x + b*11 + key;
            int band = Mathf.FloorToInt(v/depth);
            uint seed = unchecked((uint)(band*15485863 + district*982451653));
            seed ^= seed>>16;
            float span = 26 + seed%23;
            float u = x + slope*z + a*14 + (seed>>8)%71;
            int block = Mathf.FloorToInt(u/span);
            // Public land use only. Never use the match seed or seat reports.
            uint tint = unchecked((seed + (uint)block*0x9e3779b9u)*0x7feb352du);
            crop = (byte)((tint ^ (tint>>16)) & 255);
            float along = u-block*span, across = v-band*depth;
            return Mathf.Min(Mathf.Min(along,span-along),Mathf.Min(across,depth-across));
        }

        internal static float ParcelEdge(RidgeMap map, float x, float z) =>
            map.Wilds ? Plot(map.Dress(x<0 ? 0:1),x,z,out _) : 100;

        // Reuse the road texture's extent, pitch and lifetime. Red
        // describes the crop, green is the headland distance, blue is wear
        // (below 128 for a copse floor) and alpha blends out at the watershed.
        internal static void BindParcels(RidgeMap map, byte[] roads, int width, int south,
            Material stone, ref Texture2D? parcels, List<UnityEngine.Object> owned)
        {
            stone.SetFloat("_Cultivated", map.Wilds ? 1 : 0);
            if (!map.Wilds) return;
            int height = roads.Length/width;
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
            var paint=parcels.GetPixelData<Color32>(0);
            float gateA=map.GateRadius(0)*.001f, gateB=map.GateRadius(1)*.001f;
            float toe=RidgeMap.OldNorth*.001f, top=RidgeMap.ShelfEntry*.001f;
            for (int j=0;j<height;j++)
            {
                float z=(j+.5f-south)*pitch, n=z+map.Station*.001f;
                for (int i=0;i<width;i++)
                {
                    int k=j*width+i;
                    float x=(i+.5f-width*.5f)*pitch, r=Mathf.Abs(x);
                    float low=Mathf.Min(Mathf.Min(map.Margin*.001f-r,r-map.NearEdge*.001f),
                        Mathf.Min(n-(RidgeLayout.SouthY-map.Bottom)*.001f,toe-n));
                    float high=Mathf.Min(Mathf.Min(map.FarEdge*.001f-r,r-map.NearEdge*.001f),
                        Mathf.Min(n-top,map.NorthEnd*.001f-n));
                    float pass=Mathf.Min(Mathf.Min(n-toe,top-n),RidgeMap.GateHalf*.001f-
                        Mathf.Min(Mathf.Abs(r-gateA),Mathf.Abs(r-gateB)));
                    float fade=Smooth(-5,3,Mathf.Max(low,Mathf.Max(pass,high)));
                    if (fade<=0) { paint[k]=default; continue; }
                    float d=Plot(map.Dress(x<0 ? 0:1),x,z,out byte crop);
                    d=Mathf.Min(d,roads[k]*(8f/255)-1.65f);
                    paint[k]=new Color32(crop,(byte)(255*Mathf.Clamp01(d*.20f)),128,(byte)(255*fade));
                }
            }

            // Strokes stop at physical loading faces. The crop break around
            // cuttable woods is just leaf litter, even after the trees go.
            Vector2 Texel(int x,int y) => new Vector2(
                (x-RidgeLayout.OriginX)*.001f/pitch + width*.5f-.5f,
                (map.MainY-y)*.001f/pitch + south-.5f);
            void Trace(Vector2 a, Vector2 b, float radius, float strength, bool rut=false)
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
                    float weight=1-Smooth(radius-.65f,radius+1.72f,d);
                    if (weight<=0) continue;
                    if (rut)
                    {
                        float tread=radius<1 ? d : Mathf.Abs(d-.72f);
                        weight*=.69f+.31f*(1-Smooth(.05f,.43f,tread));
                    }
                    int k=j*width+i;
                    var p=paint[k];
                    int value=Mathf.RoundToInt(128+127*strength*weight);
                    p.b=(byte)(strength<0 ? Mathf.Min(p.b,value) : Mathf.Max(p.b,value));
                    paint[k]=p;
                }
            }
            void Track((int X,int Y) a,(int X,int Y) b,float radius=1.36f) =>
                Trace(Texel(a.X,a.Y),Texel(b.X,b.Y),radius,1,true);

            for (int seat=0;seat<RidgeMap.Players;seat++)
            {
                for (int i=0;i<map.CoverCount+map.GroveCount;i++)
                {
                    var g=i<map.CoverCount ? map.Cover(seat,i) : map.Grove(seat,i-map.CoverCount);
                    var p=Texel(g.X,g.Y);
                    Trace(p,p,Mathf.Max(g.Width,g.Depth)*.001f+.7f,-1);
                }
                // Prepare both faces for both factions, even if the workshop
                // never travels there. No active-campus information is read.
                for (int i=0;i<2;i++)
                {
                    var bay=map.Campus(seat,i);
                    var berth=new CampusReport { Radial=Mathf.Abs(bay.X-RidgeLayout.OriginX) };
                    Track(berth.Door(map,seat,true),berth.Ore(map,seat),1.84f);
                }
                for (int i=0;i<RidgeMap.StartsPerBank;i++)
                {
                    int pad=RidgeLayout.Candidate(seat,i);
                    Track(map.ExitAt(pad,0),map.BuildAt(RidgeLayout.HomePost(pad)));
                    int node=RidgeLayout.HomeNode(pad);
                    for (int slot=0;slot<RidgeLayout.SlotCount;slot++)
                        Track(map.PickupAt(node,slot),map.DeliveryAt(pad,slot,false),.59f);
                }
            }
            for(int seat=0;seat<RidgeMap.Players;seat++)
            for(int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(seat,i);
                int radius=lot.Depth;
                Trace(Texel(lot.X-lot.Width+radius,lot.Y),Texel(lot.X+lot.Width-radius,lot.Y),radius*.001f+.5f,1);
                var door=map.WorkyardEntrance(seat,i);
                Track(door,(lot.X,lot.Y),1.72f);
            }
            for (int id=0;id<RidgeLayout.PadCount;id++)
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
                var node=map.Site(id);
                Trace(Texel(node.X-RidgeLayout.PadHalfX,node.Y),Texel(node.X+RidgeLayout.PadHalfX,node.Y),
                    RidgeLayout.NodeHalfZ*.001f+.84f,.77f);
                var load=map.PickupAt(id,RidgeLayout.SlotCount/2);
                Track(load,(node.X,node.Y));
                if (node.Type==0 || id>=RidgeLayout.SiteCount) continue;
                int pad=node.Type<=2 ? node.Seat*3+1 : RidgeLayout.Yard(node.Seat);
                Track(load,map.DeliveryAt(pad,RidgeLayout.SlotCount/2,true));
            }
            parcels.Apply(true,false);
            stone.SetTexture("_Parcels",parcels);
        }
    }
}
