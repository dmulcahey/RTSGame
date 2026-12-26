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
        private const float EstuaryFade = 56;

        // Keep a reserve inside the surveyed turning clearance. The apron
        // cut uses this same limit so no wet ledge survives across its toe.
        internal const int TalusReach = (RidgeCoast.StandOff-RidgeCoast.HullRadius)*4/5;
        internal const float StrandRadius = 1.55f;

        // The rock, ledge and planted seams share this public cross
        // section. Distances are measured from the dry bearing in metres.
        private const float StrandStep = .46f;
        private const float TalusShoulder = 3.6f;
        private readonly struct TidalFace
        {
            internal readonly float Fault, Bay, Run, Shoulder, Fall;
            internal TidalFace(Vector3 p,float remaining,bool weathered=true,float sand=0)
            {
                Fault=Mathf.Clamp01(Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f));
                Bay=Mathf.SmoothStep(0,1,(Mathf.PerlinNoise(7+p.z*.14f,18+p.x*.14f)-.23f)*2);
                if (!weathered)
                {
                    Run=TalusReach*.001f*(.13f+.36f*Fault+.51f*Bay)*Mathf.Clamp01(remaining/.82f);
                    Shoulder=.14f+.42f*Fault;
                    Fall=.047f+.18f*(1-Fault);
                    return;
                }
                float seam=Mathf.PerlinNoise(84+p.x*1.43f,63+p.z*1.43f);
                // Broaden and lower the shoulder where a gravel fan
                // reaches the tide. Both roots and strata stop inside
                // the same turning allowance, including on short returns.
                float stone=.11f+.21f*Fault+.49f*Bay+.19f*seam;
                Run=TalusReach*.001f*Mathf.Clamp01(Mathf.Lerp(stone,.81f+.19f*seam,sand))*
                    Mathf.Clamp01(remaining/.82f);
                Shoulder=Mathf.Lerp(.12f+.31f*Fault+.29f*seam,.33f+.14f*seam,sand);
                Fall=Mathf.Lerp(.041f+.13f*(1-Fault)+.18f*(1-seam),.21f+.12f*(1-Fault),sand);
            }
        }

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
            // Each low fan starts on the same dry bearing or fracture
            // rendered by Edge. Use the chart alone, leaving the observer's
            // existing ground mask to hide plants under a known landing.
            float original=PlantRadius("StrandSedge",map.Scale);
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                var a=RidgeField.World(edge.X,edge.Y,map.Station);
                var b=RidgeField.World(end.X,end.Y,map.Station);
                a.y=b.y=RidgeCoast.BankHeight*.001f;
                var normal=new Vector3(edge.DX,0,-edge.DY);
                float length=(b-a).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/StrandStep));
                float offset=Range(0,29);
                for (int k=0;k<count;k++)
                {
                    var p=Vector3.Lerp(a,b,k/(float)count);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    var cut=new TidalFace(p,remaining,sand:ValleySea.Sediment(p.x,p.z));
                    float reedbed=Mathf.PerlinNoise(p.x*.121f+76+offset,p.z*.121f+21);
                    float bend=1-Mathf.SmoothStep(0,1,remaining/3.8f);
                    float mass=Mathf.SmoothStep(0,1,(reedbed+.16f*cut.Bay+.35f*bend-.55f)*3.6f);
                    if(mass<.08f) continue;
                    // Separate clumps on the crest from pockets in the
                    // stone. Even a dense bed leaves gaps at the water.
                    float hollow=Mathf.PerlinNoise(83+p.x*.89f,p.z*.89f+offset);
                    float green=Mathf.SmoothStep(0,1,(hollow-.26f)*2.3f);
                    float shelf=cut.Shoulder*cut.Run;
                    void Tuft(float reach,float fall,float height)
                    {
                        float spread=Mathf.Min(Range(.78f,1.24f)*height,
                            (TalusReach*.001f-reach-RidgePlanting.WindMargin)/original);
                        if(spread<.3f) return;
                        var foot=p+normal*reach-Vector3.up*(fall+.027f);
                        var scale=new Vector3(spread,height,spread*Range(.82f,1));
                        plants.AddStand("StrandSedge",Matrix4x4.TRS(foot,
                            Quaternion.Euler(0,random.Next(360),0),scale));
                    }
                    if (Range(0,1)<(.14f+.72f*mass)*(.42f+.58f*green))
                    {
                        float inset=Mathf.Min(.36f,remaining*.54f+.04f);
                        float tall=Range(.43f,.85f)+mass*(.24f+.5f*green);
                        Tuft(-Range(.035f,inset),0,tall);
                        if (green>.56f && remaining>.73f && Range(0,1)<mass*.64f)
                            Tuft(-Range(.42f,.83f),0,tall*Range(.48f,.76f));
                    }
                    // On a steep cut, stay on the bank. Where a ledge
                    // collects silt, seat each shorter fan in that joint.
                    if (shelf<.072f || cut.Fall>shelf*1.24f) continue;
                    float damp=Mathf.PerlinNoise(p.z*.57f+19,p.x*.57f+offset);
                    float pool=Mathf.SmoothStep(0,1,(damp-.35f)*3.2f);
                    if (Range(0,1)<(.12f+.74f*pool)*mass)
                    {
                        float t=Range(.29f,.81f);
                        Tuft(t*shelf,t*cut.Fall,Range(.52f,.86f)+.18f*pool);
                    }
                }
            }
            // The lee of each rising bed carries a continuous thicket.
            // Keep it in the observer's existing ground-cover batch.
            Headlands(map,coast,(x,y,angle,span,mass)=>
            {
                float dx=Mathf.Cos(angle),dz=Mathf.Sin(angle);
                for(int i=0;i<2+5*mass;i++)
                {
                    float across=span*Range(.27f,.83f),along=span*Range(-.81f,.79f);
                    int u=x+Mathf.RoundToInt(1000*(dx*along-dz*across));
                    int v=y-Mathf.RoundToInt(1000*(dz*along+dx*across));
                    float width=Range(.68f,StrandRadius-RidgePlanting.WindMargin);
                    int gap=Setback(width,false);
                    if(!coast.Dry(u,v,gap,gap))continue;
                    float crown=mass*Range(.86f,1.85f)*(1-.62f*Mathf.Abs(along)/span);
                    Plant("NurseryGreen",u,v,width,.61f+crown);
                }
            });
            if (map.Flanks) Riparian(map,coast,plants);
            return plants;
        }

        // FS-N01. A dipping outcrop crosses the point obliquely. Follow
        // both returns down to the water, but carry one strike upslope,
        // independent of the chart's rectangular parcels and the camera.
        private static void Headlands(RidgeMap map,RidgeCoast coast,
            System.Action<int,int,float,float,float> plate,
            System.Action<ShoreEdge,bool,float>? face=null)
        {
            var draw=new System.Random(map.Dress(1)+8723);
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            var returns=new Dictionary<(int,int),ShoreEdge>();
            foreach(var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                returns[(end.X,end.Y)]=edge;
            }
            foreach(var edge in coast.Shores)
            {
                // The river inlet and the ends of the survey have their
                // own continuous profiles. Only use real two-sided turns.
                if(!returns.TryGetValue((edge.X,edge.Y),out var incoming))continue;
                bool island=edge.Region>=RidgeMap.Banks;
                float angle=Mathf.Atan2(edge.DY,-edge.DX)+Range(.51f,1.03f);
                float dx=Mathf.Cos(angle),dz=Mathf.Sin(angle);
                float length=Range(7,12)*(island ? 1.48f : 1);
                // Keep this stream identical in the strand and rock passes.
                float left=length*Range(.36f,.69f),right=length*Range(.43f,.85f);
                face?.Invoke(incoming,true,left);
                face?.Invoke(edge,false,right);
                float phase=Range(0,6);
                for(float s=1.6f;s<length;s+=Range(1.24f,2.39f))
                {
                    float t=s/length;
                    float swing=t*(1.68f*Mathf.Sin(s*.52f+phase)+Range(-.91f,.91f));
                    int x=edge.X+Mathf.RoundToInt(1000*(dx*s-dz*swing));
                    int y=edge.Y-Mathf.RoundToInt(1000*(dz*s+dx*swing));
                    float mass=(1-Smooth(.42f,1,t))*Range(.66f,1);
                    float span=Mathf.Min(s*.30f,.92f+2.47f*mass);
                    // Fractured rings span <1.37 radii on each axis. Bound
                    // the oblique footprint of the whole slab at any yaw.
                    int gap=Mathf.CeilToInt(1700*span);
                    if(!coast.Dry(x,y,gap,gap))continue;
                    plate(x,y,angle+Range(-.31f,.28f),span,mass);
                }
            }
        }

        // Guide 1.0 CU-W01 / CW-W01 and R1 CU-N01, FS-N01, CU-N11, FS-N04.
        // The shoreline is a continuous working edge. No dock, ramp, crew,
        // resource or private starting choice contributes to this geometry.
        internal static (ValleyMesh.TidalBank Bank,(string Name,ValleyMesh Geometry,bool Shadows)[] Scenery)
            Estuary(RidgeMap map,RidgeCoast coast,ValleyMesh? canopy=null,ValleySea.Chart? chart=null)
        {
            var dry=new ValleyMesh();
            var submerged=new ValleyMesh { SmoothSharedVertices=true };
            var strand=new ValleyMesh();
            var uplands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(0)+9817,true);
            var wash=new Landscape(new ValleyMesh(),map.Dress(1)+9329,true,strand);
            var beachStone=map.Capes ? new Landscape(new ValleyMesh(),map.Dress(1)+13579,true,strand) : null;
            float X(int x)=>(x-RidgeLayout.OriginX)*.001f;
            float Z(int y)=>(map.MainY-y)*.001f;
            const float water=ValleyFall.Water;
            const float bench=RidgeMap.ShelfRise*.001f;
            const float lip=RidgeCoast.BankHeight*.001f;
            float flankLimit=(map.Flanks ? map.Margin : EstuaryFlank)*.001f;
            const float fade=EstuaryFade;
            const float deep=water-18;
            float mouth=Z(coast.ShelfTop);

            // Preserve every endpoint, including short returns at the back
            // of a bay. The additional rings sample the submerged cut and
            // its transition into the navigable channel, never a new wall.
            chart ??= new ValleySea.Chart(map,coast);
            var xx=chart.X;
            var yy=chart.Y;
            var band=chart.Band;
            var floor=new int[xx.Length,yy.Length];
            var beach=new int[xx.Length,yy.Length];
            float StrandDistance(int i,int j)=>Mathf.Min(Mathf.Min(18,band[i,j].Gap),
                .001f*Mathf.Max(0,Mathf.Abs(xx[i]-RidgeLayout.OriginX)-RidgeMap.ThirdHalf));
            // The sounding reaches zero at the surveyed lip. Sink the hidden
            // bed a little farther, so a corner with three zero soundings
            // cannot leave an opaque triangle coplanar with the sea.
            const float bedRecess=.13f;
            float Bed(int i,int j)=>water-Mathf.Max(bedRecess,band[i,j].Depth(ValleySea.Sounding(coast,xx[i],yy[j])));
            // The rear slopes meet the two river terraces and the inlet.
            // Shade the actual public grade. Keep a full flat lip at the
            // outer end of every slope for the dock and landing geometry.
            Vector3 FaceNormal(int x,int y)
            {
                const int sample=250;
                int dx=coast.Grade(x-sample,y)-coast.Grade(x+sample,y);
                int dz=coast.Grade(x,y+sample)-coast.Grade(x,y-sample);
                return new Vector3(dx,2*sample,dz).normalized;
            }
            int GroundPoint(ValleyMesh tile,float x,float z,float h,float gap,Color32 deposit=default)
            {
                float slope=(bench-lip)/(RidgeCoast.Slope*.001f);
                var n=h>lip ? new Vector3(0,1,slope).normalized : Vector3.up;
                return tile.Add(new Vector3(x,h,z),n,deposit,
                    new Vector4(gap,1,h-water,21));
            }
            float DryHeight(int x,int y)
            {
                if (map.Relief)
                {
                    int radius=Mathf.Abs(x-RidgeLayout.OriginX);
                    bool north=y==coast.ShelfTop && radius<=coast.SideStart;
                    if (north || y>=coast.ShelfTop && radius==coast.SideStart)
                    {
                        // A cut elsewhere can insert an extra line through
                        // a seam. Keep this vertex on the original straight
                        // edge, avoiding a second millimetre rounding.
                        const int pitch=RidgeMap.ReliefPitch;
                        int at=north ? x : y;
                        int rem=(at-(north ? RidgeLayout.OriginX : RidgeLayout.SouthY))%pitch;
                        if (rem<0) rem+=pitch;
                        int lo=Mathf.Max(at-rem,north ? RidgeLayout.OriginX-coast.SideStart : coast.ShelfTop);
                        int hi=Mathf.Min(at-rem+pitch,north ? RidgeLayout.OriginX+coast.SideStart : coast.Bottom);
                        if (at>lo && at<hi)
                        {
                            int a=north ? coast.Grade(lo,y) : coast.Grade(x,lo);
                            int b=north ? coast.Grade(hi,y) : coast.Grade(x,hi);
                            return Mathf.Lerp(a*.001f,b*.001f,(at-lo)/(float)(hi-lo));
                        }
                    }
                }
                return coast.Grade(x,y)*.001f;
            }
            int Sample(int i,int j,bool land)
            {
                var lookup=land ? beach : floor;
                if (lookup[i,j]!=0) return lookup[i,j]-1;
                int x=xx[i],y=yy[j];
                // Duplicate the *position* along the edge on two planes.
                // One continuous vertical face joins them. A blended water
                // triangle here would leave the last metre of a dock afloat.
                float h=land ? DryHeight(x,y) : Bed(i,j);
                float gap=land ? StrandDistance(i,j) : 0;
                var deposit=band[i,j].Deposit;
                var tile=land ? dry : submerged;
                int at;
                if (land && map.Flanks && h>lip+.001f)
                    at=tile.Add(new Vector3(X(x),h,Z(y)),FaceNormal(x,y),deposit,
                        new Vector4(gap,1,h-water,21));
                else at=GroundPoint(tile,X(x),Z(y),h,gap,deposit);
                lookup[i,j]=at+1;
                return at;
            }
            var rimTop=new int[chart.Seam.Count];
            var rimBed=new int[chart.Seam.Count];
            int Point(int k,bool land)
            {
                if (k>=0) return Sample(k%xx.Length,k/xx.Length,land);
                int index=~k;
                var ring=land ? rimTop : rimBed;
                if (ring[index]==0)
                {
                    var p=chart.Seam[index];
                    var a=band[p.A%xx.Length,p.A/xx.Length].Deposit;
                    var b=band[p.B%xx.Length,p.B/xx.Length].Deposit;
                    ring[index]=GroundPoint(land ? dry : submerged,p.X,p.Z,
                        land ? lip : water-bedRecess,0,Color32.Lerp(a,b,p.T))+1;
                }
                return ring[index]-1;
            }
            void Polygon(int[] loop,bool land)
            {
                int root=Point(loop[0],land);
                var tile=land ? dry : submerged;
                for (int k=2;k<loop.Length;k++)
                {
                    int b=Point(loop[k-1],land),c=Point(loop[k],land);
                    if (root!=b && root!=c && b!=c) tile.Face(root,b,c);
                }
            }
            for (int j=0;j<yy.Length-1;j++)
            for (int i=0;i<xx.Length-1;i++)
            {
                // South of the inlet the survey's central dry rectangle
                // masks shipping only. The original land and river own it.
                if (map.Flanks && yy[j]>=coast.ShelfTop &&
                    xx[i]>=RidgeLayout.OriginX-coast.SideStart && xx[i+1]<=RidgeLayout.OriginX+coast.SideStart) continue;
                if (chart.Split(i,j,out var cell))
                {
                    Polygon(cell.Land,true);
                    Polygon(cell.Sea,false);
                    continue;
                }
                bool land=chart.Dry[i,j];
                var surface=land ? dry : submerged;
                int a=Sample(i,j,land),b=Sample(i+1,j,land);
                int c=Sample(i+1,j+1,land),d=Sample(i,j+1,land);
                if (land && map.Relief) surface.SlopeFace(a,b,c,d);
                else surface.Face(a,b,c,d);
            }

            // Keep the dry bearing coincident with its survey and round the
            // shoulder below it. Fade to zero runout at every return, then
            // continue below the lowest wave into the sampled bed.
            void Edge(Vector3 start,Vector3 finish,Vector3 normal,bool tidal=false,bool talus=true,
                bool folded=false,bool junction=false)
            {
                float length=(finish-start).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/(tidal ? StrandStep : .83f)));
                int last=0;
                for (int k=0;k<=count;k++)
                {
                    var p=Vector3.Lerp(start,finish,k/(float)count);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    float sand=tidal ? ValleySea.Sediment(p.x,p.z) : 0;
                    var cut=new TidalFace(p,remaining,tidal,sand);
                    float fault=cut.Fault, bay=cut.Bay, run=cut.Run;
                    // At the turn the same rock continues behind the toe
                    // stones. Keep the sand on the dry bearing and wash it
                    // down into the pockets, away from the exposed face.
                    float turn=junction ? 1-Smooth(0,TalusShoulder,Mathf.Abs(Mathf.Abs(p.x)-coast.SideStart*.001f)) : 0;
                    int V(float reach,float level,float shade,float rake,bool inland=false,float deposit=1)
                    {
                        byte tone=(byte)(shade*(106+54*fault));
                        var q=new Vector3(p.x,level,p.z)+normal*(reach*run);
                        var facing=((inland ? -normal : normal)+Vector3.up*(rake*run)).normalized;
                        return strand.Add(q,facing,new Color32(tone,tone,tone,0),
                            new Vector4(sand*deposit,0,level-water,21));
                    }
                    int top;
                    float toe=1;
                    if (folded)
                    {
                        // CU-N01 / FS-N01. Roll the exposed bed up from the
                        // surveyed bearing. The low broken ridge and its
                        // seaward nose stay inside the original runout.
                        float bed=Smooth(.25f,.68f,fault+.17f*(bay-.5f)-.10f*sand);
                        float grain=Smooth(.24f,.76f,Mathf.PerlinNoise(89+p.z*1.13f,43+p.x));
                        float spur=Smooth(.32f,.69f,.51f*grain+.49f*fault);
                        float rise=.015f+.31f*spur+.10f*bed;
                        float ridge=.16f+.17f*grain;
                        float fines=1-.88f*spur;
                        float joint=.09f+.74f*(1-grain);
                        float bevel=.17f+.11f*grain, lower=joint, upper=joint+.12f;
                        float plate=0;
                        // The first point and its lee carry two dipping
                        // plates. One broad shelf fractures into a shorter
                        // step, then into the existing stones at the wash.
                        // Keep every plan coordinate and wet edge fixed.
                        float at=(Mathf.Abs(p.x)*1000-coast.SideStart-RidgeCoast.DryLength)/RidgeCoast.DockHalf;
                        if (at>0 && at<1)
                        {
                            const float split=.58f;
                            bool first=at<split;
                            float dip=first ? at/split : (at-split)/(1-split);
                            plate=Smooth(0,first ? .10f : .18f,dip)*(1-Smooth(.71f,1,dip));
                            float tilt=(first ? 1 : .73f)*(1-dip);
                            rise=Mathf.Lerp(rise,.079f+.31f*tilt+.035f*fault,plate);
                            bevel=Mathf.Lerp(bevel,.055f+.05f*grain,plate);
                            fines=Mathf.Lerp(fines,.09f+.12f*grain,plate);
                            lower=Mathf.Lerp(lower,.08f+.42f*tilt,plate);
                            upper=Mathf.Lerp(upper,.32f+.42f*tilt+.10f*fault,plate);
                        }
                        float peak=Mathf.Lerp(p.y-.18f*cut.Fall,p.y+rise,Smooth(0,.82f,remaining));
                        // Split normals at the fracture. The scan projects
                        // along each face without reversing midway across it.
                        top=V(0,p.y,.78f,1.1f,true);
                        V(ridge,peak,1.18f,3.1f,true,fines);
                        V(ridge,peak,1.18f,5.2f,deposit:fines);
                        V(ridge+.16f+.14f*bed,Mathf.Lerp(peak,p.y-cut.Fall,bevel),
                            1.04f+.21f*plate,1.7f+1.8f*plate,deposit:fines);
                        // Expose the tilted beds in short lenses. Where
                        // one dies out, carry a continuous slope down to
                        // the wash instead of an unbroken ledge and shadow.
                        float shoulder=p.y-cut.Fall;
                        float spray=water+.10f+.23f*bay*(1-sand);
                        float pocket=Smooth(.29f,.73f,.68f*(1-fault)+.32f*bay);
                        float washLine=.63f+.15f*bed-.35f*pocket;
                        float face=Mathf.Lerp(washLine,cut.Shoulder,joint);
                        float ledge=Mathf.Lerp(washLine,cut.Shoulder,joint+.12f);
                        V(cut.Shoulder,shoulder,1.03f-.24f*plate,1.4f-1.18f*plate,deposit:fines);
                        V(Mathf.Lerp(ledge,.52f+.35f*bed,spur),Mathf.Lerp(spray,shoulder,upper),
                            1+.18f*spur+.13f*plate,1.3f+1.4f*spur,deposit:fines);
                        V(Mathf.Lerp(face,.31f+.16f*bed,spur),Mathf.Lerp(spray,shoulder,lower),
                            .95f-.26f*spur-.09f*plate,1.3f-1.5f*spur,deposit:fines);
                        V(washLine,spray,.91f+.13f*sand,1.1f,deposit:.40f+.41f*pocket);
                        toe=.89f-.36f*pocket;
                    }
                    else
                    {
                        top=V(0,p.y,1,6);
                        V(cut.Shoulder,p.y-cut.Fall,1.09f,2.2f,deposit:1-.63f*turn);
                        if (tidal) V(.74f+.19f*fault,water+.10f+.23f*bay*(1-sand),
                            .81f+.13f*sand,1.1f,deposit:1-.89f*turn);
                        else V(.39f+.43f*fault,water+.14f+.26f*bay,.81f,1.1f);
                    }
                    V(toe,water-.14f,.88f,1.7f);
                    V(.84f,water-RidgeCoast.Draft*.001f,.63f,0);
                    if (k!=0)
                        for (int r=0;r<(folded ? 9 : 4);r++)
                            if (!folded || r!=1) strand.Face(last+r,last+r+1,top+r+1,top+r);
                    last=top;
                    if(tidal && talus && remaining>.34f)
                        wash.Talus(p-normal*(turn*.07f)-Vector3.up*(turn*.09f),normal,run,fault,bay,remaining,sand);
                    if(folded && remaining>.82f)
                        beachStone!.CapeToe(p,normal,run*toe,remaining,fault,bay,sand);
                }
            }
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                bool point=map.Capes && edge.Region<RidgeMap.Banks && edge.DY<0 &&
                    Mathf.Abs(edge.X-RidgeLayout.OriginX)==coast.SideStart;
                bool junction=point || map.Capes && edge.Region<RidgeMap.Banks && edge.DY<0 &&
                    Mathf.Abs(end.X-RidgeLayout.OriginX)==coast.SideStart;
                Edge(new Vector3(X(edge.X),lip,Z(edge.Y)),new Vector3(X(end.X),lip,Z(end.Y)),
                     new Vector3(edge.DX,0,-edge.DY),true,junction:junction);
                wash.ReturnStone(new Vector3(X(edge.X),point ? lip-.13f : lip,Z(edge.Y)));
            }
            // Carry the existing cut section along each oblique shoulder.
            // The lip follows the public segment. The outer deposits use
            // a separate stream from the working faces and island trees.
            foreach (var cut in coast.Cuts)
            {
                var normal=new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X).normalized;
                // Only the free return carries the fold. The first chord
                // shares the working face's mineral exposure at the turn.
                int radius=Mathf.Min(Mathf.Abs(cut.X-RidgeLayout.OriginX),Mathf.Abs(cut.EndX-RidgeLayout.OriginX));
                bool outer=map.Capes && cut.Region<RidgeMap.Banks && Mathf.Max(cut.Y,cut.EndY)<coast.BaseY;
                Edge(new Vector3(X(cut.X),lip,Z(cut.Y)),new Vector3(X(cut.EndX),lip,Z(cut.EndY)),
                    normal,true,false,outer && radius>coast.SideStart,outer && radius==coast.SideStart);
            }
            // A separate stream preserves the inlet, talus and island trees.
            // Keep the ledges in the same apron-clipped visual strata.
            var beds=new Landscape(new ValleyMesh(),map.Dress(1)+12967,true,strand);
            Headlands(map,coast,(x,y,angle,span,mass)=>
                beds.Fold(new Vector3(X(x),coast.Grade(x,y)*.001f,Z(y)),angle,span,mass),
                (edge,reverse,length)=>
                {
                    var c=edge.At(reverse ? edge.Length : 0);
                    var normal=new Vector3(edge.DX,0,-edge.DY);
                    beds.Promontory(new Vector3(X(c.X),lip,Z(c.Y)),normal,reverse,
                        Mathf.Min(length,edge.Length*.0005f));
                });
            // A broken upper course follows the wet line on the seeded
            // chart. Only the rendering batch changes. The dry surface
            // and submerged bed keep their original grids.
            var reefs=new Landscape(new ValleyMesh(),map.Dress(1)+8147,true,strand);
            foreach (var edge in coast.Shores)
            {
                var corner=new Vector3(X(edge.X),lip,Z(edge.Y));
                var normal=new Vector3(edge.DX,0,-edge.DY);
                reefs.Strata(corner,normal,edge.Length*.001f,edge.Region>=RidgeMap.Banks);
            }
            var headlands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(1)+1711,true,uplands.Rock);
            var rims=new List<Vector3[,]>(2);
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
                List<Vector3>? wall=null;
                if (map.Relief)
                {
                    // The eased descent is not a straight line. Interpolate
                    // only between actual rim vertices, retaining every
                    // join of the picking mesh on this exposed river wall.
                    wall=new List<Vector3>();
                    int start=System.Array.BinarySearch(yy,coast.ShelfTop);
                    int stop=System.Array.BinarySearch(yy,innerY);
                    Vector3 from=a;
                    for (int j=start-1;j>=stop;j--)
                    {
                        var to=new Vector3(a.x,coast.Grade(inside,yy[j])*.001f,Z(yy[j]));
                        int parts=Mathf.Max(1,Mathf.CeilToInt((to.z-from.z)/StrandStep));
                        for (int k=0;k<parts;k++) wall.Add(Vector3.Lerp(from,to,k/(float)parts));
                        from=to;
                    }
                    wall.Add(from);
                }
                rims.Add(wash.Inlet(a,toe,btm,side,wall));
                if(map.Flanks)
                {
                    // No old dry scenery beyond the rim. Carry the bed
                    // below the open water to meet the outer divide.
                    int e=side>0 ? xx.Length-1 : 0;
                    for(int j=1;j<yy.Length;j++)
                    {
                        int toe0=Sample(e,j-1,false), toe1=Sample(e,j,false);
                        int deep0=GroundPoint(submerged,side*(flankLimit+fade),Z(yy[j-1]),deep,0);
                        int deep1=GroundPoint(submerged,side*(flankLimit+fade),Z(yy[j]),deep,0);
                        if(side>0) submerged.Face(toe0,deep0,deep1,toe1);
                        else submerged.Face(toe1,deep1,deep0,toe0);
                    }
                    // Continue each home beach a few metres beyond play.
                    // The south hills close over the bed, never the map.
                    int last=yy.Length-1;
                    for(int i=0;i<xx.Length-1;i++)
                    {
                        if(side*(xx[i]-RidgeLayout.OriginX)<coast.SideStart ||
                            side*(xx[i+1]-RidgeLayout.OriginX)<coast.SideStart) continue;
                        bool land=chart.Dry[i,last-1] || chart.Split(i,last-1,out _) &&
                            !coast.Wet(xx[i],coast.Bottom) && !coast.Wet(xx[i+1],coast.Bottom);
                        var tile=land ? strand : submerged;
                        float Height(int k)=>land ? coast.Grade(xx[k],coast.Bottom)*.001f : Bed(k,last);
                        int Join(int k,float away,float level)=>GroundPoint(tile,X(xx[k]),Z(coast.Bottom)-away,level,
                            land ? StrandDistance(k,last) : 0,band[k,last].Deposit);
                        float h0=Height(i), h1=Height(i+1);
                        float outcrop=5+3*Mathf.Sin(X(xx[i])*.23f);
                        float run=5+3*Mathf.Sin(X(xx[i+1])*.23f);
                        tile.Face(Join(i,0,h0),Join(i+1,0,h1),Join(i+1,run,h1),Join(i,outcrop,h0));
                        tile.Face(Join(i,outcrop,h0),Join(i+1,run,h1),Join(i+1,run+12,deep),Join(i,outcrop+12,deep));
                    }
                    continue;
                }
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
                int flank=side>0 ? xx.Length-1 : 0;
                for (int j=0;j<yy.Length-1;j++)
                {
                    bool land=yy[j]>=outerY;
                    var tile=land ? strand : submerged;
                    int Join(float x,int k) => GroundPoint(tile,x,Z(yy[k]),
                        land ? coast.Grade(outside,yy[k])*.001f : Bed(flank,k),
                        land ? StrandDistance(flank,k) : 0,band[flank,k].Deposit);
                    Strip(tile,Join(corner.x,j),Join(rim.x,j),Join(rim.x,j+1),Join(corner.x,j+1));
                    int Shelf(int k)=>GroundPoint(submerged,rim.x,Z(yy[k]),Bed(flank,k),0,band[flank,k].Deposit);
                    int Far(int k)=>GroundPoint(submerged,rim.x+side*fade,Z(yy[k]),deep,0);
                    Strip(submerged,Shelf(j),Far(j),Far(j+1),Shelf(j+1));
                }
            }
            float beyond=Z(coast.Top);
            float offshore=Bed(System.Array.BinarySearch(xx,RidgeLayout.OriginX),0);
            int North(float x,bool horizon) => GroundPoint(submerged,x,beyond+(horizon ? fade : 0),
                horizon ? deep : Mathf.Lerp(offshore,deep,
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
            if (canopy!=null)
            {
                // Follow the new outer crease in short groups. Keep the
                // scaled leaves inside the wet strip, including wind sway.
                float radius=PlantRadius("StrandSedge",map.Scale);
                foreach (var face in rims)
                {
                    // A separate stream per bank. Sedge grows in pockets
                    // along the fold, independent of the rock vertex pitch.
                    var draw=new System.Random(face[0,0].x<0 ? 3901 : 7139);
                    float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                    int end=face.GetLength(0)-6;
                    for(float at=5;at<end;at+=Range(.69f,1.86f)/StrandStep)
                    {
                        int count=draw.Next(3,9);
                        for(int i=0;i<count && at<end;i++,at+=Range(.075f,.21f)/StrandStep)
                        {
                            int k=(int)at;
                            var root=Vector3.Lerp(face[k,3],face[k+1,3],at-k);
                            float x=Mathf.Abs(root.x-face[0,0].x);
                            float room=Mathf.Min(x,TalusReach*.001f-x)-RidgePlanting.WindMargin;
                            if(room<.043f) continue;
                            float bed=Mathf.PerlinNoise(47+root.x,81+root.z*.28f);
                            if(bed<.50f) continue;
                            float edge=Mathf.Abs(2f*i/(count-1)-1);
                            float height=Range(.24f,.43f)*(.4f+.95f*bed)*(1-.52f*edge);
                            float wide=room/radius*Range(.69f,1);
                            var size=new Vector3(wide,height,wide);
                            canopy.AddStand("StrandSedge",Matrix4x4.TRS(root-Vector3.up*.021f,
                                Quaternion.Euler(0,Range(0,360),0),size));
                        }
                    }
                }
            }
            // The old lateral moraines sat on top of the extended shelf.
            // Even with full grid jitter each skirt spans <1.4 radii.
            // Clear the fade on both axes and sink the skirts to deep bed.
            float ridgeLine=flankLimit+fade+32;
            var divide=new Landscape(new ValleyMesh(),23717,true);
            foreach (int side in new[]{-1,1})
            {
                // Stagger the exposed toes. The upper cuts climb the
                // drowned valley sides without closing off the sea.
                divide.Moraine(new Site("Flanking headland",side*(ridgeLine+118),mouth+134+44*side,84,98,62,0),deep);
                divide.Moraine(new Site("Outer ridge",side*(ridgeLine+157),mouth+342+72*side,110,181,91,0),deep);
                divide.Moraine(new Site("Far shore",side*(ridgeLine+48),beyond+fade+212-56*side,198,108,64+17*side,0),deep);
            }
            return (new ValleyMesh.TidalBank(dry,strand),new[]
            {
                ("Submerged cuts",submerged,false),
                ("Shore outcrops",uplands.Rock,true),
                ("Outer headlands",divide.Rock,false)
            });
        }

        private sealed partial class Landscape
        {
            // Long, overlapping shelves, weathered back into the bank.
            // Below the tide their flared feet reach no farther than the
            // original talus. The longest axis follows the local face.
            public void Promontory(Vector3 corner,Vector3 normal,bool reverse,float length)
            {
                const float reach=TalusReach*.001f;
                var along=Vector3.Cross(Vector3.up,normal)*(reverse ? -1 : 1);
                float angle=normal.x==0 ? 0 : Mathf.PI*.5f;
                // Bridge the two cuts with a single oblique prow. As in
                // Talus, bury even the high side of the tilted crown below
                // the bearing. Leave the upper landing surface untouched.
                if(!reverse)
                    Slab(corner-Up(.91f),reach*.45f,.70f,reach*.53f,angle+Range(.35f,.91f),
                        Granite(random.Next(6)),8,tidal:true);
                for(float s=.42f;s<length;)
                {
                    float mass=1-Smooth(.23f,length,s);
                    float width=Mathf.Min(.68f*s,Range(.82f,2.71f)*(.48f+.52f*mass));
                    float depth=Range(.32f,.42f);
                    float height=Range(.57f,.71f);
                    var crest=corner+along*s+normal*(reach-1.37f*depth);
                    float burial=.14f*(1-mass)+Range(.013f,.068f);
                    Slab(crest-Up(1.27f*height+burial),width,height,depth,angle,
                        Granite(random.Next(6)),8,tidal:true);
                    s+=width*Range(1.04f,1.63f);
                }
            }

            public void Fold(Vector3 p,float angle,float span,float mass)
            {
                // Wide, low exposures break through the soil on the lee
                // slope. Sink the roots and keep the original grade intact.
                float height=.09f+.12f*mass;
                Slab(p-Up(.66f*height),span,height,span*Range(.48f,.72f),angle,
                    Granite(random.Next(6)),8,tidal:true);
            }

            // A low succession of dipping plates along each exposed
            // point. Sweep the broader roots inland and the narrower
            // plates down the face. Separate banks use a public seed.
            public void Strata(Vector3 start,Vector3 normal,float length,bool island)
            {
                var tangent=Vector3.Cross(Vector3.up,normal);
                float turn=Mathf.Atan2(tangent.z,tangent.x);
                const float lip=RidgeCoast.BankHeight*.001f;
                const float reach=TalusReach*.001f;
                float phase=Range(0,6.28f);
                float sweep=Range(.16f,.42f);
                float fall=Range(.11f,.31f);
                float scale=island ? 1.65f : 1;
                for(float s=.55f;s<length;s+=Range(1.47f,3.44f))
                {
                    float end=Mathf.Min(s,length-s);
                    float crest=.5f+.5f*Mathf.Cos(phase+s*sweep);
                    float point=1-Smooth(2,14*scale,end);
                    var seat=start+tangent*s;
                    // A dipping bed breaks out at the exposed points, but
                    // disappears under the gravel along sheltered reaches.
                    float sand=ValleySea.Sediment(seat.x,seat.z);
                    float weight=Mathf.Max(point*(1-.48f*sand),crest*(.94f-.83f*sand));
                    if(weight<.36f || Unit()>.28f+weight) continue;
                    // The top course dips underneath the dry terrace.
                    // A thin toe straddles the wet line. Taper each
                    // span back before turning onto the adjacent face.
                    float width=Mathf.Min(end*.65f,Range(1.15f,2.69f)*(.52f+weight));
                    float depth=Range(.51f,.96f)*(.42f+1.1f*weight);
                    float rise=.49f+weight*Range(.55f,1.05f);
                    var outer=seat+normal*(reach-1.37f*depth);
                    // Stagger crowns. Leave runs of bare cut between ledges.
                    float sink=Mathf.Lerp(1.14f,.71f,weight*(.49f+.51f*crest));
                    Slab(outer-Up(sink*rise),width,rise,depth,turn,Granite(random.Next(6)),8,tidal:true);
                    if(point<.35f || end<3.5f)continue;
                    float inwardReach=Mathf.Min(end*.56f,3.45f*weight);
                    float pitch=turn+fall+Range(.09f,.33f);
                    float ridge=Range(.36f,1.12f)*weight;
                    var inner=seat-normal*(.41f+1.57f*inwardReach);
                    inner.y=lip-.49f*ridge;
                    Slab(inner,inwardReach,ridge,inwardReach*.67f,pitch,Granite(random.Next(6)),8,tidal:true);
                }
            }

            // The dry line changes grade at the toe, but the exposed beds
            // and their debris run continuously down to the last return.
            public Vector3[,] Inlet(Vector3 a,Vector3 toe,Vector3 btm,int side,List<Vector3>? wall)
            {
                const float water=ValleyFall.Water;
                const float reach=TalusReach*.001f;
                const int rows=12;
                int slope=Mathf.CeilToInt((toe.z-a.z)/StrandStep);
                int count=wall!=null ? wall.Count-1 : slope+Mathf.CeilToInt((btm.z-toe.z)/StrandStep);
                var face=new Vector3[count+1,rows];
                var normal=Vector3.left*side;
                for (int k=0;k<=count;k++)
                {
                    var p=wall!=null ? wall[k] : k<slope ? Vector3.Lerp(a,toe,k/(float)slope)
                                  : k==count ? btm : Vector3.Lerp(toe,btm,(k-slope)/(float)(count-slope));
                    float remaining=Mathf.Min(p.z-a.z,btm.z-p.z);
                    var cut=new TidalFace(p,remaining);
                    float rib=Smooth(.31f,.68f,cut.Fault);
                    float spur=Smooth(.33f,.67f,Mathf.PerlinNoise(92+p.x,31+p.z*.085f));
                    float ledge=Mathf.Min(reach,remaining)*(.10f+.49f*spur+.41f*rib);
                    float run=Mathf.Clamp(cut.Run,0,reach);
                    float crest=p.y-Mathf.Clamp(cut.Fall+.19f*(1-rib),.04f,.24f*(p.y-water));
                    float spray=water+.09f+.19f*cut.Bay;
                    float joint=.40f+.39f*Smooth(.29f,.71f,Mathf.PerlinNoise(16+p.z*.17f,29+p.x));
                    float heel=.08f+.20f*cut.Bay;
                    Vector3 V(float level,float offset)=>new Vector3(p.x,level,p.z)+normal*offset;
                    // Roll the cliff itself above the surveyed rim. Long
                    // broken spurs carry shorter teeth, with shallow saddles
                    // between them. Pinch the return into the original cut
                    // gradually so no ledge ends in a flat underside.
                    float fade=Smooth(0,2.4f,remaining);
                    float grain=Smooth(.24f,.76f,Mathf.PerlinNoise(89+p.z*1.13f,43+p.x));
                    float mass=Mathf.Max(spur,.64f*cut.Bay);
                    float rise=.024f+.062f*grain+mass*(.091f+.21f*rib+.13f*grain);
                    float peak=Mathf.Lerp(Mathf.Lerp(p.y,crest,.42f),p.y+rise,fade);
                    float shoulder=ledge*Mathf.Clamp01(cut.Shoulder);
                    float width=Mathf.Min(reach*.94f,shoulder+.43f*fade*(peak-crest));
                    face[k,0]=p;
                    face[k,1]=V(Mathf.Lerp(p.y,peak,.58f),width*.27f);
                    face[k,2]=V(peak,width*(.55f+.21f*grain));
                    face[k,3]=V(Mathf.Lerp(peak,crest,.12f+.15f*rib),width);
                    face[k,4]=V(crest,shoulder);
                    face[k,5]=V(Mathf.Lerp(spray,crest,joint+.036f),ledge*(.67f-.43f*spur));
                    face[k,6]=V(Mathf.Lerp(spray,crest,joint),ledge*.93f);
                    face[k,7]=V(Mathf.Lerp(spray,crest,heel+.07f),ledge*.57f);
                    face[k,8]=V(Mathf.Lerp(spray,crest,heel),run*(.38f+.60f*cut.Bay));
                    face[k,9]=V(spray,run*(.41f+.43f*rib));
                    face[k,10]=V(water-.14f,run);
                    face[k,11]=V(water-RidgeCoast.Draft*.001f,run*.84f);
                    if (remaining>.34f)
                        Talus(new Vector3(p.x,toe.y,p.z),normal,run,cut.Fault,cut.Bay,remaining);
                }

                // Weight both slopes equally so the thin upward catches
                // survive even next to a tall face. Tag these continuous
                // banks with -2 minus developed metres. Slabs (-1) retain local
                // projection. Both share water-relative wetting.
                var granite=LinearTint(Granite(0));
                var earth=LinearTint(0xc6af86);
                var developed=new float[rows];
                for (int k=0;k<=count;k++)
                for (int r=0;r<rows;r++)
                {
                    if (r==0)
                    {
                        // Measure up from the submerged toe. Each strip
                        // crosses the undercuts once, with no reversal or
                        // stretch where the crest turns back to the bank.
                        for(int j=rows-2;j>=0;j--)
                            developed[j]=developed[j+1]+Vector3.Distance(face[k,j],face[k,j+1]);
                    }
                    var p=face[k,r];
                    var along=face[Mathf.Min(count,k+1),r]-face[Mathf.Max(0,k-1),r];
                    var down=(p-face[k,Mathf.Max(0,r-1)]).normalized+
                             (face[k,Mathf.Min(rows-1,r+1)]-p).normalized;
                    var n=Vector3.Cross(down,along).normalized*side;
                    if (r==0) n=(n+2*Vector3.up).normalized;
                    float exposure=.76f+.70f*Mathf.Abs(p.x-a.x)/reach+.30f*Mathf.Max(0,n.y);
                    var tint=Weather(p,n,granite,exposure);
                    if (r<4) tint=Color.Lerp(tint,earth,1-Smooth(0,4,r));
                    int v=Rock.Add(p,n,tint,new Vector4(-2-developed[r],0,p.y-water,21));
                    if (k==0 || r==0) continue;
                    if (side>0) Rock.Face(v-rows-1,v-rows,v,v-1);
                    else Rock.Face(v-1,v,v-rows,v-rows-1);
                }
                return face;
            }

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
            // One broken nose per surveyed turn. Even the wide base ring
            // is contained in the same wet strip as the adjacent stones.
            public void ReturnStone(Vector3 corner)
            {
                float scale=TalusReach*.001f;
                float rise=Range(.61f,.94f);
                Slab(corner-Up(1.27f*rise+.02f),scale*.54f,rise,scale*.45f,Range(.04f,3f),
                    Granite(random.Next(6)),8,tidal:true);
            }

            public void Talus(Vector3 lip,Vector3 normal,float run,float fault,float bay,float remaining,float sand=0)
            {
                // Large fractured lenses give way to runs of smaller
                // chips. Leave open stretches of the darker cut between.
                float shoulder=1-Mathf.SmoothStep(0,1,remaining/TalusShoulder);
                if (Unit()>.14f+.68f*bay+.72f*shoulder) return;
                float angle=normal.x==0 ? 0 : Mathf.PI*.5f;
                float reach=TalusReach*.001f;
                float mass=Mathf.Max(shoulder,Mathf.Max(fault,bay));
                float rise=Range(.53f,.94f)+.22f*mass;
                float width=Mathf.Min(.59f*remaining,Range(.24f,.51f+.63f*mass));
                float depth=reach*Range(.26f,.46f);
                // The shared slab's axis reach is below 1.37 times its
                // radius. Its peak including both tilts stays below 1.27.
                float runout=Mathf.Min(.055f+run*.72f,reach-1.37f*depth);
                // Bury the same course progressively in fine sediment.
                // Retain the draw sequence for the independent river inlet.
                float sink=Mathf.Max(.74f,1.27f*rise+Range(.013f,.099f))+.48f*sand;
                var root=lip+normal*runout-Up(sink);
                Slab(root,width,rise,depth,angle,Granite(random.Next(6)),7,tidal:true);
                if (Unit()>.55f) return;
                float scale=Range(.30f,.63f);
                float sign=Unit()<.5f ? -1 : 1;
                // A chip on the outward shelf stays below the dominant crest.
                var chip=root+Radial(angle)*(width*.71f*sign)+normal*(depth*.33f);
                Slab(chip,width*scale,rise*scale,depth*scale,angle,Granite(random.Next(6)),5,tidal:true);
            }

            // The same tilted stone rings as the inlet, in the actual
            // tangent frame of the exposed point. Their bases penetrate
            // the submerged cut and even their high corners stay below
            // the dry bearing. Leave the entire turning reserve intact.
            public void CapeToe(Vector3 lip,Vector3 normal,float toe,float remaining,float fault,float bay,float sand)
            {
                float mass=Smooth(.27f,.71f,.61f*fault+.39f*bay);
                if(Unit()>.17f+.37f*mass+.16f*(1-sand))return;
                var along=Vector3.Cross(Vector3.up,normal);
                float angle=Mathf.Atan2(along.z,along.x);
                const float reach=TalusReach*.001f;
                const float water=ValleyFall.Water;
                const float root=water-RidgeCoast.Draft*.001f;
                void Stone(float shift,float width,float depth,float exposure,int sides)
                {
                    // Slab spans less than 1.37 radii on either axis.
                    // Clamp against the surveyed face and both ends of
                    // its chord, including each smaller companion chip.
                    float margin=1.37f*depth;
                    float outcrop=Mathf.Clamp(toe-depth*.16f,margin,reach-margin);
                    float span=Mathf.Min(width,(remaining*.66f-Mathf.Abs(shift))/1.37f);
                    var foot=lip+along*shift+normal*outcrop;
                    foot.y=root;
                    Slab(foot,span,water-root+exposure,depth,angle,Granite(random.Next(6)),sides,tidal:true);
                }
                float scale=Range(.56f,1)*(.45f+.55f*mass);
                float radius=.21f+.50f*scale;
                Stone(0,radius,.11f+.08f*scale,.09f+.22f*scale,7);
                if(Unit()<.44f+.23f*sand)
                    Stone(radius*.63f,Range(.08f,.22f),Range(.06f,.10f),Range(.03f,.12f),5);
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
