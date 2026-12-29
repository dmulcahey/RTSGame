#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using StoneForm = Crossing.ValleyStrata.Profile;

namespace Crossing
{
    // Shared stone uses the native Spill kit's placement, material,
    // submission path and distance tiers. Give terrain its own outcrop
    // geometry instead of enlarging a loose piece of cargo to cliff scale.
    internal sealed class ValleyStrata
    {
        internal const string Overhang="RockFace02";
        internal enum Profile { Ledge, Split, Schist, Erratic }
        internal const int ProfileCount=(int)Profile.Erratic+1;
        // For each of three up axes, choose either remaining forward
        // axis and either sign on each. LookRotation supplies +det right.
        internal const int FramesPerAxis=2*2*2, FrameCount=3*FramesPerAxis;
        // A transformed bed point must be inside every tier and the
        // early underwater rejection must enclose the full deformed hull.
        // Verify both bounds while the shared meshes are created.
        internal const float CoreRadius=.23f, OuterRadius=1.20f;
        internal readonly Mesh[][] Levels;
        private ValleyStrata(Mesh[][] levels) => Levels=levels;

        // Author once per tier. No mesh generation during placement or
        // submission and no extra draw groups for orientation variants.
        internal static ValleyStrata Load(List<Object> owner)
        {
            var group=RidgeKit.RequirePrefab(RidgeCollectors.Spill).GetComponent<LODGroup>();
            var lods=group.GetLODs();
            if(lods.Length!=Cuts.Length)throw new InvalidOperationException("Unexpected rock tiers.");
            var levels=new Mesh[ProfileCount][];
            int first=owner.Count;
            try
            {
                for(int f=0;f<levels.Length;f++)
                    levels[f]=new Mesh[lods.Length];
                for(int i=0;i<lods.Length;i++)
                {
                    for(int f=0;f<levels.Length;f++)
                    {
                        var profile=(Profile)f;
                        levels[f][i]=Shape(profile,i).Bake("Exposed "+profile+" "+i);
                    }
                }
                foreach(var tier in levels)owner.AddRange(tier);
                return new ValleyStrata(levels);
            }
            catch
            {
                owner.RemoveRange(first,owner.Count-first);
                foreach(var tier in levels)if(tier!=null)
                    foreach(var mesh in tier)if(mesh)ValleyMesh.DiscardFailed(mesh);
                throw;
            }
        }

        private readonly struct Triangle
        {
            internal readonly Vector3 A,B,C;
            internal Triangle(Vector3 a,Vector3 b,Vector3 c) { A=a; B=b; C=c; }
        }

        // Central fracture, ordered around the YZ plane from the top.
        // Bury the lower seven spokes in the same stable core at every tier.
        private static readonly Vector2[][] Cleavage=
        {
            new Vector2[] // Stepped sandstone shelf
            {
                new(.773f,0f),new(.769f,-.263f),new(.736f,-.522f),new(.581f,-.671f),
                new(.146f,-.782f),new(.018f,-.725f),new(-.172f,-.77f),new(-.528f,-.725f),
                new(-.79f,0f),new(-.68f,.412f),new(-.54f,.61f),new(-.29f,.76f),
                new(.067f,.848f),new(.459f,.754f),new(.542f,.420f),new(.726f,.284f),
            },
            new Vector2[] // Split buttress
            {
                new(.573f,0f),new(.835f,-.303f),new(.783f,-.478f),new(.571f,-.638f),
                new(.044f,-.829f),new(-.222f,-.72f),new(-.515f,-.62f),new(-.66f,-.24f),
                new(-.759f,0f),new(-.697f,.39f),new(-.51f,.642f),new(-.29f,.817f),
                new(.032f,.709f),new(.455f,.737f),new(.628f,.618f),new(.821f,.412f),
            },
            new Vector2[] // Raking schist
            {
                new(.736f,0f),new(.579f,-.232f),new(.631f,-.493f),new(.302f,-.657f),
                new(.015f,-.735f),new(-.199f,-.741f),new(-.414f,-.698f),new(-.663f,-.319f),
                new(-.75f,0f),new(-.61f,.382f),new(-.381f,.637f),new(-.192f,.725f),
                new(.042f,.678f),new(.348f,.627f),new(.556f,.378f),new(.808f,.229f),
            },
        };

        // Worn silhouette of the nine exposed spokes (0..4 and 12..15).
        // A broad stepped roof, two opposing cheeks and the thinner
        // raking blade each lose a different part of the exposed rim.
        // The sharp break in the middle runs out at a different rate on each
        // flank and can disappear entirely before reaching the next joint.
        private static readonly Vector2[][] Returns=
        {
            new Vector2[] // Stepped sandstone shelf
            {
                new(.567f,0f),new(.589f,-.242f),new(.547f,-.438f),
                new(.365f,-.609f),new(.069f,-.746f),new(.072f,.676f),
                new(.381f,.599f),new(.457f,.410f),new(.604f,.263f),
            },
            new Vector2[] // Split buttress
            {
                new(.694f,0f),new(.681f,-.239f),new(.634f,-.416f),
                new(.374f,-.572f),new(.024f,-.729f),new(.081f,.756f),
                new(.471f,.633f),new(.563f,.48f),new(.619f,.251f),
            },
            new Vector2[] // Raking schist
            {
                new(.553f,0f),new(.572f,-.225f),new(.576f,-.442f),
                new(.344f,-.617f),new(.033f,-.722f),new(.036f,.762f),
                new(.331f,.603f),new(.472f,.357f),new(.712f,.211f),
            },
        };

        // Strike station, height and breadth. The harder terraces end in
        // broken cross joints. Roof and toe follow the same displacements
        // at every retained station, including the shorter middle tier.
        private static readonly Vector3[][] Beds=
        {
            new Vector3[] // Stepped sandstone shelf
            {
                new(-.891f,.614f,.524f),new(-.746f,.857f,.886f),new(-.516f,.935f,.926f),new(-.257f,1f,.992f),
                new(-.067f,.972f,1.038f),new(.138f,.943f,.898f),new(.241f,.859f,.941f),new(.392f,.904f,.886f),
                new(.727f,.79f,.831f),new(.861f,.593f,.493f),
            },
            new Vector3[] // Split buttress
            {
                new(-.823f,.499f,.488f),new(-.698f,.916f,.752f),new(-.39f,1f,.928f),new(-.241f,.973f,.89f),
                new(-.06f,.823f,.927f),new(.126f,.992f,1f),new(.363f,1.023f,.841f),new(.48f,.951f,.784f),
                new(.683f,.863f,.81f),new(.829f,.479f,.644f),
            },
            new Vector3[] // Raking schist
            {
                new(-.82f,.543f,.631f),new(-.703f,.824f,.803f),new(-.415f,.921f,.874f),new(-.203f,.854f,.996f),
                new(-.043f,.977f,.945f),new(.212f,.973f,.865f),new(.356f,.869f,.935f),new(.588f,.945f,.92f),
                new(.703f,.79f,.834f),new(.878f,.49f,.513f),
            },
        };

        // Vertical sections and horizontal span multiplier. The buried toe
        // fans outward, the soft seam below the cap pinches back into it.
        private static readonly Vector2[] Sections=
        {
            new(-0.72f,.56f),new(-0.49f,.9f),new(-0.36f,1f),new(-0.18f,.97f),new(-0.06f,.98f),
            new(.065f,.89f),new(.19f,.99f),new(.36f,.94f),new(.54f,.88f),new(.66f,.64f),
        };

        // Plan of the worn heel in XZ and the surviving height of
        // each shoulder in Y. The broad broken cheek and the polished
        // trailing edge carry through all three native silhouettes.
        private static readonly Vector3[] Heel=
        {
            new(0.843f,0.432f,-0.042f),new(0.771f,0.457f,0.274f),new(0.512f,0.512f,0.582f),new(0.399f,0.569f,0.757f),
            new(0.12f,0.566f,0.836f),new(-0.127f,0.743f,0.804f),new(-0.546f,0.776f,0.74f),new(-0.815f,0.646f,0.446f),
            new(-0.852f,0.653f,0.158f),new(-0.944f,0.627f,-0.225f),new(-0.693f,0.546f,-0.531f),new(-0.58f,0.626f,-0.744f),
            new(-0.162f,0.712f,-0.823f),new(0.227f,0.77f,-0.776f),new(0.58f,0.731f,-0.576f),new(0.763f,0.592f,-0.328f),
        };
        private static readonly float[] Girth={.53f,.852f,.95f,.984f,1,.986f,.959f,.94f,.866f,.58f};

        private static readonly Vector3[] HeelPoint=
        {
            new(-.965f,-.09f,-.127f),new(-.983f,-.041f,.109f),new(-.916f,.031f,-.108f),new(0,-.79f,0)
        };
        private static readonly Vector3[] Crown=
        {
            new(.98f,.14f,.101f),new(.947f,.06f,-.089f),new(.979f,.055f,.127f),new(-.041f,.72f,-.087f)
        };

        // The last spoke ring is not the end of a slab. The cap shared
        // by the inspection and command meshes extends beyond that ring.
        // A half turn reverses both horizontal components of its offset.
        internal static Vector3 Tip(Profile shape,bool crown,int pose)
        {
            var p=(crown ? Crown : HeelPoint)[(int)shape];
            return (pose&2)==0 ? p : new Vector3(-p.x,p.y,-p.z);
        }

        // A cut through the survey has to carry both its triangle in 3D
        // and a footprint on its supporting plane. A tall fin can have
        // nearly equal sides but project to a single line. Check aspect
        // in that plane, independent of the viewer or the slope angle.
        internal static bool Supported(Vector3 root,Vector3 end,Vector3 tip,Vector3? wall=null)
        {
            var axis=wall ?? Vector3.up;
            var a=end-root;
            var b=tip-root;
            float Longest(Vector3 u,Vector3 v)=>
                Mathf.Max((u-v).sqrMagnitude,Mathf.Max(u.sqrMagnitude,v.sqrMagnitude));
            var area=Vector3.Cross(a,b);
            float support=Vector3.Dot(area,axis);
            float longest=Longest(a,b);
            const float maxAspect=12,wallChord=2.5f;
            if(!(support>2e-8f && longest*longest<maxAspect*maxAspect*area.sqrMagnitude))return false;
            // Tidal bars are height fields and retain their own bank fit.
            // Only fitted scarps have a maximum wall chord.
            if(!wall.HasValue)return true;
            return longest<=wallChord*wallChord &&
                Longest(a-axis*Vector3.Dot(axis,a),b-axis*Vector3.Dot(axis,b))<maxAspect*support;
        }

        // Closed shells use two triangles per retained spoke per section,
        // including both ends. 320, 36 and 8 triangles respectively.
        private static readonly (int[] Spokes,int[] Steps)[] Cuts=
        {
            (new[]{0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15},new[]{0,1,2,3,4,5,6,7,8,9}),
            (new[]{0,3,5,8,11,13},new[]{1,4,8}),
            (new[]{0,4,8,12},new[]{4}),
        };

        private static Vector3 Section(Profile profile,int spoke,int step)
        {
            int k=(int)profile;
            if(profile!=Profile.Erratic)
            {
                var section=Cleavage[k][spoke];
                var station=Beds[k][step];
                float x=station.x,y=section.x,z=section.y;
                if(spoke<=4 || spoke>=12)
                {
                    var worn=Returns[k][spoke<=4 ? spoke : spoke-7];
                    float retreat=Mathf.Clamp01((Mathf.Abs(x-.31f*z)-.04f)*2.12f);
                    y=Mathf.Lerp(y,worn.x,retreat);
                    z=Mathf.Lerp(z,worn.y,retreat);
                    // Two oblique fractures die out on opposing sides.
                    // Sweep the displaced tip into the weaker mineral.
                    float wedge=Mathf.Max(0,1-Mathf.Abs(x-.28f*z-.24f)*2.87f);
                    float joint=Mathf.Max(0,1-Mathf.Abs(x+.19f*z+.39f)*3.02f);
                    y*=1-wedge*(.11f+.19f*z)-joint*(.13f-.17f*z);
                    z+=(.079f*joint-.11f*wedge)*y;
                    // Carry one parting the length of the exposed face.
                    // Its low side peels away along strike instead of
                    // ending in a rectangular nick between two stations.
                    if(profile!=Profile.Ledge)
                    {
                        bool tor=profile==Profile.Split;
                        float jointTrace=z-(tor ? .23f : -.38f)*x;
                        float notch=Mathf.Max(0,1-Mathf.Abs(jointTrace)*(tor ? 3.6f : 3.2f));
                        float side=Mathf.Clamp(jointTrace*3.1f,-1,1);
                        float crown=Mathf.Clamp01((y-.08f)*1.72f);
                        float lift=tor ? .081f+.056f*side-.070f*notch : .071f*side-.104f*notch;
                        y+=crown*lift*(1-.82f*Mathf.Abs(x));
                        z+=crown*.068f*(.38f-x)*notch;
                    }
                }
                y*=station.y;
                z*=station.z;
                return profile switch
                {
                    Profile.Ledge=>new Vector3(x+.064f*y-.092f*z,y+.049f*x-.104f*z,z+.12f*x),
                    Profile.Split=>new Vector3(x+.081f*z-.058f*y,y+.115f*x+.08f*z,z-.145f*x+.055f*y),
                    _=>new Vector3(x+.077f*y+.085f*z,y-.052f*x-.069f*z,z+.166f*x-.116f*y)
                };
            }

            float phase=spoke*2.41f+k*4.32f;
            float slip=Mathf.Sin(phase+step*1.57f);
            float bend=Mathf.Sin(phase*1.43f+step*.56f);
            float offset=Mathf.Cos(phase*.72f+step*2.17f);
            var cut=Sections[step];
            float h=cut.x;
            var rim=Heel[spoke];
            float shoulder=Mathf.Max(0,(h+.06f)/.72f);
            float width=Girth[step];
            // An oblique fracture displaces just the upthrown side.
            // Let it die in the buried heel, then knock a plane off
            // the newly exposed corner.
            float seam=Mathf.Clamp01((h+.078f*rim.x-.179f*rim.z-.092f)*7.85f);
            float shift=seam*Mathf.Clamp01(.57f-.51f*rim.x-.46f*rim.z);
            float east=rim.x*width+.058f*h-.11f*shift+.014f*slip;
            float north=rim.z*width-.153f*h+.046f*shift+.012f*offset;
            float level=h+(rim.y-.66f)*shoulder+.016f*offset+.007f*bend;
            float fissure=Mathf.Max(0,1-4.25f*Mathf.Abs(north-.27f*east+.38f*h-.11f));
            east*=1-.155f*fissure*(.37f+.63f*shoulder);
            level-=.133f*fissure*shoulder;
            float chip=Mathf.Max(0,.84f*east+.22f*north+.7f*level-.747f);
            return new Vector3(east-.59f*chip,level-.48f*chip,north);
        }

        private static ValleyMesh Shape(Profile profile,int tier)
        {
            var output=new ValleyMesh();
            var (spokes,steps)=Cuts[tier];
            int sides=spokes.Length;
            var facets=new List<Triangle>(2*sides*steps.Length);
            var normals=new List<Vector3>(facets.Capacity);
            // Compensate the four long chords of the last tier for each
            // silhouette. Check the expanded vertices against the same bound.
            float farScale=profile==Profile.Ledge ? 1.19f : profile==Profile.Schist ? 1.178f : 1.18f;
            void Cut(Vector3 a,Vector3 b,Vector3 c)
            {
                if(tier==Cuts.Length-1){ a*=farScale; b*=farScale; c*=farScale; }
                if(!(a.sqrMagnitude<=OuterRadius*OuterRadius && b.sqrMagnitude<=OuterRadius*OuterRadius &&
                    c.sqrMagnitude<=OuterRadius*OuterRadius))
                    throw new InvalidOperationException("Unbounded rock shoulder.");
                var n=Vector3.Cross(b-a,c-a);
                if(!(Vector3.Dot(a,n)>CoreRadius*n.magnitude))
                    throw new InvalidOperationException("Open or inverted rock core.");
                facets.Add(new Triangle(a,b,c));
                normals.Add(n);
            }

            // Choose the diagonal that leaves more solid stone behind the
            // nearer face. Short chords alone can invert a fractured lip.
            static float Support(Vector3 a,Vector3 b,Vector3 c) =>
                Vector3.Dot(a,Vector3.Cross(b-a,c-a).normalized);
            var lower=new Vector3[sides];
            var upper=new Vector3[sides];
            var foot=HeelPoint[(int)profile];
            var cap=Crown[(int)profile];
            for(int h=0;h<steps.Length;h++)
            {
                for(int j=0;j<sides;j++)upper[j]=Section(profile,spokes[j],steps[h]);
                for(int j=0;j<sides;j++)
                {
                    int next=(j+1)%sides;
                    var a=lower[j]; var b=upper[j]; var c=upper[next]; var d=lower[next];
                    if(h==0)Cut(foot,b,c);
                    else if(Mathf.Min(Support(a,b,c),Support(a,c,d))>
                        Mathf.Min(Support(a,b,d),Support(d,b,c)))
                    {
                        Cut(a,b,c); Cut(a,c,d);
                    }
                    else
                    {
                        Cut(a,b,d); Cut(d,b,c);
                    }
                    if(h==steps.Length-1)Cut(cap,c,b);
                }
                (lower,upper)=(upper,lower);
            }

            // One area-weighted normal per continuous fan. A shared vertex
            // alone does not join faces across a fracture. Splitting only
            // at actual creases keeps the triplanar stone and moss continuous
            // along internal diagonals, including across the native hard edges.
            int count=facets.Count*3;
            var parent=new int[count];
            var edges=new Dictionary<(Vector3,Vector3),int>(count);
            int Next(int i)=>i%3==2 ? i-2 : i+1;
            Vector3 Point(int i)
            {
                var t=facets[i/3];
                return i%3==0 ? t.A : i%3==1 ? t.B : t.C;
            }
            int Root(int i)
            {
                while(parent[i]!=i)i=parent[i];
                return i;
            }
            for(int i=0;i<count;i++)parent[i]=i;
            for(int i=0;i<count;i++)
            {
                int j=Next(i);
                var a=Point(i); var b=Point(j);
                edges.Add((a,b),i);
                if(!edges.TryGetValue((b,a),out int reverse))continue;
                // Small chisel marks are not splitting planes. Splitting the
                // projection along every small turn cuts the moss into strips,
                // especially across the long diagonals of the middle tier.
                // Preserve the major cleavage where it meets a return.
                // A shared diagonal on that plane stays smooth.
                float crease=profile switch
                {
                    Profile.Erratic=>.55f, Profile.Ledge=>.79f, Profile.Split=>.77f, _=>.82f
                };
                if(Vector3.Dot(normals[i/3].normalized,normals[reverse/3].normalized)<crease)continue;
                parent[Root(i)]=Root(Next(reverse));
                parent[Root(j)]=Root(reverse);
            }
            foreach(var (a,b) in edges.Keys)
                if(!edges.ContainsKey((b,a)))throw new InvalidOperationException("Open deformed rock shell.");
            var sums=new Vector3[count];
            var indices=new int[count];
            for(int i=0;i<count;i++)sums[Root(i)]+=normals[i/3];
            int Vertex(int i)
            {
                int key=Root(i);
                if(indices[key]!=0)return indices[key]-1;
                var p=Point(i);
                var n=sums[key].normalized;
                // The top face varies by instance. Shade recessed joints
                // by their radial depth instead of baking a local up axis.
                float weathering=Mathf.InverseLerp(.38f,.94f,p.magnitude);
                var hue=Color.Lerp(new Color(.143f,.134f,.127f,0),new Color(.32f,.297f,.263f,0),weathering);
                // Negative y selects rigid stone; z is the public water datum.
                int id=output.Add(p,n,hue,new Vector4(-1,-1,ValleyFall.Water,21));
                indices[key]=id+1;
                return id;
            }
            for(int i=0;i<count;i+=3)output.Face(Vertex(i),Vertex(i+1),Vertex(i+2));
            return output;
        }
    }

    internal sealed partial class ValleyMesh
    {
        internal ValleyMesh?[]? Strata { get; private set; }
        // Expose a different face of a shared native stone without
        // mirroring its normals or changing the surveyed world envelope.
        // Rotate the positive radii with the signed axes. Rotating the
        // mesh alone would turn thin bedding into a standing wall.
        internal void BedRock(int profile,int frame,Vector3 anchor,Vector3 strike,Vector3 normal,Vector3 radii)
        {
            var across=Vector3.Cross(strike,normal);
            Vector3 Axis(int i)=>i==0 ? strike : i==1 ? normal : across;
            int upright=frame/ValleyStrata.FramesPerAxis;
            int outward=(upright+1+((frame>>2)&1))%3;
            int along=3-upright-outward;
            var up=Axis(upright);
            var forward=Axis(outward);
            if((frame&1)!=0)up=-up;
            if((frame&2)!=0)forward=-forward;
            var size=new Vector3(radii[along],radii[upright],radii[outward]);
            var pose=Matrix4x4.TRS(anchor,Quaternion.LookRotation(forward,up),size);
            RockGroup(profile).AddStand(RidgeCollectors.Spill,pose);
        }

        // The last group uses the authored survey mesh at native metre
        // scale, with its own off-centre bounds and projected LODs.
        internal void OverhangingRock(Vector3 foot,Vector3 forward,Vector3 up,float scale)
        {
            var pose=Matrix4x4.TRS(foot,Quaternion.LookRotation(forward,up),Vector3.one*scale);
            RockGroup(ValleyStrata.ProfileCount).AddStand(ValleyStrata.Overhang,pose);
        }

