#nullable enable
using UnityEngine;

namespace Crossing
{
    // CU-W01 promenade trees and CW-W01 orchard. Each crown grows from a
    // single branch end, leaving daylight between the arms of the tree.
    internal static class RidgeGrove
    {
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
                    if (paired>1 && exposed>0)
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
            if (ValleyTerrain.WindwardReach(map,lot)>0)
                YoungGrowth(growth,map,lot,pine,belt,tree.Radius,tree.Rise);
        }

        // The young cohort and a wind-thrown sapling share the standing
        // timber's species, wind envelope, visibility and removal lifetime.
        // Keep the entire bole inside the existing blocked compartment.
        private static void YoungGrowth(ValleyMesh leaves,RidgeMap map,
            (int X,int Y,int Width,int Depth) lot,string pine,Vector2 belt,float radius,float rise)
        {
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
                leaves.AddStand(pine,Matrix4x4.TRS(foot,turn,new Vector3(width,height,width)));
            }
            float vigor=.87f+.21f*Mathf.Abs(belt.y);
            Grow(-.64f,3.65f*vigor,3.76f,-.093f);
            Grow(-.37f,2.05f,2.43f,.14f);
            Grow(-.79f,1.23f,1.62f,-.16f);
            Grow(.75f,1.81f*vigor,2.24f,.18f);
            Grow(.68f,3.35f*vigor,1.43f,-1,true);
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
