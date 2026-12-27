#nullable enable
using UnityEngine;

namespace Crossing
{
    // CU-W01 promenade trees and CW-W01 orchard. Each crown grows from a
    // single branch end, leaving daylight between the arms of the tree.
    internal static class RidgeGrove
    {
        // A seed tree, its light gaps and its successive cohorts share
        // one public feature. Work in survey millimetres until placing the
        // final root. No tree is planted against the union's bounding box.
        internal static ValleyMesh EstuaryStand(RidgeMap map,int bank,int index,ValleyMesh wood,int variant)
        {
            var leaves=new ValleyMesh();
            var canopy=new System.Collections.Generic.List<(Vector2 Foot,float Radius)>();
            int climate=map.Dress(bank);
            Vector3 Root(int x,int y)=>new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
            float Room(int x,int y,out (int X,int Y,int Width,int Depth) home)
            {
                float best=0;
                home=default;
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
            // A lobe describes harvestable ground, not a planting station.
            // Establish the dominant trees, fill the wider shoulders with
            // their companions, then let younger cohorts colonize the gaps.
            for (int generation=0;generation<2;generation++)
            foreach (var body in map.GroveBodies(bank,index))
            {
                var (wet,exposed,down)=ValleyTerrain.WoodClimate(map,bank,body.X,body.Y);
                int seed=unchecked(body.X*397+body.Y*109+climate+variant*104729);
                var draw=new System.Random(seed);
                float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)draw.NextDouble());
                float direction=down.sqrMagnitude>.0001f ? Mathf.Atan2(down.y,down.x) : Pick(-Mathf.PI,Mathf.PI);
                direction+=Pick(-.65f,.65f);
                var axis=new Vector2(Mathf.Cos(direction),Mathf.Sin(direction));
                var side=new Vector2(-axis.y,axis.x);
                float age=Mathf.Clamp01(Pick(.36f,1)+.41f*wet-.38f*exposed);
                int ox=body.X+Mathf.RoundToInt(body.Width*Pick(-.22f,.22f));
                int oy=body.Y+Mathf.RoundToInt(body.Depth*Pick(-.22f,.22f));
                float area=body.Width*.002f*(body.Depth*.002f);
                if (generation==0)
                {
                    var spreading=map.Scale.Get("QuayParasol");
                    int openings=Mathf.CeilToInt(area/(spreading.WidthM*spreading.DepthM));
                    float bearing=Pick(0,2*Mathf.PI);
                    for (int j=0;j<openings;j++)
                    {
                        float arc=bearing+j*2.399963f;
                        float reach=j==0 ? 0 : Pick(.45f,.77f);
                        int x=ox+Mathf.RoundToInt(body.Width*reach*Mathf.Cos(arc));
                        int y=oy-Mathf.RoundToInt(body.Depth*reach*Mathf.Sin(arc));
                        var foot=Root(x,y);
                        var ground=new Vector2(foot.x,foot.z);
                        float shade=Shade(ground,out float gap);
                        float room=Room(x,y,out var home);
                        if (room+RidgePlanting.WindMargin<RidgeLayout.Clearance*.001f ||
                            shade>.24f || gap<Mathf.Min(.39f*room,1.6f)) continue;
                        // A tall emergent and lower, spreading companions.
                        // Allow branches to overlap, never a root or crown
                        // outside this clearing's true surveyed footprint.
                        float open=Mathf.Min(room,gap*1.65f);
                        int form=open>3.2f && j==0 && age>.42f ? 2 :
                            Pick(0,1)<.18f+.6f*wet-.17f*exposed ? 1 : 0;
                        var (name,_,_)=RidgeEast.TreeDesign(form);
                        var leaf=ValleyTerrain.PlantEnvelope(name+"Leaf",map.Scale);
                        var trunk=ValleyTerrain.PlantEnvelope(name+"Wood",map.Scale);
                        var bounds=leaf.Shape;
                        bounds.Encapsulate(trunk.Shape);
                        float radius=Mathf.Max(leaf.Radius,trunk.Radius);
                        float growth=j==0 ? Pick(.95f,1.17f) : Pick(.61f,.97f);
                        float spread=Mathf.Min(open/radius,growth*Mathf.Lerp(.72f,.97f,age));
                        float rise=Mathf.Min(1.95f*spread,growth*Mathf.Lerp(.79f,1.29f,age));
                        var pose=Matrix4x4.TRS(foot,Quaternion.Euler(0,draw.Next(360),0),
                            new Vector3(spread,rise,spread*Pick(.72f,.99f)));
                        var light=new Vector3(axis.x,0,axis.y);
                        pose=Canopy(pose,bounds,home,map,light*(.07f+.08f*exposed),51,light);
                        wood.AddStand(name+"Wood",pose);
                        leaves.AddStand(name+"Leaf",pose);
                        canopy.Add((ground,radius*pose.GetColumn(0).magnitude*.66f));
                    }
                    continue;
                }

                // Offspring travel downhill and laterally, collecting into
                // uneven scallops. The open upper lip stays sparse. Density
                // follows surveyed area and the native crown's dimensions.
                var adult=map.Scale.Get("FirWide");
                int recruits=Mathf.CeilToInt(area*(1+.78f*age)/(adult.WidthM*adult.DepthM));
                float bend=Pick(-.55f,.55f);
                float turn=Pick(0,2*Mathf.PI);
                for (int j=0;j<recruits;j++)
                {
                    float a=turn+2.399963f*j+Pick(-.31f,.31f);
                    float r=Mathf.Sqrt((j+Pick(.12f,.91f))/recruits);
                    float t=r*Mathf.Sin(a);
                    var p=side*t+axis*(r*Mathf.Cos(a)*.78f+bend*t*t+.17f);
                    int x=ox+Mathf.RoundToInt(body.Width*p.x),y=oy-Mathf.RoundToInt(body.Depth*p.y);
                    float room=Room(x,y,out var home);
                    if (room+RidgePlanting.WindMargin<RidgeLayout.Clearance*.001f) continue;
                    var foot=Root(x,y);
                    var ground=new Vector2(foot.x,foot.z);
                    float shade=Shade(ground,out float gap);
                    // Leave a genuine opening between boles. Share light
                    // laterally rather than filling a dark floor with tiny,
                    // expensive copies of a mature crown.
                    if (gap<.91f || shade>.69f) continue;
                    // Recruit full spires where a first canopy has left
                    // space overhead. A stem at the drip line can still
                    // share the sky with the tree next to it.
                    float light=Mathf.Clamp01(.48f+.22f*gap-.8f*shade);
                    float vigor=Mathf.Clamp01((.49f+.66f*age+.32f*light-.48f*r*r)*Pick(.67f,1.25f));
                    bool fir=Pick(0,1)<.18f+.63f*wet;
                    // These three native kits carry branched sprays all the
                    // way to command distance. Keep the wind-shaped profile
                    // by narrowing the same tree, not the old tiered cones.
                    bool slender=gap<1.42f || exposed>.61f;
                    string key=fir ? (slender || vigor<.68f ? "Fir" : "FirWide") : "LarchWide";
                    var tree=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    // A lower, uneven fringe follows the open side of each
                    // lobe. Internal seams use the room of the deeper body.
                    float shelter=Mathf.InverseLerp(.96f,3.85f,room);
                    float height=map.Scale.Get(key).HeightM*(.26f+1.35f*vigor)*light*
                        Mathf.Lerp(.54f+.24f*wet,1,shelter);
                    float width=Mathf.Min(room,Mathf.Min(height*Pick(.24f,slender ? .32f : .42f),gap*1.23f));
                    height=Mathf.Min(height,(slender ? 5.1f : 4.3f)*width);
                    if (height<.79f) continue;
                    float spread=width/tree.Radius;
                    var pose=Matrix4x4.TRS(foot,Quaternion.Euler(0,draw.Next(360),0),
                        new Vector3(spread,height/tree.Rise,spread*Pick(.67f,1)));
                    var wind=new Vector3(p.x,0,p.y);
                    pose=Canopy(pose,tree.Shape,home,map,wind*(.16f+.15f*exposed),Pick(39,71),wind);
                    leaves.AddStand(key,pose);
                    canopy.Add((ground,tree.Radius*pose.GetColumn(0).magnitude*.71f));
                }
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
                int skirts=Mathf.CeilToInt(radius*.46f);
                for (int i=0;i<skirts;i++,angle+=2.399963f)
                {
                    float reach=radius*(.49f+.64f*(float)draw.NextDouble());
                    int u=x+Mathf.RoundToInt(1000*reach*Mathf.Cos(angle));
                    int v=y-Mathf.RoundToInt(1000*reach*Mathf.Sin(angle));
                    ValleyTerrain.Copse(map,u,v,Mathf.Clamp01(radius*.48f),false,Floor);
                }
            }
            void Floor(string key,int x,int y,int yaw,Vector3 size)
            {
                float room=Room(x,y,out _);
                if (room<=0) return;
                var foot=Root(x,y);
                float shade=Shade(new Vector2(foot.x,foot.z),out float gap);
                if (gap<.23f) return;
                if (key=="NurseryGreen") size*=1.18f+.48f*shade;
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
                float width=native.Radius*size.x,rise=native.Rise*size.y;
                var up=ValleyTerrain.StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*width)));
                float fit=Mathf.Min(1,room/(width+rise*new Vector2(up.x,up.z).magnitude));
                if (fit*rise<.18f) return;
                var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,size*fit));
            }
            return leaves;
        }

        // A woodlot is one public obstacle. Keep its roots, horizontal
        // spread and drawing order, including the paired fellable trunks.
        // Only the vertical growth of the younger layers follows the light.
        internal static void LayerWoodlot(ValleyMesh growth,string pine,float radius)
        {
            if (growth.Plants is not { } plants) return;
            int count=0;
            foreach (var (key,_) in plants)
                if (key==pine) count++;
            if (count==0) return;

            // Read all leaders before shortening any shoot. A tree shaded
            // by a taller neighbour must not release a third tree mid-pass.
            var crowns=new (Vector2 foot,float reach,float top,int order)[count];
            int n=0;
            for (int i=0;i<plants.Count;i++)
            {
                var (key,m)=plants[i];
                if (key!=pine) continue;
                float breadth=Mathf.Sqrt(m.m00*m.m00+m.m20*m.m20);
                crowns[n++]=(new Vector2(m.m03,m.m23),radius*breadth,m.m11,i);
            }
            for (int i=0;i<plants.Count;i++)
            {
                var (key,m)=plants[i];
                bool tree=key==pine;
                if (!tree && key!="NurseryGreen" && key!="NurseryBloom") continue;
                var foot=new Vector2(m.m03,m.m23);
                float breadth=Mathf.Sqrt(m.m00*m.m00+m.m20*m.m20);
                float shade=0;
                foreach (var neighbour in crowns)
                {
                    if (tree && (neighbour.top<m.m11 || neighbour.top==m.m11 && neighbour.order>=i)) continue;
                    // The catalogue radius encloses the rectangular bounds
                    // of every level. Compare bough widths inside that
                    // envelope. Seedlings respond to the overhead tree.
                    float reach=tree ? .71f*(neighbour.reach+radius*breadth) : neighbour.reach;
                    float distance=(neighbour.foot-foot).sqrMagnitude;
                    if (distance<reach*reach)
                        shade=Mathf.Max(shade,1-distance/(reach*reach));
                }
                // Stagger conifer tips where two crowns compete. Under
                // them a low spreading bed gives way to taller shoots in
                // the gaps. Keep the original maximum scale for LOD.
                if (tree) m.m11*=Mathf.Lerp(1,.64f,shade);
                else m.m11=Mathf.Min(breadth,m.m11*Mathf.Lerp(1.36f,.63f,shade));
                plants[i]=(key,m);
            }
        }

        // Open-grown broadleaf stools on exposed strips stay low. Coppice
        // both halves of the same tree together, never an individual card.
        // The shelter axis is the original seeded belt through the lot,
        // independent of camera, player, route or standing intelligence.
        internal static void DressWoodlot(ValleyMesh growth,ValleyMesh wood,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,string pine,Vector2 belt,float mature)
        {
            if (growth.Plants is not { } plants || wood.Plants is not { } trunks) return;
            int shortSide=Mathf.Min(lot.Width,lot.Depth);
            float aspect=shortSide/(float)Mathf.Max(lot.Width,lot.Depth);
            float exposed=Mathf.InverseLerp(.8f,.55f,aspect);
            int paired=0;
            while (paired<plants.Count && plants[paired].Item1.EndsWith("Leaf",System.StringComparison.Ordinal))
                paired++;
            var tree=ValleyTerrain.PlantEnvelope(pine,map.Scale);
            var herb=ValleyTerrain.PlantEnvelope("NurseryGreen",map.Scale);
            var bloom=ValleyTerrain.PlantEnvelope("NurseryBloom",map.Scale);
            bool level=ValleyTerrain.LevelBight(map);
            bool windward=ValleyTerrain.WindwardReach(map,lot)>0;
            bool inland=!windward && ValleyTerrain.StrandWoods(map);
            bool pairedRim=windward && map.Headlands && SharedEdge(map,lot).Length>0;
            if (windward && !level) Shelter(growth,wood,map,lot,paired,pine,tree.Radius,herb.Radius,bloom.Radius);
            for (int i=0;i<plants.Count;i++)
            {
                var (key,m)=plants[i];
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                int y=map.MainY-Mathf.RoundToInt(1000*m.m23);
                int dx=x-lot.X,dz=lot.Y-y;
                float room=ValleyTerrain.GrowingRoom(lot,dx,dz);
                if (i<paired)
                {
                    // Constrain the mature leader to its local shelter
                    // width only in narrow, multi-stem belts. Keep the
                    // full horizontal canopy, root and cutting target.
                    if (!level && paired>1 && exposed>0 && !pairedRim)
                    {
                        float limit=Mathf.Max(.54f*m.m11,1.1f*room/mature);
                        m.m11=Mathf.Lerp(m.m11,Mathf.Min(m.m11,limit),exposed);
                        int j=trunks.Count-paired+i;
                        trunks[j]=(trunks[j].Item1,m);
                        plants[i]=(key,m);
                    }
                    continue;
                }
                bool fir=key==pine;
                var envelope=fir ? tree : key=="NurseryBloom" ? bloom : herb;
                float breadth=Mathf.Sqrt(m.m00*m.m00+m.m20*m.m20);
                var edge=new Vector2(dx/(float)lot.Width,dz/(float)lot.Depth);
                float open=Mathf.Clamp01(.5f-Vector2.Dot(edge,belt));
                if (inland && fir)
                {
                    // The first planting fits a circle at each root. That
                    // leaves whole ranks of thin, equally exposed stems.
                    // Open the actual crown into the available daylight.
                    // Cuttable broadleaves above retain their original pose.
                    plants[i]=(key,InlandLeader(map,lot,m,tree.Shape,edge,belt,open));
                    continue;
                }
                Vector3 lean;
                if (fir)
                {
                    // Light-seeking leaders at the rim turn into the open
                    // side. Keep the native boughs and root socket rigid.
                    lean=new Vector3(edge.x,0,edge.y)*Mathf.Lerp(.045f,.12f,open);
                }
                else
                {
                    // Existing low shoots make broad, overlapping colonies.
                    // Follow the real downhill normal over the root bed.
                    int span=Mathf.Max(1,Mathf.RoundToInt(500*breadth*envelope.Radius));
                    lean=new Vector3(map.Grade(x-span,y)-map.Grade(x+span,y),0,
                        map.Grade(x,y+span)-map.Grade(x,y-span))/(2*span);
                    float expand=Mathf.Clamp(room/(breadth*envelope.Radius),1,Mathf.Lerp(1.36f,1.10f,open));
                    m.m00*=expand; m.m20*=expand;
                    m.m02*=expand; m.m22*=expand;
                    breadth*=expand;
                }
                // sin(angle) <= tan(angle). The entire displaced crown at
                // every native LOD remains inside the original wind margin.
                float spare=room-breadth*envelope.Radius;
                if (spare>0 && lean.sqrMagnitude>0)
                {
                    lean=Vector3.ClampMagnitude(lean,spare/(envelope.Rise*m.m11));
                    var turn=Quaternion.FromToRotation(Vector3.up,Vector3.up+lean);
                    var root=m.GetColumn(3);
                    m=Matrix4x4.Rotate(turn)*m;
                    m.SetColumn(3,root);
                }
                plants[i]=(key,m);
            }
            if (inland || level)
            {
                // The inland mantle belongs to this same fellable batch.
                // No permanent copies of a removed stand on the verge.
                UnderCrown(growth,paired,pine,map,lot,-1,inland);
            }
            else if (windward)
            {
                int fallen=YoungGrowth(growth,map,lot,pine,belt,tree.Radius,tree.Rise);
                RootBeds(growth,map,lot,pine,paired,belt);
                if (map.Headlands) Shoulder(growth,map,lot);
                if (map.Foreland && pairedRim && fallen>=0) Windfall(growth,map,lot,fallen);
                if (pairedRim) UnderCrown(growth,paired,pine,map,lot,fallen);
            }
        }

        // The mature cohort runs along a bend in the existing windrow.
        // Lower shoots occupy the opening beside it. A single sheltered
        // shoulder can carry a second leader, leaving the other edge low.
        // Fit the actual rotated native bounds, including the trunk and
        // distant proxy, rather than widening the whole compartment.
        private static Matrix4x4 InlandLeader(RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,Matrix4x4 stem,Bounds crown,
            Vector2 edge,Vector2 belt,float open)
        {
            float along=Vector2.Dot(edge,belt);
            float cross=edge.y*belt.x-edge.x*belt.y;
            float bend=.34f*Mathf.Sin(3.2f*along+2*belt.x);
            float arm=cross-bend;
            float shoulder=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.15f,.8f,Mathf.Abs(arm)));
            float arc=Mathf.Lerp(.3f,1,shoulder)*(1-.46f*open);
            float width=Mathf.Max(stem.GetColumn(0).magnitude,stem.GetColumn(2).magnitude);
            // Let established groups rise above the low runners without
            // turning a narrow fringe sapling into an unsupported spire.
            float leader=Mathf.Min(width*1.75f,Mathf.Lerp(3.7f,7.8f,arc));
            stem.m11=Mathf.Lerp(stem.m11,Mathf.Max(stem.m11,leader),.48f+.52f*arc);
            var opening=new Vector3(-belt.y,0,belt.x)*Mathf.Sign(arm);
            var light=opening*Mathf.Lerp(.05f,.19f,open)+new Vector3(edge.x,0,edge.y)*.08f;
            return Canopy(stem,crown,lot,map,light,47+21*cross,opening);
        }

        // Broad crowns suppress lower firs beneath the actual drip line.
        // Let a few established spires at the inland side break above the
        // branches. Preserve each existing foot, lean and root proportions.
        private static void UnderCrown(ValleyMesh leaves,int paired,string pine,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,int fallen,bool inland=false)
        {
            var plants=leaves.Plants!;
            float lip=(map.MainY-lot.Y+lot.Depth)*.001f;
            var shadeTrees=new (Vector3 centre,float reach)[paired];
            for (int j=0;j<paired;j++)
            {
                var (name,tree)=plants[j];
                var box=ValleyTerrain.PlantEnvelope(name,map.Scale).Shape;
                var centre=tree.MultiplyPoint3x4(box.center);
                float reach=.5f*(tree.GetColumn(0).magnitude*box.extents.x+
                    tree.GetColumn(2).magnitude*box.extents.z);
                shadeTrees[j]=(centre,reach);
            }
            for (int i=paired;i<plants.Count;i++)
            {
                var (key,m)=plants[i];
                if (key!=pine || m.m11<.8f*m.GetColumn(1).magnitude) continue;
                float shade=0;
                foreach (var (centre,reach) in shadeTrees)
                {
                    float here=new Vector2(m.m03-centre.x,m.m23-centre.z).magnitude;
                    float weight=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.43f,1.72f,here/reach));
                    shade=Mathf.Max(shade,weight);
                }
                float shelter=inland ? 1 : Mathf.InverseLerp(0,lot.Depth*.0015f,lip-m.m23);
                float tip=Mathf.Lerp(2.45f,7.1f,shelter)*Mathf.Lerp(1,.48f,shade);
                float min=Mathf.Min(m.GetColumn(0).magnitude,
                    Mathf.Min(m.GetColumn(1).magnitude,m.GetColumn(2).magnitude));
                float gain=Mathf.Min(1,Mathf.Max(tip/m.m11,1/min));
                if (gain<1) plants[i]=(key,m*Matrix4x4.Scale(Vector3.one*gain));
            }
            if (inland || map.Foreland || ValleyTerrain.LevelBight(map))
                ForestFloor(leaves,map,lot,pine,paired,fallen,shadeTrees,inland);
        }

        // Real drip lines, bare root plates and windfall form distinct
        // growing sites. Keep every older cutting socket and all live
        // timing intact. A cleared lot retires its own understory too.
        private static void ForestFloor(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,string pine,int paired,int fallen,
            (Vector3 Centre,float Reach)[] cover,bool inland)
        {
            var plants=leaves.Plants!;
            int count=plants.Count;
            int climate=map.Dress(lot.X<RidgeLayout.OriginX ? 0 : 1);
            bool seedGaps=inland || map.Terraces || ValleyTerrain.LevelBight(map);
            // Expose the actual grounded bole through the leaf litter.
            // Suppress only the centre. Keep shelter on its uphill side.
            Vector2 heel=default,branch=default;
            if (fallen>=0)
            {
                var tree=plants[fallen].Item2;
                heel=new Vector2(tree.m03,tree.m23);
                branch=new Vector2(tree.m01,tree.m21);
            }
            for (int i=paired;i<count;i++)
            {
                var (name,m)=plants[i];
                if (name is not ("NurseryGreen" or "StrandSedge" or "NurseryBloom")) continue;
                var point=new Vector2(m.m03,m.m23);
                float shade=0;
                foreach (var (centre,reach) in cover)
                    shade=Mathf.Max(shade,Mathf.Clamp01(1-(point-new Vector2(centre.x,centre.z)).sqrMagnitude/(reach*reach)));
                float slope=1-m.GetColumn(1).normalized.y;
                float gain=ValleyTerrain.CoastalGrowth(climate,m.GetColumn(3),name,shade,slope);
                if (fallen>=0) gain*=Mathf.SmoothStep(.38f,1,Mathf.InverseLerp(.13f,.78f,Bole(point)));
                // The old ground fans inherited the size of the orchard
                // stock. Leave the largest in shade and reduce exposed tips.
                var herb=ValleyTerrain.PlantEnvelope(name,map.Scale);
                float width=herb.Radius*Mathf.Max(m.GetColumn(0).magnitude,m.GetColumn(2).magnitude);
                float height=herb.Rise*m.GetColumn(1).magnitude;
                // A tiny shoot already close to the soil should still
                // emerge above the buried socket at its final height.
                gain=Mathf.Max(gain,Mathf.Min(1,.16f/height));
                if (seedGaps && name=="NurseryGreen")
                    gain=Mathf.Min(gain,(.51f+.17f*shade)/width);
                gain=Mathf.Min(gain,(.84f+.49f*shade)/width);
                gain=Mathf.Min(gain,(.68f+.34f*shade)/height);
                plants[i]=(name,m*Matrix4x4.Scale(Vector3.one*gain));
            }

            if (seedGaps)
            {
                // Seeding only at the old stems stacked big fans against
                // each trunk but left bare wedges under the outer boughs.
                // Sample the gaps as well. Estimate shade from this
                // compartment's actual crowns, independent of neighbours.
                float pineRadius=ValleyTerrain.PlantRadius(pine,map.Scale);
                // Short salt-pruned beds can overlap. Space inland colonies
                // by the registered crown diagonal, retaining the light gaps.
                const float fringePitch=2.73f;
                float pitch=fringePitch;
                if (inland)
                {
                    var adult=map.Scale.Get(pine);
                    pitch=Mathf.Max(pitch,new Vector2(adult.WidthM,adult.DepthM).magnitude);
                }
                int across=Mathf.CeilToInt(lot.Width*.002f/pitch);
                int along=Mathf.CeilToInt(lot.Depth*.002f/pitch);
                var rows=new System.Random(unchecked(lot.X*71+lot.Y*397+climate));
                float Offset()=>.09f+.82f*(float)rows.NextDouble();
                for (int a=0;a<across;a++)
                for (int b=0;b<along;b++)
                {
                    int x=lot.X+Mathf.RoundToInt(lot.Width*(2*(a+Offset())/across-1));
                    int y=lot.Y+Mathf.RoundToInt(lot.Depth*(2*(b+Offset())/along-1));
                    var point=new Vector2(x-RidgeLayout.OriginX,map.MainY-y)*.001f;
                    float shade=0;
                    foreach (var (centre,reach) in cover)
                    {
                        float r=1.48f*reach;
                        shade=Mathf.Max(shade,1-(point-new Vector2(centre.x,centre.z)).sqrMagnitude/(r*r));
                    }
                    // Along an exposed lip, let some colonies stop before
                    // joining. Keep taller seedlings where there is room
                    // between the existing trees and the fallen bole.
                    bool room=true;
                    for (int i=0;i<count;i++)
                    {
                        var (key,m)=plants[i];
                        if (i==fallen || i>=paired && key!=pine) continue;
                        var d=point-new Vector2(m.m03,m.m23);
                        if (d.sqrMagnitude<.71f*.71f) room=false;
                        if (i<paired) continue;
                        float r=m.GetColumn(0).magnitude*pineRadius;
                        shade=Mathf.Max(shade,1-d.sqrMagnitude/(r*r));
                    }
                    if (shade<.16f && Offset()<.27f) continue;
                    ValleyTerrain.Copse(map,x,y,.37f+.63f*shade,room,Grow);
                }
                return;
            }

            void Grow(string key,int x,int y,int yaw,Vector3 size)
            {
                float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                if (room<=0) return;
                var foot=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
                float distance=Bole(new Vector2(foot.x,foot.z));
                var plant=ValleyTerrain.PlantEnvelope(key,map.Scale);
                float radius=plant.Radius*size.x,height=plant.Rise*size.y;
                bool tree=key is "FirWide" or "LarchWide";
                if (distance<(tree ? radius+.32f : .34f)) return;
                if (tree)
                {
                    for (int i=0;i<plants.Count;i++)
                    {
                        var (other,m)=plants[i];
                        if (i>=paired && other!=pine && other is not ("FirWide" or "LarchWide")) continue;
                        float dx=m.m03-foot.x,dz=m.m23-foot.z;
                        if (dx*dx+dz*dz<.47f*.47f) return;
                    }
                }
                int r=Mathf.Max(1,Mathf.RoundToInt(500*radius));
                var up=new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                    map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
                if (tree) up=Vector3.Lerp(Vector3.up,up,.24f).normalized;
                float extent=radius+height*new Vector2(up.x,up.z).magnitude;
                float fit=Mathf.Min(1,room/extent);
                if (fit<.54f || height*fit<(tree ? .71f : .18f)) return;
                var basis=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                leaves.AddStand(key,Matrix4x4.TRS(foot,basis,size*fit));
            }

            // A couple of small shoots at the foot used to suppress an
            // entire colony. Grow the upper layer at the uneven drip line
            // instead. Give the leader room to fan out, curl around its
            // downslope side and break up into lower runners. Keep the
            // sunny side of the crown and the length of the bole open.
            for (int i=0;i<count;i++)
            {
                var (name,stem)=plants[i];
                bool mature=i<paired;
                if (!mature && (name!=pine || i==fallen || stem.m11<.8f*stem.GetColumn(1).magnitude)) continue;
                var root=new Vector2(stem.m03,stem.m23);
                float width=mature ? cover[i].Reach :
                    stem.GetColumn(0).magnitude*ValleyTerrain.PlantRadius(pine,map.Scale);
                float shelter=Mathf.Clamp(width,.48f,mature ? 2.42f : 1.23f);
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*root.x),y=map.MainY-Mathf.RoundToInt(1000*root.y);
                var seed=new System.Random(unchecked(x*193+y*547+climate));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                int step=RidgeMap.ReliefPitch/2;
                var fall=new Vector2(map.Grade(x-step,y)-map.Grade(x+step,y),
                    map.Grade(x,y+step)-map.Grade(x,y-step));
                float angle=fall.sqrMagnitude>0 ? Mathf.Atan2(fall.y,fall.x) : Pick(-Mathf.PI,Mathf.PI);
                float arc=Pick(1.48f,3.73f)*(seed.Next(2)==0 ? -1 : 1);
                float bias=Pick(-1.15f,.82f),breadth=Pick(.73f,1.19f);
                // The established floor already owns the small shoots.
                // Space this taller cohort by its fan width along the arc
                // and retain the widest colonies in the mature shade.
                int fans=2+Mathf.CeilToInt(shelter*Mathf.Abs(arc)/(mature ? .43f : .68f));
                for (int j=0;j<fans;j++)
                {
                    float t=(j+Pick(.09f,.91f))/fans;
                    float turn=angle+bias+arc*(t-.43f);
                    float span=shelter*(Pick(.31f,.89f)+.48f*t*t);
                    var d=new Vector2(Mathf.Cos(turn),Mathf.Sin(turn))*span;
                    int u=x+Mathf.RoundToInt(1000*d.x),v=y-Mathf.RoundToInt(1000*d.y);
                    float room=ValleyTerrain.GrowingRoom(lot,u-lot.X,lot.Y-v);
                    float age=(1-.64f*t*t)*Pick(.74f,1.23f);
                    string key=j==0 || Pick(0,1)<.74f-.33f*t ? "NurseryGreen" : "StrandSedge";
                    int yaw=seed.Next(360);
                    float broad=age*breadth*Pick(.91f,1.72f),slim=Pick(.51f,.93f);
                    if (room<=0 || Bole(root+d)<.53f) continue;
                    var foot=new Vector3(u-RidgeLayout.OriginX,map.Grade(u,v)-65,map.MainY-v)*.001f;
                    float leaf=ValleyTerrain.CoastalGrowth(climate,foot,key,1-t,0);
                    var herb=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    float height=age*(mature ? 1.32f : 1.05f)*Mathf.Lerp(.57f,1,leaf);
                    height=Mathf.Min(height,(mature ? 1.28f : 1.07f)/herb.Rise);
                    int r=Mathf.Max(1,Mathf.RoundToInt(500*broad*herb.Radius));
                    var up=new Vector3(map.Grade(u-r,v)-map.Grade(u+r,v),2*r,
                        map.Grade(u,v+r)-map.Grade(u,v-r)).normalized;
                    float extent=herb.Radius*broad+herb.Rise*height*new Vector2(up.x,up.z).magnitude;
                    float gain=Mathf.Min(1,room/extent);
                    if (gain<.49f || herb.Rise*height*gain<.34f) continue;
                    var size=new Vector3(broad,height,broad*slim);
                    var basis=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                    leaves.AddStand(key,Matrix4x4.TRS(foot,basis,size*gain));
                }
            }

            float Bole(Vector2 point)
            {
                if (branch.sqrMagnitude<=0) return float.PositiveInfinity;
                float t=Mathf.Clamp01(Vector2.Dot(point-heel,branch)/branch.sqrMagnitude);
                return (point-heel-branch*t).magnitude;
            }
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

        // The full-circle bound is appropriate for newly seeded sites.
        // Mature trees already have a heading. Let a crown lean towards
        // light and open along the slope without crossing a cutting line.
        // Evaluate the wood and leaves together at every authored level.
        private static Matrix4x4 Canopy(Matrix4x4 original,Bounds crown,
            (int X,int Y,int Width,int Depth) lot,RidgeMap map,Vector3 light,float twist,Vector3 wind)
        {
            var foot=original.GetColumn(3);
            var along=(lot.X-RidgeLayout.OriginX)*.001f-foot.x;
            var deep=(map.MainY-lot.Y)*.001f-foot.z;
            const float reserve=RidgePlanting.WindMargin+.001f;
            float half=lot.Width*.001f-reserve,depth=lot.Depth*.001f-reserve;
            var posed=original;
            // A squat leader has less room for lateral growth before
            // the native fork and its attached sprays flatten.
            float breadth=Mathf.Max(original.GetColumn(0).magnitude,original.GetColumn(2).magnitude);
            float limit=Mathf.Min(1.86f,2*original.GetColumn(1).magnitude/breadth);
            float best=0;
            var local=crown.center;
            var extent=crown.extents;
            float Room(float centre,float room,float x,float y,float z)
            {
                float offset=x*local.x+z*local.z;
                float radius=Mathf.Abs(x)*extent.x+Mathf.Abs(z)*extent.z;
                float spare=room-Mathf.Abs(y)*extent.y;
                float shift=centre-y*local.y;
                if (spare<=Mathf.Abs(shift)) return 0;
                return Mathf.Min((spare-shift)/Mathf.Max(.001f,radius-offset),
                    (spare+shift)/Mathf.Max(.001f,radius+offset));
            }
            // A bend must not stretch the bole away from its socket.
            // Retain the original if none of the daylight openings fit.
            // A light-seeking trunk on the crest can lift the downhill
            // toes. Let the bole take part of the local fall while the
            // rooted socket stays fixed. Pose crown and bark together.
            int rootX=RidgeLayout.OriginX+Mathf.RoundToInt(1000*foot.x);
            int rootY=map.MainY-Mathf.RoundToInt(1000*foot.z);
            int r=RidgeMap.ReliefPitch/2;
            var slope=new Vector3(map.Grade(rootX-r,rootY)-map.Grade(rootX+r,rootY),0,
                map.Grade(rootX,rootY+r)-map.Grade(rootX,rootY-r))/(2*r);
            var lead=Vector3.ClampMagnitude((2*light+slope)/3,.16f);
            var lean=Quaternion.FromToRotation(Vector3.up,Vector3.up+lead);
            // The longest axis need not face the shared opening. Rank
            // several headings by the daylight they actually occupy.
            for (int trial=0;trial<7;trial++)
            {
                float yaw=trial==0 ? 0 : (trial%2==1 ? 1 : -1)*((trial+1)/2)*twist;
                Quaternion turn=Quaternion.AngleAxis(yaw,Vector3.up);
                var pose=Matrix4x4.Rotate(lean*turn)*original;
                float right=Room(along,half,pose.m00,pose.m01,pose.m02);
                float forward=Room(deep,depth,pose.m20,pose.m21,pose.m22);
                float growth=Mathf.Min(limit,Mathf.Min(right,forward));
                if (growth<1) continue;
                float opening=growth+Vector3.Dot(pose.MultiplyVector(local),lead*.4f+wind*.32f);
                if (opening<=best) continue;
                best=opening;
                pose.SetColumn(0,pose.GetColumn(0)*growth);
                pose.SetColumn(2,pose.GetColumn(2)*growth);
                pose.SetColumn(3,foot);
                posed=pose;
            }
            return posed;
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

        // These compartments were surveyed separately for cutting. Where
        // they actually touch, the sheltered canopy continues across that
        // line. Only the immutable survey can seed this growth, even after
        // one compartment has been worked or falls out of sight.
        private static void Shelter(ValleyMesh leaves,ValleyMesh wood,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,int paired,string pine,float pineRadius,
            float herbRadius,float flowerRadius)
        {
            var (side,seam,first,length)=SharedEdge(map,lot);
            int bank=lot.X<RidgeLayout.OriginX ? 0 : 1;
            if (length==0) return;
            var plants=leaves.Plants!;
            var trunks=wood.Plants!;
            // Both lots read the same seed fall from the middle of the
            // contact. The two banks of seedlings follow different winds.
            var line=new System.Random(unchecked(seam*43+first*97+length));
            int seed=first+Mathf.RoundToInt(length*(.32f+.36f*(float)line.NextDouble()));
            var roll=new System.Random(unchecked(lot.X*71+lot.Y*67+map.Dress(bank)));
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)roll.NextDouble());
            float flank=Range(-.82f,.82f);
            float width=lot.Width*.001f,depth=lot.Depth*.001f;
            var older=new Vector2(width*(1.14f+.41f*flank),depth*Range(-.52f,.16f));
            var fringe=new Vector2(width*Range(.67f,1.41f),depth*Range(.48f,.78f));
            var join=new Vector2(Mathf.Min(.34f*width,2.06f),.001f*(lot.Y-seed)+side*.52f);
            if (map.Headlands)
            {
                // Do not mirror the same planting line in both cuts.
                bool projects=first>lot.Y-lot.Depth;
                join.y=.001f*(lot.Y-first-length*(projects ? .35f : .67f));
                fringe=new Vector2(width*(projects ? 1.34f : .95f),depth*(projects ? .54f : .16f));
            }
            // A single oblique opening follows the real fall of the
            // ground across both compartments. Open it where shallow
            // soil drains off the rock. Anchor to the surveyed relief,
            // independent of standing neighbours or recent harvesting.
            int toe=map.Headlands ? map.Grade(seam,first) : 0;
            int topGrade=map.Headlands ? map.Grade(seam,first+length) : 0;
            float Break(int x,int y)
            {
                if (topGrade==toe) return 0;
                float high=(map.Grade(x,y)-toe)/(float)(topGrade-toe);
                float bend=(x-seam)/(float)(RidgeCoast.RockStrike*length);
                float offset=Mathf.Abs(high+bend-.51f);
                float neck=Mathf.SmoothStep(1,0,Mathf.InverseLerp(.04f,.32f,offset));
                int r=RidgeMap.ReliefPitch/2;
                float slope=new Vector2(map.Grade(x-r,y)-map.Grade(x+r,y),
                    map.Grade(x,y-r)-map.Grade(x,y+r)).magnitude/(2*r);
                return neck*Mathf.SmoothStep(.43f,1,Mathf.InverseLerp(.11f,.34f,slope));
            }
            int leader=-1;
            for (int i=paired;i<plants.Count;i++)
                if (plants[i].Item1==pine && (leader<0 || plants[i].Item2.m11>plants[leader].Item2.m11))
                    leader=i;
            for (int i=0;i<plants.Count;i++)
            {
                var (name,m)=plants[i];
                float dx=(m.m03-(seam-RidgeLayout.OriginX)*.001f)*side;
                float dz=m.m23-(map.MainY-lot.Y)*.001f;
                var p=new Vector2(dx,dz);
                float old=(p-older).sqrMagnitude;
                float lee=(p-join).sqrMagnitude;
                float edge=(p-fringe).sqrMagnitude;
                if (i<paired)
                {
                    // Young coppice beneath the old leaders, at exactly
                    // the same cutting socket. Keep crown and wood paired.
                    float exposure=Mathf.Clamp01((p-older).magnitude/width);
                    float reduced=Range(.58f,.77f);
                    if (map.Headlands)
                    {
                        // The sheltered old leaders draw sun above the
                        // openings. Retain the height difference to their
                        // exposed, younger neighbours, not a level roof.
                        float raised=Mathf.Lerp(1.26f,reduced+.18f,exposure*exposure);
                        float aspect=Mathf.Min(m.GetColumn(0).magnitude,m.GetColumn(2).magnitude);
                        m.m11=Mathf.Min(m.m11*raised,1.94f*aspect);
                    }
                    else m.m11*=Mathf.Lerp(1f,reduced,exposure*exposure);
                    int j=trunks.Count-paired+i;
                    if (map.Headlands)
                    {
                        var crown=ValleyTerrain.PlantEnvelope(name,map.Scale).Shape;
                        crown.Encapsulate(ValleyTerrain.PlantEnvelope(trunks[j].Item1,map.Scale).Shape);
                        float slope=flank+.41f*Mathf.Sin(.91f*p.x-.57f*p.y);
                        var light=new Vector3(-side*.09f,0,.12f*slope);
                        // When the adjoining spur projects into the
                        // opening, these outer trees take the weather.
                        // Sweep the long arms inland and lower young
                        // leaders at the exposed mouth of the stand.
                        var wind=Vector3.zero;
                        if (first==lot.Y-lot.Depth)
                        {
                            float inland=Mathf.Clamp01(.5f-.5f*p.y/depth);
                            m.m11=Mathf.Min(m.m11,.66f+.54f*inland*inland);
                            wind=new Vector3(.3f*side,0,-1);
                        }
                        m=Canopy(m,crown,lot,map,light,57f+29f*slope,wind);
                    }
                    trunks[j]=(trunks[j].Item1,m);
                    plants[i]=(name,m);
                    continue;
                }
                if (i==leader) continue;
                bool tree=name==pine;
                bool sheltered=lee<old && lee<edge;
                var anchor=sheltered ? join : old<edge ? older : fringe;
                float spread=(p-anchor).magnitude;
                // Keep isolated founders. Draw the young cohort toward
                // the sheltered ridge and comb its edge into broken spurs.
                float pull=Range(.21f,.64f);
                if (roll.Next(5)==0) pull*=.14f;
                var q=Vector2.Lerp(p,anchor,pull);
                q.y+=flank*(q.x-anchor.x)*.24f;
                q.x+=.45f*Mathf.Sin(q.y+flank);
                if (map.Headlands)
                {
                    // Leave light at the foot of the old trunks. Broad,
                    // young trees collect toward the outside of the gap.
                    q=Vector2.Lerp(q,anchor,tree ? .29f : .16f);
                    q.y+=.56f*Mathf.Sin(.91f*q.x+flank);
                }
                int x=seam+side*Mathf.RoundToInt(1000*q.x);
                int y=lot.Y-Mathf.RoundToInt(1000*q.y);
                float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                if (tree)
                {
                    bool clear=true;
                    for (int j=0;j<paired;j++)
                    {
                        var trunk=plants[j].Item2;
                        var offset=new Vector2((x-RidgeLayout.OriginX)*.001f-trunk.m03,(map.MainY-y)*.001f-trunk.m23);
                        if (offset.sqrMagnitude<.85f*.85f) { clear=false; break; }
                    }
                    if (!clear) continue;
                }
                float radius=tree ? pineRadius : name=="NurseryBloom" ? flowerRadius : herbRadius;
                float original=new Vector2(m.m00,m.m20).magnitude;
                if (original<=0 || room<original*radius*.77f) continue;
                float heart=Mathf.Clamp01(1-spread/(width*.93f));
                float span=Mathf.Min(room/radius,original*Range(1.04f,1.38f));
                if (tree)
                {
                    // Taller, linked conifers on the shared edge. The
                    // outer windbreak is lower and wider with visible gaps.
                    float top=sheltered ? 6.9f : old<edge ? 5.8f : 3.3f;
                    if (map.Headlands) top=sheltered ? 5.3f : old<edge ? 4.5f : 2.1f;
                    float rise=Mathf.Lerp(m.m11,top*Range(.73f,1.19f),heart);
                    if (map.Headlands)
                    {
                        float rim=Mathf.SmoothStep(1f,.51f,Mathf.InverseLerp(.12f,.82f,q.y/depth));
                        rise*=rim;
                        // Retain rooted young growth beneath the daylight
                        // gap instead of a second wall of high tips.
                        float understory=Mathf.Min(rise,1.57f+.68f*heart);
                        rise=Mathf.Lerp(rise,understory,Break(x,y));
                        // The exposed rim shortens a tree twice, first
                        // under the old crowns and then in the wind. Keep
                        // its bole and root spread in proportion to the
                        // resulting height, even on a broad original site.
                        const float openSpread=1.68f;
                        float lower=rise*Range(1.18f,openSpread);
                        span=Mathf.Min(room/radius,Mathf.Clamp(span,lower,rise*openSpread));
                    }
                    else span=Mathf.Min(room/radius,Mathf.Max(span,rise*Range(.86f,1.33f)));
                    m.m11=Mathf.Min(span*1.41f,rise);
                }
                else m.m11*=Mathf.Lerp(.74f,1.52f,heart);
                float gain=span/original;
                m.m00*=gain; m.m20*=gain; m.m02*=gain; m.m22*=gain;
                m.m03=(x-RidgeLayout.OriginX)*.001f;
                m.m13=(map.Grade(x,y)-65)*.001f;
                m.m23=(map.MainY-y)*.001f;
                plants[i]=(name,m);
            }
            if (!map.Headlands) return;
            // One lee clump on the lower spur, a higher group behind
            // the adjoining brow. Do not plant parallel ranks of leaders
            // or fill the daylight at the foot of a mature fork.
            bool spur=first>lot.Y-lot.Depth;
            var shoots=new System.Random(unchecked(seam*97+first*41+side*length));
            float Jitter(float a,float b)=>Mathf.Lerp(a,b,(float)shoots.NextDouble());
            float reach=length*.001f;
            float crosswind=spur ? .21f : .77f;
            int stems=Mathf.CeilToInt(reach*.68f);
            for (int j=0;j<stems;j++)
            {
                float angle=2.399963f*j+Jitter(-.58f,.58f);
                float arm=j==0 ? 0 : Jitter(.88f,2.54f);
                float along=arm*Mathf.Sin(angle),flange=arm*Mathf.Cos(angle);
                float deep=reach*crosswind+along+side*flange/RidgeCoast.RockStrike;
                float inset=(spur ? 1.48f : 2.72f)+flange;
                int x=seam+side*Mathf.RoundToInt(1000*inset);
                int y=first+Mathf.RoundToInt(1000*deep);
                float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                if (room<=0 || inset<=0) continue;
                var foot=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
                float maturity=j==0 ? 1 : Jitter(.24f,.76f);
                float height=Mathf.Lerp(1.28f,spur ? 4.27f : 5.93f,maturity);
                float opening=Break(x,y);
                height=Mathf.Lerp(height,1.31f,opening);
                float widthLimit=room/pineRadius;
                float trunk=Mathf.Min(height*Jitter(1.04f,1.37f),widthLimit);
                float space=trunk*pineRadius;
                bool open=trunk>1.19f;
                for (int k=0;open && k<plants.Count;k++)
                {
                    var (name,m)=plants[k];
                    bool adult=k<paired;
                    if (!adult && name!=pine) continue;
                    float extent=adult ? Mathf.Max(1.11f,1.42f*m.m11) :
                        pineRadius*m.GetColumn(0).magnitude;
                    float gap=adult ? extent+.47f*space : (.47f+.23f*maturity)*(extent+space);
                    var delta=new Vector2(foot.x-m.m03,foot.z-m.m23);
                    if (delta.sqrMagnitude<gap*gap) open=false;
                }
                if (open)
                {
                    var size=new Vector3(trunk,Mathf.Min(height,trunk*1.26f),trunk*Jitter(.85f,1));
                    leaves.AddStand(pine,Matrix4x4.TRS(foot,Quaternion.Euler(0,shoots.Next(360),0),size));
                }

                // Two spreading root masses cross the grain of the rock.
                // Young sheltered fans climb up to the wind limit on each
                // side without borrowing ground from the neighbouring lot.
                int count=shoots.Next(5,11);
                float phase=Jitter(-Mathf.PI,Mathf.PI);
                for (int k=0;k<count;k++)
                {
                    float a=phase+2.399963f*k;
                    float r=Mathf.Sqrt((k+.5f)/count);
                    float across=.69f*inset+1.18f*r*Mathf.Cos(a);
                    if (across<.49f) continue;
                    int u=seam+side*Mathf.RoundToInt(1000*across);
                    int v=y+Mathf.RoundToInt(1680*r*Mathf.Sin(a));
                    float edgeRoom=ValleyTerrain.GrowingRoom(lot,u-lot.X,lot.Y-v);
                    float span=Mathf.Min(edgeRoom/herbRadius,Jitter(1.02f,1.71f)-.53f*r);
                    if (span<.35f) continue;
                    var root=new Vector3(u-RidgeLayout.OriginX,map.Grade(u,v)-65,map.MainY-v)*.001f;
                    float rise=Jitter(.66f,1.57f)*(1-.45f*r);
                    var size=new Vector3(span,Mathf.Min(rise,span*1.64f),span*Jitter(.73f,1));
                    leaves.AddStand("NurseryGreen",Matrix4x4.TRS(root,Quaternion.Euler(0,shoots.Next(360),0),size));
                }
            }
        }

        // Rock ribs cut through the contact between the two stands.
        // Wet fans and taller grasses grow into the breaks. One lot
        // can be cut without stranding growth from the neighbouring lot.
        private static void Shoulder(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot)
        {
            var (side,seam,first,length)=SharedEdge(map,lot);
            if (side==0) return;
            bool projecting=first>lot.Y-lot.Depth;
            var shoots=new System.Random(unchecked(seam*347+first*71+side*length));
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)shoots.NextDouble());
            var grass=ValleyTerrain.PlantEnvelope("StrandSedge");
            var leaf=ValleyTerrain.PlantEnvelope("NurseryGreen");
            var bloom=ValleyTerrain.PlantEnvelope("NurseryBloom");
            float lip=(first-lot.Y+lot.Depth)*.001f;
            float deep=length*.001f;
            float phase=Range(-Mathf.PI,Mathf.PI);
            Vector3 Surface(int x,int y,float width,float extent)
            {
                int span=Mathf.Max(1,Mathf.RoundToInt(500*width*extent));
                return new Vector3(map.Grade(x-span,y)-map.Grade(x+span,y),2*span,
                    map.Grade(x,y+span)-map.Grade(x,y-span)).normalized;
            }
            void Root(string key,int x,int y,int yaw,Vector3 size,Vector3 up)
            {
                var foot=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
                var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                leaves.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
            if (projecting)
                Cutbank(side,seam,first,lot.Y-lot.Depth,lot.Width,true,(key,x,y,yaw,size)=>
                {
                    var shape=key=="StrandSedge" ? grass : leaf;
                    float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                    if (room<=0) return;
                    var up=Surface(x,y,size.x,shape.Radius);
                    float radius=shape.Radius*size.x+shape.Rise*size.y*new Vector2(up.x,up.z).magnitude;
                    if (radius<=room) Root(key,x,y,yaw,size,up);
                });
            for (int bank=0;bank<4;bank++)
            {
                // Stagger the two sides across the actual projecting
                // shoulder. The open bays on one side face sheltered
                // growth on the other.
                float across=bank<2 ? Range(.88f,1.21f) : Range(1.44f,3.34f);
                float down=bank switch
                {
                    0=>projecting ? -.19f*lip : .43f*deep,
                    1=>projecting ? .3f*deep : .78f*deep,
                    2=>projecting ? .74f*deep : .15f*deep,
                    _=>.98f-lip
                };
                int cx=seam+side*Mathf.RoundToInt(1000*across);
                int cy=first+Mathf.RoundToInt(1000*down);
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
                    float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                    if (room<=0) continue;
                    bool edge=Mathf.Cos(a+phase)<.36f || age>.78f;
                    bool flowers=!edge && age<.44f && bank==2;
                    var envelope=edge ? grass : flowers ? bloom : leaf;
                    float width=Range(.86f,1.53f)*(1-.32f*age);
                    float height=Range(.82f,1.65f)*(1-.48f*age);
                    var up=Surface(x,y,width,envelope.Radius);
                    float limit=room-height*envelope.Rise*new Vector2(up.x,up.z).magnitude;
                    width=Mathf.Min(width,limit/envelope.Radius);
                    if (width<.41f) continue;
                    string key=edge ? "StrandSedge" : flowers ? "NurseryBloom" : "NurseryGreen";
                    int yaw=shoots.Next(360);
                    var size=new Vector3(width,height,width*Range(.62f,.98f));
                    Root(key,x,y,yaw,size,up);
                }
            }
        }

        // Short, asymmetric beds collect at the visible side of a mature
        // bole. These are part of the woodlot, not the independent strand.
        // Clip every level to its wind allowance before posing on the bank.
        private static void RootBeds(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,string pine,int paired,Vector2 belt)
        {
            const string key="NurseryGreen";
            var herb=ValleyTerrain.PlantEnvelope(key,map.Scale);
            var plants=leaves.Plants!;
            int count=plants.Count;
            for (int i=0;i<count;i++)
            {
                var (name,m)=plants[i];
                bool broad=i<paired;
                if (!broad && (name!=pine || m.m11<3.5f)) continue;
                int cx=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                int cy=map.MainY-Mathf.RoundToInt(1000*m.m23);
                var draw=new System.Random(unchecked(cx*101+cy*53));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                float start=Mathf.Atan2(belt.y,belt.x)+Range(-1.4f,1.4f);
                float sweep=Range(1.48f,3.76f);
                float reach=broad ? Range(.63f,1.11f) : Range(.47f,.78f);
                int sprouts=Mathf.CeilToInt(reach*sweep/.42f);
                for (int j=0;j<=sprouts;j++)
                {
                    float t=(j+.5f)/(sprouts+1);
                    float angle=start+sweep*t+Range(-.13f,.13f);
                    float d=reach*Range(.65f,1.24f);
                    int x=cx+Mathf.RoundToInt(1000*d*Mathf.Cos(angle));
                    int y=cy-Mathf.RoundToInt(1000*d*Mathf.Sin(angle));
                    float room=ValleyTerrain.GrowingRoom(lot,x-lot.X,lot.Y-y);
                    float age=Mathf.Sin(t*Mathf.PI)*Range(.6f,1);
                    float height=Range(.17f,.27f)+(broad ? .48f : .31f)*age;
                    float width=(.53f+.61f*age)*Range(.74f,1.18f);
                    var yaw=Quaternion.Euler(0,draw.Next(360),0);
                    float taper=Range(.71f,1);
                    if (room<=0) continue;
                    int r=Mathf.Max(1,Mathf.RoundToInt(500*width*herb.Radius));
                    var slope=new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                        map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
                    float allowance=room-herb.Rise*height*new Vector2(slope.x,slope.z).magnitude;
                    if (allowance<herb.Radius*width*.72f) continue;
                    width=Mathf.Min(width,allowance/herb.Radius);
                    var foot=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
                    var turn=Quaternion.FromToRotation(Vector3.up,slope)*yaw;
                    leaves.AddStand(key,Matrix4x4.TRS(foot,turn,new Vector3(width,height,width*taper)));
                }
            }
        }

        // The young cohort and a wind-thrown sapling share the standing
        // timber's species, wind envelope, visibility and removal lifetime.
        // Keep the entire bole inside the existing blocked compartment.
        private static int YoungGrowth(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,string pine,Vector2 belt,float radius,float rise)
        {
            int windfall=-1;
            float side=belt.x<0 ? -1 : 1;
            void Grow(float along,float height,float width,float tilt,bool fallen=false)
            {
                float span=radius*width+RidgePlanting.WindMargin;
                float reach=rise*height;
                // The longer edge opens a different lane into the wind.
                // Turn the bole off the lot axis and settle the far end
                // against the surveyed grade, including cross-slope falls.
                var heading=new Vector2(side*tilt,0);
                if (fallen)
                {
                    float cross=(lot.Depth-lot.Width)/(float)Mathf.Min(lot.Depth,lot.Width);
                    heading=new Vector2(heading.x,Mathf.Clamp(2.6f*cross,-.8f,.8f)).normalized;
                }
                float half=lot.Width*.001f-span-Mathf.Abs(heading.x)*reach;
                float depth=lot.Depth*.001f-span-Mathf.Abs(heading.y)*reach;
                if (half<=0 || depth<=0) return;
                float offset=along+.11f*belt.y;
                if (map.Headlands && !fallen)
                {
                    // Draw the outer pair towards its leader, stagger the
                    // inner saplings back from the seaward rock.
                    offset+=.125f*Mathf.Sin(8*along+belt.x);
                    depth*=.58f+.36f*Mathf.Abs(Mathf.Cos(6*along+belt.y));
                }
                int x=lot.X+Mathf.RoundToInt(1000*side*offset*half);
                int y=lot.Y-Mathf.FloorToInt(1000*depth*(1-.12f*Mathf.Abs(along+belt.y)));
                int grade=map.Grade(x,y);
                float up=1;
                if (fallen)
                {
                    int tipX=x+Mathf.RoundToInt(1000*heading.x*reach);
                    int tipY=y-Mathf.RoundToInt(1000*heading.y*reach);
                    up=(map.Grade(tipX,tipY)-grade)*.001f/reach+.04f;
                }
                var direction=new Vector3(heading.x,up,heading.y);
                var turn=Quaternion.FromToRotation(Vector3.up,direction)*
                    Quaternion.Euler(0,Mathf.Atan2(belt.y,belt.x)*Mathf.Rad2Deg+along*150,0);
                var foot=new Vector3(x-RidgeLayout.OriginX,grade-65,map.MainY-y)*.001f;
                if (fallen) windfall=leaves.Plants!.Count;
                leaves.AddStand(pine,Matrix4x4.TRS(foot,turn,new Vector3(width,height,width)));
            }
            float vigor=.87f+.21f*Mathf.Abs(belt.y);
            Grow(-.64f,3.65f*vigor,3.76f,-.093f);
            Grow(-.37f,2.05f,2.43f,.14f);
            Grow(-.79f,1.23f,1.62f,-.16f);
            Grow(.75f,1.81f*vigor,2.24f,.18f);
            Grow(.68f,3.35f*vigor,1.43f,-1,true);
            return windfall;
        }

        // A fall into the sheltered side of a join catches low growth.
        // Repose the existing conifer in its original instance slot. The
        // grove submits registered plants only, including after redressing.
        private static void Windfall(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,int index)
        {
            var plants=leaves.Plants!;
            var (pine,old)=plants[index];
            var edge=SharedEdge(map,lot);
            int lip=lot.Y-lot.Depth;
            if (edge.First!=lip || edge.Side*old.m01>=0 || pine is not ("Fir" or "FirWide")) return;
            var tree=ValleyTerrain.PlantEnvelope(pine,map.Scale);
            var along=new Vector2(old.m01,.7f*old.m21).normalized;
            var across=new Vector2(-along.y,along.x);
            float length=Mathf.Min(lot.Width*.00083f,1.68f*old.GetColumn(1).magnitude);
            float width=length*.78f;
            int x=RidgeLayout.OriginX+Mathf.RoundToInt(old.m03*1000);
            int y=lip+Mathf.CeilToInt(1000*(tree.Radius*width+length*Mathf.Max(0,along.y)+
                RidgePlanting.WindMargin+.15f));
            int u=x+Mathf.RoundToInt(1000*length*along.x);
            int v=y-Mathf.RoundToInt(1000*length*along.y);
            Vector3 Normal(int a,int b,int r)=>new Vector3(map.Grade(a-r,b)-map.Grade(a+r,b),
                2*r,map.Grade(a,b+r)-map.Grade(a,b-r)).normalized;
            bool Fits(Bounds box,Matrix4x4 matrix)
            {
                for (int i=0;i<8;i++)
                {
                    var corner=matrix.MultiplyPoint3x4(new Vector3((i&1)==0 ? box.min.x : box.max.x,
                        (i&2)==0 ? box.min.y : box.max.y,(i&4)==0 ? box.min.z : box.max.z));
                    int dx=RidgeLayout.OriginX+Mathf.RoundToInt(corner.x*1000)-lot.X;
                    int dz=lot.Y-map.MainY+Mathf.RoundToInt(corner.z*1000);
                    if (ValleyTerrain.GrowingRoom(lot,dx,dz)<0) return false;
                }
                return true;
            }
            // The butt extends below the upright pivot. Seat that end
            // directly, roll the crown onto the slope, and reject a bole
            // bridging a hollow or cutting through an intervening rise.
            var heel=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-15,map.MainY-y)*.001f;
            var tip=new Vector3(u-RidgeLayout.OriginX,map.Grade(u,v)+35,map.MainY-v)*.001f;
            var axis=tip-heel;
            if (Mathf.Abs(axis.y)>.35f*axis.magnitude) return;
            for (int i=1;i<8;i++)
            {
                var p=Vector3.Lerp(heel,tip,i*.125f);
                int a=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                int b=map.MainY-Mathf.RoundToInt(p.z*1000);
                if (Mathf.Abs(1000*p.y-map.Grade(a,b))>130) return;
            }
            var down=-Normal(x,y,800)-Normal(u,v,800);
            var turn=Quaternion.LookRotation(Vector3.ProjectOnPlane(down,axis),axis);
            var size=new Vector3(width,axis.magnitude/tree.Shape.size.y,width*.81f);
            var pose=Matrix4x4.TRS(heel-axis*(tree.Shape.min.y/tree.Shape.size.y),turn,size);
            if (!Fits(tree.Shape,pose)) return;
            plants[index]=(pine,pose);

            // Ferns collect under the boughs, short sedges on the broken
            // edges and beyond the tip. Append only to the removable lot.
            int climate=map.Dress(lot.X<RidgeLayout.OriginX ? 0 : 1);
            var seeds=new System.Random(unchecked(lot.X*83+lot.Y*239+climate));
            float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seeds.NextDouble());
            for (int j=0;j<4;j++)
            {
                int side=j%2==0 ? 1 : -1;
                var heart=along*(length*(j*.37f+Draw(.04f,.18f)))+across*(side*Draw(.54f,1.04f));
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
                    string key=Draw(0,1)<.38f+.46f*age ? "NurseryGreen" : "StrandSedge";
                    float span=(.54f+.62f*age)*Draw(.81f,1.19f);
                    float rise=(.24f+.57f*age)*Draw(.78f,1.07f);
                    if (key=="StrandSedge") rise*=.73f;
                    var scale=new Vector3(span,rise,span*Draw(.60f,.91f));
                    int yaw=seeds.Next(360);
                    if (ValleyTerrain.GrowingRoom(lot,a-lot.X,lot.Y-b)<=0) continue;
                    var bed=ValleyTerrain.PlantEnvelope(key,map.Scale);
                    var up=Normal(a,b,Mathf.Max(1,Mathf.RoundToInt(500*span*bed.Radius)));
                    var foot=new Vector3(a-RidgeLayout.OriginX,map.Grade(a,b)-65,map.MainY-b)*.001f;
                    var bend=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
                    var stem=Matrix4x4.TRS(foot,bend,scale);
                    if (Fits(bed.Shape,stem)) leaves.AddStand(key,stem);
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