        private ValleyMesh RockGroup(int index)
        {
            var groups=Strata??=new ValleyMesh?[ValleyStrata.ProfileCount+1];
            return groups[index]??=new ValleyMesh();
        }
    }

    internal sealed partial class RidgePlanting
    {
        // Reuse normal visibility, shadow and reflection budgets. Separate
        // batch keys by native mesh set within the same kit and sector.
        internal void AddStrata(ValleyMesh?[] groups,Transform site,Material stone,ValleyStrata strata)
        {
            for(int f=0;f<groups.Length;f++)
                if(groups[f] is {} tile)
                    AddPlants(tile,site,stone,null,f==ValleyStrata.ProfileCount ? null : strata.Levels[f]);
        }
    }
    internal static partial class ValleyTerrain
    {
        // The river and the external shore cut through the same bedrock.
        // Both query this fold in metres along and across the survey strike.
        private static float ShoreFold(float s,float t)=>
            Mathf.Sin(.076f*s-.04f*t+.73f*Mathf.Sin(.129f*t));

        private sealed partial class Landscape
        {
            // Reuse the public ErodedBeds survey. Never query entities,
            // occupancy, a viewer's choices or game state during placement.
            private sealed class StrataField
            {
                private readonly RidgeMap map;
                private readonly Landscape landscape;
                private readonly ValleyMesh.InlandPages plates;
                private readonly ValleyMesh stone,foliage;
                private readonly Func<Vector3,float> ground;
                private readonly Func<Vector3,float,Vector3> descent;
                private readonly uint climate;
                private bool hasBed;
                private Vector3 bedOrigin,bedStrike,bedRun,bedSize;
                private enum Mineral { Sandstone, Granite, Slate }
                private uint draw;
                private int profile,frame,stride;

                // Mineral controls the joint set, bedding, debris and the
                // world-space finish. A single outcrop must not stamp its
                // mineral's one mesh into every neighbouring fracture.
                private void BeginExposure(Vector3 p)
                {
                    hasBed=false;
                    uint h=JointKey(Mathf.RoundToInt(p.x*1000),Mathf.RoundToInt(p.z*1000))^climate;
                    profile=(int)(h%ValleyStrata.ProfileCount);
                    frame=(int)((h>>8)%ValleyStrata.FrameCount);
                    stride=(h&16)==0 ? 1 : ValleyStrata.ProfileCount-1;
                }
                private const float Water=ValleyFall.Water;

                internal StrataField(RidgeMap map,Landscape landscape,ValleyMesh.InlandPages plates,Func<Vector3,float> ground,
                    Func<Vector3,float,Vector3> descent)
                {
                    this.map=map; this.landscape=landscape; this.plates=plates;
                    stone=landscape.Rock; foliage=landscape.leaves;
                    this.ground=ground; this.descent=descent;
                    climate=JointKey(map.Dress(0),map.Dress(1));
                }

                private void Seed(Vector3 p,int salt) =>
                    draw=JointKey(Mathf.RoundToInt(p.x*1000)+salt,Mathf.RoundToInt(p.z*1000))^climate;
                private float Pick(float a,float b)
                {
                    draw=unchecked(1664525u*draw+1013904223u);
                    return a+(b-a)*((draw>>8)*(1f/16777216));
                }

                // A tidal grade may be the water surface. Seat formations
                // below that surface on the sounding, including their toes.
                private float Floor(Vector3 p)
                {
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                    int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                    var coast=map.Coast;
                    if(x<coast.Left || x>coast.Right || y<coast.Top || y>coast.Bottom)
                        return float.NegativeInfinity;
                    if((y<=map.ShelfTop || Mathf.Abs(x-RidgeLayout.OriginX)>map.LandMargin) &&
                        coast.Wet(x,y))return Water-.001f*coast.Depth(x,y);
                    return ground(p);
                }

                // Align the strike to the surveyed chord. A hanging end
                // can be masked by the other end biting into the wall.
                // Check the larger gap after limiting the tilt.
                private void Layer(StoneForm shape,Vector3 p,Vector3 strike,Vector3 surface,float half,
                    float rise,float width,float dip)
                {
                    p.y=Floor(p);
                    if(p.y+ValleyStrata.OuterRadius*Mathf.Max(half,Mathf.Max(rise,width))<=Water)return;
                    // Check both the exposed toe and the long ends on
                    // slopes. A second strike-only cut can leave the
                    // downhill edge of an entire ledge unsupported.
                    if(p.y>Water+rise && surface.y<.98f)
                    {
                        Course(shape,p,strike,surface,half,rise,width,out _);
                        return;
                    }
                    float reach=.61f*half;
                    var offset=strike*reach;
                    float left=Floor(p-offset), right=Floor(p+offset);
                    if(!float.IsFinite(left) || !float.IsFinite(right))return;
                    float grade=(right-left)/(2*reach);
                    strike.y=Mathf.Clamp(grade,strike.y-.27f,strike.y+.27f);
                    float lift=strike.y*reach;
                    float gap=Mathf.Max(p.y-lift-left,p.y+lift-right)*surface.y;
                    half*=1-.40f*Smooth(.18f,1.09f,gap/rise);

                    // Cut tidal ledges back on the water-facing side. A
                    // long inclined sheet must not leave a single sharp
                    // corner protruding far above an otherwise wet bed.
                    float shore=1-Smooth(0,.83f,(p.y-Water)/rise);
                    strike.y*=1-.93f*shore;
                    strike.Normalize();
                    var bed=Vector3.ProjectOnPlane(Vector3.Lerp(surface,Vector3.up,shore),strike).normalized;
                    if(bed.sqrMagnitude<.5f)return;
                    var normal=Quaternion.AngleAxis(dip*(1-.87f*shore),strike)*bed;
                    half=Mathf.Lerp(half,Mathf.Min(half,2.36f*rise),shore);
                    width=Mathf.Lerp(width,Mathf.Min(width,1.78f*rise),shore);
                    float seat=Mathf.Lerp(.18f,ValleyStrata.CoreRadius,shore);
                    Place(shape,p,strike,normal,new Vector3(half,rise,width),seat,false);
                }

                // Only loose fragments tumble. Whole ledges keep their
                // broad foot down but alternate their two broken ends.
                private void Place(StoneForm shape,Vector3 p,Vector3 axis,Vector3 normal,Vector3 size,float embed,bool fallen)
                {
                    if(!hasBed && !fallen)
                    {
                        hasBed=true;
                        bedOrigin=p; bedStrike=axis; bedSize=size;
                        bedRun=Vector3.Cross(axis,normal);
                        if(bedRun.y>0)bedRun=-bedRun;
                    }
                    // Keep all longitudinal beds along strike. Only
                    // rounded erratics can also turn across the sweep.
                    int turns=shape==StoneForm.Erratic ? 6 : 2;
                    int pose=fallen ? frame : ValleyStrata.FramesPerAxis | (frame&turns);
                    stone.BedRock((int)shape,pose,p-normal*(size.y*embed),axis,normal,size);
                    profile=(profile+stride)%ValleyStrata.ProfileCount;
                    frame=(frame+7)%ValleyStrata.FrameCount;
                }

                // Fallen scree and smaller pieces carried out by the tide.
                private void Fragment(Vector3 p,Vector3 direction,float span,float rise,float run,
                    float lean,float follow,StoneForm? settled=null)
                {
                    p.y=Floor(p);
                    if(p.y+ValleyStrata.OuterRadius*Mathf.Max(span,Mathf.Max(rise,run))<=Water)return;
                    var fall=descent(p,Mathf.Clamp(.56f*run,.54f,2.3f));
                    // Loose debris rests on the apron, never on the face
                    // of the parent cliff. Test the footprint at the final
                    // anchor, including displaced heels and beach returns.
                    if(fall.sqrMagnitude>.49f)return;
                    // At the tide line exposed bedding is abraded flat.
                    // Keep long axes from pitching a narrow point out of
                    // the water while most of a slab is below the sounding.
                    float shore=1-Smooth(0,.67f,(p.y-Water)/rise);
                    var bed=(Vector3.up+Vector3.ClampMagnitude(fall*follow,1.32f)*(1-.91f*shore)).normalized;
                    var axis=Vector3.ProjectOnPlane(direction,bed).normalized;
                    if(axis.sqrMagnitude<.5f)return;
                    var normal=Quaternion.AngleAxis(lean*(1-.89f*shore),axis)*bed;
                    bool fallen=follow>.9f && shore<.5f;
                    float turn=follow>.3f ? Pick(-19,19) : (frame/ValleyStrata.FramesPerAxis-1)*9;
                    axis=Quaternion.AngleAxis(turn,normal)*axis;
                    // Trace the tangent plane through the seed. Pull back
                    // unsupported ends when the slope leaves a long face
                    // hanging above a cut. Preserve short weathered lips.
                    var grade=Vector3.up+fall;
                    float bearing=rise*Mathf.Max(.35f,Vector3.Dot(grade,normal));
                    float reach=follow>.3f ? 1.04f : 1.28f;
                    float length=reach*bearing;
                    float drop=Mathf.Abs(Vector3.Dot(grade,Vector3.Cross(axis,normal)));
                    float sweep=Mathf.Abs(Vector3.Dot(grade,axis));
                    if(run*drop>length)run=Mathf.Max(.36f*run,length/drop);
                    if(span*sweep>length)span=Mathf.Max(.43f*span,length/sweep);
                    if(shore>0)
                    {
                        span=Mathf.Lerp(span,Mathf.Min(span,2.36f*rise),shore);
                        run=Mathf.Lerp(run,Mathf.Min(run,1.78f*rise),shore);
                    }
                    // In every orientation the surveyed point maps to
                    // a signed cardinal axis at embed, inside every tier.
                    float embed=settled.HasValue ? ValleyStrata.CoreRadius :
                        Mathf.Lerp(Pick(.14f,ValleyStrata.CoreRadius),ValleyStrata.CoreRadius,shore);
                    Place(settled ?? (StoneForm)profile,p,axis,normal,new Vector3(span,rise,run),
                        embed,fallen && !settled.HasValue);
                }

                private Vector3 Bearing(Vector3 p,Vector3 fall)
                {
                    var rockFrame=map.Geology;
                    float skew=.56f*(Lithology(map,p)-.5f);
                    var bed=new Vector3(rockFrame.East-skew*rockFrame.North,0,
                        rockFrame.North+skew*rockFrame.East).normalized;
                    var tangent=Vector3.Cross(Vector3.up,fall).normalized;
                    if(Vector3.Dot(tangent,bed)<0)bed=-bed;
                    // Strike turns with the major scarp, but cuts obliquely
                    // across a gentle bank and runs on through shallow water.
                    float bend=.24f+.61f*Smooth(.14f,.87f,fall.magnitude);
                    return Vector3.Lerp(bed,tangent,bend).normalized;
                }
                private Vector3 Twist(Vector3 p,float range)=>
                    Quaternion.AngleAxis(Pick(-range,range),Vector3.up)*p;

                // A single release opens into an asymmetric fan. Larger
                // fragments stop against the foot, smaller scree scatters out
                // into the wash. Don't grow gravel rows on a vertical wall.
                private void Talus(Mineral mineral,Vector3 p,Vector3 axis,Vector3 down,float span,int count)
                {
                    // Release a coarse wedge and its companion together.
                    // Finer pieces collect in small pockets on either side
                    // of the descending tongue, decreasing in both thickness
                    // and breadth farther from the scar.
                    var path=Twist(down,18);
                    var across=Vector3.Cross(Vector3.up,path);
                    if(Vector3.Dot(across,axis)<0)across=-across;
                    float bend=Pick(-1.19f,1.19f);
                    float reach=Pick(2.15f,3.73f);
                    bool granite=mineral==Mineral.Granite;
                    // Paired spalls at the heel share the parent's break.
                    // Finer chips spread along a second, oblique wash.
                    float seam=bend<0 ? -1 : 1;
                    for(int i=0;i<count;i++)
                    {
                        float t=(i+Pick(.04f,.81f))/count;
                        float load=(1-t)*(1-t);
                        float size=span*(.104f+1.11f*load)*Pick(.79f,1.11f);
                        float lane=i==0 ? 0 : i==1 ? -.65f : (i&1)!=0 ? .47f : -.31f;
                        float drift=bend*t*t+(seam*lane+Pick(-.26f,.26f))*(.73f+.67f*t);
                        float travel=i==1 ? .32f+.56f*t : t*reach*(.47f+.53f*t);
                        var q=p+span*(path*travel+across*drift);
                        var fall=descent(q,.93f);
                        if(fall.sqrMagnitude>1.21f)continue;
                        if(i<2)
                        {
                            var wedge=granite ? StoneForm.Split :
                                mineral==Mineral.Slate ? StoneForm.Schist : StoneForm.Ledge;
                            float rise=granite ? .74f : mineral==Mineral.Slate ? .35f : .5f;
                            Fragment(q,Twist(axis,i==0 ? 12 : granite ? 49 : 19),size,rise*size,
                                size*Pick(granite ? .62f : .39f,granite ? .92f : .72f),
                                Pick(-16,13),1,i==0 ? wedge : granite ? StoneForm.Erratic : StoneForm.Schist);
                        }
                        else
                        {
                            bool flake=!granite && Pick(0,1)<.51f;
                            float rise=size*(flake ? Pick(.38f,.54f) : Pick(.57f,.91f));
                            Fragment(q,Twist(across,63),size,rise,size*Pick(.43f,.85f),Pick(-29,31),1);
                        }
                    }
                }

                // Low glacial deposits occupy a broad band rather than a
                // line of individual cliff exposures. Use the same ceiling on
                // placements as the shelf and fan they replace. Set the
                // largest stones into the lee, with smaller strays downslope.
                private void Moraine(Vector3 p,Vector3 fall,Vector3 strike,float span,float strength)
                {
                    var wash=Twist(strike,31);
                    var direction=fall.sqrMagnitude>.01f ? fall.normalized : Vector3.Cross(wash,Vector3.up);
                    float radius=span*Pick(.33f,.49f)*(.79f+.43f*strength);
                    float wear=Smooth(.02f,.32f,fall.magnitude);
                    float side=Pick(0,1)<.5f ? -1 : 1;
                    // A split face and its broken plate settle against
                    // the large block. Leave the shorter loose fragments
                    // free to tumble farther out through the wash.
                    bool rib=(profile&1)!=0;
                    var block=profile==0 ? StoneForm.Split : StoneForm.Erratic;
                    void Settle(Vector3 q,float r,StoneForm shape)
                    {
                        bool slab=shape==StoneForm.Ledge || shape==StoneForm.Schist;
                        float height=slab ? .35f : .47f+.15f*wear;
                        Fragment(q,Twist(wash,slab ? 17 : 41),r,r*Pick(height,slab ? .54f : .66f+.16f*wear),
                            r*Pick(slab ? .53f : .61f,slab ? .8f : .95f),Pick(-10,16),1,shape);
                    }
                    Settle(p,radius,block);
                    Settle(p+wash*(side*radius*Pick(.85f,1.24f))+direction*(radius*Pick(.06f,.58f)),
                        radius*Pick(.48f,.76f),rib ? StoneForm.Schist : StoneForm.Ledge);
                    if(strength<.46f)return;
                    var toe=p+direction*(radius*Pick(.64f,1.47f))-wash*(side*radius*Pick(.68f,1.35f));
                    Settle(toe,radius*Pick(.41f,.66f),block==StoneForm.Split ? StoneForm.Erratic : StoneForm.Split);
                    int debris=strength>.68f ? 5 : 3;
                    for(int i=0;i<debris;i++)
                    {
                        float t=(i+Pick(.03f,.86f))/debris;
                        // Weight the first two spalls towards the parent:
                        // the broad leading chip and one heel still jam in
                        // the exposed seam. Tumble the rest through the wash.
                        var q=i==0 ? p+radius*(direction*Pick(.62f,.94f)+wash*Pick(-.48f,.46f)) :
                            i==1 ? p+radius*(direction*Pick(.18f,.66f)-wash*(side*Pick(.67f,1.02f))) :
                            toe+radius*(direction*(t*Pick(.92f,1.91f))+wash*Pick(-1.15f,1.36f));
                        float r=radius*(.086f+.36f*(1-t)*(1-t))*Pick(.72f,1.14f);
                        if(descent(q,.93f).sqrMagnitude>1.21f)continue;
                        if(i==0)Settle(q,r,rib ? StoneForm.Ledge : StoneForm.Schist);
                        else Fragment(q,Twist(wash,i==1 ? 28 : 63),r,r*Pick(.51f,.9f),r*Pick(.58f,.86f),Pick(-27,19),1);
                    }
                }

                // Abrasion exposes a stepped bench at a bank. The inland
                // core retains its back, but the two seaward returns lose
                // height along the local contour. Leave a torn side open
                // for broken stone, rather than packing the whole toe with
                // another row of full-height blocks.
                private void CutBank(Vector3 p,Vector3 fall,Vector3 strike,float span,float strength,
                    Mineral mineral,float folding,bool wall)
                {
                    var land=new Vector3(strike.x,0,strike.z).normalized;
                    if(land.sqrMagnitude<.5f)return;
                    var wash=fall.sqrMagnitude>.005f ? fall.normalized : Vector3.Cross(land,Vector3.up);
                    var contour=Vector3.Cross(Vector3.up,wash);
                    if(Vector3.Dot(land,contour)<0)land=-land;
                    // A joint breaks the end off the parent mass. Alternate
                    // the hard shoulder and the low tilted return rather
                    // than following the entire bank with parallel ribs.
                    var edge=new Breakline(map,p,contour,fall.magnitude);
                    float rib=edge.Ribs;
                    float sweep=Mathf.Lerp(.84f,.06f,rib)+.12f*Pick(-1,1);
                    var axis=Vector3.Lerp(land,contour,sweep).normalized;
                    var slide=Vector3.Cross(axis,Vector3.up);
                    float side=edge.Side;
                    float grade=Smooth(.11f,.84f,fall.magnitude);
                    float crown=(.15f+.21f*rib+.11f*grade+.038f*strength)*(1-.45f*edge.Gully);
                    float throwAlong=side*Pick(.43f,.72f);
                    bool brittle=mineral==Mineral.Slate;
                    bool tor=mineral==Mineral.Granite && (profile&1)==0;
                    float lean=Pick(.69f,.85f)-.29f*rib+.08f*strength;
                    float width=Pick(.32f,.48f)+.16f*rib;
                    float turn=(brittle ? 32 : 16)*folding+Pick(-11,11);
                    var crest=tor ? StoneForm.Split : brittle ? StoneForm.Schist : StoneForm.Ledge;

                    void Return(StoneForm kind,float shift,float step,float half,float high,float breadth,
                        float swing,float dip)
                    {
                        var q=p+span*(axis*shift+slide*step);
                        var slope=descent(q,Mathf.Clamp(.42f*span*half,.71f,2.3f));
                        if(slope.sqrMagnitude>.49f)return;
                        var face=(Vector3.up+slope).normalized;
                        var along=Vector3.ProjectOnPlane(axis,face).normalized;
                        Layer(kind,q,Quaternion.AngleAxis(swing,face)*along,face,
                            half*span,high*span,breadth*span,dip);
                    }

                    // Move the shoulder into the dry bank. Keep its front
                    // return partly washed even where the shelf changes grade.
                    float apron=Smooth(.17f,1.27f,(Floor(p)-Water)/span);
                    float setback=Mathf.Lerp(.05f,.28f,rib)*(1-.65f*apron);
                    Return(crest,-throwAlong*.29f,-setback,lean,crown,width,turn,brittle ? -10 : -5);
                    if(!hasBed)return;
                    // Cap and submerged return belong to one bed. Slates
                    // shear nearly parallel, a granite buttress breaks
                    // across the seam. Expose the thin edge in the wash.
                    if(rib>.52f)
                    {
                        // High shoulders recede inland, cut by one steep
                        // joint. Their loose end is exposed to the channel.
                        Return(StoneForm.Schist,-throwAlong*.79f,-setback-.23f,
                            lean*.74f,crown*.84f,width*.61f,turn-side*Pick(13,35),-14);
                        if(edge.Gully<.48f && strength>.44f)
                            Return(StoneForm.Split,throwAlong,.095f,
                                lean*.53f,crown*.61f,width*.63f,turn+side*Pick(31,58),8);
                    }
                    else if(edge.Gully<.64f)
                    {
                        // A long low bed carries one much smaller broken
                        // step at the water, then exposes the shingle fan.
                        Return(StoneForm.Schist,throwAlong*.37f,.24f+.09f*apron,
                            lean*.77f,crown*.66f,width*.68f,turn+side*Pick(4,16),-6);
                    }
                    // One scar with a tapering scatter. Keep a broken wet
                    // fringe even where the rest of the beach is submerged.
                    var toe=p+span*(slide*(.32f+.067f*folding)+axis*(.24f*side));
                    if(Floor(toe)<Water-.19f)toe=Vector3.Lerp(p,toe,.43f);
                    Talus(mineral,toe,axis,slide,span*Pick(.13f,.215f),rib>.52f ? 3 : wall ? 5 : 4);
                }

