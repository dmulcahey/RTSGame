#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Guide 1.0 CU-W01 / CW-W01 and R1 CU-N01, FS-N01, CU-N11, FS-N04.
        // The shoreline is a continuous working edge. No dock, ramp, crew,
        // resource or private starting choice contributes to this geometry.
        internal static List<(string Name,ValleyMesh Geometry,bool Ground,bool Shadows)>
            Estuary(RidgeMap map,RidgeCoast coast)
        {
            var dry=new ValleyMesh();
            var submerged=new ValleyMesh();
            var strand=new ValleyMesh();
            var uplands=new Landscape(new ValleyMesh(),map.Dress(0)+9817,true);
            float X(int x)=>(x-RidgeLayout.OriginX)*.001f;
            float Z(int y)=>(map.MainY-y)*.001f;
            const float water=RidgeCoast.Water*.001f;
            const float bench=RidgeMap.ShelfRise*.001f;
            const float lip=RidgeCoast.BankHeight*.001f;
            float mouth=Z(coast.ShelfTop);
            float flank=X(coast.Right);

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
            int Sample(int i,int j,bool land)
            {
                var lookup=land ? beach : floor;
                if (lookup[i,j]!=0) return lookup[i,j]-1;
                int x=xx[i],y=yy[j];
                // Duplicate the *position* along the edge on two planes.
                // One continuous vertical face joins them. A blended water
                // triangle here would leave the last metre of a dock afloat.
                float h=land ? coast.Grade(x,y)*.001f : Mathf.Min(coast.Bed(x,y)*.001f,water);
                float above=h-water;
                float slope=(bench-lip)/(RidgeCoast.Slope*.001f);
                var n=land && y>coast.ShelfTop-RidgeCoast.Slope ?
                    new Vector3(0,1,slope).normalized : Vector3.up;
                float gap=land ? StrandDistance(x,y)*.001f : 0;
                var tile=land ? dry : submerged;
                int at=tile.Add(new Vector3(X(x),h,Z(y)),n,new Color32(128,128,128,0),
                    new Vector4(gap,1,above,21));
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

            // Strata recede behind the line of the dry lip. Nothing reaches
            // above the surveyed approach or into a hull's turning envelope.
            void Edge(Vector3 start,Vector3 finish,Vector3 normal)
            {
                int count=Mathf.Max(1,Mathf.CeilToInt((finish-start).magnitude/.83f));
                int last=0;
                for (int k=0;k<=count;k++)
                {
                    var p=Vector3.Lerp(start,finish,k/(float)count);
                    float fault=Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f);
                    var cut=normal*(k==0 || k==count ? 0 : .018f+.084f*fault);
                    int V(Vector3 q,float shade)
                    {
                        byte tone=(byte)(shade*(111+43*fault));
                        return strand.Add(q,normal,new Color32(tone,tone,tone,0),
                            new Vector4(0,0,q.y-water,21));
                    }
                    int top=V(p,1);
                    V(p-Vector3.up*(.13f+.11f*fault)-cut,.84f);
                    V(new Vector3(p.x,water+.16f+.17f*fault,p.z)-cut*.6f,.75f);
                    V(new Vector3(p.x,water,p.z),.9f);
                    if (k!=0)
                        for (int r=0;r<3;r++) strand.Face(last+r,last+r+1,top+r+1,top+r);
                    last=top;
                }
            }
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                Edge(new Vector3(X(edge.X),lip,Z(edge.Y)),new Vector3(X(end.X),lip,Z(end.Y)),
                     new Vector3(edge.DX,0,-edge.DY));
            }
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
                // Continue the cropped flanks out of play, returning to the
                // existing 330 m watershed edge without an exposed end cap.
                float outer=Z(outerY);
                var corner=new Vector3(X(outside),lip,outer);
                var rim=new Vector3(side*330,lip,outer);
                if (side>0) Edge(corner,rim,Vector3.forward);
                else Edge(rim,corner,Vector3.forward);
                float join=Z(coast.ShelfTop-RidgeCoast.Slope);
                for (int k=0;k<2;k++)
                {
                    float z0=k==0 ? mouth : join, z1=k==0 ? join : outer;
                    float h0=k==0 ? bench : lip;
                    var back=new Vector3(X(outside),h0,z0);
                    var front=new Vector3(X(outside),lip,z1);
                    var wide=new Vector3(side*330,lip,z1);
                    var tail=new Vector3(side*330,h0,z0);
                    if (side>0) strand.Quad(back,front,wide,tail,0xbba681);
                    else strand.Quad(tail,wide,front,back,0xbba681);
                    var foot0=new Vector3(tail.x,water,z0);
                    var foot1=new Vector3(wide.x,water,z1);
                    if (side>0) strand.Quad(wide,foot1,foot0,tail,0x94877d);
                    else strand.Quad(tail,foot0,foot1,wide,0x94877d);
                }
            }
            int seed=0;
            foreach (var r in coast.Rocks)
            {
                int x=(r.L+r.R)/2,y=(r.T+r.B)/2;
                uplands.TidalRock(new Vector3(X(x),coast.Grade(x,y)*.001f,Z(y)),
                    (r.R-r.L)*.0005f,(r.B-r.T)*.0005f,seed++);
            }
            var divide=new Landscape(new ValleyMesh(),23717,true);
            foreach (int side in new[]{-1,1})
            {
                divide.Moraine(new Site("Flanking headland",side*(flank+121),mouth+78,84,98,53,0),water);
                divide.Moraine(new Site("Outer ridge",side*(flank+174),mouth+241,110,181,77,0),water);
                divide.Moraine(new Site("Far shore",side*148,Z(coast.Top)+165,198,98,65,0),water);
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
            public void TidalRock(Vector3 centre,float halfX,float halfZ,int seed)
            {
                // Use the same eroded slab rings as the upper ravine. Keep
                // them within the public rock, even at the foot of a slope.
                float height=Mathf.Min(halfX,halfZ)*.88f;
                for (int k=0;k<9;k++)
                {
                    int i=k%3-1,j=k/3-1;
                    float x=halfX*i*.51f,z=halfZ*j*.51f;
                    float lift=height*Range(.64f,1.3f)*(1-.19f*(Mathf.Abs(i)+Mathf.Abs(j)));
                    var p=centre+new Vector3(x,-Mathf.Abs(z)*.11f-.12f,z);
                    Slab(p,halfX*.30f,lift,halfZ*.30f,0,Granite(k+seed),8);
                }
            }
        }
    }
}
