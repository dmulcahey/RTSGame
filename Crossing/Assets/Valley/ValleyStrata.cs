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
                new(.687f,0f),new(.74f,-.27f),new(.63f,-.54f),new(.47f,-.705f),
                new(.146f,-.782f),new(.018f,-.725f),new(-.172f,-.77f),new(-.528f,-.725f),
                new(-.79f,0f),new(-.68f,.412f),new(-.54f,.61f),new(-.29f,.76f),
                new(.067f,.848f),new(.48f,.68f),new(.62f,.515f),new(.577f,.216f),
            },
            new Vector2[] // Split buttress
            {
                new(.6f,0f),new(.773f,-.24f),new(.68f,-.5f),new(.52f,-.604f),
                new(.044f,-.829f),new(-.222f,-.72f),new(-.515f,-.62f),new(-.66f,-.24f),
                new(-.759f,0f),new(-.697f,.39f),new(-.51f,.642f),new(-.29f,.817f),
                new(.032f,.709f),new(.446f,.66f),new(.627f,.488f),new(.734f,.266f),
            },
            new Vector2[] // Raking schist
            {
                new(.704f,0f),new(.551f,-.223f),new(.638f,-.435f),new(.271f,-.682f),
                new(.015f,-.735f),new(-.199f,-.741f),new(-.414f,-.698f),new(-.663f,-.319f),
                new(-.75f,0f),new(-.61f,.382f),new(-.381f,.637f),new(-.192f,.725f),
                new(.042f,.678f),new(.381f,.602f),new(.612f,.414f),new(.653f,.187f),
            },
        };

        // Worn silhouette of the nine exposed spokes (0..4 and 12..15).
        // The sharp break in the middle runs out at a different rate on each
        // flank and can disappear entirely before reaching the next joint.
        private static readonly Vector2[][] Returns=
        {
            new Vector2[] // Stepped sandstone shelf
            {
                new(.545f,0f),new(.612f,-.242f),new(.582f,-.433f),
                new(.27f,-.699f),new(.069f,-.746f),new(.072f,.676f),
                new(.356f,.616f),new(.603f,.472f),new(.674f,.253f),
            },
            new Vector2[] // Split buttress
            {
                new(.735f,0f),new(.616f,-.186f),new(.43f,-.433f),
                new(.255f,-.682f),new(.024f,-.729f),new(.081f,.756f),
                new(.411f,.712f),new(.577f,.484f),new(.623f,.237f),
            },
            new Vector2[] // Raking schist
            {
                new(.578f,0f),new(.637f,-.291f),new(.469f,-.458f),
                new(.344f,-.617f),new(.033f,-.722f),new(.036f,.762f),
                new(.422f,.571f),new(.647f,.373f),new(.621f,.222f),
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
                new(-.067f,.972f,1.038f),new(.138f,.932f,.88f),new(.241f,.824f,.947f),new(.392f,.896f,.886f),
                new(.727f,.79f,.831f),new(.861f,.593f,.493f),
            },
            new Vector3[] // Split buttress
            {
                new(-.823f,.499f,.488f),new(-.698f,.916f,.752f),new(-.39f,1f,.928f),new(-.241f,.973f,.89f),
                new(-.06f,.892f,.942f),new(.126f,.98f,1f),new(.363f,1.035f,.841f),new(.48f,.96f,.784f),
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
                float crease=profile==Profile.Erratic ? .55f : .825f;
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
            var profiles=Strata??=new ValleyMesh?[ValleyStrata.ProfileCount];
            (profiles[profile]??=new ValleyMesh()).AddStand(RidgeCollectors.Spill,pose);
        }
    }

    internal sealed partial class RidgePlanting
    {
        // Reuse normal visibility, shadow and reflection budgets. Separate
        // batch keys by native mesh set within the same kit and sector.
        internal void AddStrata(ValleyMesh?[] groups,Transform site,Material stone,ValleyStrata strata)
        {
            for(int f=0;f<groups.Length;f++)
                if(groups[f] is {} tile)AddPlants(tile,site,stone,null,strata.Levels[f]);
        }
    }
    internal static partial class ValleyTerrain
    {
        private sealed partial class Landscape
        {
            // Reuse the public ErodedBeds survey. Never query entities,
            // occupancy, a viewer's choices or game state during placement.
            private sealed class StrataField
            {
                private readonly RidgeMap map;
                private readonly ValleyMesh stone,foliage;
                private readonly Func<Vector3,float> ground;
                private readonly Func<Vector3,float,Vector3> descent;
                private readonly uint climate;
                private enum Mineral { Sandstone, Granite, Slate }
                private uint draw;
                private int profile,frame,stride;

                // Mineral controls the joint set, bedding, debris and the
                // world-space finish. A single outcrop must not stamp its
                // mineral's one mesh into every neighbouring fracture.
                private void BeginExposure(Vector3 p)
                {
                    uint h=JointKey(Mathf.RoundToInt(p.x*1000),Mathf.RoundToInt(p.z*1000))^climate;
                    profile=(int)(h%ValleyStrata.ProfileCount);
                    frame=(int)((h>>8)%ValleyStrata.FrameCount);
                    stride=(h&16)==0 ? 1 : ValleyStrata.ProfileCount-1;
                }
                private const float Water=ValleyFall.Water;

                internal StrataField(RidgeMap map,ValleyMesh stone,ValleyMesh foliage,Func<Vector3,float> ground,
                    Func<Vector3,float,Vector3> descent)
                {
                    this.map=map; this.stone=stone; this.foliage=foliage;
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
                    for(int i=0;i<count;i++)
                    {
                        float t=(i+Pick(.04f,.81f))/count;
                        float load=(1-t)*(1-t);
                        float size=span*(.104f+1.11f*load)*Pick(.79f,1.11f);
                        float lane=i==0 ? 0 : (i&1)!=0 ? .47f : -.31f;
                        float drift=bend*t*t+(lane+Pick(-.26f,.26f))*(.73f+.67f*t);
                        var q=p+span*(path*(t*reach*(.62f+.38f*t))+across*drift);
                        var fall=descent(q,.93f);
                        if(fall.sqrMagnitude>1.21f)continue;
                        if(i<2)
                        {
                            var wedge=granite ? StoneForm.Erratic :
                                mineral==Mineral.Slate ? StoneForm.Schist : StoneForm.Ledge;
                            float rise=granite ? .79f : .52f;
                            Fragment(q,Twist(axis,i==0 ? 17 : 42),size,rise*size,size*Pick(.62f,.92f),
                                Pick(-16,13),1,i==0 ? wedge : StoneForm.Split);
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
                    float sweep=Pick(.19f,.69f);
                    var axis=Vector3.Lerp(land,contour,sweep).normalized;
                    var slide=Vector3.Cross(axis,Vector3.up);
                    float side=Pick(0,1)<.5f ? 1 : -1;
                    float grade=Smooth(.11f,.84f,fall.magnitude);
                    float crown=.24f+.135f*grade+.063f*strength;
                    float throwAlong=side*Pick(.32f,.57f);
                    bool brittle=mineral==Mineral.Slate;
                    bool tor=mineral==Mineral.Granite && (profile&1)==0;
                    float lean=Pick(.48f,.69f)+.13f*strength+(brittle ? .073f : 0);
                    float width=Pick(.32f,.46f)+(tor ? .06f : 0);
                    float turn=16*folding+Pick(-15,15);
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

                    Return(crest,-throwAlong*.29f,-.12f,lean,crown,width,turn,brittle ? -12 : -6);
                    Return(tor ? StoneForm.Erratic : StoneForm.Split,throwAlong,.19f,
                        lean*Pick(.47f,.68f),crown*Pick(.57f,.93f),width*.68f,
                        turn+side*Pick(39,72),-11);
                    if(!wall && strength<.46f)return;
                    Return(brittle ? StoneForm.Ledge : StoneForm.Schist,-throwAlong,.28f,
                        lean*Pick(.43f,.67f),crown*.60f,width*.64f,turn-side*Pick(24,49),9);
                    // One scar with a tapering scatter. Keep a broken wet
                    // fringe even where the rest of the beach is submerged.
                    var toe=p+span*(slide*(.32f+.067f*folding)+axis*(.24f*side));
                    if(Floor(toe)<Water-.19f)toe=Vector3.Lerp(p,toe,.43f);
                    Talus(mineral,toe,axis,slide,span*Pick(.13f,.215f),wall ? 4 : 3);
                }

                // The outcrop is a skin over a surveyed shoulder. A
                // single centre contact on a convex edge leaves a black
                // floating tip. Fit both chords, including the fall line,
                // and retract a cleft where the ground rolls away.
                private bool Course(StoneForm shape,Vector3 q,Vector3 strike,Vector3 face,
                    float half,float rise,float width,out (Vector3 Axis,Vector3 Normal,Vector3 Size) bed)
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
                    void Proportion()
                    {
                        half=Mathf.Min(half,2.32f*width);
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
                    if(cliff>0)
                    {
                        half*=1-.24f*cliff;
                        width=Mathf.Min(width,half*(.85f-.19f*cliff));
                        rise=Mathf.Min(rise,width*(.56f+.09f*cliff));
                        var step=Vector3.Cross(axis,plane);
                        bool Seated(Vector3 edge,float depth)
                        {
                            var point=q+edge-plane*(depth*rise);
                            return point.y<=Floor(point)+.03f;
                        }
                        for(int pass=0;pass<2;pass++)
                        {
                            var ends=axis*(.79f*half);
                            var sides=step*(.66f*width);
                            var ledge=axis*(.58f*half);
                            var side=step*(.51f*width);
                            bool tips=Seated(ends,.33f) && Seated(-ends,.33f);
                            bool flanks=Seated(sides,.36f) && Seated(-sides,.36f);
                            bool supported=Seated(ledge+side,.42f) && Seated(ledge-side,.42f) &&
                                Seated(side-ledge,.42f) && Seated(-ledge-side,.42f);
                            if(tips && flanks && supported)break;
                            if(pass>0)return false;
                            half*=tips && supported ? .87f : .61f;
                            width*=flanks && supported ? .87f : .62f;
                            half=Mathf.Min(half,1.84f*width);
                            width=Mathf.Min(width,.83f*half);
                            rise=Mathf.Min(rise,.68f*width);
                        }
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

                // A broken spine replaces the lone head and random toe on
                // dry ground. The first plate is fitted to both survey chords.
                // Grow only from the surviving footprint. Leave a grass-filled
                // opening at the torn end; throw the displaced corner down
                // the fall line into a short, finer tail of the same mineral.
                private void Breakthrough(Vector3 p,Vector3 fall,Vector3 strike,Vector3 normal,
                    Mineral mineral,float span,float strength,float joint,float fold,float fault)
                {
                    float slope=Smooth(.038f,.38f,fall.magnitude);
                    float exposure=.34f*strength+.38f*joint+.28f*slope;
                    float extent=Mathf.Min(7.26f,span*(1.08f+.51f*joint));
                    bool slate=mineral==Mineral.Slate,granite=mineral==Mineral.Granite;
                    var main=slate ? StoneForm.Schist : granite ? StoneForm.Split : StoneForm.Ledge;
                    // Long low caps cross open grass. Taller blocks emerge
                    // against rising ground, never a freestanding wall.
                    float half=extent*(.52f+.19f*exposure);
                    float width=half*(granite ? .72f : slate ? .48f : .59f);
                    float height=Mathf.Min((.29f+.82f*slope)*(1+.35f*exposure),
                        width*(granite ? .55f : slate ? .40f : .48f));
                    if(!Course(main,p,strike,normal,half,height,width,out var body))return;
                    var axis=body.Axis;
                    var face=body.Normal;
                    var down=Vector3.Cross(axis,face);
                    if(Vector3.Dot(down,fall)<0){ down=-down; axis=-axis; }
                    float sign=Pick(0,1)<.5f ? 1 : -1;
                    var rib=axis*(sign*body.Size.x);
                    var flank=down*body.Size.z;
                    float turn=slate ? 7+9*fold : granite ? 35+21*fault : 18+14*fold;

                    void Plate(StoneForm shape,float along,float across,float angle,float length,
                        float thickness,float depth)
                    {
                        var q=p+along*rib+across*flank;
                        float level=Floor(q);
                        if(level<=Water+.29f || Mathf.Abs(level-q.y)*face.y>body.Size.y)return;
                        q.y=level;
                        Course(shape,q,Quaternion.AngleAxis(sign*angle,face)*axis,face,
                            body.Size.x*length,body.Size.y*thickness,body.Size.z*depth,out _);
                    }

                    // Granite breaks across the joint. Slate peels into
                    // parallel waning blades. Eroded sandstone steps back
                    // in benches, preserving a saddle between exposures.
                    Plate(granite ? StoneForm.Ledge : StoneForm.Split,
                        .97f+.28f*joint,.22f+.25f*fold,turn,.69f,.89f,.76f);
                    Plate(slate ? StoneForm.Ledge : StoneForm.Schist,
                        -.71f+.19f*fault,.72f+.18f*fold,-.65f*turn,.64f,.68f,.61f);
                    if(exposure>.51f)
                        Plate(main,granite ? -.47f : .56f,-.83f,.37f*turn,.73f,.69f,.51f);

                    var start=p+flank*(.86f+.28f*joint)+rib*(.32f-.39f*fold);
                    if(Floor(start)<=Water+.34f)return;
                    var flow=fall.sqrMagnitude>.0016f ? fall.normalized :
                        new Vector3(down.x,0,down.z).normalized;
                    var tangent=new Vector3(axis.x,0,axis.z).normalized;
                    float loose=Mathf.Min(body.Size.z*.58f,body.Size.y*1.04f);
                    Talus(mineral,start,tangent,flow,loose,exposure>.51f ? 4 : 2);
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
                    float split=Smooth(.43f,.72f,belt);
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
                    float fault=Mathf.Sin(.031f*along-.017f*across+.8f*Mathf.Cos(.007f*across));
                    if(!wall)
                    {
                        // Isolated weathered erratics still occupy pockets
                        // of drift. The same deposit over a resistant seam
                        // exposes a longer run of the underlying bed.
                        float drift=.54f*Mathf.Cos(.036f*across+1.31f*Mathf.Sin(.018f*along))
                            +.46f*Mathf.Sin(.015f*along-.012f*across);
                        if(fall.sqrMagnitude<.12f && drift>.24f && bedding.Exposure<.31f && p.y>Water+.31f)
                        {
                            float packing=Mathf.Max(strength,.18f+.71f*Smooth(.24f,.88f,drift));
                            Moraine(p,fall,new Vector3(rock.East,0,rock.North),span,packing);
                            return;
                        }
                        strike=bedding.Strike(rock,groundNormal,strike);
                        Breakthrough(p,fall,strike,groundNormal,mineral,span,strength,bedding.Exposure,fold,fault);
                        return;
                    }

                    // Continue the same seam into the steeper folded
                    // beds. Break the dip on cross-cut mineral contacts.
                    float dip=.27f+.23f*split+.14f*fault;
                    float warp=.31f*fold-.13f*split;
                    var layer=new Vector3(rock.North*dip+rock.East*warp,1,
                        rock.North*warp-rock.East*dip);
                    var seam=Vector3.Cross(layer,groundNormal);
                    if(Vector3.Dot(seam,strike)<0)seam=-seam;
                    strike=Vector3.Lerp(strike,seam.normalized,Smooth(.06f,.41f,seam.magnitude)).normalized;
                    var inclined=bedding.Strike(rock,groundNormal,strike);
                    strike=Vector3.Lerp(strike,inclined,.62f*bedding.Exposure).normalized;
                    var side=Pick(0,1)<.5f ? -1f : 1f;
                    float swell=Pick(.81f,1.14f);
                    float offset=Pick(-.22f,.24f);

                    // Set the resistant course first. Where the slope has
                    // rolled away the buried footprint can be much shorter
                    // than the original exposure. Grow from its actual ends.
                    bool slate=mineral==Mineral.Slate,granite=mineral==Mineral.Granite;
                    float stem=Smooth(-.56f,.67f,.62f*fold+.45f*fault+(granite ? .42f : slate ? .17f : -.38f));
                    float length=(granite ? .77f : slate ? .84f : .93f)+.083f*fault;
                    float breadth=(slate ? .48f : granite ? .62f : .50f)+.075f*fold;
                    float relief=(granite ? .32f : slate ? .267f : .245f)*swell;
                    var course=slate ? StoneForm.Schist : granite ? StoneForm.Split : StoneForm.Ledge;
                    if(!Course(course,p,strike,groundNormal,span*length,span*relief,span*breadth,out var root))
                    {
                        // A wide mass can overhang a tight turn. Keep the
                        // same measured support tests on one short course
                        // along the strongest fissures. Do not span the gap.
                        if(bedding.Exposure<.62f || strength<.32f)return;
                        span*=.59f;
                        if(!Course(course,p,strike,groundNormal,span*length,span*relief,span*breadth,out root))return;
                    }
                    strike=root.Axis;
                    groundNormal=root.Normal;
                    var run=Vector3.Cross(strike,groundNormal);
                    if(Vector3.Dot(run,fall)<0){ strike=-strike; run=-run; }
                    var rockSize=root.Size;

                    // The field fixes the fracture family. The measured
                    // shoulder fixes how much of each return survives. Turn
                    // the full bed frame, then seat the piece on fresh
                    // survey chords at that location.
                    void Return(StoneForm piece,float swing,float shift,float step,float reach,float width,float height)
                    {
                        var delta=strike*(rockSize.x*side*shift)+run*(rockSize.z*step);
                        var q=p+delta;
                        float h=Floor(q);
                        if(!float.IsFinite(h))return;
                        float rise=height*rockSize.y;
                        float gap=Mathf.Abs(h-q.y)*groundNormal.y;
                        if(gap>rise)q=p+delta*Mathf.Max(.48f,rise/gap);
                        var axis=Quaternion.AngleAxis(side*swing,groundNormal)*strike;
                        Course(piece,q,axis,groundNormal,rockSize.x*reach,rise,rockSize.z*width,out _);
                    }

                    // Granite breaks at crossing joints into a blunt nose
                    // and a steep return. Fissile rock continues down strike
                    // with a chipped, raking heel. Sandstone preserves a
                    // second offset bench until erosion opens a saddle.
                    if(granite)
                    {
                        Return(StoneForm.Ledge,32+36*stem,.71f+.16f*fold,.27f+.37f*fault,.65f,.66f,.97f);
                        Return(StoneForm.Split,-24-23*stem,-.72f+.16f*offset,.51f+.17f*fault,.51f,.53f,.78f);
                    }
                    else if(slate)
                    {
                        Return(StoneForm.Split,9+18*fault,1.04f-.14f*stem,.11f+.31f*fold,.60f,.71f,.89f);
                        Return(StoneForm.Ledge,-36+17*fault,-.74f+.19f*fold,.61f+.17f*stem,.51f,.50f,.69f);
                    }
                    else
                    {
                        Return(StoneForm.Split,14+25*stem,.87f+.13f*fold,.37f+.27f*fault,.55f,.66f,.91f);
                        Return(StoneForm.Schist,-16-19*stem,-.59f+.23f*fault,.81f+.17f*fold,.49f,.54f,.62f);
                    }
                    if(strength>.52f && p.y>Water+.59f*span)
                    {
                        float slip=granite ? .39f+.23f*fault : -.34f+.22f*fold;
                        Return(granite ? StoneForm.Schist : StoneForm.Split,
                            35*fold-21*fault,slip,.87f+.11f*stem,.27f,.27f,.51f);
                    }

                    // A single long stride used to skip a narrow gravel
                    // pocket and bury the entire fan under the water. Walk
                    // down the survey to the first rest or wet transition.
                    var foot=p+run*(rockSize.z*(.93f+.21f*fault))+strike*(rockSize.x*offset);
                    float toeHeight=Floor(foot);
                    if(toeHeight<Water+.12f)
                    {
                        float crestHeight=Floor(p);
                        if(!float.IsFinite(toeHeight) || crestHeight<=Water+.12f)return;
                        foot=Vector3.Lerp(p,foot,(crestHeight-Water-.12f)/(crestHeight-toeHeight));
                    }
                    var grade=descent(foot,1.6f);
                    for(int i=0;i<3 && grade.sqrMagnitude>.22f;i++)
                    {
                        float level=Floor(foot);
                        if(level<=Water+.18f)break;
                        float strideLength=Mathf.Min(.48f*span,(level-Water)/grade.magnitude);
                        var next=foot+grade.normalized*strideLength;
                        float lower=Floor(next);
                        if(!float.IsFinite(lower) || lower>=level)break;
                        float stop=Mathf.Max(Water+.12f,lower);
                        foot=Vector3.Lerp(foot,next,(level-stop)/(level-lower));
                        grade=descent(foot,1.6f);
                        if(lower<=Water+.12f)break;
                    }
                    if(Floor(foot)<=Water-1.5f || grade.sqrMagnitude>1.04f)return;
                    float apron=Mathf.Min(span*.31f,rockSize.z*Pick(.38f,.63f));
                    var tangent=new Vector3(strike.x,0,strike.z).normalized;
                    Talus(mineral,foot,tangent,grade.sqrMagnitude>.015f ? grade.normalized : fall.normalized,
                        apron,fall.sqrMagnitude>.57f && p.y>Water+.59f*span ? 6 : 3);

                }

                internal void Shoulder(Vector3 p,float strength)
                {
                    Seed(p,139);
                    var fall=descent(p,3.8f);
                    float cliff=Smooth(.24f,1.08f,fall.magnitude);
                    float length=Pick(2.84f,5.41f)*(.68f+.54f*strength+.74f*cliff);
                    Formation(p,fall,length,strength,fall.sqrMagnitude>.14f);
                    // Keep the wet sheltered pockets formerly under the
                    // static fans. Re-seat these roots on the real bed.
                    float wet=Hollow(map.Dress(p.x<0 ? 0 : 1),p.x,p.z);
                    var along=Vector3.Cross(Vector3.up,fall.normalized);
                    for(int i=0;i<3;i++)
                    {
                        if(Pick(0,1)>.31f+.38f*wet)continue;
                        var root=p+fall.normalized*(length*Pick(.57f,1.41f))+along*(length*Pick(-1,1));
                        root.y=Floor(root);
                        if(root.y<=Water || descent(root,.53f).sqrMagnitude>1.75f)continue;
                        string key=Pick(0,1)<.56f ? "NurseryGreen" : "StrandSedge";
                        var native=PlantEnvelope(key,map.Scale);
                        float wide=Pick(.31f,.84f)/native.Radius;
                        var size=new Vector3(wide,Pick(.24f,.61f)/native.Rise,wide*Pick(.48f,.91f));
                        foliage.AddStand(key,Matrix4x4.TRS(root-Up(.055f),Quaternion.Euler(0,Pick(0,360),0),size));
                    }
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

                // Recessed shale on the dry chart follows the picking mesh
                // to within 70 mm vertically. On a steep scarp little of that
                // relief survives perpendicular to the rock. Expose a broken
                // resistant course at the strongest rise behind each face.
                // Every limb is seated on its own chords of the public survey.
                internal void Scarp(Vector3 lip,Vector3 face,Vector3 low,Vector3 high,float grade)
                {
                    var rock=map.Geology;
                    float s=lip.x*rock.East+lip.z*rock.North+rock.Along;
                    float t=lip.x*rock.North-lip.z*rock.East+rock.Across;
                    float fold=Mathf.Sin(.182f*s+.09f*t+.37f*Mathf.Sin(.27f*t));
                    float split=Mathf.Cos(.294f*t-.19f*s+.72f*fold);
                    // Weather through the weak joints. The surviving lenses
                    // can cross cut boundaries and leave long open scarps.
                    if(.62f*fold*split+.38f*Mathf.Sin(.13f*t+.42f*fold)<.19f)return;
                    var p=Vector3.Lerp(low,high,.74f+.11f*fold);
                    p.y=Floor(p);
                    if(p.y<=Water+2.5f)return;
                    var fall=descent(p,1.35f);
                    if(fall.sqrMagnitude<1 || Vector3.Dot(fall,face)<.72f)return;
                    // Break across the local dip. A shelf backs into the
                    // wall and splinters along the joint on its upper side.
                    float pitch=.23f+.23f*split;
                    var sheet=new Vector3(rock.East*pitch+rock.North*.22f,1,
                        rock.North*pitch-rock.East*.22f);
                    var normal=(Vector3.up+fall).normalized;
                    var strike=Vector3.Cross(sheet,normal).normalized;
                    if(Vector3.Dot(Vector3.Cross(strike,normal),fall)<0)strike=-strike;
                    float mineral=Lithology(map,lip);
                    var body=mineral<.33f ? StoneForm.Ledge : mineral<.68f ? StoneForm.Split : StoneForm.Schist;
                    float wear=Smooth(ScarpRise,2.33f,grade);
                    float length=(2.34f+.64f*wear+.34f*split)*(.98f+.11f*fold);
                    BeginExposure(p);
                    if(!Course(body,p,strike,normal,length,length*(body==StoneForm.Schist ? .29f : .40f),
                        length*(body==StoneForm.Ledge ? .68f : .78f),out var root))return;
                    var run=Vector3.Cross(root.Axis,root.Normal);
                    void Flank(StoneForm piece,float shift,float step,float roll,float scale)
                    {
                        var q=p+root.Axis*(root.Size.x*shift)+run*(root.Size.z*step);
                        float h=Floor(q),radius=root.Size.x*scale;
                        if(h<=Water+1.2f || Mathf.Abs(q.y-h)*root.Normal.y>.43f*radius)return;
                        q.y=h;
                        var turn=Quaternion.AngleAxis(roll,root.Normal)*root.Axis;
                        Course(piece,q,turn,root.Normal,radius,radius*.48f,radius*.85f,out _);
                    }
                    float side=split>0 ? 1 : -1;
                    Flank(body==StoneForm.Split ? StoneForm.Ledge : StoneForm.Split,
                        side*(.77f+.17f*fold),.56f-.24f*split,side*(21+17*fold),.81f+.14f*split);
                    Flank(body==StoneForm.Schist ? StoneForm.Split : StoneForm.Schist,
                        -side*(.19f+.16f*split),-1.23f+.17f*fold,-side*(17+26*split),1.03f-.24f*fold);
                    if(wear>.53f)
                        Flank(body==StoneForm.Schist ? StoneForm.Ledge : StoneForm.Split,
                            side*(.43f+.15f*split),-1.85f+.21f*fold,side*(53-23*split),.66f);
                }

                internal const float ScarpRise=1.12f; // metres gained per horizontal metre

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

                internal void Strand(Vector3 p,float exposure)
                {
                    Seed(p,197);
                    var fall=descent(p,2.14f);
                    if(fall.sqrMagnitude<.001f)return;
                    // Preserve stretches of bare alluvium, including entire
                    // bends. Adjacent bars compete under a common erosion
                    // field. Within a resistant reach, run obliquely across
                    // the tide and vary burial with the actual sounding.
                    float fold=Mathf.PerlinNoise(67+.036f*p.x-.021f*p.z,31+.029f*p.z+.012f*p.x);
                    float strength=Smooth(.37f,.67f,fold)*Smooth(.47f,.78f,exposure);
                    if(Pick(0,1)>.025f+.87f*strength)return;
                    var down=fall.normalized;
                    float length=Pick(2.48f,5.23f)*(.85f+.54f*strength);
                    float offset=Mathf.Clamp((Floor(p)-Water)/fall.magnitude,-1.1f,4.1f);
                    var axis=Twist(down,47);
                    var root=p+down*offset-axis*(length*Pick(.17f,.96f));
                    // A bar may run into the base of a cliff. Let the
                    // parent outcrop own that steep return.
                    var slope=descent(root,2.14f);
                    if(slope.sqrMagnitude>.23f)return;
                    Formation(root,slope,length,strength,false);
                    if(strength<.55f)return;
                    var toe=root+axis*(length*.78f);
                    Fragment(toe,axis,length*Pick(.45f,.89f),length*Pick(.22f,.39f),
                        length*Pick(.26f,.44f),Pick(-13,18),.51f);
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
                        float best=0;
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
                            if(resistance<=best)continue;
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