                // The outcrop is a skin over a surveyed shoulder. A
                // single centre contact on a convex edge leaves a black
                // floating tip. Fit both chords, including the fall line,
                // and retract a cleft where the ground rolls away.
                private bool Course(StoneForm shape,Vector3 q,Vector3 strike,Vector3 face,
                    float half,float rise,float width,out (Vector3 Axis,Vector3 Normal,Vector3 Size) bed,
                    Vector3? join=null)
                {
                    bed=default;
                    float level=Floor(q);
                    if(level<=Water || Mathf.Abs(level-q.y)*face.y>rise)return false;
                    q.y=level;
                    var fall=descent(q,Mathf.Clamp(.42f*width,.71f,2.1f));
                    var normal=(Vector3.up+fall).normalized;
                    if(Vector3.Dot(normal,face)<.71f)return false;
                    var axis=Vector3.ProjectOnPlane(strike,normal).normalized;
                    if(axis.sqrMagnitude<.5f)return false;
                    var across=Vector3.Cross(axis,normal);

                    const float bearing=.74f;
                    float Chord(ref Vector3 direction,float length)
                    {
                        float reach=bearing*length;
                        float low=Floor(q-direction*reach),high=Floor(q+direction*reach);
                        if(!float.IsFinite(low) || !float.IsFinite(high))return float.PositiveInfinity;
                        direction.y=Mathf.Clamp((high-low)/(2*reach),direction.y-.31f,direction.y+.31f);
                        float lift=direction.y*reach;
                        return Mathf.Max(level-low-lift,level-high+lift)*normal.y;
                    }

                    float end=Chord(ref axis,half),toe=Chord(ref across,width);
                    if(Mathf.Max(end,toe)>1.82f*rise)return false;
                    // The two corrected secants need not be orthogonal.
                    // Reconstruct a positive frame before applying scale.
                    var plane=Vector3.Cross(across,axis).normalized;
                    if(Vector3.Dot(plane,normal)<.88f)return false;
                    axis.Normalize();
                    half*=1-.50f*Smooth(.12f,.72f,end/rise);
                    width*=1-.50f*Smooth(.12f,.72f,toe/rise);
                    // Slate and the resistant lips of sandstone survive
                    // as long knives of rock. Do not round every exposed
                    // mass to the proportions of a broken granite block.
                    float aspect=shape==StoneForm.Schist ? 2.94f : shape==StoneForm.Ledge ? 2.61f : 2.32f;
                    void Proportion()
                    {
                        half=Mathf.Min(half,aspect*width);
                        width=Mathf.Min(width,.89f*half);
                        rise=Mathf.Min(rise,.56f*width);
                    }
                    Proportion();

                    // A tilted secant has a different horizontal reach.
                    // Recheck only the suspect ends from the buried pose.
                    var centre=q-plane*(ValleyStrata.CoreRadius*rise);
                    float Trim(Vector3 direction,float radius)
                    {
                        var edge=direction*(bearing*radius);
                        var a=centre-edge;
                        var b=centre+edge;
                        float gap=Mathf.Max(a.y-Floor(a),b.y-Floor(b))*plane.y;
                        if(gap>.83f*rise)return 0;
                        return radius*(1-.41f*Smooth(.05f,.37f,gap/rise));
                    }
                    if(end>.08f*rise)half=Trim(axis,half);
                    if(toe>.08f*rise)width=Trim(Vector3.Cross(axis,plane),width);
                    if(half<=0 || width<=0)return false;
                    Proportion();

                    // Both centre chords can be seated while a diagonal
                    // corner overhangs the dark side of a convex knuckle.
                    // Trace the two lower corners from the final bed. Pull a
                    // chipped toe in, drop a whole unsupported shelf.
                    var heel=Vector3.Cross(axis,plane);
                    if(heel.y>0)heel=-heel;
                    var lip=q-plane*(ValleyStrata.CoreRadius*rise)+heel*(.52f*width);
                    var shoulder=axis*(.54f*half);
                    var left=lip-shoulder;
                    var right=lip+shoulder;
                    float overhang=Mathf.Max(left.y-Floor(left),right.y-Floor(right))*plane.y;
                    if(overhang>.78f*rise)return false;
                    float retreat=Smooth(.06f,.52f,overhang/rise);
                    half*=1-.19f*retreat;
                    width*=1-.29f*retreat;
                    Proportion();
                    // The exposed end of a slab can look seated along the
                    // fall line yet cross a narrow saddle. On a steep wall
                    // the gap measured straight down also becomes a poor
                    // estimate of contact. Probe INTO the rock at each
                    // shoulder, including the uphill side of the strike.
                    float cliff=1-Smooth(.36f,.80f,plane.y);
                    if(cliff>0 || end>.08f*rise || toe>.08f*rise)
                    {
                        // A convex turn loses its tips. Leave more span
                        // along supported planar faces than across saddles.
                        half*=1-cliff*(.09f+.15f*retreat);
                        width=Mathf.Min(width,half*(.85f-.19f*cliff));
                        rise=Mathf.Min(rise,width*(.56f+.09f*cliff));
                        var step=Vector3.Cross(axis,plane);
                        bool Seated(Vector3 edge,float depth)
                        {
                            var point=q+edge-plane*(depth*rise);
                            return point.y<=Floor(point)+.03f;
                        }
                        bool BuriedTip(bool crown)
                        {
                            var tip=ValleyStrata.Tip(shape,crown,frame);
                            return Seated(axis*(tip.x*half)+step*(tip.z*width),ValleyStrata.CoreRadius-tip.y);
                        }
                        for(int pass=0;pass<2;pass++)
                        {
                            var ends=axis*(.79f*half);
                            var sides=step*(.66f*width);
                            var ledge=axis*(.58f*half);
                            var side=step*(.51f*width);
                            bool tips=Seated(ends,.33f) && Seated(-ends,.33f) &&
                                (shape==StoneForm.Erratic || BuriedTip(false) && BuriedTip(true));
                            bool flanks=Seated(sides,.36f) && Seated(-sides,.36f);
                            bool supported=Seated(ledge+side,.42f) && Seated(ledge-side,.42f) &&
                                Seated(side-ledge,.42f) && Seated(-ledge-side,.42f);
                            if(tips && flanks && supported)break;
                            if(pass>0)return false;
                            half*=tips && supported ? .87f : .61f;
                            width*=flanks && supported ? .87f : .62f;
                            half=Mathf.Min(half,.79f*aspect*width);
                            width=Mathf.Min(width,.83f*half);
                            rise=Mathf.Min(rise,.68f*width);
                        }
                    }
                    // A neighbour fitted independently can shrink away
                    // from its parent. Test the meeting point in the final
                    // local bed, after trimming and tilting the footprint.
                    // A tip too thin to reach this seam stays below soil.
                    if(join.HasValue)
                    {
                        var d=join.Value-q;
                        float u=Vector3.Dot(d,axis)/half;
                        float v=Vector3.Dot(d,Vector3.Cross(axis,plane))/width;
                        if(u*u+v*v>.46f || Mathf.Abs(Vector3.Dot(d,plane))>.31f*rise)return false;
                    }
                    bed=(axis,plane,new Vector3(half,rise,width));
                    Place(shape,q,axis,plane,bed.Size,ValleyStrata.CoreRadius,false);
                    return true;
                }

                // The same folded contact selects an exposure and fixes
                // the direction of its beds. Cut the mineral plane with
                // the measured surface so a seam turns with the hillside,
                // even where a nearly level meadow interrupts the scarp.
                private readonly struct Bedding
                {
                    private readonly float along,across;
                    internal readonly float Exposure;

                    internal Bedding(float east,float north,float height)
                    {
                        float hinge=.059f*east+.038f*north;
                        float bend=.024f*east-.038f*north;
                        float phase=.115f*north-.047f*east-.11f*height+
                            .81f*Mathf.Sin(hinge)+.65f*Mathf.Sin(bend);
                        Exposure=1-Smooth(.10f,.93f,Mathf.Abs(Mathf.Sin(phase)));
                        float a=.81f*Mathf.Cos(hinge),b=.65f*Mathf.Cos(bend);
                        along=-.047f+.059f*a+.024f*b;
                        across=.115f+.038f*a-.038f*b;
                    }

                    internal Vector3 Strike(RidgeMap.Bedrock rock,Vector3 normal,Vector3 regional)
                    {
                        var face=new Vector3(rock.East*along+rock.North*across,-.11f,
                            rock.North*along-rock.East*across);
                        var joint=Vector3.Cross(face,normal);
                        if(Vector3.Dot(joint,regional)<0)joint=-joint;
                        float blend=Smooth(.018f,.086f,joint.magnitude)*(.4f+.57f*Exposure);
                        return Vector3.Lerp(regional,joint.normalized,blend).normalized;
                    }
                }

                // The hard laminae show up in more than one outcrop. Let
                // their long axes rake up the face together, including
                // through the narrower band surveyed from the coast. A
                // sandstone cap stays level, a cross joint breaks the tor.
                private static Vector3 Rake(StoneForm kind,Vector3 strike,Vector3 normal,float fold,float fault)
                {
                    float cliff=1-Smooth(.53f,.91f,normal.y);
                    float angle=kind==StoneForm.Schist ? 31+14*fold+6*fault :
                        kind==StoneForm.Split ? -18+19*fault : 9*fold-5*fault;
                    var axis=Quaternion.AngleAxis(angle*cliff,normal)*strike;
                    if(Vector3.Cross(axis,normal).y>0)axis=-axis;
                    return axis;
                }

                // The forest lattice and the receiving bed share the same
                // survey. Its damp edge is a good place to disclose a
                // fracture without filling a meadow with stray boulders.
                private float Shelter(Vector3 p)
                {
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                    int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                    float canopy=map.WoodlandDensity(x,y)*.001f;
                    float open=map.MeadowLight(x,y)*.001f;
                    float wet=Hollow(map.Dress(p.x<0 ? 0 : 1),p.x,p.z);
                    float wash=1-Smooth(.48f,3.7f,p.y-Water);
                    return Smooth(.18f,.84f,.59f*canopy+.34f*wet+.23f*wash+.19f*(1-open));
                }

                // A short rooted bank grows around one end of the actual
                // surviving ledge. Split its three sockets between a broad
                // mature fan and smaller runners. Leave the exposed side open.
                private void SeamRoots(int sockets)
                {
                    if(!hasBed || sockets<=0)return;
                    // A shoulder may already have traded the gravel tail
                    // for this bank. Never plant a second fan on that bed.
                    hasBed=false;
                    float shelter=Shelter(bedOrigin);
                    float soak=1-Smooth(.12f,2.34f,bedOrigin.y-Water);
                    float vitality=Mathf.Clamp01(.79f*shelter+.47f*soak);
                    if(vitality<.22f)return;
                    float side=(frame&1)==0 ? 1 : -1;
                    float start=Pick(-.41f,.29f);
                    for(int i=0;i<sockets;i++)
                    {
                        float run=start+side*(i==1 ? .49f : i==2 ? -.38f : 0);
                        var root=bedOrigin+bedStrike*(run*bedSize.x)+bedRun*(bedSize.z*Pick(.77f,1.18f));
                        root.y=Floor(root);
                        if(root.y<=Water+.064f)continue;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*root.x);
                        int y=map.MainY-Mathf.RoundToInt(1000*root.z);
                        if(map.RiverWet(x,y))continue;
                        float mature=i==0 ? 1 : Pick(.56f,.91f);
                        float radius=mature*(.54f+.30f*vitality);
                        int probe=Mathf.RoundToInt(610*radius);
                        var up=StandUp(map,x,y,probe);
                        if(up.y<.76f || !RootShelf(map,x,y,probe,up))continue;
                        bool rush=root.y-Water<.28f+.19f*soak || vitality<.48f && i==1;
                        string key=rush ? "StrandSedge" : "NurseryGreen";
                        var plant=PlantEnvelope(key,map.Scale);
                        up=Vector3.Lerp(Vector3.up,up,rush ? .25f : .67f).normalized;
                        float height=mature*(.32f+.29f*vitality);
                        float width=radius/plant.Radius;
                        var size=new Vector3(width,height/plant.Rise,width*Pick(.65f,.97f))*FringeFit(radius,height,up);
                        if(!rush)size=RidgeGrove.FernCrown(map,root,plant.Shape,size,vitality);
                        var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,Pick(0,360),0);
                        foliage.AddStand(key,Matrix4x4.TRS(root-Up(.001f*RiparianSink),turn,size));
                    }
                }

                // A broad mantle carries the split. The buried shoulders
                // share a low saddle on the uphill side and a torn edge in
                // the wash. Let the entire shoulder swell at a resistant
                // crossing instead of raising thin blades off the surface.
                // Keep the existing ceilings of four fitted parts and a fan
                // of at most six fragments. A fern replaces a chip.
                private void JointGroup(Vector3 p,Vector3 fall,Vector3 strike,Vector3 face,StoneForm rock,
                    float span,float strength,float fold,float fault,bool wall)
                {
                    Seed(p,193);
                    BeginExposure(p);
                    float shelter=Shelter(p);
                    float grade=Smooth(.09f,1.13f,fall.magnitude);
                    bool split=rock==StoneForm.Split,slate=rock==StoneForm.Schist;
                    float crossing=Smooth(-.43f,.77f,fold*fault+.43f*strength-.18f*shelter);
                    float wallRock=Smooth(.68f,1.52f,fall.magnitude);
                    // A resistant nose breaks across the grain. The rest
                    // of the same bed peels off down the dip. Use one
                    // fracture for the parent, both returns and the talus.
                    float fracture=Pick(0,1);
                    float nose=Smooth(.26f,.81f,.46f*crossing+.46f*fracture+(split ? .18f : 0));
                    float half=span*(.58f+.16f*shelter+.18f*crossing+.055f*grade);
                    float breadth=(split ? .64f : slate ? .49f : .57f)+.083f*crossing+.05f*fold;
                    breadth=Mathf.Lerp(breadth,split ? .63f : slate ? .47f : .60f,wallRock);
                    float height=.16f+.14f*grade+.042f*crossing+.071f*wallRock;
                    float thickness=Mathf.Min(height*half,.49f+grade*span*.36f);
                    float lean=8*fold-(split ? 12 : 4)*fault;
                    strike=Quaternion.AngleAxis(lean,face)*Rake(rock,strike,face,fold,fault);
                    // A horizontal intersection is a useful shelf on a bank.
                    // On a tall cut the joint runs *up* the wall, exposing
                    // a long broken cheek with a short cross-cut at its foot.
                    // Resolve it in the slope frame so extending the stone
                    // along its bed never projects a shelf across open air.
                    if(wallRock>0)
                    {
                        var contour=Vector3.Cross(Vector3.up,face).normalized;
                        var climb=Vector3.Cross(face,contour);
                        var edge=new Breakline(map,p,contour,fall.magnitude);
                        float pitch=Mathf.Lerp(9,64,edge.Ribs);
                        float rake=pitch+(slate ? 8 : -4)+9*fold-8*fault-22*nose;
                        // Leave a break around the wet chute. The backing
                        // mass supports the measured beds rather than
                        // completely obscuring their exposed shoulders.
                        half*=1-wallRock*(.12f+.27f*edge.Gully);
                        thickness*=1-wallRock*(.26f+.32f*edge.Gully);
                        breadth*=1+wallRock*(.18f*nose-.24f*edge.Ribs);
                        float angle=Mathf.Deg2Rad*rake*edge.Side;
                        var ribAxis=contour*Mathf.Cos(angle)+climb*Mathf.Sin(angle);
                        if(Vector3.Dot(strike,ribAxis)<0)strike=-strike;
                        strike=Vector3.Lerp(strike,ribAxis,wallRock).normalized;
                    }
                    if(!Course(rock,p,strike,face,half,thickness,half*breadth,out var main))
                    {
                        // A hard turn can lose the original long slab. Seat
                        // one short exposed corner with the same full tests.
                        if(!wall || strength<.32f ||
                            !Course(rock,p,strike,face,half*.59f,thickness*.65f,half*breadth*.61f,out main))return;
                    }
                    var axis=main.Axis;
                    var down=Vector3.Cross(axis,main.Normal);
                    if(Vector3.Dot(down,fall)<0){down=-down;axis=-axis;}
                    float sign=fault+.31f*fold>0 ? 1 : -1;
                    var rib=axis*(main.Size.x*sign);
                    var run=down*main.Size.z;
                    void Leaf(StoneForm kind,float along,float across,float roll,float length,float wide,float high)
                    {
                        var delta=rib*along+run*across;
                        var q=p+delta;
                        float h=Floor(q);
                        if(h<=Water+.08f || Mathf.Abs(q.y-h)*main.Normal.y>main.Size.y*high)return;
                        q.y=h;
                        var course=Quaternion.AngleAxis(roll*sign,main.Normal)*axis;
                        Course(kind,q,course,main.Normal,length*main.Size.x,high*main.Size.y,wide*main.Size.z,
                            out _,p+delta*.58f);
                    }
                    // Vary the shape of the entire joint. An intact sill
                    // steps back under the turf. A broken buttress turns
                    // out of it, with a shorter cheek across the torn end.
                    float cut=Mathf.Lerp(slate ? -11 : 7,48,nose)+8*fault;
                    Leaf(split ? StoneForm.Ledge : StoneForm.Split,
                        .24f+.31f*fracture+.12f*fold,-.69f+.27f*nose+.09f*fault,cut,
                        .93f-.19f*nose,.76f+.15f*nose,.77f+.25f*nose);
                    if(split || strength+.37f*crossing>.39f)
                        Leaf(nose>.57f ? StoneForm.Split : slate ? StoneForm.Ledge : StoneForm.Schist,
                            -.51f+.34f*nose-.12f*fault,.41f+.31f*nose+.12f*fold,
                            -9-31*nose+7*fold,.84f-.27f*nose,.68f+.21f*nose,.64f+.22f*nose);
                    if(strength>.53f && crossing>.26f)
                        Leaf(StoneForm.Schist,-.37f+.22f*fold,-.57f+.12f*nose,cut-21,.56f,.65f,.63f);
                    // The low point of a tilted bed can be at the end of
                    // the strike, metres from the middle of its long side.
                    var rim=new Vector2(-rib.y,-run.y).normalized;
                    var toe=p+(rim.sqrMagnitude>.5f ? .79f*(rib*rim.x+run*rim.y) : run*.79f);
                    var flow=fall.sqrMagnitude>.0016f ? fall.normalized : new Vector3(down.x,0,down.z).normalized;
                    toe=Runout(toe,ref flow,span*.42f);
                    if(toe.y<Water-.68f)return;
                    var tangent=Vector3.Cross(Vector3.up,flow);
                    if(tangent.sqrMagnitude<.5f)return;
                    int pieces=wall ? fall.sqrMagnitude>.57f && p.y>Water+.59f*span ? 6 : 3 : strength>.51f ? 4 : 2;
                    int roots=shelter>.58f && (frame&3)==0 ? 2 : 0;
                    var mineral=slate ? Mineral.Slate : split ? Mineral.Granite : Mineral.Sandstone;
                    float fan=Mathf.Min(.27f*span,main.Size.z*(.47f+.09f*crossing));
                    Talus(mineral,toe,tangent,flow,fan,pieces-roots);
                    SeamRoots(roots);
                }

                // Follow the local fall to the first bench. A long stride
                // can overshoot a narrow toe and strand the whole fan in
                // the meadow. Refine only the step that crossed the break.
                private Vector3 Runout(Vector3 toe,ref Vector3 flow,float stride)
                {
                    toe.y=Floor(toe);
                    if(toe.y<=Water+.17f)return toe;
                    var slope=descent(toe,1.34f);
                    for(int i=0;i<3 && slope.sqrMagnitude>.24f;i++)
                    {
                        flow=slope.normalized;
                        var next=toe+flow*Mathf.Min(stride,(toe.y-Water)/slope.magnitude);
                        next.y=Floor(next);
                        if(!float.IsFinite(next.y) || next.y>=toe.y)break;
                        slope=descent(next,1.34f);
                        if(next.y<=Water+.17f || slope.sqrMagnitude<=.24f)
                        {
                            for(int j=0;j<3;j++)
                            {
                                var mid=(toe+next)*.5f;
                                mid.y=Floor(mid);
                                if(mid.y<=Water+.17f || descent(mid,1.34f).sqrMagnitude<=.24f)next=mid;
                                else toe=mid;
                            }
                            return next.y<=Water+.17f ? toe : next;
                        }
                        toe=next;
                    }
                    return toe;
                }

