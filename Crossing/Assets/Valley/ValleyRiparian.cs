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

        private static int Dune(RidgeCoast coast,int apron)
        {
            int dune=coast.ShelfTop-RidgeCoast.Slope;
            foreach (var seam in coast.Seams) dune=Mathf.Min(dune,seam.Y-apron);
            return dune;
        }

        // Only cape woods within one side slope of the windward return,
        // with at least a full service depth of bare ground before the
        // existing beach growth. Two lot lengths is the maximum sheltered
        // fetch. Keep the same public footprint after felling.
        internal static int WindwardReach(RidgeMap map,(int X,int Y,int Width,int Depth) lot)
        {
            if (!map.Capes || map.Coast is not { } coast || lot.Y+lot.Depth>=coast.ShelfTop) return 0;
            int radius=Mathf.Abs(lot.X-RidgeLayout.OriginX)+lot.Width;
            if (radius>=coast.SideStart || coast.SideStart-radius>coast.SideEnd-coast.SideStart) return 0;
            int apron=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance+Mathf.CeilToInt(1000*StrandRadius);
            int gap=lot.Y-lot.Depth-Dune(coast,apron);
            return gap>Mathf.Max(apron,2*lot.Depth) && gap<=4*lot.Depth ? gap : 0;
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
                for (int i=0;i<survey.GroveCount;i++) reserve.Add(survey.Grove(bank,i));
                // A broad reserve around each surveyed road segment also
                // protects its bends. Ignore inland routes far from the shelf.
                foreach (var road in map.Roads(bank))
                {
                    if (Mathf.Min(road.Y,road.V)>coast.ShelfTop+apron) continue;
                    reserve.Add(((road.X+road.U)/2,(road.Y+road.V)/2,
                        Mathf.Abs(road.U-road.X)/2+HoldingPitch,Mathf.Abs(road.V-road.Y)/2+HoldingPitch));
                }
            }
            void Grounded(string key,int x,int y,int yaw,Vector3 size,int gap)
            {
                foreach (var area in reserve)
                    if (Mathf.Abs(x-area.X)<area.Width+gap && Mathf.Abs(y-area.Y)<area.Depth+gap) return;
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=(map.Grade(x,y)-RiparianSink)*.001f;
                plants.AddStand(key,Matrix4x4.TRS(foot,Quaternion.Euler(0,yaw,0),size));
            }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            {
                var lot=survey.Grove(bank,i);
                int run=WindwardReach(map,lot);
                if (run==0) continue;
                int climate=map.Dress(bank);
                var draw=new System.Random(unchecked(climate*751+lot.X*59+lot.Y*31));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                int lip=lot.Y-lot.Depth;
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
                            dz>.32f || heart<.23f ? "StrandSedge" : "NurseryGreen";
                        float tall=(.13f+heart*(.78f+.49f*wet))*Range(.72f,1.23f);
                        float width=(.38f+heart)*Range(.87f,1.46f);
                        int yaw=draw.Next(360);
                        float taper=Range(.66f,1);
                        if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                        width=Mathf.Min(width,(StrandRadius-RidgePlanting.WindMargin)/PlantRadius(key));
                        var size=MeadowCrown(key,new Vector3(width,tall,width*taper),heart);
                        int gap=Mathf.CeilToInt(1000*(PlantRadius(key)*size.x+RidgePlanting.WindMargin));
                        Grounded(key,x,y,yaw,size,gap);
                    }
                }
                // Older patches collect under the trees. Detached colonies
                // seed smaller offsets into the open, leaving broken edges
                // and bare soil between groups instead of paired hedgerows.
                float half=lot.Width*.001f;
                for (int k=0;k<4;k++)
                    Knot(half*Range(-.94f,.94f),Range(1.15f,5.55f),Range(2.27f,3.35f),Range(.74f,1),Range(-.91f,.91f));
                for (int k=0;k<4;k++)
                {
                    float t=(k+Range(.05f,.95f))*.25f;
                    float down=Mathf.Lerp(4,run*.001f-1,t);
                    float lateral=half*Range(-1.16f,1.16f);
                    float span=Range(2.27f,3.45f);
                    float angle=Range(0,2*Mathf.PI);
                    float vigor=Range(.68f,1)*(1-.34f*t);
                    Knot(lateral,down,span,vigor,angle);
                    float reach=span*Range(1.08f,1.92f);
                    Knot(lateral+Mathf.Cos(angle)*reach,down+Mathf.Sin(angle)*reach,
                        span*Range(.46f,.84f),vigor*Range(.52f,.93f),angle+Range(-1.2f,1.2f));
                }
            }
            // The working quay stops at SideStart. Its first oblique point
            // and hollow are public dry cuts, absent from the straight runs
            // seeded by Strand. Follow their actual bearings. No tree or
            // observer state enters this low, wind-pruned fringe.
            foreach (var cut in coast.Cuts)
            {
                int r0=Mathf.Abs(cut.X-RidgeLayout.OriginX),r1=Mathf.Abs(cut.EndX-RidgeLayout.OriginX);
                if (cut.Region>=RidgeMap.Banks || Mathf.Max(cut.Y,cut.EndY)>=coast.BaseY ||
                    Mathf.Min(r0,r1)<coast.SideStart ||
                    Mathf.Max(r0,r1)>coast.SideStart+RidgeCoast.DockHalf+RidgeCoast.DryLength) continue;
                var edge=new Vector2(cut.EndX-cut.X,cut.EndY-cut.Y);
                var tangent=edge.normalized;
                var inland=new Vector2(-tangent.y,tangent.x);
                int climate=map.Dress(cut.Region);
                var draw=new System.Random(unchecked(climate*577+cut.X*71+cut.Y*19));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                // Fleshy shoots collect in the lee, sedges at the exposed
                // tips. Stagger the centres and bow each group inland.
                float across=Range(.16f,.84f),reach=Range(.39f,.92f)*apron;
                var centre=new Vector2(cut.X,cut.Y)+edge*across+inland*reach;
                float wet=Hollow(climate,(centre.x-RidgeLayout.OriginX)*.001f,(map.MainY-centre.y)*.001f);
                float spread=Range(1.23f,2.28f);
                float bend=Range(-1.4f,1.4f);
                float turn=Range(0,2*Mathf.PI);
                int count=Mathf.CeilToInt(2.7f*spread*spread);
                for (int j=0;j<count;j++)
                {
                    float a=turn+2.399963f*j+Range(-.31f,.31f);
                    float r=Mathf.Sqrt((j+Range(.06f,.92f))/count);
                    float cross=r*Mathf.Cos(a),tail=r*Mathf.Sin(a);
                    var pos=centre+1000*spread*(tangent*(cross+bend*tail)+inland*(1.67f*tail+.49f*cross*cross));
                    int x=Mathf.RoundToInt(pos.x),y=Mathf.RoundToInt(pos.y);
                    float shelter=Mathf.Clamp01(.54f+.43f*wet+.21f*tail);
                    float age=shelter*(1-.82f*r*r);
                    string key=age<.33f || tail<-.47f ? "StrandSedge" : "NurseryGreen";
                    float wide=(.56f+age)*Range(.96f,1.48f);
                    float rise=(.19f+age)*Range(.76f,1.19f);
                    float taper=Range(.61f,1);
                    int yaw=draw.Next(360);
                    float radius=PlantRadius(key);
                    wide=Mathf.Min(wide,(StrandRadius-RidgePlanting.WindMargin)/radius);
                    var low=MeadowCrown(key,new Vector3(wide,rise,wide*taper),age);
                    float breadth=Mathf.Lerp(low.x,wide,shelter);
                    var size=new Vector3(breadth,low.y,breadth*taper);
                    int gap=Mathf.CeilToInt(1000*(radius*size.x+RidgePlanting.WindMargin));
                    // Leave two strand radii of bare rock even at full gust.
                    int dry=gap+Mathf.CeilToInt(2000*StrandRadius);
                    if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+gap || !coast.Dry(x,y,dry,dry)) continue;
                    Grounded(key,x,y,yaw,size,gap);
                }
            }
        }

        // CU-N01 and FS-N01. Small wind-pruned colonies run inland from the
        // broken shore. Only the surveyed woodlots carry a continuous canopy.
        internal static void Riparian(RidgeMap map,RidgeCoast coast,ValleyMesh plants)
        {
            int gap=Mathf.CeilToInt(StrandRadius*1000);
            int apron=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance+gap;
            int dune=Dune(coast,apron);

            // Reserve the whole public lot, including where a clearing can
            // open later. Stay seaward of the seams and their approach roads.
            bool Outer(int radial,int y)=>radial>=coast.SideStart+gap || y<=dune;
            var reserve=new List<(int X,int Y,int Width,int Depth)>();
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.Survey.GroveCount;i++)
            {
                var g=map.Survey.Grove(bank,i);
                if(Outer(Mathf.Abs(g.X-RidgeLayout.OriginX)+g.Width+gap,g.Y-g.Depth-gap))
                    reserve.Add(g);
            }
            // The outer veins have public working faces too. Do not
            // let scrub conceal a seam even before it has been scouted.
            for(int i=0;i<map.DrySites;i++)
            {
                if (!map.CoastNode(i)) continue;
                var ore=map.Site(i);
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
                        if (map.Relief && !sapling) size=MeadowCrown(key,size,heart);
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
                        var root=RidgeField.World(x,v,map.Station);
                        root.y=map.Grade(x,v)*.001f-.29f;
                        plants.AddStand(tree,Matrix4x4.TRS(root,Quaternion.Euler(0,timber.Next(360),0),
                            new Vector3(width,height,width*(.9f+Cone(.10f)))));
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
            if (map.Capes) WoodlandFringe(map,coast,plants,reserve,apron);
        }
    }
}
