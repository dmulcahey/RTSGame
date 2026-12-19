#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Lateral end of the dry return. The surface and the submerged
        // continuation use the same station in survey millimetres.
        internal const int EstuaryFlank = 330000;

        // Keep a reserve inside the surveyed turning clearance. The apron
        // cut uses this same limit so no wet ledge survives across its toe.
        internal const int TalusReach = (RidgeCoast.StandOff-RidgeCoast.HullRadius)*4/5;
        internal const float StrandRadius = 1.55f;

        // Irregular stands along the dry rim. Their poses depend only on the
        // public chart. An observed landing can suppress a stand temporarily.
        internal static ValleyMesh Strand(RidgeMap map,RidgeCoast coast)
        {
            var plants=new ValleyMesh();
            var random=new System.Random(map.Dress(0)+7183);
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)random.NextDouble());
            int Setback(float radius,bool fringe)=>Mathf.Max(240,Mathf.CeilToInt(1000*(radius+RidgePlanting.WindMargin))
                -(fringe ? TalusReach*4/5 : 0));
            void Plant(string key,int x,int y,float radius,float height)
            {
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=coast.Grade(x,y)*.001f-.045f;
                float width=radius/PlantRadius(key,map.Scale);
                var scale=new Vector3(width,height,width*Range(.77f,1));
                plants.AddStand(key,Matrix4x4.TRS(foot,Quaternion.Euler(0,random.Next(360),0),scale));
            }
            foreach (var edge in coast.Shores)
            {
                for (int at=220;at<edge.Length;at+=random.Next(1550,4830))
                {
                    var site=edge.At(at);
                    float hollow=Mathf.PerlinNoise((site.X-RidgeLayout.OriginX)*.000103f+31,
                        (map.MainY-site.Y)*.000103f+23);
                    bool shoulder=Mathf.Min(at,edge.Length-at)<4400;
                    if (!shoulder && hollow<.36f) continue;
                    // A low spreading fringe interrupted by deeper thickets
                    // around the returns. The seed is local to this chart.
                    float vigor=shoulder ? 1 : Mathf.SmoothStep(.2f,1,(hollow-.36f)*3.9f);
                    int count=3+Mathf.RoundToInt(vigor*random.Next(8,17));
                    int depth=random.Next(240,Mathf.RoundToInt(450+3400*vigor));
                    int drift=random.Next(-1400,1400);
                    for (int i=0;i<count;i++)
                    {
                        bool fringe=i<3;
                        string key=!fringe && random.Next(8)==0 ? "NurseryBloom" : "NurseryGreen";
                        float radius=fringe ? Range(.44f,.86f) : Range(.71f,StrandRadius-RidgePlanting.WindMargin);
                        // Roots stay on dry soil. Low leaves can trail over
                        // the cut, even in wind never beyond the wet toe.
                        int setback=Setback(radius,fringe);
                        int across=fringe ? setback+random.Next(0,310)
                            : Mathf.Max(setback,depth+random.Next(-880,1380));
                        var (x,y)=site.At(-across,drift+random.Next(-1610,1611));
                        if (!coast.Dry(x,y,setback,setback)) continue;
                        float height=fringe ? Range(.21f,.56f) : Range(.45f,.68f+vigor*.77f);
                        Plant(key,x,y,radius,height);
                    }
                }
            }
            // The last scatter step rarely coincides with a bend. Grow low
            // fans into both adjoining shoulders, using the same dry-root,
            // wind and observed-landing masks as the rest of the fringe.
            foreach (var edge in coast.Shores)
            for (int end=0;end<2;end++)
            {
                var site=edge.At(end*edge.Length);
                int count=random.Next(4,10);
                for (int i=0;i<count;i++)
                {
                    float radius=Range(.54f,1.04f);
                    int gap=Setback(radius,true);
                    int along=gap+i*random.Next(110,380);
                    var (x,y)=site.At(-gap-random.Next(16,190+i*97),end==0 ? along : -along);
                    if (coast.Dry(x,y,gap,gap))
                        Plant("NurseryGreen",x,y,radius,Range(.24f,.81f));
                }
            }
            return plants;
        }

        // Guide 1.0 CU-W01 / CW-W01 and R1 CU-N01, FS-N01, CU-N11, FS-N04.
        // The shoreline is a continuous working edge. No dock, ramp, crew,
        // resource or private starting choice contributes to this geometry.
        internal static List<(string Name,ValleyMesh Geometry,bool Ground,bool Shadows)>
            Estuary(RidgeMap map,RidgeCoast coast,ValleyMesh? canopy=null)
        {
            var dry=new ValleyMesh();
            var submerged=new ValleyMesh();
            var strand=new ValleyMesh();
            var uplands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(0)+9817,true);
            var wash=new Landscape(new ValleyMesh(),map.Dress(1)+9329,true,strand);
            float X(int x)=>(x-RidgeLayout.OriginX)*.001f;
            float Z(int y)=>(map.MainY-y)*.001f;
            const float water=RidgeCoast.Water*.001f;
            const float bench=RidgeMap.ShelfRise*.001f;
            const float lip=RidgeCoast.BankHeight*.001f;
            const float flankLimit=EstuaryFlank*.001f;
            const float fade=56;
            const float deep=water-18;
            float mouth=Z(coast.ShelfTop);

            // Preserve every endpoint, including short returns at the back
            // of a bay. The additional rings sample the submerged cut and
            // its transition into the navigable channel, never a new wall.
            var (xx,yy)=ValleySea.Grid(coast);
            var floor=new int[xx.Length,yy.Length];
            var beach=new int[xx.Length,yy.Length];
            int StrandDistance(int x,int y)
            {
                int nearest=18000;
                foreach (var edge in coast.Shores)
                {
                    int u=x-edge.X,v=y-edge.Y;
                    int along=Mathf.Clamp(v*edge.DX-u*edge.DY,0,edge.Length);
                    int dx=Mathf.Abs(u+edge.DY*along),dy=Mathf.Abs(v-edge.DX*along);
                    nearest=Mathf.Min(nearest,Mathf.Max(dx,dy));
                }
                return Mathf.Min(nearest,Mathf.Max(0,Mathf.Abs(x-RidgeLayout.OriginX)-RidgeMap.ThirdHalf));
            }
            // The sounding reaches zero at the surveyed lip. Sink the hidden
            // bed a little farther, so a corner with three zero soundings
            // cannot leave an opaque triangle coplanar with the sea.
            float Bed(int x,int y)=>water-Mathf.Max(.13f,ValleySea.Sounding(coast,x,y)*.001f);
            int GroundPoint(ValleyMesh tile,float x,float z,float h,float gap)
            {
                float slope=(bench-lip)/(RidgeCoast.Slope*.001f);
                var n=h>lip ? new Vector3(0,1,slope).normalized : Vector3.up;
                return tile.Add(new Vector3(x,h,z),n,new Color32(128,128,128,0),
                    new Vector4(gap,1,h-water,21));
            }
            int Sample(int i,int j,bool land)
            {
                var lookup=land ? beach : floor;
                if (lookup[i,j]!=0) return lookup[i,j]-1;
                int x=xx[i],y=yy[j];
                // Duplicate the *position* along the edge on two planes.
                // One continuous vertical face joins them. A blended water
                // triangle here would leave the last metre of a dock afloat.
                float h=land ? coast.Grade(x,y)*.001f : Bed(x,y);
                float gap=land ? StrandDistance(x,y)*.001f : 0;
                var tile=land ? dry : submerged;
                int at=GroundPoint(tile,X(x),Z(y),h,gap);
                lookup[i,j]=at+1;
                return at;
            }
            for (int j=0;j<yy.Length-1;j++)
            for (int i=0;i<xx.Length-1;i++)
            {
                bool land=ValleySea.LandCell(coast,xx[i],yy[j],xx[i+1],yy[j+1]);
                var surface=land ? dry : submerged;
                surface.Face(Sample(i,j,land),Sample(i+1,j,land),
                             Sample(i+1,j+1,land),Sample(i,j+1,land));
            }

            // Keep the dry bearing coincident with its survey and round the
            // shoulder below it. Fade to zero runout at every return, then
            // continue below the lowest wave into the sampled bed.
            void Edge(Vector3 start,Vector3 finish,Vector3 normal,bool tidal=false)
            {
                float length=(finish-start).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/(tidal ? .46f : .83f)));
                int last=0;
                for (int k=0;k<=count;k++)
                {
                    var p=Vector3.Lerp(start,finish,k/(float)count);
                    float fault=Mathf.Clamp01(Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f));
                    float bay=Mathf.SmoothStep(0,1,(Mathf.PerlinNoise(7+p.z*.14f,18+p.x*.14f)-.23f)*2);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    float run=TalusReach*.001f*(.13f+.36f*fault+.51f*bay)*
                        Mathf.Clamp01(remaining/.82f);
                    int V(float reach,float level,float shade,float rake)
                    {
                        byte tone=(byte)(shade*(106+54*fault));
                        var q=new Vector3(p.x,level,p.z)+normal*(reach*run);
                        var facing=(normal+Vector3.up*(rake*run)).normalized;
                        return strand.Add(q,facing,new Color32(tone,tone,tone,0),
                            new Vector4(0,0,level-water,21));
                    }
                    int top=V(0,p.y,1,6);
                    V(.14f+.42f*fault,p.y-(.047f+.18f*(1-fault)),1.09f,2.2f);
                    V(.39f+.43f*fault,water+.14f+.26f*bay,.81f,1.1f);
                    V(1,water-.14f,.88f,1.7f);
                    V(.84f,water-RidgeCoast.Draft*.001f,.63f,0);
                    if (k!=0)
                        for (int r=0;r<4;r++) strand.Face(last+r,last+r+1,top+r+1,top+r);
                    last=top;
                    if(tidal && remaining>.72f)
                        wash.Talus(p,normal,run,fault,bay,remaining);
                }
            }
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                Edge(new Vector3(X(edge.X),lip,Z(edge.Y)),new Vector3(X(end.X),lip,Z(end.Y)),
                     new Vector3(edge.DX,0,-edge.DY),true);
            }
            var headlands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(1)+1711,true,uplands.Rock);
            foreach (int side in new[]{-1,1})
            {
                // The two sides of the inlet are a river cut, not places
                // to berth. Join at the exact toe of the 65 m grade.
                int inside=RidgeLayout.OriginX+side*RidgeMap.ThirdHalf;
                int outside=side<0 ? coast.Left : coast.Right;
                int innerY=coast.BaseY,outerY=coast.BaseY;
                foreach (var b in coast.Land)
                {
                    if (b.B!=coast.ShelfTop) continue;
                    if (inside==b.L || inside==b.R) innerY=b.T;
                    if (outside==b.L || outside==b.R) outerY=b.T;
                }
                var a=new Vector3(X(inside),bench,mouth);
                var toe=new Vector3(a.x,lip,Z(coast.ShelfTop-RidgeCoast.Slope));
                var btm=new Vector3(a.x,lip,Z(innerY));
                Vector3 normal=Vector3.left*side;
                if (side>0) { Edge(a,toe,normal); Edge(toe,btm,normal); }
                else { Edge(btm,toe,normal); Edge(toe,a,normal); }
                // Continue the entire cross-section past the survey. Use
                // the very same dry, submerged and wet materials and samples
                // as the adjacent tiles. These returns have no colliders.
                float outer=Z(outerY);
                var corner=new Vector3(X(outside),lip,outer);
                var rim=new Vector3(side*flankLimit,lip,outer);
                headlands.Return(corner,rim,side);
                if (side>0) Edge(corner,rim,Vector3.forward);
                else Edge(rim,corner,Vector3.forward);
                var shoulder=new Vector3(rim.x,lip,Z(coast.ShelfTop-RidgeCoast.Slope));
                var high=new Vector3(rim.x,bench,mouth);
                if (side>0) { Edge(rim,shoulder,Vector3.right); Edge(shoulder,high,Vector3.right); }
                else { Edge(high,shoulder,Vector3.left); Edge(shoulder,rim,Vector3.left); }
                void Strip(ValleyMesh tile,int p,int q,int r,int s)
                {
                    if(side>0) tile.Face(p,q,r,s);
                    else tile.Face(q,p,s,r);
                }
                for (int j=0;j<yy.Length-1;j++)
                {
                    int y0=yy[j],y1=yy[j+1];
                    bool land=y0>=outerY;
                    var tile=land ? strand : submerged;
                    int Join(float x,int y) => GroundPoint(tile,x,Z(y),
                        land ? coast.Grade(outside,y)*.001f : Bed(outside,y),
                        land ? StrandDistance(outside,y)*.001f : 0);
                    Strip(tile,Join(corner.x,y0),Join(rim.x,y0),Join(rim.x,y1),Join(corner.x,y1));
                    int Shelf(int y)=>GroundPoint(submerged,rim.x,Z(y),Bed(outside,y),0);
                    int Far(int y)=>GroundPoint(submerged,rim.x+side*fade,Z(y),deep,0);
                    Strip(submerged,Shelf(y0),Far(y0),Far(y1),Shelf(y1));
                }
            }
            float beyond=Z(coast.Top);
            int North(float x,bool horizon) => GroundPoint(submerged,x,beyond+(horizon ? fade : 0),
                horizon ? deep : Mathf.Lerp(Bed(RidgeLayout.OriginX,coast.Top),deep,
                    Mathf.Clamp01((Mathf.Abs(x)-flankLimit)/fade)),0);
            float before=-flankLimit-fade;
            foreach (float x in new[]{-flankLimit,flankLimit,flankLimit+fade})
            {
                submerged.Face(North(before,true),North(x,true),North(x,false),North(before,false));
                before=x;
            }
            int seed=0;
            foreach (var r in coast.Rocks)
                uplands.TidalRock(coast,r,map.Station,seed++,map.Scale);
            // The old lateral moraines sat on top of the extended shelf.
            // Even with full grid jitter each skirt spans <1.4 radii.
            // Clear the fade on both axes and sink the skirts to deep bed.
            const float ridgeLine=flankLimit+fade+32;
            var divide=new Landscape(new ValleyMesh(),23717,true);
            foreach (int side in new[]{-1,1})
            {
                divide.Moraine(new Site("Flanking headland",side*(ridgeLine+118),mouth+78,84,98,71,0),deep);
                divide.Moraine(new Site("Outer ridge",side*(ridgeLine+154),mouth+241,110,181,95,0),deep);
                divide.Moraine(new Site("Far shore",side*148,beyond+fade+138,198,98,83,0),deep);
            }
            return new List<(string,ValleyMesh,bool,bool)>
            {
                ("Tidal approaches",dry,true,true),
                ("Submerged cuts",submerged,false,false),
                ("Waterline strata",strand,false,true),
                ("Shore outcrops",uplands.Rock,false,true),
                ("Outer headlands",divide.Rock,false,false)
            };
        }

        private sealed partial class Landscape
        {
            // On the unplayable extension a broken outcrop wraps the corner.
            // Leave a wide gap to the playable survey. The broadest axis is
            // less than 5 m, the fractured envelope less than 7 m.
            public void Return(Vector3 start,Vector3 rim,int side)
            {
                float length=Mathf.Abs(rim.x-start.x);
                for(float along=length-10;along>-22;along-=Range(1.3f,3.1f))
                {
                    float bay=Mathf.PerlinNoise(35+rim.z*.65f,27+along*.095f);
                    if(Mathf.Abs(along)>6 && bay<.39f)continue;
                    float size=Mathf.Abs(along)<4 ? 1 : Mathf.Clamp01((bay-.26f)*1.72f);
                    float retreat=Range(.2f,2.3f);
                    float w=Range(1.6f,2.7f)+size*2.1f;
                    float d=Range(.9f,1.6f)+size*1.2f;
                    float x=rim.x-side*(along>=0 ? along : retreat);
                    float z=rim.z+(along>=0 ? -retreat : along);
                    // Bury the flared underside through the bed at the
                    // broadest possible reach on the 56 metre fade.
                    const float sink=6.1f;
                    var foot=new Vector3(x,rim.y-sink,z);
                    Slab(foot,w,sink+Range(0,1.3f)+size*2.9f,d,along>=0 ? 0 : Mathf.PI*.5f,
                        Granite(random.Next(6)),8,tidal:true);
                    int j=random.Next(8);
                    var root=Vector3.Lerp(crown[j],crown[(j+1)%8],.49f);
                    if(root.y<rim.y+.18f)continue;
                    float scale=Mathf.Min(Range(.85f,1.64f),2.4f/PlantRadius("NurseryGreen"));
                    leaves.AddStand("NurseryGreen",Matrix4x4.TRS(root-Up(.05f),
                        Quaternion.Euler(0,random.Next(360),0),new Vector3(scale,scale*.71f,scale)));
                }
            }

            // Use the ravine's eroded cross sections, with the long axis
            // parallel to the local strike. Every keel sinks into the bank,
            // every crest remains below the dry shoe of a landing craft.
            public void Talus(Vector3 lip,Vector3 normal,float run,float fault,float bay,float remaining)
            {
                if (Unit()>.085f+.73f*bay) return;
                float angle=normal.x==0 ? 0 : Mathf.PI*.5f;
                float reach=TalusReach*.001f;
                float rise=.29f+.36f*fault+Range(.02f,.26f);
                float width=Mathf.Min(.44f*remaining,Range(.26f,.59f+1.12f*bay));
                float depth=reach*Range(.18f,.42f);
                // The shared slab's axis reach is below 1.37 times its
                // radius. Its peak including both tilts stays below 1.27.
                float runout=Mathf.Min(run*.85f,reach-1.37f*depth);
                float sink=Mathf.Max(.82f,1.27f*rise+Range(.035f,.15f));
                var root=lip+normal*runout-Up(sink);
                Slab(root,width,rise,depth,angle,Granite(random.Next(6)),6,tidal:true);
            }

            public void TidalRock(RidgeCoast coast,(int L,int T,int R,int B) box,int station,int seed,RidgeScaleSnapshot scaleSnapshot)
            {
                int x0=(box.L+box.R)/2,y0=(box.T+box.B)/2;
                var centre=RidgeField.World(x0,y0,station);
                float halfX=(box.R-box.L)*.0005f,halfZ=(box.B-box.T)*.0005f;
                float height=Mathf.Min(halfX,halfZ);
                const float grade=(RidgeMap.ShelfRise-RidgeCoast.BankHeight)/(float)RidgeCoast.Slope;
                float Room(Vector3 foot) => Mathf.Min(halfX-Mathf.Abs(foot.x-centre.x),
                    halfZ-Mathf.Abs(foot.z-centre.z))-RidgePlanting.WindMargin;
                void Scrub(Vector3 foot,float mass)
                {
                    string key=random.Next(12)==0 ? "NurseryBloom" : "NurseryGreen";
                    float scale=Mathf.Min(mass,Room(foot)/PlantRadius(key));
                    if(scale<.28f)return;
                    var size=new Vector3(scale,scale*Range(.52f,.98f),scale*.86f);
                    leaves.AddStand(key,Matrix4x4.TRS(foot-Up(.04f),Quaternion.Euler(0,random.Next(360),0),size));
                }
                void Spur(float u,float v,float breadth,float depth,float lift,bool grove=false)
                {
                    // Variable partitions overlap a dominant spine. Keep the
                    // widest fractured ring inside its public obstruction.
                    float w=halfX*Mathf.Min(breadth,(1-Mathf.Abs(u))*.68f);
                    float d=halfZ*Mathf.Min(depth,(1-Mathf.Abs(v))*.68f);
                    int x=x0+Mathf.RoundToInt(u*halfX*1000),y=y0-Mathf.RoundToInt(v*halfZ*1000);
                    var p=RidgeField.World(x,y,station);
                    float h=height*lift;
                    p.y=coast.Grade(x,y)*.001f-.12f-Mathf.Max(0,1.4f*d*grade-h*.24f);
                    Slab(p,w,h,d,0,Granite(random.Next(7)),8);
                    int sector=random.Next(8);
                    // Choose the high seam of the dominant mass. A tree on
                    // a lower spur can pass through its larger neighbour.
                    if(grove)
                        for(int j=0;j<8;j++)
                            if(crown[j].y+crown[(j+1)%8].y>crown[sector].y+crown[(sector+1)%8].y)
                                sector=j;
                    var edge=Vector3.Lerp(crown[sector],crown[(sector+1)%8],.46f);
                    Scrub(edge,grove ? Range(1.64f,2.25f) : Range(.72f,1.36f));
                    if(!grove)return;
                    for(int i=0;i<5;i++)
                    {
                        int j=(sector+i+6)%8;
                        Scrub(Vector3.Lerp(crown[j],crown[(j+1)%8],Range(.13f,.87f)),Range(.84f,1.94f));
                    }
                    // A trunk shares its actual crest seam with low growth,
                    // surrounded by broken stone rather than an isolated cap.
                    var foot=edge-Up(.12f);
                    int form=(seed+sector)%3;
                    var (name,original,_)=RidgeEast.TreeDesign(form);
                    float radius=Mathf.Max(PlantRadius(name+"Wood",scaleSnapshot),PlantRadius(name+"Leaf",scaleSnapshot));
                    float tree=Mathf.Min(Range(4.5f,8.4f),original*Room(foot)/(radius*.83f));
                    if(tree>1.9f)Crown(Rock,leaves,foot,form,tree,random.Next(360),.83f);
                }
                float sign=seed%2==0 ? 1 : -1;
                Spur(sign*Range(.11f,.29f),Range(-.16f,.23f),.49f,.52f,Range(1.15f,1.36f),true);
                Spur(-sign*Range(.18f,.37f),Range(-.27f,-.04f),.39f,.42f,Range(.51f,.67f));
                Spur(sign*Range(.05f,.35f),Range(.35f,.54f),.32f,.28f,Range(.42f,.63f));
                float phase=Range(0,6.28f);
                for (int k=0;k<9;k++)
                {
                    var dir=Radial(phase+(k+Range(-.24f,.24f))*Mathf.PI*2/9);
                    float r=Range(.51f,.79f);
                    Spur(r*dir.x,r*dir.z,Range(.14f,.35f),Range(.19f,.31f),
                        Range(.12f,.37f)+.17f*Mathf.Max(0,dir.z));
                }
            }
        }
    }
}