                // One patch of exposed bedrock shares a fault direction,
                // pitch and sequence of mineral layers. Use the downhill
                // tangent in metres on the slope so a ten-metre sheet never
                // turns into ten metres horizontally across a vertical cut.
                private void Formation(Vector3 p,Vector3 fall,float span,float strength,bool wall)
                {
                    BeginExposure(p);
                    float belt=Lithology(map,p);
                    var mineral=belt<.33f ? Mineral.Sandstone : belt<.68f ? Mineral.Granite : Mineral.Slate;
                    var groundNormal=(Vector3.up+fall).normalized;
                    var strike=Vector3.ProjectOnPlane(Bearing(p,fall),groundNormal).normalized;
                    if(strike.sqrMagnitude<.5f)return;
                    if(Vector3.Dot(Vector3.Cross(strike,groundNormal),fall)<0)strike=-strike;

                    // Fold the same strike across adjoining cuts. A harder rib
                    // breaks obliquely along this plane. Sandstone terraces
                    // occupy its shallower, recessed part.
                    var rock=map.Geology;
                    float along=p.x*rock.East+p.z*rock.North+rock.Along;
                    float across=p.x*rock.North-p.z*rock.East+rock.Across;
                    float fold=Mathf.Sin(.024f*along+.62f*Mathf.Sin(.046f*across));
                    p.y=Floor(p);
                    if(!float.IsFinite(p.y))return;
                    if(p.y-Water<.59f*span && fall.sqrMagnitude<.23f)
                    {
                        CutBank(p,fall,strike,span,strength,mineral,fold,wall);
                        return;
                    }
                    var bedding=new Bedding(along,across,p.y);
                    if(!wall && fall.sqrMagnitude<.12f && bedding.Exposure<.31f)
                    {
                        float drift=.54f*Mathf.Cos(.036f*across+1.31f*Mathf.Sin(.018f*along))
                            +.46f*Mathf.Sin(.015f*along-.012f*across);
                        if(drift>.38f && p.y>Water+.31f)
                        {
                            Moraine(p,fall,new Vector3(rock.East,0,rock.North),span,
                                Mathf.Max(strength,.18f+.71f*Smooth(.24f,.88f,drift)));
                            return;
                        }
                    }
                    strike=bedding.Strike(rock,groundNormal,strike);
                    float tear=Mathf.Sin(.031f*along-.017f*across+.8f*Mathf.Cos(.007f*across));
                    var shape=mineral==Mineral.Sandstone ? StoneForm.Ledge :
                        mineral==Mineral.Slate ? StoneForm.Schist : StoneForm.Split;
                    JointGroup(p,fall,strike,groundNormal,shape,span,strength,fold,tear,wall);
                }

                internal void Shoulder(Vector3 p,float strength)
                {
                    Seed(p,139);
                    var fall=descent(p,3.8f);
                    float cliff=Smooth(.24f,1.08f,fall.magnitude);
                    float length=Pick(2.84f,5.41f)*(.68f+.54f*strength+.74f*cliff);
                    Formation(p,fall,length,strength,fall.sqrMagnitude>.14f);
                    SeamRoots(3);
                }

                // Short broken toes at angular, low, natural shore turns.
                // The opposite chord is the first reflected about the shared
                // bisector. Sample each arm at its own dry heel, so the
                // deposits never bridge open water across a concave cove.
                internal void ShoreTurn(Vector3 p,Vector3 axis,Vector3 tangent,float radius,float bend)
                {
                    Seed(p,181);
                    BeginExposure(p);
                    float r=Mathf.Min(.48f*radius,Pick(.69f,1.46f)*Smooth(.24f,.78f,bend));
                    if(r<.32f)return;
                    var heel=p-axis*(.19f*r);
                    if(Floor(heel)<=Water || Floor(heel)>Water+.68f)return;
                    var cross=Vector3.Cross(Vector3.up,axis);
                    float belt=Lithology(map,heel);
                    var shape=belt<.33f ? StoneForm.Ledge : belt<.68f ? StoneForm.Split : StoneForm.Schist;
                    Fragment(heel,Twist(cross,34),r,r*Pick(.45f,.69f),r*Pick(.52f,.76f),Pick(-12,12),.55f,shape);
                    for(int i=0;i<3;i++)
                    {
                        var arm=i==1 ? 2*Vector3.Dot(tangent,axis)*axis-tangent : tangent;
                        var inward=Vector3.ProjectOnPlane(-axis,arm).normalized;
                        float distance=i==2 ? Pick(1.63f,1.91f) : Pick(.67f,1.14f);
                        float size=r*(i==2 ? Pick(.14f,.28f) : Pick(.37f,.68f));
                        var q=p+arm*(r*distance)+inward*(size*Pick(.07f,.33f));
                        if(Floor(q)<=Water || Floor(q)>Water+.84f)continue;
                        Fragment(q,Twist(arm,43),size,size*Pick(.38f,.68f),size*Pick(.54f,.94f),Pick(-9,17),.55f);
                    }
                }

                // Inclined sections of Poly Haven rock_face_01 and rock_face_02
                // (Dario Barresi, 02 processing by Rico Cilliers, CC0). Each cell
                // averages the outermost 5 x 5 rays in object space across UV cuts.
                // Packed low to high: linear RGB with cavity, roughness, signed
                // normal XY biased by 128, projected relief in mm biased by 32768.
                // Remove scan dip once. The actual grade supplies it on each bank.
                private readonly struct BedScan
                {
                    private const int Side=24;
                    internal readonly float Width,Height;
                    private readonly ulong[] data;

                    internal BedScan(float width,float height,ulong[] cells)
                    {
                        if(cells.Length!=Side*Side || width<=0 || height<=0)
                            throw new InvalidOperationException("Incomplete rock section.");
                        Width=width;Height=height;data=cells;
                    }

                    // Select a real sample rather than averaging opposite sides
                    // of a break. The fitted mesh interpolates neighbouring rays.
                    internal ulong Read(float x,float y)
                    {
                        int i=Mathf.Clamp(Mathf.FloorToInt(x*(Side/Width)),0,Side-1);
                        int j=Mathf.Clamp(Mathf.FloorToInt(y*(Side/Height)),0,Side-1);
                        return data[i+Side*j];
                    }
                }

                // The apron-clipped strand uses the same Rock Face 01/02
                // rays as the inland wall. Crop the real span in metres so
                // a fragment cannot repeat the entire face in miniature.
                internal static ulong TidalSample(bool broad,float u,float v,float span,float depth,float slip,float wear)
                {
                    var scan=broad ? Face01 : Face02;
                    float w=Mathf.Min(scan.Width,span),h=Mathf.Min(scan.Height,depth);
                    return scan.Read((scan.Width-w)*slip+u*w,(scan.Height-h)*wear+v*h);
                }

                // A bank can drop sharply along an outer chord even when
                // both corners are buried. Seat the return at every crossed
                // survey axis and NW-SE triangle diagonal before submission.
                // The two charts use opposite half-pitch origins. Both lie
                // on this half-pitch lattice in world metres.
                internal static void SeatReturn(RidgeMap map,ref Vector3 a,ref Vector3 b)
                {
                    if(a.y<=Water && b.y<=Water)return;
                    const float pitch=RidgeMap.ReliefPitch*.0005f;
                    var ray=b-a;
                    // A clipped cove cuts through triangles between grid
                    // lines. If the tidal chart cannot certify the whole
                    // chord dry, close that return below the water instead.
                    int xMid=Mathf.RoundToInt((a.x+b.x)*500);
                    int yMid=map.MainY-Mathf.RoundToInt((a.z+b.z)*500);
                    int dx=1+Mathf.CeilToInt(Mathf.Abs(ray.x)*500);
                    int dy=1+Mathf.CeilToInt(Mathf.Abs(ray.z)*500);
                    if((yMid-dy<=map.ShelfTop || Mathf.Abs(xMid)+dx>=map.LandMargin) &&
                        !map.Coast.Dry(RidgeLayout.OriginX+xMid,yMid,dx,dy))
                    {
                        a.y=Mathf.Min(a.y,Water-.14f);
                        b.y=Mathf.Min(b.y,Water-.14f);
                        return;
                    }
                    float drop=0;
                    for(int axis=0;axis<3;axis++)
                    {
                        float x=axis==0 ? a.x : axis==1 ? a.z : a.x+a.z;
                        float y=axis==0 ? b.x : axis==1 ? b.z : b.x+b.z;
                        float high=Mathf.Max(x,y);
                        float at=pitch*(1+Mathf.FloorToInt(Mathf.Min(x,y)/pitch));
                        for(;at<high;at+=pitch)
                        {
                            var q=a+ray*((at-x)/(y-x));
                            float support=SurveyGrade(map,q);
                            // At a chart seam the two interpolation grids
                            // can land on different half pitches. A sample
                            // on the line belongs to just one side. Test the
                            // next survey millimetre on the other side too.
                            if(axis==1 && Mathf.RoundToInt(at*1000)==map.MainY-map.ShelfTop)
                                support=Mathf.Min(support,SurveyGrade(map,q+Vector3.forward*.001f));
                            if(axis==0 && Mathf.RoundToInt(Mathf.Abs(at)*1000)==map.LandMargin)
                                support=Mathf.Min(support,SurveyGrade(map,q+Vector3.right*(at<0 ? -.001f : .001f)));
                            float gap=q.y-Mathf.Max(support,Water);
                            drop=Mathf.Max(drop,gap+.056f);
                        }
                    }
                    a.y-=drop;
                    b.y-=drop;
                }

                // Two broken courses with an irregular, overlapping return. A
                // scan never repeats along the run. Each uses a fresh window
                // in metres, with a narrow end buried in the adjacent ground.
                private void Bank(Vector3 lip,Vector3 down,float half,float run,float relief,bool tidal)
                {
                    var along=Vector3.Cross(Vector3.up,down);
                    var grain=map.Geology;
                    float s=lip.x*grain.East+lip.z*grain.North+grain.Along;
                    float t=lip.x*grain.North-lip.z*grain.East+grain.Across;
                    float fold=ShoreFold(s,t);
                    float mineral=Lithology(map,lip);
                    float dip=Vector3.Dot(along,new Vector3(grain.East,0,grain.North));
                    float side=dip+.35f*fold<0 ? -1 : 1;
                    uint seam=JointKey(Mathf.RoundToInt(lip.x*1000),Mathf.RoundToInt(lip.z*1000));
                    float wear=(seam&255)/255f;
                    float chip=((seam>>8)&255)/255f;
                    float joint=((seam>>16)&255)/255f;
                    var exposure=new Breakline(map,lip,along,descent(lip-down*(run*.5f),1.8f).magnitude);
                    float ribs=exposure.Ribs;
                    relief*=1-.48f*exposure.Gully;
                    var stone=LinearTint(Granite(mineral<.33f ? 2 : wear<.41f ? 5 : 3));
                    float wash=tidal ? .83f*TalusReach*.001f : Mathf.Min(.68f,.15f*run);
                    var sideAxis=along*half;
                    var toe=lip+down*wash;
                    var heel=lip-down*run;
                    if(!float.IsFinite(Floor(toe+sideAxis)) || !float.IsFinite(Floor(toe-sideAxis)) ||
                        !float.IsFinite(Floor(heel+sideAxis)) || !float.IsFinite(Floor(heel-sideAxis)))return;

                    // A second exposed bed only fits where there is enough dry
                    // grade to back it. Hold both until every support is valid.
                    bool stacked=run>4.4f && half>1.43f && relief>.76f;
                    const int rows=7,maxWidth=10,course=rows*maxWidth;
                    int width=half>2.36f ? maxWidth : 8;
                    int count=stacked ? 2 : 1;
                    bool wideBase=half>2.72f || chip>.52f+.21f*fold;
                    float split=.34f+.17f*wear+.057f*fold;
                    // Keep a coherent seam of exposed stone on each side
                    // of the gully. Vary the width and pitch of the actual
                    // source window with the extent of the missing return.
                    float breach=.23f*exposure.Gully+.27f*ribs;
                    Span<Vector3> strip=stackalloc Vector3[course*2];
                    Span<ulong> rays=stackalloc ulong[course*2];
                    for(int band=0;band<count;band++)
                    {
                        bool top=band!=0;
                        var scan=wideBase!=top ? Face01 : Face02;
                        float start=top ? split-.056f : 0;
                        float end=top || !stacked ? 1 : split+.27f+.08f*joint;
                        float depth=run*(end-start);
                        float skew=side*(top ? -.36f : .33f)*(.29f+.67f*ribs);
                        float bias=side*(top ? .31f*(chip-.36f)+.52f*breach : -.11f*joint-.44f*breach);
                        float radius=Mathf.Min(half*((top ? .91f-.11f*joint : .99f)-breach),scan.Width*.5f);
                        float cropX=(scan.Width-2*radius)*(top ? wear : joint);
                        float rise=Floor(lip-down*(end*run))-Floor(lip-down*(start*run));
                        if(!float.IsFinite(rise))return;
                        float span=Mathf.Min(scan.Height,Mathf.Sqrt(depth*depth+rise*rise));
                        float cropY=(scan.Height-span)*(top ? joint : chip);
                        for(int j=0;j<rows;j++)
                        {
                            // Narrow cross beds at the wash. Move the joint on
                            // the back course off the exposed toe of the first.
                            float a=j switch
                            {
                                0=>0,1=>.044f+.056f*joint,2=>.21f+.068f*chip,
                                3=>.31f+.12f*wear,4=>.55f+.11f*chip,5=>.79f+.08f*wear,_=>1
                            };
                            float u=!top && j==0 ? -wash : start*run+a*depth;
                            float centre=half*(bias+skew*(a-.45f)+.067f*fold*Mathf.Sin(a*5));
                            float breadth=Mathf.Min(half-Mathf.Abs(centre),radius*(1-.31f*Mathf.Abs(a-joint)));
                            int row=band*course+j*width;
                            for(int i=0;i<width;i++)
                            {
                                float x=2f*i/(width-1)-1;
                                if(i!=0 && i<width-1)
                                    x+=.057f*Mathf.Sin(2.74f*i+.84f*j+2*wear+band);
                                float cross=x*breadth;
                                var q=lip+along*(centre+cross)-down*u;
                                float h=Floor(q);
                                if(!float.IsFinite(h))return;
                                ulong ray=scan.Read(cropX+radius+cross,cropY+a*span);
                                rays[row+i]=ray;
                                if(!top && j==0)
                                    q.y=tidal ? Water-RidgeCoast.Draft*.001f-.14f : Mathf.Min(h,Water)-.17f;
                                else if(j==0 || i==0 || i==width-1 || j==rows-1 || h<=Water)
                                    q.y=h-.19f-.23f*relief;
                                else
                                {
                                    // Shear along one bed and across the next.
                                    // Local source relief displaces the entire
                                    // cut, including the lip and inner break.
                                    float measured=((int)(ray>>48)-32768)*.001f;
                                    float rake=x*side;
                                    float fissure=a-.17f*rake-.22f-.28f*joint;
                                    float jointLine=rake-.31f*a-.58f*(wear-.5f);
                                    float shelf=.88f+.24f*(a-rake)-.48f*Smooth(-.023f,.076f,fissure);
                                    float rib=1.22f-.74f*Smooth(.012f,.20f,Mathf.Abs(jointLine))
                                        -.38f*Smooth(.36f,.52f,Mathf.Abs(jointLine+.22f));
                                    float scar=1-.43f*(1-Smooth(.013f,.118f,Mathf.Abs(fissure)));
                                    float height=relief*Mathf.Lerp(shelf,rib,ribs)*scar+measured;
                                    // Break through to the lower bed in the
                                    // wash. Keep the contact discontinuous
                                    // where a rib has weathered away.
                                    if(!top && j<=2)
                                        height*=.17f+.83f*Smooth(-.25f,.37f,measured+.28f*jointLine);
                                    float nose=j==1 ? (top ? .74f : .47f) : j==rows-2 ? .67f : 1;
                                    q.y=h+Mathf.Clamp(height,.076f*relief,1.51f*relief)*nose;
                                }
                                strip[row+i]=q;
                            }
                        }
                        int toeRow=band*course,heelRow=toeRow+(rows-1)*width;
                        for(int j=1;j<rows;j++)
                        {
                            int left=toeRow+j*width,right=left+width-1;
                            SeatReturn(map,ref strip[left-width],ref strip[left]);
                            SeatReturn(map,ref strip[right-width],ref strip[right]);
                        }
                        for(int i=1;i<width;i++)
                        {
                            if(top)SeatReturn(map,ref strip[toeRow+i-1],ref strip[toeRow+i]);
                            SeatReturn(map,ref strip[heelRow+i-1],ref strip[heelRow+i]);
                        }
                    }
                    for(int band=0;band<count;band++)
                    {
                        if(SubmitBed(strip.Slice(band*course),rays.Slice(band*course),width,rows,
                            stone,along,.66f,.97f,.97f))continue;
                        // A concealed gully can cut through a seemingly mild
                        // transect. Replace the entire unsupported sheet by
                        // one shorter, closed stone where the wall supports it.
                        var seat=lip-down*(run*(band==0 ? .46f : .81f));
                        BedBlock(seat,(band==0)==wideBase ? Face01 : Face02,
                            half*(.83f-.41f*ribs),run*(.21f+.13f*ribs),relief,
                            side*(.11f+.41f*ribs),wear,chip,mineral,default);
                    }
                    // Eroded cross-joints leave small angular pieces jammed
                    // against the lower shoulder. Use the dry grade for
                    // each chip and let a steep face shed the whole fan.
                    for(int i=0;i<4;i++)
                    {
                        uint k=JointKey((int)(seam>>16)+i,(int)(seam&65535));
                        float radius=half*(.21f-.037f*i);
                        float across=side*half*(.57f+.38f*(k&255)/255f);
                        var foot=lip+along*across-down*(run*(.06f+.25f*((k>>8)&255)/255f));
                        // Attached talus on a scarp is outside the walkable loose-bed layer.
                        landscape.Spall(plates,ground,foot,along,radius,(k>>24)/255f,float.PositiveInfinity,stone);
                    }
                }

