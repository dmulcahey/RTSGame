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
            void Grounded(string key,int x,int y,int yaw,Vector3 size,int gap,
                int sink=RiparianSink,Vector3? normal=null)
            {
                foreach (var area in reserve)
                    if (Mathf.Abs(x-area.X)<area.Width+gap && Mathf.Abs(y-area.Y)<area.Depth+gap) return;
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=(map.Grade(x,y)-sink)*.001f;
                var turn=Quaternion.Euler(0,yaw,0);
                if (normal is { } up) turn=Quaternion.FromToRotation(Vector3.up,up)*turn;
                plants.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
            // Grade over the plant's actual radius. Keep the tilted
            // foliage and full gust inside the original strand envelope.
            void PlantOnSlope(string key,int x,int y,int yaw,Vector3 size,Vector2? summit,bool pocket=false)
            {
                var envelope=PlantEnvelope(key);
                int r=Mathf.Max(1,Mathf.RoundToInt(500*size.x*envelope.Radius));
                var up=new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                    map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
                float sin=new Vector2(up.x,up.z).magnitude;
                float radius=envelope.Radius*size.x,top=envelope.Rise*size.y;
                float gain=Mathf.Min(1,Mathf.Min(MeadowRise/(top+radius*sin),
                    (StrandRadius-RidgePlanting.WindMargin)/(radius+top*sin)));
                int gap=Mathf.CeilToInt(1000*((radius+top*sin)*gain+RidgePlanting.WindMargin));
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
            void Mat(int cx,int cy,Vector2 axis,float span,float vigor,bool tidal,int lip,int run,bool pockets=false)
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
                Vector2? summit,int lip=0,int run=0)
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
                        float wide=(.63f+.89f*age)*Range(.76f,1.18f);
                        float tall=(.2f+1.01f*age)*Range(.7f,1.26f);
                        var size=MeadowCrown(key,new Vector3(wide,tall,wide*Range(.6f,.95f)),age);
                        int yaw=patch.Next(360);
                        if (!summit.HasValue && (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron))) continue;
                        PlantOnSlope(key,x,y,yaw,size,summit);
                    }
                }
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
                var contact=map.Headlands ? RidgeGrove.SharedEdge(map,lot) : default;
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
            if (map.Headlands)
            {
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var peak=coast.SpurPeak(bank);
                    var summit=new Vector2((peak.X-RidgeLayout.OriginX)*.001f,(map.MainY-peak.Y)*.001f);
                    int sign=bank==0 ? -1 : 1;
                    int half=Mathf.Abs(peak.X-RidgeLayout.OriginX)-coast.SideStart;
                    int climate=map.Dress(bank);
                    var cones=new System.Random(unchecked(climate*409+peak.X));
                    float Range(float a,float b)=>Mathf.Lerp(a,b,(float)cones.NextDouble());
                    int service=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance;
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

                    // Ferns follow the wet folds. Small groups of tawny
                    // sedges and flowers break through at the drier ends.
                    // Span is measured across the real shoulder, in metres.
                    void Fold(float centre,float down,float span,float angle)
                    {
                        var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                        var normal=new Vector2(-axis.y,axis.x);
                        float bend=Range(-1.25f,1.25f);
                        float phase=Range(-2,2);
                        int length=Mathf.CeilToInt(2*span/.48f);
                        for (int i=0;i<length;i++)
                        {
                            float t=(i+Range(.04f,.96f))/length;
                            float mass=.53f+.35f*Mathf.Sin(9*t+phase)+.12f*Mathf.Sin(22*t+phase);
                            int count=1+Mathf.RoundToInt(5*mass);
                            for (int j=0;j<count;j++)
                            {
                                float reach=span*(2*t-1)+Range(-.35f,.35f);
                                float flank=bend*Mathf.Sin(5*t)+Range(-1,1)*(.44f+1.52f*mass);
                                var offset=axis*reach+normal*flank;
                                int x=peak.X+sign*Mathf.RoundToInt(centre*half+1000*offset.x);
                                int y=edge-Mathf.RoundToInt(1000*(down+offset.y));
                                float wet=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                                float age=Mathf.Clamp01((.55f+.45f*wet)*(.31f+mass)*Range(.67f,1.15f));
                                string key=j==0 && mass<.38f ? "StrandSedge" :
                                    j==1 && t>.61f && t<.77f && age>.45f ? "NurseryBloom" : "NurseryGreen";
                                float wide=(.62f+age)*Range(.87f,1.33f);
                                float tall=(.23f+.76f*age)*Range(.74f,1.25f);
                                int yaw=cones.Next(360);
                                var size=MeadowCrown(key,new Vector3(wide,tall,wide*Range(.6f,.93f)),age);
                                PlantOnSlope(key,x,y,yaw,size,summit);
                            }
                        }
                    }
                    Fold(.57f,-4.7f,6.6f,1.11f);
                    Fold(.11f,2.7f,6.8f,.91f);
                    Fold(-.35f,4.3f,5.2f,-.88f);
                    Fold(.43f,6.8f,4.8f,.54f);
                    // Follow the exposed outer ridge, the two lee folds
                    // and finally the low opening beside the quay. The
                    // reach is relative to the real headland, with full
                    // wind clearance from the wet cuts at every station.
                    void Verge(float outwards,float down,float dx,float dz,float bow,float width,float ripe)
                    {
                        int x=peak.X+sign*Mathf.RoundToInt(half*outwards);
                        int y=edge-Mathf.RoundToInt(1000*down);
                        SeedBank(x,y,new Vector2(sign*dx,dz),sign*bow,width,ripe,summit);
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
                return;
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
                    if (ReturnRoom(x,y,gap)) Grounded(key,x,y,yaw,size,gap);
                }
                var drift=(inland+tangent*bend).normalized;
                Mat(Mathf.RoundToInt(centre.x),Mathf.RoundToInt(centre.y),drift,
                    1.71f*spread,.72f+.24f*wet,true,0,0);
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
                        root.y=map.Grade(x,v)*.001f-ReturnSink/1000f;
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