                private static readonly BedScan Face01=new(7.10823f,6.76774f,new ulong[]
                {
                    0x836abc76da22322e,0x83d6939adf152326,0x83c7939adf152326,0x83289292df12212b,0x82e96d5ce00d1d29,0x82e97684dd112735,
                    0x81fdcf95e1101f26,0x81bbc77ee1111f23,0x8161c286e0111e22,0x80f9a290dd162a2d,0x803595aee0152832,0x7f84ae8de10d1b23,
                    0x7f5aa770e10f1b23,0x7fb3b96be012232d,0x7ffee079e114242c,0x80c7f17cdf111e2a,0x80e9e981dd132231,0x80dae98ddf132230,
                    0x80caec8bdf121f31,0x80bee889e5080e1a,0x80c6e880e7080d19,0x80abe17ae7080f1b,0x810aaa5edf12222e,0x811da946e0121d1d,
                    0x83bfbc76da22322e,0x83b0bc76da22322e,0x841c939adf152326,0x837d9292df12212b,0x82ecc870dc162936,0x82b5ce8edb1a2f3a,
                    0x8154bb8cdf121f28,0x81319c8bdd142329,0x80e39d91dd17272e,0x8086b67edd182c35,0x802bb784dc192d37,0x7fd9ae8de10d1b23,
                    0x7fb0a770e10f1b23,0x7fc6b372e30d1820,0x7ff3a563e20e1b24,0x8029a96ede142430,0x8041a380dd15232e,0x805e9a6add172530,
                    0x806f637cdf101a21,0x80646870da232e2e,0x808d7165d82a3a3b,0x80bc686eda203235,0x80ff8964de152224,0x8172a946e0121d1d,
                    0x8415bc76da22322e,0x8406bc76da22322e,0x83fec28edb26342f,0x8372c38eda223335,0x8209d28fda1b2d39,0x815acd8fda1c2f3e,
                    0x810cc079d91e323b,0x810bbb8dd91e3139,0x80d4b9a6db1a2f3e,0x8016c2a7d9233339,0x7fcfce98d630464f,0x7f7bd88dda1f333e,
                    0x7f5ed08cdf12222e,0x7f5fc163e0112231,0x7f90c568e20d1922,0x7fd3c56ce013222d,0x8008bd66e2101b21,0x8070ba5bd9253b43,
                    0x809cc76bd530464f,0x80bcc27dd33b4f55,0x80bfb582d62e434f,0x80cfb573d7293c41,0x80dfc666de172321,0x8106d763e1131f1e,
                    0x8368d372de1c2a2c,0x8359d372de1c2a2c,0x82f9d36cd72b3e41,0x82c0cc87d62a3c3e,0x8145c2aada1a2a38,0x809fc287d9213747,
                    0x80b7c679d9203641,0x80bbc88cd8213743,0x8058c5bdda1a2e3f,0x7f72c5b0db1e303a,0x7f3fd885d8263b46,0x7f1ecc87d7243b45,
                    0x7f31bb66da182a36,0x7f66b66edd172937,0x7f8ab768df12212e,0x7fd79f57de14242d,0x80258b63dc1c2c30,0x805d8965dc1c2a2d,
                    0x80898270d9283c44,0x80a2956ad7253b48,0x80b29276d828404a,0x80c1ac82d9233c4d,0x80abb47bde1a313f,0x80a9c36fe60c1617,
                    0x8036d68de6070d1c,0x8202ec81e30d1627,0x81ddde77db202e39,0x8178d295dc202e3a,0x8061cc99dd142539,0x8032c484dc16293c,
                    0x803cc66cdb1b3040,0x8059c26fd9213744,0x7ff0bdbddd182938,0x7ed8b8a0dd182528,0x7ebecd89df131f23,0x7eb0cd62e0111c21,
                    0x7ef7b85add13232e,0x7f48a44ae0101e27,0x7fc89849dc1f2d30,0x8036af62db1f3033,0x8071bf64d732423d,0x80a0bc6dd72f3f3c,
                    0x80cec066d8314240,0x80f2c96dd82a3d3e,0x810abc83da213234,0x80f59d8ddb1d2e33,0x80de9c82dd17272f,0x80c79390e8091012,
                    0x808cd68de6070d1c,0x805fe476e309132f,0x8056dc7ddf0d1a39,0x801ad785de0f1e46,0x7ff3ca8bd91a3052,0x7fc5c78fdb192b40,
                    0x7fb9d176d8263a45,0x7fb1c27bda22333c,0x7f6baa9cdc233134,0x7f549984da1e2e33,0x7f61ad87da1f3239,0x7f46a884db1c2f37,
                    0x7f569d6edb192d38,0x7fb1af5cdb203336,0x7fe3c66dd7334039,0x7ffcbf6ad9303d36,0x8019c067d8334138,0x8050ca6fd6354540,
                    0x8088c16bd53b4a46,0x809bc578d734423f,0x80a7c46ad8283b3f,0x80c4bf7adf152125,0x80b4cd75e40d171d,0x80c5c184e50c1314,
                    0x7f2fd67fe7080f1b,0x7f28d273e6060d1f,0x7f5ecb6fdb15294a,0x7f87d077da162d57,0x7f78ce88d8182f5b,0x7f3dbe95dc17293c,
                    0x7f3bb96eda213035,0x7f6abd85da2b3938,0x7f68c488d8243a47,0x7f61c67cda1c3341,0x7f4ccc95d91f343c,0x7f0fcd8edb1b2f39,
                    0x7f25cf64d924383d,0x7f64c86fda223638,0x7f86ca6dd92b3a36,0x7f98c470da2b362e,0x7fc5be68d8303a30,0x7ffdbe69d7354138,
                    0x802fc571d5384947,0x8039c380d8283d44,0x804abc6dd9273b43,0x8066c782df152227,0x8051bc76e0111e26,0x811bc184e50c1314,
                    0x7e71c398e6080f12,0x7e8fcb70e00f1d24,0x7ecbd168dd152733,0x7ef3d47dda1a2f44,0x7ed0d584db162946,0x7edbbe71db1a2d38,
                    0x7f15b472dc1c2c31,0x7f2ba67fdc1e2c2e,0x7f4c8c68dc162732,0x7f619c83db182b39,0x7ef4c7a4db1c2e38,0x7ea5ac82dd16252d,
                    0x7eeba269dd1b2c36,0x7f40896add18272d,0x7f31b18edc1f3238,0x7f2cc475d62e4345,0x7f53c367d62e4547,0x7f7bcf71d6304850,
                    0x7fa8d16dd7294049,0x7fbfd26fd820384b,0x7fefc169da1d3343,0x800ac475dc16293a,0x8015ce7cdd13263a,0x8006ce7cdd13263a,
                    0x7e16b195e8080d11,0x7e27a565e5091116,0x7e59a567e10d1823,0x7e7f9c73e20d1827,0x7eaf8f5de20f1b26,0x7f018054dd152533,
                    0x7f58825bdb1a2d39,0x7f8a8969da21353f,0x7f96ac81da203036,0x7f3aa198de18252e,0x7f135a6fe20e1921,0x7f4d406ae10f1a20,
                    0x7f8c7182e0142023,0x7f66b39edc213132,0x7ecdc991da1d303a,0x7edbbe78d62d444c,0x7eebcd76d6283f4e,0x7ef2cd7ad52a4356,
                    0x7f17cb6ed8223849,0x7f4ab766d7273f4e,0x7f8ebe67d9223945,0x7f90c47ed9203845,0x7f7fd28adb1e3543,0x7f70d28adb1e3543,
                    0x7e3ca883e5090f15,0x7e658c6ce30d1720,0x7e928f61de13212e,0x7ed18c61df101e2c,0x7f0e855dde152435,0x7f478a5ddd182734,
                    0x7f8dad55db223543,0x7f9bad7eda1f2e35,0x7fa98a66de192831,0x7fd86d6be0131f28,0x7ff77570e1132027,0x7ffa9295df15232d,
                    0x7fbfc2a3dc1b2c34,0x7f19c3b5dd1b282d,0x7e62c679dc1a272b,0x7e78c38eda1e3144,0x7e7bc57bd81e3247,0x7e81b877da1f3447,
                    0x7ea4c06ada1e3243,0x7efacb6adb1c2e3a,0x7f22ca76da1d2f3e,0x7f0cc791d8233944,0x7ef4c782d7263d4b,0x7ee6c782d7263d4b,
                    0x7e0ebb96e50b131a,0x7e5ac057e30e181f,0x7eacb05bda1a2c3f,0x7f03ac4ddc182a3c,0x7f6e8455df142134,0x7fb17453dd192939,
                    0x7fef8563de16222e,0x801d7b7dde14212c,0x802aad7cdc1c2a34,0x801ac496d9223744,0x8009cf88db1f2d32,0x7fd8c8b0dc1c2a30,
                    0x7f5ac4aadc1b2931,0x7f22af9ddd17232b,0x7ec08780dd19232c,0x7eda7674db192731,0x7ee26079df1a2834,0x7eed4978de16212c,
                    0x7f0b5f65dd15212c,0x7f284e79e30e161a,0x7f266379e50c131a,0x7f314577e50b1115,0x7f314a7be60a1116,0x7f224a7be60a1116,
                    0x7de69c74e60a1219,0x7e29934be30d1723,0x7ea18841e00f1b28,0x7f138767de132137,0x7f779a53de152335,0x7fdeb25fdb1d2c3d,
                    0x801ead5eda21303c,0x8049ac63dd1c2935,0x80579b86e0152029,0x7ff09babde192731,0x7fa3da9cdc1b282b,0x7f6ca2b2e016222b,
                    0x7f08b798dc1a2733,0x7ed4ca9add1b2a38,0x7e9ac081de142133,0x7eb7ce6bdd172432,0x7ef3d26ddb1a2936,0x7f0ace76dc1e2e3d,
                    0x7f22b66add1a2834,0x7f66ad5fe0111b25,0x7fa9946ae1101923,0x7fdb9c6cdf16222a,0x7f874a7be60a1116,0x7f784a7be60a1116,
                    0x7e4e6d8ee7080f18,0x7e917a56e20c1521,0x7ef99358e0101d31,0x7f4ab167dc162539,0x7f93be6fda1f3148,0x7fc6d471d726384d,
                    0x7ffbd263d8263744,0x803ed870d5314559,0x8065c480d8293b4b,0x8017afb4d9223345,0x7f98a296de14202d,0x7f8caf7adb1a2938,
                    0x7f6d619bdc162330,0x7f135596e20f1720,0x7ee7527ee0101a24,0x7ee65b6ee115202a,0x7f205a62e1131e28,0x7f615e61e1101924,
                    0x7f946465e20f1925,0x7fc67065e10f1823,0x7ffc8f73de131f2e,0x7ff0b19bde172431,0x7fe2b19bde172431,0x7fd3b19bde172431,
                    0x7e93b5a3e00c1622,0x7ea8c96edf12202f,0x7ec5d777dd162433,0x7eddd973d91d2f46,0x7f16d478d722344f,0x7f3ed579d7253751,
                    0x7f65c574d9213042,0x7facbf60dc1d2b38,0x7ff9be6add1a2834,0x8006a99adc1a2938,0x7f99aeaadc1b2937,0x7f77c393dc1a2a37,
                    0x7f92d172da1d2e3e,0x7fa9a977d91e2f41,0x7fa89f73da213243,0x7fb19271dc1c2c3a,0x7fc89482da1f3145,0x7fc6a67adb1a2b40,
                    0x7feaa466dc192837,0x8007b273de18242c,0x7ff2c296d91d3143,0x7fc0cc90d91d3042,0x7fb1cc90d91d3042,0x7fa2cc90d91d3042,
                    0x7e499e6fe20e1721,0x7e6e9a73e10e1926,0x7e69a37edf121d29,0x7e7fb590db152335,0x7e7bc277dd152334,0x7ec8c370db1b2939,
                    0x7f02d86cd9213041,0x7f35d268d8223245,0x7f84d86ad8233547,0x7fa1dd78d9243441,0x7f76babeda1d2a35,0x7f12c57fdb192735,
                    0x7f08c286dc192839,0x7f22bd6ddb192736,0x7f3ebd6eda1c2c3d,0x7f56c96edc1a2938,0x7f67bd77d9213448,0x7f78b276da1d2f42,
                    0x7f9aa95cdc182838,0x7fc2b870da182936,0x7fe5b570e0111d2a,0x7fcf9a94de16283b,0x7fc09a94de16283b,0x7fb19a94de16283b,
                    0x7ed49592e7070b10,0x7ee48370e7080e14,0x7f047e6de7090f16,0x7eefb0a3de121d2a,0x7e7aca9bde131e29,0x7e89bf69dd16212e,
                    0x7e8faf71e1111820,0x7eacc467df141f2b,0x7edfd56edb182433,0x7ee1ca88dd17232f,0x7eabc692db1a252f,0x7eb1a06ce0111b25,
                    0x7ec38471e0111b26,0x7efa8a67e0131e29,0x7f267965de15212d,0x7f676664e0131e28,0x7fa05c62e10f1923,0x7fcc626ce1111b26,
                    0x7fe37867e2101c27,0x800d6c5ee10d1a25,0x8013748be10f1d29,0x7ff77e81e30b161f,0x7fe87e81e30b161f,0x7fd97e81e30b161f,
                    0x7eedc67fed03060a,0x7f23bf77ea05080c,0x7fc0a888e6070e15,0x7edac5ade7070b10,0x7e40a985e7080c12,0x7e41b385e60a1016,
                    0x7e59c070e4090e15,0x7e6cba64e30b121b,0x7eb7c661e1101824,0x7ee0aa8de0111a24,0x7e9f7468e50a0f14,0x7ee0785de40c141c,
                    0x7f2c7d5de20d151e,0x7f797f62df14202c,0x7fc0785ae0111d2a,0x80066f55e20d1a28,0x803e856ce20e1820,0x80647f6ae1101e2c,
                    0x80709074e2101e2e,0x806fb477df122234,0x803ccc94db173048,0x804d7e81e30b161f,0x803e7e81e30b161f,0x802f7e81e30b161f,
                    0x826cac58de11212f,0x8296b25ce20e1a23,0x82cfb65be30d1920,0x8304b16ae30c1820,0x8143957ae8080f15,0x800c7595e8080e17,
                    0x7fb07b8be8060b10,0x7f3e8b69e905080c,0x7f539251e6090f15,0x7fc36964e6090f17,0x7fb8847ce7070e14,0x7f955569e3101c28,
                    0x7fc45b67e40a151f,0x8011736be6081017,0x80745f5ae7081017,0x80c45a75e809111b,0x80bd9174e30c1623,0x805cb492df152333,
                    0x803bbb78de13212e,0x802fb56fe30d1824,0x80457e90e30b1825,0x80367e90e30b1825,0x80277e90e30b1825,0x80857e81e30b161f,
                    0x82c1ac58de11212f,0x82ecb25ce20e1a23,0x829fcd63e20d1820,0x8279d471e30c171f,0x828cd975e10e1b26,0x826bb181e40c161e,
                    0x82349594e7081017,0x81ee896fe6091119,0x81f18a82e50d1820,0x8147a27aea050c0f,0x816ea47be9050c11,0x81759f81e708121b,
                    0x81737b92e9060c11,0x817f8b71ea050c10,0x81b5946aec04090e,0x81bf9c94e9071018,0x817baaabe50a1724,0x8095a5a4e708101a,
                    0x805eb279e20c1928,0x8003c393e30c1924,0x7ff8cf8be10b1827,0x7fe9cf8be10b1827,0x7fdacf8be10b1827,0x7fcbcf8be10b1827,
                    0x8317ac58de11212f,0x8303cd63e20d1820,0x82f4cd63e20d1820,0x81efb771e30c161e,0x81f9bc70e40d1820,0x8217ca77e30b1621,
                    0x8221ca83e609121a,0x821bc474e6091218,0x81f3c298ec040b10,0x815d9f90ee010809,0x8136c569ea020b0d,0x8160bc62ec020a0d,
                    0x8166b681ec030a0d,0x816eca62eb080f13,0x81c5c85ce30b171f,0x81d0ba92e7070e14,0x8175b3a8e40a151e,0x80c4a8b8e40c1722,
                    0x8030b4a8df0f1f33,0x7fc5a6a3e40a151f,0x7f98b99ae20b1721,0x7f89b99ae20b1721,0x7f7ab99ae20b1721,0x7f6bb99ae20b1721,
                    0x8367cd63e20d1820,0x81b9ce64e6111d24,0x81aace64e6111d24,0x819bce64e6111d24,0x8183d472e20b1823,0x8191cb7ae30b1621,
                    0x819acc84e508121a,0x819ccc89e8071117,0x815ecb90ed020a0b,0x815cba79e9060e12,0x8123a496eb050c0f,0x810ebc72ed03090c,
                    0x8112b27beb050b0e,0x8148b561e8070d12,0x8176c686e70a1218,0x8165cc8fe50a131b,0x8132c49fe40c171f,0x8094b6b8e30a161f,
                    0x8006bba7e30c1a25,0x7f9ccea3e7081019,0x7f5bd09be30b141f,0x7f4dd09be30b141f,0x7f3ed09be30b141f,0x7f2fd09be30b141f,
                    0x821dce64e6111d24,0x820ece64e6111d24,0x8200ce64e6111d24,0x81f1ce64e6111d24,0x80fbcf74e7091116,0x80ebda76eb050d12,
                    0x80fdda6ce50a151f,0x8107d37ee8070e14,0x80f9c88ce9060e12,0x8100c27ce8070f14,0x80d7c599e9060e12,0x80c5bd6ee7060d14,
                    0x80e9bd6ee7080f16,0x80f5d26de7081017,0x80face7de8060e15,0x8101d182e20c1926,0x80c1c6a8e10d1b27,0x8041c7a6eb050c0f,
                    0x7fb7b08feb060e13,0x7f3fa9a1e509141e,0x7fb1d09be30b141f,0x7fa2d09be30b141f,0x7f93d09be30b141f,0x7f84d09be30b141f,
                    0x8273ce64e6111d24,0x8264ce64e6111d24,0x8255ce64e6111d24,0x8160cf74e7091116,0x8151cf74e7091116,0x8049cd76e30c1927,
                    0x803ec16ced030b0f,0x8053b775e9050f13,0x8076cc72e8060d12,0x806fd091e8060d11,0x8048be75ea060c10,0x8058d082e70a1218,
                    0x8040d286e6081017,0x804cd173e708111a,0x8061d370e508131e,0x8071ca7ce20b1825,0x8038caa5e40a1620,0x7fb3b392ec030a0c,
                    0x7f9d917ae50c141a,0x7f7999a6e30d1820,0x7f6a99a6e30d1820,0x7f5b99a6e30d1820,0x7fe9d09be30b141f,0x7fdad09be30b141f,
                    0x82c8ce64e6111d24,0x82bace64e6111d24,0x81c4cf74e7091116,0x81b5cf74e7091116,0x80aecd76e30c1927,0x809fcd76e30c1927,
                    0x802cae65eb040a0f,0x7fecd078eb040c10,0x7fdbc470eb050a0e,0x8005bd7bea050b0f,0x8008c084ea060c12,0x7feeb68ee60b141e,
                    0x7fb7c888e6081119,0x7fabc975e509131d,0x7fd7d172e50b141e,0x7ff9cf84e30e1c2a,0x7fc0be82ea040c0f,0x7f9abb77ec040c0f,
                    0x7fbfb45de60c161b,0x7fce99a6e30d1820,0x7fbf99a6e30d1820,0x7fb099a6e30d1820,0x7fa299a6e30d1820,0x7f9399a6e30d1820,
                });
                private static readonly BedScan Face02=new(4.87041f,5.68153f,new ulong[]
                {
                    0x822b9944d8091d2a,0x82059944d8091d2a,0x81e09944d8091d2a,0x81ba9944d8091d2a,0x820da262da071c28,0x81e7a262da071c28,
                    0x81ee9d79d40f1f2a,0x81c89d79d40f1f2a,0x81b88f78d50c1f2b,0x81816893d20d202c,0x81427995d60d1c29,0x810d677dd210202f,
                    0x810d785fd60f1d28,0x81079274d40f1d29,0x80edb27ecf11222d,0x80b6b994d20f1e29,0x807fa274d2101f2a,0x8082956bd70a1d28,
                    0x804b7f85d70b1e28,0x800e8c8bd70b1e28,0x7fe7a56bd40d1f29,0x7ff38e5cd60b1f28,0x7ff4607ed9081d23,0x7fce607ed9081d23,
                    0x823f9944d8091d2a,0x82199944d8091d2a,0x81f39944d8091d2a,0x81cd9944d8091d2a,0x81a79944d8091d2a,0x81faa262da071c28,
                    0x81d4a262da071c28,0x81b49a88da091a26,0x81af9b59da0d1a25,0x81aa887dd70d1d29,0x816e7195d4101e2c,0x81437e6cd50e1d29,
                    0x81278169d211232f,0x81216671d014252f,0x81104f76d40f1d28,0x80e3338ed111232d,0x80986a70d70a1c26,0x80a16965d311222e,
                    0x8093646dd0142732,0x8072608fcb192d37,0x802a3d88d210212c,0x7ff55b80d70b1a25,0x7fd39072d50b1d25,0x7fd37d72d30d222c,
                    0x82529944d8091d2a,0x822c9944d8091d2a,0x82069944d8091d2a,0x81e09944d8091d2a,0x81ba9944d8091d2a,0x81949944d8091d2a,
                    0x81bc9e59da071a26,0x81b2999cd60a1d28,0x815d8b6fd50d1c26,0x816ea380d60f1e27,0x8141b07cd90e1d21,0x8101ae84d413272e,
                    0x80ff9f68d511242f,0x81309c5dce172d3c,0x814b935ec7213948,0x814f8e7bc12f4655,0x8092a873cc1b2e3b,0x8080a270d0162832,
                    0x806f8d76d512212c,0x806e9b70d2162730,0x8089936dcc1b2f36,0x804c939dd6112129,0x7ff5648ccc1e2e31,0x7f8d9f77d0152936,
                    0x8208ab4fcd1b2e36,0x81e2ab4fcd1b2e36,0x81bcab4fcd1b2e36,0x8196ab4fcd1b2e36,0x8170ab4fcd1b2e36,0x814aab4fcd1b2e36,
                    0x8185b148cf182c37,0x81b19c7cd80b1e2a,0x81919771ce192c3b,0x8193948ac91e3241,0x80f3a899cb1a2e3a,0x807ebd62ca1d333d,
                    0x807ecb53cf162c38,0x80abcc50ca1b3241,0x80dcc657c12c4653,0x80c7b96fc42b424c,0x805b7479ce1b2c30,0x80728182ce1e2d2f,
                    0x804d9c8ad0172832,0x801fb77dd1152731,0x8011c76ecc1a2f38,0x7febb987d01b2a2c,0x7f97bc73c72a383a,0x7f21a790cb1f3039,
                    0x8199a84ec823383f,0x8173a84ec823383f,0x814da84ec823383f,0x8127a84ec823383f,0x8101a84ec823383f,0x80dba84ec823383f,
                    0x8113b554ca1f333e,0x8110c473d1162735,0x811eb85ec4253b4b,0x8107b68fc8253742,0x8067b188c91d303c,0x7fe7b674cd1a2c36,
                    0x7fd9a06fd0172831,0x7fe9966bcd1c2e38,0x8008a562cc1e3036,0x802a9761ce1d2e32,0x80469e6dd31a282b,0x804b9f72ce212c2b,
                    0x8043aa83c923343a,0x8033a181cd1d2e38,0x7fecaa8acd1b2d35,0x7f23cdaccf182936,0x7e8adb68cc1c2b3d,0x7e58da82c2223f60,
                    0x8137b765ca20353c,0x8111b765ca20353c,0x80ebb765ca20353c,0x80c5b765ca20353c,0x809fb765ca20353c,0x8079b765ca20353c,
                    0x8086c672ce1d2e35,0x8082ba5bcb20313d,0x8091c975cb21323f,0x7ff9c48ace1b2a33,0x7f97b274cd1c2d36,0x7fa5985cd0192930,
                    0x7fcb995cce1d2e38,0x7ff8986acf1c2c33,0x800e856ad1182831,0x80378867d2192931,0x80607b60d219292e,0x80896359d31e2b31,
                    0x80856268d4142533,0x803e829dd40f2233,0x7fa5bfafca1b2e3f,0x7ded84c7dc0b1926,0x7d3fd691d90e1c31,0x7d19d691d90e1c31,
                    0x7e03685fd5111e30,0x8085ce79cf1a2a35,0x805fce79cf1a2a35,0x8039ce79cf1a2a35,0x8013ce79cf1a2a35,0x7fedce79cf1a2a35,
                    0x7fbfc571c7253845,0x7fbccf76ca223240,0x7f7fb17ecc1e2f3c,0x7f6b795dd2172531,0x7f91695ed0192833,0x7faf6e6ccc21333d,
                    0x7fcf7c60d3152229,0x80017f5ed117242c,0x803c8655d6141e25,0x808a8459d318232d,0x80a58d65d2192733,0x80bba250d1172532,
                    0x808ebf74c821354c,0x8078b75cc9233243,0x7fcba2b1cf18293b,0x7dfe76e4d5102334,0x7cdf76e2dc0b1a26,0x7cb976e2dc0b1a26,
                    0x7e16685fd5111e30,0x7df0685fd5111e30,0x7f78ae65cb1c2e3f,0x7f52ae65cb1c2e3f,0x7f2cae65cb1c2e3f,0x7f06ae65cb1c2e3f,
                    0x7f12b75ace1b2b39,0x7f2e9f57cd1c2c3b,0x7f5c874bc8233344,0x7f8d8056cf1b2834,0x7fbd7b51d01b2833,0x7fe3755ad11b2830,
                    0x80048d58d21b262d,0x801b9553d01d2a34,0x80209b73d01a2734,0x802cc254cd1c2938,0x8047c662c921313f,0x805cce60cd1b2b3a,
                    0x8023c069c91f3245,0x8006be5bc5243749,0x7fdb93aed318293b,0x7e497cdcd1132941,0x7cf96beada0b1b29,0x7cd36beada0b1b29,
                    0x7e2a685fd5111e30,0x7e04685fd5111e30,0x7ef9a866cd1b2a39,0x7ed3a866cd1b2a39,0x7efb639bd315202b,0x7ed5639bd315202b,
                    0x7ee97c4dcd1d2c3a,0x7f2f8147cb1f2f3e,0x7f6a7e53ca213340,0x7f7aa263cb20303d,0x7f91b66ec5283949,0x7f97ba5ac922313f,
                    0x7fb7ad53ce1e2b36,0x7fc7a366d21a262e,0x7ffbae6bce1e2d38,0x7fd3b668cb1e2d3c,0x7fe3ac45cd1e2f3d,0x8010b85dcc1f303d,
                    0x7fc39775cf192b3e,0x7fc5bb55c5283b4d,0x7fe7ad89c32b3f51,0x7ea870e9ce1b3048,0x7d0e71e5d90e1f31,0x7ce871e5d90e1f31,
                    0x7e3d685fd5111e30,0x7e17685fd5111e30,0x7e3e9a52d1172635,0x7ee6a866cd1b2a39,0x7ec0a866cd1b2a39,0x7ed68179d9121d29,
                    0x7eee7663ce1a2938,0x7f2f7c51d01c2a36,0x7f7c8c56cb1f303e,0x7f969081d1182734,0x7f626d79d6101f2b,0x7f4a815fd7101f2a,
                    0x7f8a9671d8121e26,0x7f9aca47cd1e2b38,0x7fb4cc73c22b3c4e,0x7facc876c32c3e4e,0x7f77c16cc524384a,0x7f9cc758c1304254,
                    0x7f50ca8ec8203248,0x7f2eb45bc624364a,0x7f57b361cd1e2d3b,0x7ef782c0d70c2030,0x7d5e6be3dc0c1b2a,0x7d386be3dc0c1b2a,
                    0x7e51685fd5111e30,0x7e2b685fd5111e30,0x7e519a52d1172635,0x7e848c52d514212e,0x7ec27048d90f1b28,0x7eff704bd2162635,
                    0x7f307a4cd3162432,0x7f65734dd3162430,0x7fab784ed01b2934,0x7fc89f8dce1c2f3f,0x7fc59969ce1e2f3d,0x7ffc8563d5112230,
                    0x8008867bd90b202d,0x7fab91a7d2142739,0x7f82ac99d018293b,0x7f5a8e64d90b1c29,0x7f738164dc091620,0x7f629076d70d1e2d,
                    0x7f317b88d80c1d29,0x7f267b4dd413222f,0x7f687754da0b1a26,0x7f467eb2dd071a25,0x7dbe70cfdc0b1b2c,0x7cb162f2ed040c15,
                    0x7e2c5649de091624,0x7e3d6b4fd6101f30,0x7e6f7747d5132231,0x7eac7751d4152433,0x7efa8342d3162534,0x7f35825cd415222d,
                    0x7f538c5dd316242f,0x7f7ba056d2162635,0x7f9c9a66cb1e3040,0x7faf8069d3152635,0x7fd28f4ccf192a3a,0x8014a75bc8233643,
                    0x8023a27ece192b39,0x80237b5ecc193248,0x80136e9bd90b1e2e,0x7f9f586adc061824,0x7f8d6382df07141d,0x7f617a6fde071520,
                    0x7f6e6b6bdd091722,0x7f5b6d6bdc091824,0x7f468b73de061621,0x7f32a08ddb091821,0x7e2170cce0081724,0x7cd480f6fc010409,
                    0x7e7c5657dc081a27,0x7e95646cdb091b28,0x7ea67656dc0c1926,0x7ed67d59d3152539,0x7f08915ad0182939,0x7f3b8c50d3132536,
                    0x7f607a5cd213283b,0x7f7d7458d0152a3c,0x7faf725bd70e2235,0x7fc28571dc0b1c2c,0x7fb4a160d114293a,0x7fceb670d0162838,
                    0x7fdeb458d412222f,0x8011a757ce142b3f,0x80379e66d2152c3c,0x80308e5bd2142838,0x8013608bdd071822,0x7fe9775dd4102334,
                    0x7fdb7954cd172d46,0x7ff48d4fd3122539,0x7feb7267d70f2132,0x7faa89b2d6112435,0x7e839ba8e0061622,0x7e5d9ba8e0061622,
                    0x7ebd925adb071d29,0x7ed1817bdb0a1b25,0x7eda7045db0f1e27,0x7f047b66d2152737,0x7f0d7d62d4112532,0x7f438551dc081923,
                    0x7f7d7e44dc081c29,0x7fb27c4dde091925,0x7fdb8a55da0c1e29,0x7ff18c68db091c24,0x800c645cdd081a24,0x80435a49dd081722,
                    0x8078735ede091924,0x80676f5ed70d2131,0x80956d4fd3132739,0x80aa7551d2122739,0x80c2746dd4102434,0x80845981d9071c2a,
                    0x803f7d7fdb0a1c2d,0x7ff4a35bd80e2131,0x7ff2ad79d1152938,0x7fb5af9fd5182b38,0x7efe84c6d90b1a27,0x7e2d787cd40c1f28,
                    0x7ea78e5fdc071c24,0x7ef27e46dc0e1b20,0x7f1c795edc10181c,0x7f2e835fd9131c21,0x7f387c55d8141e24,0x7f65714ede0d171b,
                    0x7f9c804dd611212d,0x7fc97f4fd6102230,0x7ff48c59d11a2c37,0x8012865bd512252f,0x803f9e51d2162833,0x80899b4cd7132128,
                    0x80c78d48d9112229,0x80fda068d412242e,0x8118aa76cc21323c,0x81309d6fc9293e4a,0x81588b5fcf192c36,0x814f695dd3192832,
                    0x810d8288d01a2a35,0x80557681db0a1f2f,0x80217083d50c243b,0x7fba809fdc091f33,0x7f2574a5cc1c3348,0x7ea27ca0cc152833,
                    0x7e96a44fd711202d,0x7edca24fd01c2a34,0x7f03a35bd615212a,0x7f309851d80f1e26,0x7f588652d610242c,0x7f83906ed611242d,
                    0x7f989951da0d1f27,0x7fca9f4ee308171c,0x7ff49857d8122028,0x800aa561d2162731,0x8025a75bd1162a35,0x8054ac50d80e2228,
                    0x808ec161d8111e25,0x80a7c464d8101f27,0x80d1b964d90e2229,0x810ea94acc1e333c,0x8140a656c7223642,0x814ac462ca25333b,
                    0x811ac492cc1f2e35,0x80669097df051925,0x802bb86fe3051b23,0x7fffa08dd7112633,0x7fab9972cf1c313c,0x7f26839fcd1b2e3a,
                    0x7e99734cd614222f,0x7ecb854ece1c2b37,0x7eff8f57cc1f303c,0x7f258656d3192934,0x7f609650da0a1e29,0x7f758b70da0a242e,
                    0x7f9c8f47d50f2732,0x7fd07f56d712242c,0x7fef7c53d90e222c,0x800f7060d60e2533,0x80268469d40e2833,0x80408f5edd062329,
                    0x80668a6bd50d2536,0x80857257d60b2433,0x80c78b59d4112935,0x80eea750d0142b37,0x8109af5ace1b2e36,0x80f4cb82cd253339,
                    0x809cc89ad219272d,0x8007b290da061c2c,0x7fd4a165e2051722,0x7fcd9f83dc091926,0x7f83b276d70f1d27,0x7f409cbdd6101e29,
                    0x7eca8b63dc0b1827,0x7ede854fd711202f,0x7f199051d9111e2a,0x7f418854d8101d2a,0x7f6b834ed613212d,0x7f9b904dd8132029,
                    0x7fd08246d6132028,0x7ffd8953d8121e26,0x80247651db0f1b22,0x805d784ad514242e,0x80807159d611242f,0x80a17759db0d2028,
                    0x80c87456da0e222c,0x80ea6e5ad60b2430,0x810c6f5dd60d2936,0x810c6c80da0e2834,0x80b39c90d4112a37,0x8060bb8ece1c2c37,
                    0x80119797d412262e,0x7f9d9980dc0a1f29,0x7faa9d4ddf0a1a20,0x7f99af7ed3152a34,0x7f33ba8ed314252e,0x7eecc698ce172a31,
                    0x7ef38172d90d1e2e,0x7efa9673d3132538,0x7f198348d114283b,0x7f53924acf1a2c3d,0x7f868855cf172838,0x7fa98856d11a2937,
                    0x7fc78d56d2172733,0x7ff28d49d7151f24,0x8026834adc11191d,0x8063824edb121a1e,0x80938655d6172024,0x80ba7c54dd0f181c,
                    0x80e69552d8111f24,0x8110aa55d5152329,0x812b9e52dc0d1d23,0x81518f61d3142c39,0x8111709cd80d2837,0x807e9378d413293a,
                    0x7ff3a89acf182c3a,0x7f6caf6ad514262d,0x7f5dbd79d5152229,0x7f3dc97ad415232b,0x7edac883ce1b2d3a,0x7eb4c883ce1b2d3a,
                    0x7f0e6a63d70f1f30,0x7f1f7464d50f2034,0x7f3c755ad6112032,0x7f5d835acf1a2a39,0x7f848354d21b2935,0x7fb29458d2172836,
                    0x7fc38765d513212f,0x7fea884ad613212d,0x801c8649d415242e,0x80578848d7142027,0x808f994ad610242d,0x80baa15fd60c272f,
                    0x80cc9668da0c1b23,0x80e39764d80f1d28,0x80f89c50d80f1c25,0x8123c85bd90f1d25,0x8133c766d513222a,0x810ec072d90f1e25,
                    0x7ff9a9a1da0c1f2a,0x7f637b7ed213252e,0x7edfd192d0162631,0x7ec0d665d214222a,0x7e9ad665d214222a,0x7ec7c883ce1b2d3a,
                    0x7f45754fd5102131,0x7f766551d212253b,0x7f745f70d60f2034,0x7f827a53d4132233,0x7fb17755d2172735,0x7fdc724cca233340,
                    0x7ffa6c6fcf212f39,0x80227151d11d2932,0x804e7b4ece1f2e39,0x808a7d45c9273742,0x80cf6f4cd5112633,0x80f76b58db0b202b,
                    0x810a6e65de071924,0x8109817fdf071721,0x80dea787dc081722,0x80c4a773dc091824,0x80a3c172db091924,0x8075bb85db0b1b24,
                    0x7feb72a8d70c1f2e,0x7f73aaa5d30e1e28,0x7f4daaa5d30e1e28,0x7ed3d665d214222a,0x7eadd665d214222a,0x7e87d665d214222a,
                    0x7fbf5c63d90e1f2e,0x7fa0647bd80e1d2e,0x7f996154da0c1a2a,0x7fe34d51d7112132,0x80354b50d01a2d3b,0x806f4760c72e424d,
                    0x809b524cd1182a3a,0x80d05a62d5112533,0x80bd6964d610212c,0x80db6e50dc0d1c24,0x81048353d80e212f,0x8123835bdc0a1b25,
                    0x81428a67de061721,0x81228795e104161c,0x80dd7180e005171e,0x809e7984dd081823,0x80519192dc081722,0x802ba86dda0b1a25,
                    0x8045ab57ce1e2f3d,0x804ca071cf1b2b39,0x7fd3727ec61d2e39,0x7fad727ec61d2e39,0x7f87727ec61d2e39,0x7f61727ec61d2e39,
                    0x805c4a67d50d1f2d,0x803a3b77d90d1c2b,0x803f584de0091724,0x8076654bda0f1e29,0x80a1614bd1203037,0x80d85f4ac7304148,
                    0x811a574dda0e1e27,0x81615b4ad9101f2a,0x819b5a4ad2182b37,0x81db6554cd1c3142,0x81748b98da0d1f2e,0x81298c63df061824,
                    0x81389168df061820,0x8151757fe004171d,0x812a8b81e105181c,0x80ea8597df051820,0x80678cb1df06171e,0x800d997dd0182c3a,
                    0x8000a663c6243b4f,0x8013af6ebe364c60,0x7fe49a94cc1b2d3a,0x7fbe9a94cc1b2d3a,0x7f999a94cc1b2d3a,0x7f739a94cc1b2d3a,
                    0x80d34658d1111f2d,0x80b45a96d2101f2e,0x80955d54d50f1c2a,0x80d2604ad70c1e2b,0x80fb6f4ce1061520,0x812b6640db091e29,
                    0x816c5b4ae30a151f,0x81a0614fdd151f26,0x817a614fdd151f26,0x817aa988db071d2c,0x8154a988db071d2c,0x812d895edc071824,
                    0x8107895edc071824,0x8165757fe004171d,0x813d8b81e105181c,0x80a28dacde061921,0x807c8dacde061921,0x801e8780d0182c3b,
                    0x7ffe9e6cc8233851,0x7ffaab7ac135495c,0x7fd4ab7ac135495c,0x7fd29a94cc1b2d3a,0x7fac9a94cc1b2d3a,0x7f869a94cc1b2d3a,
                });

                // Take the lower cliff from the same coast transect as the
                // upper scarp. Stay between its station midpoints so a dry
                // joint cannot bridge a neighbouring cove.
                internal void SeaCliff(Vector3 lip,Vector3 face,float station,float depth,float rise)
                {
                    float grade=rise/depth;
                    float half=.48f*station;
                    var along=Vector3.Cross(Vector3.up,face);
                    float rock=Lithology(map,lip);
                    float fold=SurfFold(map,lip);
                    float heel=Floor(lip-face*3.2f);
                    float head=Mathf.Max((heel-lip.y)/3.2f,grade);
                    var edge=new Breakline(map,lip-face*(.43f*depth),along,head);
                    float rib=edge.Ribs;
                    uint key=JointKey(Mathf.RoundToInt(lip.x*1000),Mathf.RoundToInt(lip.z*1000))^climate;
                    float slip=(key&255)/255f,chip=((key>>8)&255)/255f;
                    float side=edge.Side;

                    // The watershed owns the wall above this point. Add a
                    // short, dipping shelf only over the gentler toe. A row
                    // of independent upright blocks here doubles the cliff.
                    bool stack=edge.Form>0 && head>.61f && edge.Gully<.59f;
                    bool steps=edge.Form<0 && head>.34f && edge.Gully<.75f;
                    if(grade>=.39f && grade<.92f && edge.Gully<.67f)
                    {
                        float run=depth*(.67f+.22f*rib);
                        float relief=Mathf.Min(.50f*half,.47f+.68f*grade);
                        Bank(lip,face,half,run,relief,true);
                    }

                    // Headland, notch and wash alternate through the fold.
                    // The central fault stays open on an eroded turn. A wide
                    // sill carries a down-current fan in the sheltered reach.
                    if(head<.24f || head+.51f*fold+.17f*rock-.47f*edge.Gully<.78f)return;
                    if(stack || steps)
                    {
                        // Leave the rill at the lower end open to the tide.
                        // Two separated toes around a patch of visible silt
                        // replace the row of similarly sized edge boulders.
                        bool pocket=fold+.41f*chip<.49f+.66f*edge.Gully;
                        int faces=pocket ? 1 : stack && slip>.68f ? 3 : 2;
                        for(int j=0;j<faces;j++)
                        {
                            bool primary=j==0;
                            float shift=primary ? (stack ? .17f+.23f*chip : -.13f*slip)
                                : j==1 ? -.65f-.06f*chip : .81f;
                            float space=primary ? (stack ? .46f : .61f) : j==1 ? .26f : .13f;
                            float across=half*space;
                            float inset=primary ? (stack ? 1.37f : .68f)+chip*.44f : .34f+.15f*slip;
                            float axis=inset+TalusReach*.001f*(primary ? .93f : .76f);
                            // Wave-cut shoulders descend into a broken
                            // sill. Their height follows the resisting bed
                            // and the erosion slot between adjacent spurs.
                            float lift=primary ? (stack ? 1.36f+.87f*slip+.46f*head : .68f+.76f*chip)
                                : (j==1 ? .81f+.46f*chip : .43f);
                            lift*=1-.39f*edge.Gully;
                            lift=Mathf.Min(lift,2.86f*Mathf.Min(across,axis));
                            var q=lip+along*(side*shift*half)-face*inset;
                            q.y=Water+lift*.08f;
                            BedBlock(q,primary==stack ? Face02 : Face01,across,axis,lift,0,
                                primary ? chip : slip,primary ? slip : 1-chip,rock,face,
                                primary && stack ? Cut.Spur : Cut.Step);
                        }
                        return;
                    }
                    bool split=rib>.52f;
                    int count=split ? (head>1.12f ? 3 : 2) : (fold>.54f ? 4 : 2);
                    for(int i=0;i<count;i++)
                    {
                        uint h=JointKey((int)(key&65535),i+(int)(key>>16));
                        float wear=(h&255)/255f;
                        float tear=((h>>8)&255)/255f;
                        float offset=split ? i switch
                        {
                            0=>.22f+.25f*slip,1=>-.47f-.17f*tear,_=>.64f+.14f*chip
                        } : i switch
                        {
                            0=>-.29f+.31f*slip,1=>.41f+.21f*wear,2=>.73f+.11f*tear,_=>-.74f
                        };
                        float width=split ? (i==0 ? .48f : i==1 ? .34f : .18f) :
                            (i==0 ? .71f : i==1 ? .35f : .16f);
                        float breadth=half*Mathf.Min(width,.96f-Mathf.Abs(offset));
                        float setback=(split ? 1.13f : .63f)/(1+i)*(.71f+.48f*wear);
                        float run=setback+TalusReach*.001f*(.57f+.36f*wear);
                        float load=(1-.48f*edge.Gully)*(.71f+.42f*tear);
                        float height=(split ? 1.79f : .95f)*load/(1+.62f*i);
                        height=Mathf.Min(height,1.61f*Mathf.Min(run,breadth));
                        var p=lip+along*(side*offset*half)-face*setback;
                        p.y=Water+height*(.19f-.066f*i);
                        BedBlock(p,(h&65536)==0 ? Face01 : Face02,breadth,run,height,
                            0,wear,tear,rock,face);
                    }
                }

                // Read the wall in its own inclined plane. The same folded
                // bed exposes a broad tread on a dip slope, diagonal splays
                // along the broken shoulder and steep ribs across a headland.
                internal void Scarp(Vector3 p)
                {
                    var fall=descent(p,1.92f);
                    float grade=fall.magnitude;
                    if(grade<.76f)return;
                    var rock=map.Geology;
                    float s=p.x*rock.East+p.z*rock.North+rock.Along;
                    float t=p.x*rock.North-p.z*rock.East+rock.Across;
                    float fold=ShoreFold(s,t);
                    float fault=Mathf.Cos(.21f*t-.16f*s+.84f*fold);
                    float mineral=Lithology(map,p);
                    float exposure=Smooth(.74f,2.12f,grade);
                    if(exposure+.27f*fold*fault+.19f*Mathf.Abs(mineral-.5f)<.085f)return;
                    uint joint=JointKey(Mathf.RoundToInt(p.x*1000),Mathf.RoundToInt(p.z*1000))^climate;
                    float chip=(joint&255)/255f,tear=((joint>>8)&255)/255f;
                    var down=fall/grade;
                    var along=Vector3.Cross(Vector3.up,down);
                    var edge=new Breakline(map,p,along,grade);
                    // A folded contact runs through several exposures. The
                    // rake comes from the same stratum as the shoulder above,
                    // interrupted by cross joints on the steepest noses.
                    var normal=(Vector3.up+fall).normalized;
                    var bedding=new Bedding(s,t,p.y);
                    float side=edge.Side;
                    float rake=.16f*fold+.12f*fault+side*(edge.Form>0 ? .85f : .11f);
                    var regional=(along+Vector3.Cross(normal,along)*rake).normalized;
                    var strike=bedding.Strike(rock,normal,regional);
                    bool broad=tear+.22f*mineral>.56f;
                    var scan=broad ? Face01 : Face02;
                    float abrasion=1-.29f*edge.Gully-.18f*edge.Wet;
                    float scale=abrasion*(.87f+.16f*exposure+.19f*chip+.12f*bedding.Exposure);
                    float width=(scan.Width+3.62f)*scale*(edge.Form<0 ? 1.06f : edge.Form>0 ? .83f : .98f);
                    float height=scan.Height*scale*(edge.Form<0 ? .72f : edge.Form>0 ? 1.06f : .88f);
                    float relief=abrasion*(.39f+.55f*exposure+.24f*chip+.31f*edge.Ribs+.32f*bedding.Exposure);
                    // The resistant ends of steep, narrow beds retain the
                    // scanned underside. Where a full ledge cannot seat,
                    // expose the weathered layer that follows the wall.
                    Vector3 heel,lip;
                    if(broad || grade<1.04f || chip+.34f*bedding.Exposure<.64f ||
                        !CliffShelf(p,normal,along,strike,scale,chip,tear,out heel,out lip))
                    {
                        if(!Expose(p,normal,strike,scan,width,height,relief,edge,chip,tear,mineral,out heel,out lip))return;
                    }
                    // A sheltered cross-joint traps soil where the upper
                    // return meets a real ledge. Keep growth off vertical
                    // surfaces and open water through the usual shelf test.
                    if(chip<.22f+.34f*edge.Gully && edge.Ribs<.76f)
                    {
                        Seed(p,211);
                        BeginExposure(p);
                        bedOrigin=lip;
                        bedOrigin.y=Floor(lip);
                        bedStrike=along;
                        bedRun=down*(-1);
                        bedSize=new Vector3(1.43f,relief,.73f);
                        hasBed=true;
                        SeamRoots(2);
                    }
                    if(tear<.28f)return;
                    // Shed fragments down the measured drainage line. Where
                    // the foot is submerged the tidal pass owns the runout.
                    var foot=Runout(heel,ref down,1.12f+chip);
                    if(foot.y<=Water || descent(foot,.9f).sqrMagnitude>.31f)return;
                    along=Vector3.Cross(Vector3.up,down);
                    var stone=LinearTint(Granite(mineral<.33f ? 2 : tear<.46f ? 5 : 3));
                    float radius=.83f+.39f*chip;
                    for(int i=0;i<3;i++)
                    {
                        float drift=i==0 ? 0 : i==1 ? -.61f : -.78f+.42f*chip;
                        float drop=i==0 ? .17f : i==1 ? .62f : .94f+.27f*tear;
                        var q=foot+(along*(side*drift)+down*drop)*radius;
                        var cut=i==0 ? along : (along+down*(side*(i==1 ? -.43f : .78f))).normalized;
                        landscape.Spall(plates,ground,q,cut,radius*(1-.32f*i),i==1 ? chip : tear,float.PositiveInfinity,stone);
                    }
                }

                // Fit the intact Rock Face 02 to the local fracture plane.
                // The authoring origin is at the foot. In the registered
                // mesh, an inclination of .66 rad seats both the scanned
                // toe and the upper return behind the measurement plane.
                private bool CliffShelf(Vector3 p,Vector3 normal,Vector3 along,Vector3 strike,
                    float scale,float chip,float tear,out Vector3 heel,out Vector3 lip)
                {
                    heel=lip=default;
                    // Only intact beds wide enough for the measured
                    // 4.87 m face can carry its toe. Eroded pockets
                    // receive a fitted section instead of a squeezed cap.
                    if(scale<1)return false;
                    scale=Mathf.Min(scale,1.23f);
                    float half=2.46f*scale, rise=3*scale;
                    var right=Vector3.Lerp(along,strike,.17f+.21f*chip).normalized;
                    var climb=Vector3.Cross(normal,right);
                    var centre=p+normal*((.075f+.13f*tear)*scale);
                    // Keep the full inclined hull off navigable water. Test
                    // the rear plane on the real slope, including across the
                    // middle where a gully can undercut both end bearings.
                    int reach=1+Mathf.CeilToInt(4100*scale);
                    if(!map.Coast.Dry(RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                        map.MainY-Mathf.RoundToInt(p.z*1000),reach,reach))return false;
                    // Bound all three tiers of the closed return. Its
                    // edge tapers to .27 m behind the plane at both ends.
                    for(int j=-4;j<=4;j++)
                    {
                        float v=j*.25f;
                        var rear=centre+climb*(rise*v)-normal*((.90f-.69f*Mathf.Abs(v))*scale);
                        for(int i=-4;i<=4;i++)
                        {
                            var q=rear+right*(half*.25f*i);
                            if(q.y>Floor(q)-.05f)return false;
                        }
                    }
                    float c=Mathf.Cos(.66f),s=Mathf.Sin(.66f);
                    var up=climb*c+normal*s;
                    var forward=normal*c-climb*s;
                    stone.OverhangingRock(centre-up*(2.367f*scale),forward,up,scale);
                    heel=p-climb*rise;
                    lip=p+climb*rise;
                    return true;
                }

                // A section through the scanned face. Project short chords
                // along the wall normal, so even a near-vertical exposure
                // cannot turn a downhill return into a tall freestanding fin.
                private bool Expose(Vector3 p,Vector3 normal,Vector3 strike,BedScan scan,
                    float width,float height,float relief,Breakline edge,float chip,float tear,float mineral,
                    out Vector3 heel,out Vector3 lip)
                {
                    heel=lip=default;
                    const int columns=10,rows=6;
                    Span<Vector3> bed=stackalloc Vector3[columns*rows];
                    Span<ulong> rays=stackalloc ulong[columns*rows];
                    Span<byte> turns=stackalloc byte[columns*rows];
                    var climb=Vector3.Cross(normal,strike);
                    float side=edge.Side;
                    // Walk the actual rock seam. Each station inherits a
                    // cross-joint, a varying bed thickness and a displaced
                    // leading edge. One end runs beneath the next ledge,
                    // the other splays into the soft pocket above its foot.
                    float joint=.21f+.52f*tear;
                    float skew=side*(.045f+.16f*chip);
                    // A steep rib exposes a long broken buttress. Across
                    // strike, the same cut recedes above a broad lower
                    // shelf. Let the chipped side of the seam lose a
                    // whole course, without cutting a hole in the mesh.
                    float buttress=Smooth(.19f,.82f,.66f*edge.Ribs+.42f*chip-.16f*edge.Gully);
                    float worn=side*(.12f+.13f*edge.Gully);
                    static bool SupportedCell(ReadOnlySpan<Vector3> patch,int k,Vector3 axis,bool turn)
                    {
                        var a=patch[k-columns-1];var b=patch[k-columns];
                        var c=patch[k];var d=patch[k-1];
                        return turn
                            ? ValleyStrata.Supported(d,a,b,axis) && ValleyStrata.Supported(d,b,c,axis)
                            : ValleyStrata.Supported(a,b,c,axis) && ValleyStrata.Supported(a,c,d,axis);
                    }
                    for(int attempt=0;attempt<2;attempt++)
                    {
                        float dx=0,dz=0;
                        bool fit=true;
                        for(int i=0;i<columns && fit;i++)
                        {
                            float u=i/(columns-1f);
                            float run=side*(u-.5f);
                            float seam=1-Smooth(.016f,.23f,Mathf.Abs(u-joint));
                            float slip=.063f*Mathf.Sin(7*u+4*chip)+.077f*run+.074f*seam;
                            float pinch=Smooth(.21f,.51f,Mathf.Abs(run+.092f*tear));
                            float spread=1-.31f*pinch-.24f*seam;
                            float setback=worn*(u-joint);
                            float offset=.063f*seam+.041f*Mathf.Sin(4*u+4*tear);
                            for(int j=0;j<rows;j++)
                            {
                                int at=j*columns+i;
                                float v=j switch {0=>0,1=>.21f,2=>.39f+offset,3=>.56f+offset,4=>.80f,_=>1};
                                bool rim=i==0 || i==columns-1 || j==0 || j==rows-1;
                                float retreat=(.14f+.06f*side)*Mathf.Abs(v-.48f);
                                float across=(u-.5f)*(1-retreat)+skew*(v-.5f);
                                float cross=(v-.5f)*spread+slip+setback*(v-.18f);
                                var q=p+strike*(across*width)+climb*(cross*height);
                                float h=Floor(q);
                                if(!float.IsFinite(h)){fit=false;break;}
                                float seat=Mathf.Clamp((h-q.y)*normal.y,-1.24f,1.24f);
                                var atWall=q+normal*seat;
                                float gap=(Floor(atWall)-atWall.y)*normal.y;
                                if(!float.IsFinite(gap) || Mathf.Abs(gap)>.84f){fit=false;break;}
                                seat+=gap;
                                ulong ray=scan.Read((.025f+.105f*chip+.84f*u+.04f*across)*scan.Width,
                                    (.44f+.12f*tear+.81f*cross)*scan.Height);
                                rays[at]=ray;
                                float measured=((int)(ray>>48)-32768)*.001f;
                                // Resistant stone survives on alternate sides
                                // of a fault. The overlying bed retreats where
                                // the lower one projects. The undersides and
                                // the compressed middle are real faces.
                                float fault=Smooth(joint-.11f,joint+.11f,u+skew*(v-.46f));
                                float nose=side<0 ? 1-fault : fault;
                                float shelf=j switch {
                                    1=>.63f+.27f*nose,2=>.98f-.34f*nose,
                                    3=>.23f+.18f*nose,4=>.56f-.29f*nose,_=>0};
                                float spur=j switch {
                                    1=>.34f+.24f*nose,2=>.66f-.36f*nose,
                                    3=>.39f+.66f*nose,4=>.42f+.31f*nose,_=>0};
                                float loss=(.28f+.31f*buttress)*seam+.19f*pinch+.11f*edge.Gully;
                                float lift=relief*(Mathf.Lerp(shelf,spur,buttress)-loss)+measured;
                                lift=Mathf.Clamp(lift,-.24f,1.11f*relief);
                                q+=normal*(seat+(rim ? -.22f : lift));
                                if(rim)
                                {
                                    float sink=q.y-Floor(q)+.13f;
                                    if(sink>.51f){fit=false;break;}
                                    if(sink>0)q.y-=sink;
                                }
                                dx=Mathf.Max(dx,Mathf.Abs(q.x-p.x));
                                dz=Mathf.Max(dz,Mathf.Abs(q.z-p.z));
                                bed[at]=q;
                            }
                        }
                        if(fit && map.Coast.Dry(RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                            map.MainY-Mathf.RoundToInt(p.z*1000),1+Mathf.CeilToInt(dx*1000),
                            1+Mathf.CeilToInt(dz*1000)))
                        {
                            for(int i=1;i<columns;i++)
                            {
                                int k=(rows-1)*columns+i;
                                SeatReturn(map,ref bed[i-1],ref bed[i]);
                                SeatReturn(map,ref bed[k-1],ref bed[k]);
                            }
                            for(int j=1;j<rows;j++)
                            {
                                int a=j*columns,b=a+columns-1;
                                SeatReturn(map,ref bed[a-columns],ref bed[a]);
                                SeatReturn(map,ref bed[b-columns],ref bed[b]);
                            }
                            for(int j=1;j<rows && fit;j++)
                            for(int i=1;i<columns;i++)
                            {
                                int k=i+j*columns;
                                var a=bed[k-columns-1];var b=bed[k-columns];var c=bed[k];var d=bed[k-1];
                                // Across an undercut the longer diagonal can
                                // slice straight through a proud joint. Shorten
                                // the chord without moving the surveyed lip.
                                bool turn=(a-c).sqrMagnitude>(b-d).sqrMagnitude;
                                for(int cut=0;cut<2;cut++)
                                {
                                    fit=SupportedCell(bed,k,normal,turn);
                                    if(fit)break;
                                    turn=!turn;
                                }
                                turns[k]=turn ? (byte)1 : (byte)0;
                                if(!fit)break;
                            }
                            if(fit)
                            {
                                // Break the two exposed shoulders along the same
                                // cross fault. The resistant cheek projects uphill,
                                // the opposite one loses its corner. The scanned
                                // relief on the neighbouring course sets the slip.
                                // Keep the buried perimeter, dry footprint and all
                                // previously supported faces, including undercuts.
                                for(int rim=0;rim<2;rim++)
                                for(int i=1;i<columns-1;i++)
                                {
                                    int j=rim==0 ? 1 : rows-2;
                                    int k=i+j*columns;
                                    int outwards=j==1 ? -columns : columns;
                                    float u=i/(columns-1f);
                                    float cross=(u-joint)*side*(j==1 ? -1 : 1);
                                    float seam=1-Smooth(.02f,.21f,Mathf.Abs(cross+.08f*tear));
                                    float cheek=Smooth(-.12f,.12f,cross);
                                    float end=Smooth(.18f,.42f,Mathf.Abs(u-.5f));
                                    float cut=((int)(rays[k]>>48)-(int)(rays[k-outwards]>>48))*.001f;
                                    float slip=Mathf.Clamp(.82f*cheek-.21f-.67f*end-.42f*seam+.56f*cut,-.64f,.57f);
                                    var shoulder=bed[k];
                                    var drift=bed[k+(slip<0 ? -outwards : outwards)]-shoulder;
                                    var tip=shoulder+(drift-normal*(.74f*Vector3.Dot(drift,normal)))*Mathf.Abs(slip);
                                    if(Mathf.Abs(tip.x-p.x)>dx || Mathf.Abs(tip.z-p.z)>dz)continue;
                                    bed[k]=tip;
                                    for(int cell=k;cell<=k+columns;cell+=columns)
                                        if(!SupportedCell(bed,cell,normal,turns[cell]!=0) ||
                                            !SupportedCell(bed,cell+1,normal,turns[cell+1]!=0))
                                        {
                                            bed[k]=shoulder;
                                            break;
                                        }
                                }
                                break;
                            }
                        }
                        if(attempt>0)return false;
                        // At a turn in the escarpment obtain a smaller
                        // supported crop instead of bridging the gully.
                        width*=.74f;height*=.77f;relief*=.78f;
                    }
                    // On a near-vertical rib the bottom of the scan may
                    // run sideways or uphill. Choose the real lower and
                    // upper returns, favouring the broken part of the seam.
                    // Measure in the slope plane so burial cannot win.
                    int notch=Mathf.RoundToInt(joint*(columns-1));
                    heel=bed[notch];
                    lip=bed[(rows-1)*columns+notch];
                    var uphill=Vector3.ProjectOnPlane(Vector3.up,normal).normalized;
                    float low=Vector3.Dot(heel-p,uphill),high=Vector3.Dot(lip-p,uphill);
                    for(int j=0;j<rows;j++)
                    for(int i=0;i<columns;i++)
                    {
                        if(i>0 && i<columns-1 && j>0 && j<rows-1)continue;
                        var q=bed[j*columns+i];
                        float level=Vector3.Dot(q-p,uphill);
                        float bias=.19f*width*Mathf.Abs(i-notch)/(columns-1);
                        if(level+bias<low){heel=q; low=level+bias;}
                        if(level-bias>high){lip=q; high=level-bias;}
                    }
                    var stone=LinearTint(Granite(mineral<.33f ? 2 : chip<.46f ? 5 : 3));
                    Span<Vector3> face=stackalloc Vector3[4];
                    Span<ulong> sample=stackalloc ulong[4];
                    Span<Vector3> bearings=stackalloc Vector3[columns-1];
                    for(int j=1;j<rows;j++)
                    {
                        for(int i=1;i<columns;i++)
                        {
                            int k=i+j*columns;
                            bearings[i-1]=Vector3.Cross(bed[k]-bed[k-columns-1],bed[k-1]-bed[k-columns]).normalized;
                        }
                        for(int i=1;i<columns;i++)
                        {
                            int a=(j-1)*columns+i-1,b=a+1,c=b+columns,d=a+columns;
                            int start=turns[c],last=(start+3)&3;
                            face[start]=bed[a];face[start+1]=bed[b];face[start+2]=bed[c];face[last]=bed[d];
                            sample[start]=rays[a];sample[start+1]=rays[b];sample[start+2]=rays[c];sample[last]=rays[d];
                            float shade=j==3 ? .81f : j==1 ? .84f : .96f;
                            var left=i>1 ? bearings[i-2] : default;
                            var right=i<columns-1 ? bearings[i] : default;
                            landscape.RockFacet(face,stone,shade,plates,sample,strike,true,left,right,start!=0);
                        }
                    }
                    return true;
                }

                // A cliff is a stack of inclined beds. Sweep the four
                // exposed breaks across the measured rock face, including
                // its oblique seam and the runout where the rock falls away.
                // Two buried bearings close each section against the grade.
                private enum Cut { Fitted, Spur, Step, Bar }
                private const int Section=6;

                private bool BedBlock(Vector3 p,BedScan scan,float half,float length,float rise,
                    float rake,float chip,float tear,float mineral,Vector3 shore,Cut cutStyle=Cut.Fitted)
                {
                    bool bar=cutStyle==Cut.Bar;
                    bool wet=!bar && shore.sqrMagnitude>.5f;
                    bool spur=cutStyle==Cut.Spur;
                    bool wash=wet || bar;
                    var fall=wash ? shore : descent(p,Mathf.Clamp(.61f*length,.7f,2.1f));
                    if(!wet)
                    {
                        p.y=Floor(p);
                        if(bar)
                        {
                            if(!float.IsFinite(p.y) || p.y<Water-.86f*rise ||
                                p.y>Water+rise+length)return false;
                            p.y=Mathf.Max(p.y,Water-.21f*rise);
                        }
                        else if(p.y<=Water+.33f || fall.sqrMagnitude<.28f)return false;
                    }
                    // On a steep bend a vertical extrusion gives the lost
                    // downhill flank the height of the uphill shoulder. Fit
                    // the entire course to the dipping plane instead. Only
                    // an actual sounding has a horizontal reference surface.
                    var normal=wash ? Vector3.up : (Vector3.up+fall).normalized;
                    var contour=Vector3.Cross(Vector3.up,fall).normalized;
                    var along=(contour+Vector3.Cross(normal,contour)*rake).normalized;
                    var up=Vector3.Cross(normal,along);
                    int stations=half>1.47f || rise>1.29f ? 5 : 4;
                    Span<Vector3> points=stackalloc Vector3[Section*stations];
                    Span<ulong> rays=stackalloc ulong[Section*stations];
                    float side=chip<.5f ? -1 : 1;
                    for(int attempt=0;attempt<2;attempt++)
                    {
                        float width=Mathf.Min(2*half,scan.Width);
                        float span=Mathf.Min(2*length,scan.Height);
                        float start=(scan.Width-width)*chip;
                        float edge=(scan.Height-span)*tear;
                        float lift=Mathf.Min(rise,(spur ? 1.68f : 1.29f)*Mathf.Min(half,length));
                        // An exposed river bed lies within one geological
                        // plane. Measure dip and strike at its actual extent.
                        // Only the contact skirt follows the local relief.
                        float dip=0,pitch=0;
                        if(bar)
                        {
                            float back=Floor(p+up*length),front=Floor(p-up*length);
                            float left=Floor(p-along*half),right=Floor(p+along*half);
                            if(!float.IsFinite(back+front+left+right))return false;
                            dip=Mathf.Clamp(.42f*(back-front),-.24f*length,.79f*length);
                            pitch=Mathf.Clamp(.39f*(right-left),-.52f*half,.52f*half);
                        }
                        float dx=0,dz=0;
                        int seated=0;
                        for(int i=0;i<stations;i++)
                        {
                            float x=i*2f/(stations-1)-1;
                            bool end=i==0 || i==stations-1;
                            if(!end)x+=.19f*(tear-.5f);
                            float s=start+width*(.5f+.48f*x);
                            float key=x*side;
                            float bearing=.16f*key+.15f*(tear-.5f);
                            ulong seam=scan.Read(s,edge+span*(.43f+.17f*key));
                            float cut=((int)(seam>>48)-32768)*.001f;
                            // Cross fractures interrupt only one end. Broken
                            // flanks taper to unequal, low, embedded returns.
                            float fault=Smooth(-.25f,.09f,key+.23f*cut-.24f*tear);
                            float hinge=1-Smooth(.02f,.39f,Mathf.Abs(key+.15f-.43f*chip));
                            float spanScale=end ? (key<0 ? .32f+.29f*chip : .47f+.19f*tear)
                                : .93f-.24f*hinge;
                            float reach=Mathf.Clamp(spanScale+.15f*cut,.26f,1-Mathf.Abs(bearing));
                            float loss=end ? (key<0 ? .13f+.16f*tear : .28f+.15f*chip) : 1;
                            float shoulder=1-.36f*hinge-.22f*fault+.12f*key;
                            if(bar)
                            {
                                // The rill follows a single transverse fault:
                                // the lower bed remains broad; the upper crust
                                // ends in a jagged scarp, never a rounded tip.
                                bearing=.12f*key+.09f*cut+.07f*fault;
                                reach=Mathf.Min(1-Mathf.Abs(bearing),
                                    .92f-.29f*hinge-.16f*fault+.12f*cut);
                                loss=end && key>0 ? .34f+.31f*chip : 1;
                                shoulder=1-.36f*fault-.22f*hinge+.07f*key;
                            }
                            else if(wet)
                            {
                                // A tongue of stone changes direction
                                // through a low, drowned joint. The updip
                                // end is broad, the lea side torn away.
                                float joint=1-Smooth(.04f,.51f,Mathf.Abs(key-.19f*tear));
                                float lee=Smooth(-.6f,.46f,key+.43f*cut);
                                bearing+=.21f*lee-.16f*joint;
                                reach=Mathf.Min(1-Mathf.Abs(bearing),reach*(.84f+.18f*lee));
                                shoulder*=1.15f-.41f*joint-.23f*lee;
                            }
                            float nose=spur ? -.66f : -.41f-.16f*tear;
                            float summit=spur ? -.18f+.21f*tear : .19f+.23f*chip;
                            float waviness=Mathf.Clamp(.19f*cut+.13f*key,-.18f,.18f);
                            for(int j=0;j<Section;j++)
                            {
                                float z=j switch
                                {
                                    0=>-.78f,1=>-1,2=>nose+waviness,
                                    3=>summit+.67f*waviness,4=>.98f,_=>.77f
                                };
                                if(bar)
                                {
                                    // Close the water-cut notch vertically at
                                    // its foot. The brow overhangs that joint.
                                    float toe=-.79f+.13f*hinge+.07f*fault;
                                    z=j switch
                                    {
                                        0 or 1=>toe,2=>toe-.16f+.33f*waviness,
                                        3=>.28f+.29f*tear+waviness,4=>.98f,_=>.77f
                                    };
                                }
                                float cross=bearing+z*reach;
                                var q=p+along*(x*half)+up*(cross*length);
                                if(bar)q.y+=cross*dip+x*pitch;
                                ulong ray=scan.Read(s,edge+span*(.5f+.5f*cross));
                                float measured=((int)(ray>>48)-32768)*.001f;
                                if(j==0 || j==Section-1)
                                {
                                    // Both heels stay inside one oriented
                                    // section. Follow the sounding, never the
                                    // water surface or the centre height alone.
                                    q-=normal*(.82f*lift+.14f);
                                    float bed=Floor(q);
                                    if(!float.IsFinite(bed))return false;
                                    if(wash)q.y=Mathf.Min(q.y,bed-.14f);
                                    if(q.y<=bed-.026f)seated++;
                                }
                                else
                                {
                                    float surface=j switch
                                    {
                                        1=>.14f+.18f*chip,2=>spur ? .69f : .92f,
                                        3=>spur ? 1.11f : .87f-.27f*fault,_=>.14f+.17f*tear
                                    };
                                    // Preserve the two scans' actual relief in
                                    // metres. Small broken ends retain only
                                    // the proportional part above the bed.
                                    if(wet && j==2)surface*=.67f+.31f*hinge+.36f*fault;
                                    if(wet && j==3)surface*=1.12f-.34f*fault;
                                    if(bar)surface=j switch
                                    {
                                        1=>.11f,2=>.97f,3=>.88f-.14f*hinge,_=>.05f
                                    };
                                    float h=surface*shoulder*lift+Mathf.Clamp(measured,-.28f*lift,.32f*lift);
                                    // Expose a legible ridge where the dipping
                                    // bed meets a truncated end. Never punch
                                    // the shoulder through its returning edge.
                                    if(end || bar)
                                    {
                                        if(j==3)h=Mathf.Max(h,(end ? .74f : .38f)*lift);
                                        if(j==2)h=Mathf.Clamp(h,.39f*lift,(bar ? 1.14f : .83f)*lift);
                                        if(j==1 || j==4)h=Mathf.Min(h,.26f*lift);
                                    }
                                    q+=normal*(loss*Mathf.Clamp(h,.034f*lift,1.17f*lift));
                                }
                                int k=i*Section+j;
                                points[k]=q;
                                rays[k]=ray;
                                dx=Mathf.Max(dx,Mathf.Abs(q.x-p.x));
                                dz=Mathf.Max(dz,Mathf.Abs(q.z-p.z));
                            }
                        }
                        bool clear=wet || map.Coast.Dry(RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),
                            map.MainY-Mathf.RoundToInt(p.z*1000),1+Mathf.CeilToInt(dx*1000),
                            1+Mathf.CeilToInt(dz*1000));
                        if(clear && seated>=2*stations-1)break;
                        if(attempt>0 || wet)return false;
                        half*=.71f;
                        length*=.75f;
                    }

                    var stone=LinearTint(Granite(mineral<.33f ? 2 : chip<.46f ? 5 : 3));
                    Span<Vector3> face=stackalloc Vector3[4];
                    Span<ulong> sample=stackalloc ulong[4];
                    Span<Vector3> facets=stackalloc Vector3[stations-1];
                    for(int j=0;j<Section;j++)
                    {
                        // Keep sharp changes across the bedding. Blend only
                        // neighbouring sections of the same unbroken plane.
                        int step=j==Section-1 ? 1-Section : 1;
                        for(int i=0;i<stations-1;i++)
                        {
                            int a=i*Section+j,b=a+Section;
                            facets[i]=Vector3.Cross(points[b+step]-points[a],points[a+step]-points[b]).normalized;
                        }
                        float tint=j switch { 0=>.72f,1=>.86f,2=>1,3=>.91f,4=>.78f,_=>.61f };
                        for(int i=0;i<stations-1;i++)
                        {
                            int a=i*Section+j,b=a+Section,c=b+step,d=a+step;
                            face[0]=points[a];face[1]=points[b];face[2]=points[c];face[3]=points[d];
                            sample[0]=rays[a];sample[1]=rays[b];sample[2]=rays[c];sample[3]=rays[d];
                            var left=i>0 ? facets[i-1] : default;
                            var right=i+1<facets.Length ? facets[i+1] : default;
                            landscape.RockFacet(face,stone,tint,plates,sample,along,true,left,right);
                        }
                    }
                    // Close the exposed break at both ends. Triangulate across
                    // the short chord below the brow rather than from a pole.
                    for(int end=0;end<2;end++)
                    for(int t=0;t<4;t++)
                    {
                        int at=end*(stations-1)*Section;
                        int a=at+(t<2 ? 0 : 2);
                        int b=at+t+1;
                        int c=at+(t%2==0 ? t+2 : 5);
                        // Triangulate the notched section from the crown.
                        // A chord from the deeply buried heel can cross the
                        // undercut instead of closing it on an eroded slope.
                        if(bar)
                        {
                            a=at+3;
                            b=at+(4+t)%Section;
                            c=at+(5+t)%Section;
                        }
                        if(end!=0)(b,c)=(c,b);
                        face[0]=points[a];face[1]=points[b];face[2]=points[c];
                        sample[0]=rays[a];sample[1]=rays[b];sample[2]=rays[c];
                        landscape.RockFacet(face.Slice(0,3),stone,.81f,plates,sample,along,true);
                    }
                    return true;
                }

                // Triangulate the fitted bank across its two shore courses.
                // Follow the shallower diagonal through the measured break,
                // keeping every repeated corner paired with its source ray.
                private bool SubmitBed(ReadOnlySpan<Vector3> strip,ReadOnlySpan<ulong> rays,int columns,int rows,
                    Color stone,Vector3 axis,float foot,float joint,float crown)
                {
                    // The two high corners of a warped cell can be metres
                    // apart vertically. Shorten their shared diagonal first.
                    // Inspect all faces before emitting any. A long thin
                    // triangle is a cut through a grade break, not a ledge.
                    for(int j=1;j<rows;j++)
                    for(int i=1;i<columns;i++)
                    {
                        int k=j*columns+i;
                        var a=strip[k-columns-1];var b=strip[k-columns];var c=strip[k];var d=strip[k-1];
                        bool fit=Mathf.Abs(a.y-c.y)>Mathf.Abs(b.y-d.y)
                            ? ValleyStrata.Supported(d,a,b) && ValleyStrata.Supported(d,b,c)
                            : ValleyStrata.Supported(a,b,c) && ValleyStrata.Supported(a,c,d);
                        if(!fit)return false;
                    }
                    Span<Vector3> face=stackalloc Vector3[4];
                    Span<ulong> sample=stackalloc ulong[4];
                    for(int j=1;j<rows;j++)
                    for(int i=1;i<columns;i++)
                    {
                        int k=j*columns+i;
                        int cut=Mathf.Abs(strip[k-columns-1].y-strip[k].y)>
                            Mathf.Abs(strip[k-columns].y-strip[k-1].y) ? 1 : 0;
                        face[cut]=strip[k-columns-1]; face[1+cut]=strip[k-columns];
                        face[2+cut]=strip[k]; face[(3+cut)&3]=strip[k-1];
                        sample[cut]=rays[k-columns-1]; sample[1+cut]=rays[k-columns];
                        sample[2+cut]=rays[k]; sample[(3+cut)&3]=rays[k-1];
                        float tone=j==1 ? foot : i==3 ? joint : crown;
                        landscape.RockFacet(face,stone,tone,plates,sample,axis);
                    }
                    return true;
                }

                internal void Headland(Vector3 p,Vector3 face,float exposure,float rock)
                {
                    Seed(p,173);
                    float strength=Smooth(.33f,.79f,exposure);
                    float span=Pick(3.28f,6.41f)*(.74f+.61f*strength);
                    var q=p-face*(span*Pick(.28f,.87f));
                    var slope=descent(q,2.7f);
                    Formation(q,slope,span,strength,slope.sqrMagnitude>.23f);
                    // A high face carries the apron-clipped ribs at its
                    // foot. A loose second heel here would poke through the
                    // shelf, balanced on the grade at only its centre.
                    if(RockyFoot(map,map.Coast,p,face)>.24f)return;
                    // Mineral is not a height test. A cut in sandstone
                    // also sheds slabs along the water. Seat the upper
                    // return on the surveyed lip, then let the broken toe
                    // trail off along the sounding. Leave sheltered sand bare.
                    float load=Smooth(.14f,.67f,slope.magnitude);
                    if(strength+.49f*load<.32f)return;
                    var along=Vector3.Cross(Vector3.up,face);
                    float side=Pick(0,1)<.5f ? -1 : 1;
                    float angle=side*Pick(12,43);
                    float radius=span*(.31f+.135f*load);
                    var shape=rock<.33f ? StoneForm.Ledge : rock<.68f ? StoneForm.Split : StoneForm.Schist;
                    var heel=p-face*(.11f*radius);
                    Fragment(heel,Quaternion.AngleAxis(angle,Vector3.up)*along,radius,
                        radius*(.44f+.22f*load),radius*.58f,Pick(-13,11),.29f,shape);
                    var foot=p+radius*(along*(side*Pick(.58f,1.04f))+face*Pick(.06f,.29f));
                    Fragment(foot,Twist(along,27),radius*.61f,radius*.42f,radius*.54f,Pick(-18,16),.42f);
                }

                // Two beds exposed by one cut. Follow the valley strike on
                // slow bends and leave the gullies for silt. The resistant
                // cross-bed projects into the current. The receding layer
                // steps back uphill with one end lost under the turf.
                private bool RiverBars(Vector3 lip,Vector3 down,Vector3 along,float span,
                    float strength,float seam,float belt,Breakline edge)
                {
                    float back=Floor(lip-down*(.71f*span))-Water;
                    float cut=Smooth(.07f,.71f,back/span);
                    float ledge=.39f*strength+.33f*cut+.28f*edge.Ribs-.38f*edge.Gully;
                    if(ledge<.32f || edge.Gully>.68f)return false;
                    bool buttress=edge.Ribs>.62f && cut>.34f;
                    float side=edge.Side;
                    float skew=side*(buttress ? .27f+.31f*cut : .06f+.19f*seam);
                    float width=Mathf.Min(buttress ? 2.43f : 3.48f,
                        span*(buttress ? .38f+.14f*seam : .54f+.13f*strength));
                    float reach=Mathf.Min(buttress ? 3.18f : 2.41f,
                        span*(buttress ? .46f+.12f*strength : .27f+.12f*seam));
                    float height=(buttress ? .83f+1.17f*ledge : .29f+.94f*ledge)*(1-.36f*edge.Gully);
                    bool FloodBed(Vector3 q,float half,float run,float height,BedScan stone,float rake)
                    {
                        // Probe the middle and both corners beyond the
                        // ledge. Retreat on narrow reaches where either
                        // end runs into a meander of the opposing bank.
                        var front=q+down*(run+Mathf.Abs(rake)*half+.84f);
                        for(int i=-1;i<=1;i++)
                        {
                            var test=front+along*(i*half);
                            if(!map.TributaryWet(RidgeLayout.OriginX+Mathf.RoundToInt(test.x*1000),
                                map.MainY-Mathf.RoundToInt(test.z*1000)))return false;
                        }
                        return BedBlock(q,stone,half,run,height,rake,seam,strength,belt,down,Cut.Bar);
                    }
                    // Keep most of the mass in the eroding escarpment. A
                    // shortened survey on both sides leaves the wash open.
                    var block=lip-down*(reach*(.38f+.19f*seam))
                        +along*(side*width*(.36f-.42f*strength));
                    if(!FloodBed(block,width,reach,height,buttress ? Face02 : Face01,skew))
                        return false;
                    hasBed=true;
                    bedOrigin=block;
                    bedOrigin.y=Floor(block);
                    bedStrike=(along-down*skew).normalized;
                    bedRun=Vector3.Cross(Vector3.up,bedStrike);
                    bedSize=new Vector3(width,height,reach);
                    if(ledge>.49f)
                    {
                        // Continue the source face through the shared joint.
                        // Advance the narrow flank; retreat a wide upper shelf.
                        var step=block+bedRun*(reach*(buttress ? .63f : .98f))
                            -bedStrike*(side*width*(buttress ? 1.03f : .64f));
                        if(Floor(step)>Water)
                        {
                            float half=width*(buttress ? .82f : .71f);
                            float run=reach*(.66f+.26f*strength);
                            float rise=height*(.78f+.47f*cut);
                            FloodBed(step,half,run,rise,buttress ? Face01 : Face02,
                                skew+side*(.12f-.21f*seam));
                        }
                    }
                    return true;
                }

                // Locate the local sounding on the fall line. A high seed
                // can sit inland of a small rise: never reach beyond the
                // neighbouring survey cells to borrow a different channel.
                private bool Swash(Vector3 p,Vector3 down,out Vector3 edge)
                {
                    edge=default;
                    p.y=Floor(p);
                    var dry=p.y>Water ? p : p-down*GridPitch;
                    var wet=p.y>Water ? p+down*(2*GridPitch) : p;
                    dry.y=Floor(dry); wet.y=Floor(wet);
                    // The sea chart owns its own apron and draft envelope.
                    // Only a real inland flood surface can receive this fan.
                    if(!(dry.y>Water && wet.y<=Water && float.IsFinite(wet.y) &&
                        map.TributaryWet(RidgeLayout.OriginX+Mathf.RoundToInt(wet.x*1000),
                            map.MainY-Mathf.RoundToInt(wet.z*1000))))return false;
                    for(int j=0;j<4;j++)
                    {
                        float t=Mathf.Clamp((dry.y-Water)/(dry.y-wet.y),.23f,.77f);
                        edge=Vector3.Lerp(dry,wet,t);
                        edge.y=Floor(edge);
                        if(!float.IsFinite(edge.y))return false;
                        if(Mathf.Abs(edge.y-Water)<.036f)return true;
                        if(edge.y>Water)dry=edge;else wet=edge;
                    }
                    // At a sharp turn the last bracket may straddle several
                    // triangles. Keep the landward contact of a narrow fit.
                    edge=dry;
                    return dry.y-Water<.16f;
                }

                // One oblique bed climbs the bank, crossing the waterline
                // as a low ledge. Its torn side traps the finer scree. A
                // soft reach between resistant beds keeps its silt and reeds.
                internal void Strand(Vector3 p,float exposure)
                {
                    Seed(p,197);
                    var fall=descent(p,2.14f);
                    if(fall.sqrMagnitude<.001f)return;
                    var down=fall.normalized;
                    var grain=map.Geology;
                    float s=p.x*grain.East+p.z*grain.North+grain.Along;
                    float t=p.x*grain.North-p.z*grain.East+grain.Across;
                    float fold=ShoreFold(s,t);
                    float belt=Lithology(map,p);
                    float seam=new Bedding(s,t,p.y).Exposure;
                    float hard=Smooth(.20f,.84f,Mathf.Abs(2*belt-1));
                    float load=Smooth(.14f,.52f,fall.magnitude);
                    float strength=Smooth(.39f,.81f,.30f*hard+.21f*seam+.28f*load+.21f*exposure+.13f*fold);
                    // A hard bed cut by fast drainage survives between
                    // exposed hinges. Retain gaps on quiet, silty reaches.
                    float scar=hard*load;
                    if((strength<.32f && scar<.36f) || !Swash(p,down,out var lip))return;
                    var mineral=belt<.33f ? Mineral.Sandstone : belt<.68f ? Mineral.Granite : Mineral.Slate;
                    var tangent=Vector3.Cross(Vector3.up,down);
                    var edge=new Breakline(map,lip,tangent,fall.magnitude);
                    float rib=edge.Ribs;
                    float span=Pick(3.52f,5.23f)*(.85f+.54f*Mathf.Max(strength,scar));
                    // A sheltered bed slides toward the lower bank and
                    // spreads along the contour. The resistant rib reaches
                    // the projecting point instead. Resolve the new water
                    // intersection and fall direction before seating either.
                    // The peg between two broken ends belongs on the
                    // original crossing. Only the loose wash and exposed
                    // shoulder migrate across it toward opposing bends.
                    float migration=Smooth(.52f,.88f,rib)-(1-Smooth(.02f,.23f,rib));
                    float slip=edge.Side*migration*Mathf.Min(.52f*span,GridPitch);
                    var next=lip+tangent*slip;
                    var slope=descent(next,1.84f);
                    if(slope.sqrMagnitude>.001f && Vector3.Dot(slope,down)>0 &&
                        Swash(next,slope.normalized,out var crossing))
                    {
                        lip=crossing;
                        down=slope.normalized;
                        tangent=Vector3.Cross(Vector3.up,down);
                        load=Smooth(.14f,.52f,slope.magnitude);
                    }
                    BeginExposure(lip);
                    float height=span*(.11f+.16f*rib+.10f*load)*(1-.46f*edge.Gully);
                    float depth=span*(.59f+.43f*rib+.13f*seam);
                    var root=lip-down*(depth*.5f);
                    float backing=Floor(lip-down*depth)-Water;
                    if(Floor(root)<=Water || backing<=0)return;
                    // Keep soft openings intact. A bend carved through silt
                    // receives only the existing grass and alluvial layers.
                    float rise=Smooth(.04f,.56f,backing/depth);
                    if(.42f*strength+.36f*rise+.22f*rib-.29f*edge.Gully<.32f)return;
                    bool bars=RiverBars(lip,down,tangent,span,strength,seam,belt,edge);
                    if(!bars)
                        Bank(lip,down,span*(.65f+.08f*seam-.32f*rib),depth,Mathf.Min(1.32f,height),false);
                    // Thin scree collects at the foot of the retreating end.
                    // Keep the exposed joints visible across the whole face.
                    var heel=lip-tangent*(edge.Side*span*(.29f+.14f*seam))
                        -down*(span*(.02f+.16f*edge.Gully));
                    var fan=(down-tangent*(edge.Side*(.32f+.71f*seam))).normalized;
                    if(rise>.17f)
                        Talus(mineral,heel,tangent,fan,span*Pick(.051f,.11f),rise>.61f ? 3 : 2);
                    SeamRoots(1);
                }

                internal void Upland(Func<Vector3,float> rockMass)
                {
                    // Compete for exposed rock across the full relief. The
                    // watershed pass has isolated walls, but a long planar
                    // face may extend well beyond those masks. Sample the
                    // same lithology at its crest, middle and lower slope.
                    const float reach=9*GridPitch;
                    float width=map.Margin*.002f,depth=(map.Bottom-map.Top)*.001f;
                    float south=(map.MainY-map.Bottom)*.001f;
                    int columns=Mathf.CeilToInt(width/reach),rows=Mathf.CeilToInt(depth/reach);
                    for(int j=0;j<rows;j++)
                    for(int i=0;i<columns;i++)
                    {
                        draw=JointKey(i,j)^climate;
                        float best=0,rank=0;
                        Vector3 p=default,fall=default;
                        for(int probe=0;probe<4;probe++)
                        {
                            float x=width*((i+Pick(0,1))/columns-.5f);
                            float z=south+depth*((j+Pick(0,1))/rows);
                            int y=map.MainY-Mathf.RoundToInt(z*1000);
                            if(y>=map.ShelfTop && !map.SurveyedDrainage(y) &&
                                Mathf.Abs(x)<RidgeMap.ReliefShoe*.001f)continue;
                            var q=new Vector3(x,0,z);
                            q.y=ground(q);
                            if(q.y<=Water)continue;
                            var slope=descent(q,2.3f);
                            float grade=slope.magnitude;
                            float mass=rockMass(q);
                            float gradeBreak=Smooth(.19f,.91f,grade);
                            // A gentle slope could never reach a strong
                            // exposure on slope alone. Follow thin soil
                            // over resistant beds into the lowlands. Keep
                            // the same four probes and one winner per cell.
                            float roll=Pick(0,1);
                            float resistance=.46f*mass+.46f*gradeBreak+.17f*roll;
                            if(grade<=.4f && q.y>Water+3.1f)
                            {
                                var rock=map.Geology;
                                float s=x*rock.East+z*rock.North+rock.Along;
                                float t=x*rock.North-z*rock.East+rock.Across;
                                float rib=new Bedding(s,t,q.y).Exposure;
                                float edge=Smooth(.15f,.78f,Mathf.Abs(2*Lithology(map,q)-1));
                                float scar=.22f*edge+.27f*rib+.16f*Smooth(.014f,.24f,grade)+.11f*roll;
                                resistance=Mathf.Max(resistance,scar);
                            }
                            // The same four probes compete for one exposure.
                            // Wooded seams, steep flanks and tidal shoulders
                            // take precedence over isolated meadow stones.
                            if(resistance<.49f)continue;
                            float merit=resistance+.41f*Shelter(q)+.15f*gradeBreak;
                            if(merit<=rank)continue;
                            rank=merit;
                            best=resistance; p=q; fall=slope;
                        }
                        // Fewer isolated pebbles in deep lowland soils.
                        // Carry the surviving ridges well into the meadow.
                        if(best<.49f)continue;
                        float strength=Smooth(.42f,.88f,best);
                        float cliff=Smooth(.29f,1.14f,fall.magnitude);
                        // Coherent exposed rock begins on the long middle
                        // slope. Let it attain cliff scale there, within
                        // the existing maximum extent and site count.
                        float share=Smooth(.39f,.78f,fall.magnitude);
                        float massScale=Mathf.Lerp(strength,1,.61f*share);
                        float faceScale=Mathf.Lerp(cliff,1,.58f*share);
                        float length=(2.64f+3.05f*massScale+3.58f*faceScale)*Pick(.74f,1.24f);
                        Formation(p,fall,length,strength,fall.sqrMagnitude>.16f);
                    }
                }
            }
        }
    }
}
