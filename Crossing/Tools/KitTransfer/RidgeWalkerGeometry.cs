#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // Stage this file in the player assembly during the isolated asset transfer.
    // The six native meshes keep the same rig as WalkerPose.hlsl.
    public static class RidgeWalkerGeometry
    {
        public static Mesh TakePatrol(int lod)
        {
            if ((uint)lod>2) throw new ArgumentOutOfRangeException(nameof(lod));
            var mesh = new WalkerMesh(lod).PatrolChassis();
            mesh.name = "PatrolCU_LOD" + lod;
            return mesh;
        }

        public static Mesh Take(bool farShore, int lod)
        {
            string name = WalkerFactory.RidgeName(farShore,lod);
            var mesh = new WalkerMesh(lod).RidgeChassis(farShore);
            mesh.name = name;
            return mesh;
        }
    }

    internal sealed partial class WalkerMesh
    {
        // Painted accepts the authored albedo on both parties. Treatment.Body
        // is reserved for the recovery scene's ochre overhaul shader.
        private static readonly Finish Ivory = new(0xe7e6e0,.41f,kind:Treatment.Painted);
        private static readonly Finish Pearl = new(0xc2c7ca,.53f,kind:Treatment.Painted);
        private static readonly Finish China = new(0xfffbef,.32f,kind:Treatment.Painted);
        private static readonly Finish Cobalt = new(0x174394,.37f,kind:Treatment.Painted);
        private static readonly Finish Sapphire = new(0x295dce,.108f,.25f,light:.084f);
        private static readonly Finish DeepBlue = new(0x0d2051,.119f,.21f);
        private static readonly Finish Basalt = new(0x363533,.79f,.09f,kind:Treatment.Painted);
        private static readonly Finish Ash = new(0x575552,.68f,.1f,kind:Treatment.Painted);
        private static readonly Finish Feldspar = new(0xbeb3a2,.59f,kind:Treatment.Painted);
        private static readonly Finish Brass = new(0xd89843,.33f,.76f);
        private static readonly Finish Bond = new(0x965823,.43f,.81f);
        private static readonly Finish Wire = new(0xe49055,.33f,.75f);
        private static readonly Finish Amber = new(0xffaa32,.147f,light:2.03f);
        private static readonly Finish Quartz = new(0xffdfa4,.134f,light:1.75f);

        internal Mesh RidgeChassis(bool shore)
        {
            if (lod==2) RidgeSilhouette(shore);
            else
            {
                RidgeSpine(shore);
                if (shore) CableBay();
                else ReturnCage();
                RidgeBearing(shore);
                Bind(Joint.Head);
                if (shore) Prow();
                else Visor();
                for (int side=-1;side<=1;side+=2)
                for (int fore=-1;fore<=1;fore+=2)
                    BuildLeg(side,fore,shore ? SplitGuard : ShortGuard,shore ? Basalt : Ivory);
            }
            return FinishMesh();
        }

        // Plan width, transverse rake and crease height change independently
        // along Z. The upper shoulders are separate facets from the lower return.
        private readonly struct Frame
        {
            internal readonly float Z;
            private readonly float width, low, high, bevel, drop, axis;

            internal Frame(float z,float halfWidth,float bottom,float top,float chamfer,
                           float depth,float x=0)
            {
                Z=z; width=halfWidth; low=bottom; high=top;
                bevel=chamfer; drop=depth; axis=x;
            }

            internal Vector3[] Ring()
            {
                if (!(width>bevel && bevel>0 && drop>0 && high-low>drop))
                    throw new InvalidOperationException("Invalid walker section");
                float lower = Mathf.Min(.67f*drop,(high-low-drop)*.6f);
                float turn = Mathf.Min(.59f*bevel,.33f*width);
                return new Vector3[] {
                    new(axis+width, high-drop, Z), new(axis+width-bevel, high, Z),
                    new(axis-width+bevel, high, Z), new(axis-width, high-drop, Z),
                    new(axis-width, low+lower, Z), new(axis-width+turn, low, Z),
                    new(axis+width-turn, low, Z), new(axis+width, low+lower, Z)
                };
            }
        }

        // Each folded face gets its own flat normal. Split twisted sheets at
        // the crease rather than smoothing a concave silhouette into a box.
        private void Facet(Vector3 a,Vector3 b,Vector3 c,Finish paint,float stress=0)
        {
            var normal = Vector3.Cross(b-a,c-a);
            if (normal.sqrMagnitude<1e-16f)
                throw new InvalidOperationException("Collapsed walker facet");
            normal /= normal.magnitude;
            int first=Vertex(a,normal,paint,stress);
            Vertex(b,normal,paint,stress);
            Vertex(c,normal,paint,stress);
            Triangle(first,first+1,first+2);
        }

        private void Fold(Finish upper,Finish bevel,Finish side,Finish liner,params Frame[] sections) =>
            Skin(false,upper,bevel,side,liner,sections);

        private void Skin(bool glazed,Finish upper,Finish bevel,Finish side,Finish liner,params Frame[] sections)
        {
            if (sections[0].Z>sections[1].Z) Array.Reverse(sections);
            Vector3[] from=sections[0].Ring();
            for (int i=1;i<7;i++) Facet(from[0],from[i+1],from[i],side,.12f);
            for (int k=1;k<sections.Length;k++)
            {
                if (sections[k].Z<=sections[k-1].Z)
                    throw new InvalidOperationException("Out-of-order walker sections");
                Vector3[] to=sections[k].Ring();
                for (int i=0;i<8;i++)
                {
                    int j=(i+1)&7;
                    if (glazed && (i==0 || i==2))
                    {
                        Wrap(from[i],from[j],to[i],to[j],k==1,k==sections.Length-1);
                        continue;
                    }
                    var finish = i switch { 1 => upper, 0 or 2 => bevel, 3 or 7 => side, _ => liner };
                    float wear = i==0 || i==2 ? .51f : i==4 || i==6 ? .32f : .045f;
                    Facet(from[i],from[j],to[j],finish,wear);
                    Facet(from[i],to[j],to[i],finish,wear);
                }
                from=to;
            }
            for (int i=1;i<7;i++) Facet(from[0],from[i],from[i+1],side,.12f);
        }

        // The rolled ceramic shoulder wraps over a recessed optical strip.
        // Keep a dark land at each edge. Several real reflection planes turn
        // the sky across the visor, tapering flush at the two sealed ends.
        private static Vector3 ArcPoint(Vector3 a,Vector3 b,float t,bool flush)
        {
            var p=Vector3.Lerp(a,b,t);
            if (flush) return p;
            var crown=new Vector3(Mathf.Sign(a.x)*Mathf.Abs(a.x-b.x),Mathf.Abs(a.y-b.y),0);
            return p+.84f*t*(1-t)*crown;
        }

        private void Wrap(Vector3 a,Vector3 b,Vector3 c,Vector3 d,bool rear,bool front)
        {
            int steps=lod==0 ? 8 : 4;
            var left=a;
            var right=c;
            for(int step=1;step<=steps;step++)
            {
                float t=step/(float)steps;
                var next=ArcPoint(a,b,t,rear);
                var across=ArcPoint(c,d,t,front);
                var finish=step==1 || step==steps ? DeepBlue : Sapphire;
                Facet(left,next,across,finish);
                Facet(left,across,right,finish);
                left=next;
                right=across;
            }
        }

        internal Mesh PatrolChassis()
        {
            // CU-N12. Reuse the analytic light legs and their four actual
            // hinges. The fixed bow replaces the movable survey visor.
            if (lod==2) RidgeClips(false);
            else RidgeSpine(false,true);
            PatrolDeck();
            if (lod==2) SilhouetteLegs(false,Ivory,Pearl,Cobalt);
            else
                for(int side=-1;side<=1;side+=2)
                for(int fore=-1;fore<=1;fore+=2)
                    BuildLeg(side,fore,PatrolGuard,Ivory);
            return FinishMesh();
        }

        private void PatrolGuard(Vector3 hip,int side,int fore)
            => ShortGuard(hip,side,fore,true);

        private void PatrolDeck()
        {
            // Taper the whole deck into a low chin. The outboard forward
            // corners sit behind the two angled, ground-fixed hold screens.
            Fold(Ivory,China,Pearl,Carbon,
                new(-.842f,.192f,.897f,.995f,.035f,.027f),
                new(-.741f,.308f,.852f,1.021f,.061f,.046f),
                new(-.514f,.354f,.846f,1.044f,.068f,.048f),
                new(-.206f,.370f,.853f,1.048f,.057f,.045f),
                new( .096f,.354f,.856f,1.043f,.062f,.039f),
                new( .288f,.301f,.873f,1.020f,.059f,.044f),
                new( .399f,.241f,.870f,.981f,.059f,.029f),
                new( .475f,.149f,.849f,.941f,.041f,.026f),
                new( .522f,.061f,.846f,.906f,.022f,.016f));
            // Keep the centre boss, both clamping faces and the entire
            // rotating bearing free. The fixed coaming seats under its rim.
            PatrolShoulder();
            Fold(Seal,Carbon,Seal,Seal,
                new(.493f,.110f,.850f,.893f,.019f,.008f),
                new(.521f,.088f,.851f,.891f,.017f,.008f),
                new(.531f,.056f,.854f,.887f,.011f,.007f));
            Panel(new Vector3(0,.871f,.532f),new Vector3(.092f,.016f,.009f),Sapphire);
        }

        // The shoulder rolls out of the rear shell and narrows towards
        // the race. Preserve a dark break below the independent raised guard.
        private void PatrolShoulder()
        {
            int steps=lod==0 ? 24 : lod==1 ? 14 : 8;
            var section=new (float width,float reach,float y,Finish coat)[]
            {
                (.325f,.545f,.947f,Pearl),
                (.327f,.533f,1.022f,Ivory),
                (.306f,.473f,1.131f,China),
                (.277f,.365f,1.187f,Ivory),
                (.247f,.254f,1.208f,Carbon),
                (.241f,.241f,1.228f,Alloy),
                (.222f,.222f,1.228f,Seal),
                (.222f,.222f,.997f,Seal)
            };
            Vector3 At(int i,int k)
            {
                var cut=section[k];
                float a=(i%steps)*2*Mathf.PI/steps;
                return new Vector3(cut.width*Mathf.Cos(a),cut.y,-.152f-cut.reach*Mathf.Sin(a));
            }
            for(int i=0;i<steps;i++)
            for(int k=0;k<section.Length-1;k++)
            {
                var a=At(i,k);
                var b=At(i+1,k);
                var c=At(i+1,k+1);
                var d=At(i,k+1);
                Facet(a,b,c,section[k].coat);
                Facet(a,c,d,section[k].coat);
            }
        }

        private void RidgeSpine(bool shore,bool patrol=false)
        {
            // Narrow keel leaves the upper cylinders and a through-opening
            // visible between each pair of hips. A different chin pitch follows
            // each sensor, below the gimbal's sweep.
            Fold(Carbon,shore ? Ash : Pearl,Seal,Carbon,
                new(-.491f,.183f,.629f,.847f,.042f,.045f),
                new(-.311f,.248f,.569f,.892f,.054f,.049f),
                new(-.045f,.195f,.594f,.865f,.047f,.051f),
                new( .318f,.237f,.586f,.888f,.062f,.063f),
                new(patrol ? .478f : shore ? .554f : .598f,patrol ? .112f : shore ? .096f : .143f,
                    .677f,shore ? .779f : .828f,.034f,.023f));
            Fold(shore ? Basalt : Ivory,shore ? Ash : Pearl,Carbon,Seal,
                new(-.425f,.164f,.828f,.958f,.038f,.03f),
                new(-.247f,.224f,.804f,1.018f,.047f,.042f),
                new(-.096f,.208f,.809f,1.026f,.042f,.044f),
                new( .096f,.171f,.849f,.937f,.027f,.018f));
            // These datums mate to the two feet and centre boss of every kit.
            // Keep their actual top faces at all three levels.
            RidgeClips(shore);

            for (int side=-1;side<=1;side+=2)
            {
                var axis=Vector3.right*side;
                var chamber=new Vector3(side*.208f,.742f,-.015f);
                Rod(chamber+new Vector3(0,.036f,-.222f),chamber+new Vector3(0,.036f,.225f),
                    .037f,shore ? Bond : Piston,lod==0 ? 12 : 5);
                if (lod!=0) continue;
                for (int end=-1;end<=1;end+=2)
                {
                    var pin=chamber+new Vector3(.019f*side,.036f,end*.136f);
                    Drum(pin,.046f,.037f,Seal,null,14,.004f);
                    Drum(pin+Vector3.forward*(.015f*end),.048f,.008f,Brass,null,14);
                    Socket(pin+axis*.046f,Outboard(side),.012f);
                }
                Tube(chamber+new Vector3(.004f*side,.084f,-.21f),
                     chamber+new Vector3(.121f*side,-.104f,-.135f),
                     chamber+new Vector3(.121f*side,-.104f,.108f),
                     chamber+new Vector3(.006f*side,.11f,.22f),.016f,Loom,10,8);
                Tube(chamber+new Vector3(0,.07f,-.169f),
                     chamber+new Vector3(.096f*side,-.034f,-.106f),
                     chamber+new Vector3(.096f*side,-.034f,.091f),
                     chamber+new Vector3(0,.084f,.17f),.009f,shore ? Copper : Alloy,9,6);
            }
        }

        private void RidgeClips(bool shore)
        {
            var seat=new Vector3(0,1.0255f,-.152f);
            Panel(seat,new Vector3(.186f,.062f,.207f),Seal);
            for (int side=-1;side<=1;side+=2)
            {
                Vector3 foot=new(.154f*side,1.0355f,-.152f);
                Panel(foot,new Vector3(.074f,.091f,.084f),shore ? Brass : Alloy);
                if(lod!=0) continue;
                Panel(foot+Vector3.down*.028f,new Vector3(.091f,.042f,.155f),Carbon,.009f);
                Socket(foot+Vector3.right*(side*.037f),Outboard(side),.009f);
            }
        }

        private void RidgeBearing(bool shore)
        {
            // Pivot shared by the analytic scan in WalkerPose.hlsl.
            var axis=new Vector3(0,.895f,.307f);
            int n=lod==0 ? 22 : 7;
            Drum(axis,.146f,.119f,Carbon,Upright,n,lod==0 ? .009f : 0);
            Drum(axis+Vector3.up*.067f,.117f,.052f,shore ? Brass : Alloy,Upright,n);
            if (lod!=0) return;
            Drum(axis+Vector3.up*.024f,.155f,.018f,Seal,Upright,24,.004f);
            for(int i=0;i<12;i++)
            {
                float t=i*(Mathf.PI/6);
                Socket(axis+new Vector3(.133f*Mathf.Cos(t),.060f,.133f*Mathf.Sin(t)),
                    Upright,.007f);
            }
        }

        // Bearings terminate under the guards, exposed at the outer face.
        // Link arms meet the shock's fixed eye at the published rig point.
        private void Journal(Vector3 hip,int side,int fore,Finish rim)
        {
            var axis=Vector3.right*side;
            Drum(hip-axis*.109f,.102f,.203f,Seal,Across,lod==0 ? 16 : 7);
            Drum(hip-axis*.068f,.121f,.039f,rim,Across,lod==0 ? 16 : 7);
            if (lod!=0) return;
            var eye=new Vector3(.357f*side,.722f,.145f*fore);
            Rod(eye,hip-axis*.079f,.041f,Carbon);
            Rod(eye,new Vector3(side*.191f,.779f,fore*.144f),.027f,rim);
        }

        // CU-M01 and CU-Y44. The streamlined fairing is scalloped back to
        // leave the moving joint exposed. Shorten the return on the rear pair.
        private void ShortGuard(Vector3 hip,int side,int fore)
            => ShortGuard(hip,side,fore,false);

        private void ShortGuard(Vector3 hip,int side,int fore,bool patrol)
        {
            Journal(hip,side,fore,Alloy);
            float end = fore==1 ? (patrol ? .405f : .506f) : .439f;
            Fold(Ivory,China,Pearl,Seal,
                new(.204f*fore,.067f,.824f,.896f,.024f,.023f,.264f*side),
                new(.318f*fore,.112f,.84f,.961f,.035f,.046f,.304f*side),
                new((patrol && fore==1 ? .360f : .385f)*fore,.09f,.843f,.939f,.031f,.033f,.308f*side),
                new(end*fore,.036f,.82f,.877f,.013f,.017f,.271f*side));
            if(lod!=0) return;
            Drum(hip-Vector3.right*(.107f*side),.13f,.021f,Cobalt,Across,18,.003f);
            var cheek=new Vector3(side*.409f,.89f,.323f*fore);
            Socket(cheek,Outboard(side),.009f);
            var spine=new Vector3(side*.307f,.945f,.345f*fore);
            var slope=Quaternion.AngleAxis(fore*18,Vector3.right);
            Panel(spine+Vector3.up*.007f,new Vector3(.051f,.01f,.071f),Cobalt,0,slope);
            for(int i=-1;i<=1;i+=2)
                Socket(spine+new Vector3(side*i*.037f,.006f,0),slope*Upright,.006f);
        }

        // FS-M01 and FS-Y38. Two stepped shields on each independently
        // exposed hinge, separated by a warm, recessed bearing and dark slot.
        private void SplitGuard(Vector3 hip,int side,int fore)
        {
            Journal(hip,side,fore,Brass);
            float outer = fore==1 ? .571f : .535f;
            Fold(Basalt,Ash,Basalt,Seal,
                new(.144f*fore,.059f,.758f,.888f,.026f,.036f,side*.264f),
                new(.238f*fore,.135f,.824f,1.011f,.047f,.056f,side*.348f),
                new(.307f*fore,.124f,.905f,1.034f,.037f,.04f,side*.381f));
            Fold(Ash,Basalt,Basalt,Seal,
                new(.338f*fore,.106f,.875f,.993f,.027f,.04f,side*.413f),
                new(.437f*fore,.127f,.797f,.969f,.042f,.046f,side*.389f),
                new(outer*fore,.061f,.724f,.816f,.022f,.032f,side*.356f));
            Drum(new Vector3(side*.386f,.894f,fore*.322f),.043f,.179f,
                Brass,Across,lod==0 ? 14 : 6,lod==0 ? .005f : 0);
            if(lod!=0) return;
            for(int i=-1;i<=1;i+=2)
            {
                var a=new Vector3(side*(.376f+i*.054f),1.028f,.294f*fore);
                Socket(a,Upright,.008f);
                var b=new Vector3(side*(.405f+i*.057f),.981f,.391f*fore);
                Socket(b,Quaternion.AngleAxis(fore*14,Vector3.right)*Upright,.008f);
            }
            var cap=new Vector3(side*.476f,.894f,fore*.322f);
            Bezel(cap,Outboard(side),.042f,.023f,.013f,Bond,12);
            Socket(cap+Vector3.right*(side*.005f),Outboard(side),.012f);
            var badge=new Vector3(side*.383f,.943f,.462f*fore);
            Panel(badge,new Vector3(.092f,.008f,.026f),Brass,0,
                Quaternion.AngleAxis(fore*49,Vector3.right));
        }

        // CU-Y41/44/46, the open spars below the removable payload. There
        // is no load drawn here. The issued tray and real inventory ride above.
        private void ReturnCage()
        {
            Fold(Pearl,Ivory,Cobalt,Seal,
                new(-.592f,.257f,.847f,.913f,.036f,.023f),
                new(-.496f,.332f,.77f,.921f,.042f,.047f),
                new(-.286f,.311f,.824f,.911f,.041f,.026f));
            int count=lod==0 ? 10 : 5;
            const float x=.287f;
            for(int s=-1;s<=1;s+=2)
            {
                var end=new Vector3(x*s,1.018f,-.509f);
                var start=new Vector3(x*s,1.018f,.039f);
                Rod(start,end,.016f,Brass,count);
                Rod(end,end+new Vector3(-s*.04f,-.122f,-.028f),.02f,Ivory,count);
                Rod(start,start+new Vector3(-s*.087f,-.177f,.017f),.019f,Ivory,count);
                if(lod!=0) continue;
                Rod(end+Vector3.down*.066f,start+Vector3.down*.066f,.008f,Alloy,7);
                for (int k=0;k<2;k++)
                {
                    var upper=Vector3.Lerp(start,end,.261f+k*.39f);
                    var lower=upper+new Vector3(-.077f*s,-.149f,-.088f);
                    Rod(lower,upper,.013f,Cobalt,8);
                    Drum(upper,.023f,.032f,Bond,Upright,12,.003f);
                    Socket(upper+Vector3.up*.016f,Upright,.008f);
                }
            }
            Rod(new Vector3(x,1.018f,-.509f),new Vector3(-x,1.018f,-.509f),.016f,Brass,count);
            if (lod!=0) return;
            var stern=new Vector3(0,.879f,-.594f);
            Panel(stern,new Vector3(.318f,.052f,.015f),Seal,.012f);
            Mark(stern+Vector3.back*.008f,Vector3.left*.084f,Vector3.up*.022f,Identification);
            for(int s=-1;s<=1;s+=2)
            {
                var lamp=stern+Vector3.right*(s*.203f);
                Panel(lamp,new Vector3(.077f,.034f,.009f),Pearl,.007f);
                Panel(lamp+Vector3.back*.005f,new Vector3(.062f,.014f,.005f),Marker,.005f);
            }
        }

        // Expose the old extraction winch below the deck. This short fixed
        // winding is separate from the taller, removable FS-M01 ammunition reel.
        private void CableBay()
        {
            bool close=lod==0;
            var hub=new Vector3(0,.82f,-.568f);
            Drum(hub,.089f,.312f,close ? Bond : Wire,Across,close ? 22 : 8);
            for(int s=-1;s<=1;s+=2)
            {
                var edge=Vector3.right*s;
                Fold(Basalt,Ash,Feldspar,Seal,
                    new(-.682f,.035f,.766f,.877f,.014f,.036f,.21f*s),
                    new(-.557f,.064f,.703f,.961f,.019f,.068f,.217f*s),
                    new(-.367f,.051f,.774f,.907f,.021f,.049f,.17f*s));
                Drum(hub+edge*.161f,.114f,.025f,Brass,Across,close ? 18 : 7,close ? .004f : 0);
                if (!close) continue;
                Drum(hub+edge*.206f,.041f,.162f,Alloy,Across,12);
                Bezel(hub+edge*.284f,Outboard(s),.055f,.028f,.013f,Bond,16);
                Socket(hub+edge*.287f,Outboard(s),.017f);
            }
            if (!close) return;
            // Two half turns of one continuous helix per winding. Both ends
            // terminate at the inside faces of the spool cheeks.
            for(int turn=0;turn<16;turn++)
            {
                Vector3 top=hub+new Vector3(-.148f+.0185f*turn,.093f,0);
                var bottom=top+new Vector3(.00925f,-.186f,0);
                var next=top+Vector3.right*.0185f;
                Vector3 back=Vector3.back*.124f;
                Tube(top,top+back,bottom+back,bottom,.009f,Wire,7,6);
                Tube(bottom,bottom-back,next-back,next,.009f,Wire,7,6);
            }
            Rod(hub+new Vector3(-.193f,-.038f,-.122f),
                hub+new Vector3(.193f,-.038f,-.122f),.012f,Fastener,12);
        }

        // CU-M01, CU-Y44 and CU-Y46. One raked porcelain brow. The visor
        // follows the descending shoulders, with a dark return at either end.
        private void Visor()
        {
            Fold(Pearl,Ivory,Pearl,Seal,
                new(.149f,.148f,.992f,1.108f,.03f,.028f),
                new(.261f,.209f,.949f,1.122f,.048f,.047f),
                new(.514f,.212f,.902f,1.065f,.039f,.028f),
                new(.682f,.164f,.924f,1.009f,.021f,.014f));
            Skin(true,China,Sapphire,Ivory,DeepBlue,
                new(.154f,.149f,1.043f,1.147f,.058f,.057f),
                new(.248f,.204f,1.048f,1.195f,.107f,.095f),
                new(.408f,.223f,1.009f,1.155f,.111f,.091f),
                new(.585f,.194f,.972f,1.075f,.04f,.049f),
                new(.688f,.164f,.957f,1.023f,.019f,.027f));
            // Warm slit with a deep corner return at the end of the snout.
            Panel(new Vector3(0,.968f,.687f),new Vector3(.307f,.064f,.019f),Seal,lod==0 ? .013f : 0);
            Panel(new Vector3(0,.971f,.697f),new Vector3(.235f,.023f,.006f),Quartz,lod==0 ? .006f : 0);
            if(lod!=0) return;
            for(int s=-1;s<=1;s+=2)
            {
                var axis=Vector3.right*s;
                var outside=Outboard(s);
                // Sweep the lower window seal along the actual three creases.
                var a=new Vector3(s*.149f,1.090f,.154f);
                var b=new Vector3(s*.204f,1.100f,.248f);
                var c=new Vector3(s*.223f,1.064f,.408f);
                var d=new Vector3(s*.194f,1.026f,.585f);
                Rod(a,b,.006f,DeepBlue,6);
                Rod(b,c,.006f,DeepBlue,6);
                Rod(c,d,.006f,DeepBlue,6);
                Vector3 rim=new(s*.112f,1.155f,.408f);
                for(int j=0;j<4;j++)
                    Rod(ArcPoint(c,rim,.25f*j,false),ArcPoint(c,rim,.25f*(j+1),false),.004f,DeepBlue,6);
                var pivot=new Vector3(s*.221f,1.021f,.364f);
                Bezel(pivot,outside,.036f,.024f,.009f,Fastener,14);
                Drum(pivot+axis*.005f,.024f,.014f,DeepBlue,outside,12);
                Socket(pivot+axis*.012f,outside,.009f);
                var lamp=new Vector3(.132f*s,.969f,.696f);
                Bezel(lamp,Quaternion.identity,.014f,.009f,.005f,Brass,12);
                Drum(lamp+Vector3.forward*.003f,.008f,.007f,Ice,null,10);
                var intake=new Vector3(.211f*s,.98f,.464f);
                Panel(intake,new Vector3(.082f,.059f,.009f),Seal,.009f,outside);
                for(int i=-1;i<=1;i++)
                    Panel(intake+axis*.005f+Vector3.up*(i*.015f),new Vector3(.062f,.005f,.005f),
                        Alloy,0,outside);
            }
            // On the forward incline the enamel around the air return is
            // continuous. The cut line sits parallel to its sloping plane.
            var tilt=Quaternion.AngleAxis(24.3f,Vector3.right);
            Vector3 roof=new(0,1.116f,.501f);
            Panel(roof,new Vector3(.122f,.012f,.068f),Seal,.004f,tilt);
            for(int i=-1;i<=1;i++)
                Panel(roof+tilt*new Vector3(0,.007f,.016f*i),new Vector3(.107f,.004f,.007f),
                    Alloy,0,tilt);
        }

        // FS-M01. The two overlaid cheek plates remain separated from the
        // spine down to the single deep amber port at the point of the prow.
        private void Prow()
        {
            Fold(Ash,Basalt,Basalt,Seal,
                new(.143f,.139f,.991f,1.092f,.038f,.039f),
                new(.263f,.204f,.907f,1.129f,.058f,.051f),
                new(.419f,.189f,.859f,1.103f,.054f,.062f),
                new(.692f,.097f,.834f,.993f,.021f,.026f));
            Fold(Ash,Basalt,Basalt,Seal,
                new(.181f,.083f,1.063f,1.14f,.014f,.025f),
                new(.294f,.103f,1.101f,1.174f,.019f,.022f),
                new(.481f,.078f,1.051f,1.113f,.021f,.026f),
                new(.691f,.073f,.971f,1.013f,.012f,.012f));
            for(int s=-1;s<=1;s+=2)
            {
                Fold(Basalt,Ash,Basalt,Seal,
                    new(.218f,.058f,.972f,1.09f,.027f,.032f,s*.139f),
                    new(.338f,.066f,.914f,1.135f,.028f,.060f,s*.161f),
                    new(.498f,.06f,.903f,1.057f,.025f,.045f,s*.141f));
                Fold(Ash,Basalt,Ash,Seal,
                    new(.475f,.061f,.887f,1.031f,.018f,.044f,s*.15f),
                    new(.607f,.048f,.848f,1.019f,.026f,.056f,s*.122f),
                    new(.695f,.023f,.856f,.977f,.009f,.031f,s*.092f));
                if (lod!=0) continue;
                var rim=new Vector3(s*.216f,1.016f,.374f);
                Bezel(rim,Outboard(s),.045f,.023f,.015f,Bond,16);
                Drum(rim+Vector3.right*(s*.012f),.022f,.011f,Brass,Across,12);
                Socket(rim+Vector3.right*(s*.017f),Outboard(s),.009f);
                foreach(float x in new[]{.137f,.179f})
                    Socket(new Vector3(s*x,1.129f,.355f),Quaternion.AngleAxis(26f,Vector3.right)*Upright,.006f);
                var line=new Vector3(s*.075f,1.094f,.362f);
                Rod(line,new Vector3(s*.055f,1.002f,.671f),.005f,Bond,6);
            }
            Vector3 glass = new(0,.918f,.693f);
            if (lod==0)
            {
                // Recess the emitting lens in an actual dark bore. Keep the
                // outer brass lip visible from the command camera at a rake.
                Bezel(glass,Quaternion.identity,.084f,.061f,.039f,Seal,24);
                Bezel(glass+Vector3.forward*.023f,Quaternion.identity,.086f,.069f,.017f,Brass,24);
                Bezel(glass+Vector3.forward*.004f,Quaternion.identity,.061f,.048f,.019f,Bond,20);
                Drum(glass+Vector3.forward*.008f,.051f,.017f,Amber,null,24,.005f);
                Drum(glass+Vector3.forward*.016f,.027f,.008f,Quartz,null,18,.003f);
                var slope=Quaternion.AngleAxis(15.2f,Vector3.right);
                for(int i=0;i<4;i++)
                {
                    var lip=new Vector3(0,1.161f,.349f)+slope*Vector3.forward*(.022f*i);
                    Panel(lip,new Vector3(.108f,.009f,.014f),Seal,0,slope);
                    Panel(lip+slope*Vector3.up*.004f,new Vector3(.09f,.006f,.007f),Bond,0,slope);
                }
            }
            else
            {
                Drum(glass+Vector3.forward*.012f,.082f,.035f,Brass,null,8);
                Drum(glass+Vector3.forward*.032f,.054f,.014f,Amber,null,8);
            }
        }

        // At strategic size use the true footprint and a small number of
        // creases. Joint.w retains the shader's original static far pose.
        // The four feet remain separated from each other and from the keel.
        private void RidgeSilhouette(bool shore)
        {
            Finish roof=shore ? Ash : Ivory;
            Finish edge=shore ? Brass : Cobalt;
            Finish cut=shore ? Basalt : Pearl;
            Vector3[] ProfileAt(float z,float width,float top,float brow,float baseY)
            {
                float high=width*(shore ? .55f : .61f);
                return new Vector3[] {
                    new(width,brow,z), new(high,top,z), new(-high,top,z),
                    new(-width,brow,z), new(-width*.74f,baseY,z), new(width*.74f,baseY,z)
                };
            }
            var a=ProfileAt(shore ? -.671f : -.588f,shore ? .194f : .28f,
                shore ? .912f : 1.021f,.835f,shore ? .728f : .772f);
            for(int i=1;i<5;i++) Facet(a[0],a[i+1],a[i],shore ? Wire : Pearl);
            void Extend(Vector3[] b,Finish shoulder)
            {
                for(int i=0;i<6;i++)
                {
                    int j=(i+1)%6;
                    var f=i switch { 1=>roof, 0 or 2=>shoulder, 4=>Seal, _=>cut };
                    Facet(a[i],a[j],b[j],f);
                    Facet(a[i],b[j],b[i],f);
                }
                a=b;
            }
            Extend(ProfileAt(-.21f,.248f,1.02f,.865f,.614f),edge);
            Extend(ProfileAt(.082f,.205f,1.009f,.81f,.631f),cut);
            Extend(ProfileAt(.265f,.22f,shore ? 1.149f : 1.19f,.973f,.615f),cut);
            Extend(ProfileAt(shore ? .711f : .691f,shore ? .084f : .166f,
                shore ? .999f : 1.036f,.959f,shore ? .82f : .889f),shore ? Basalt : Sapphire);
            for(int i=1;i<5;i++) Facet(a[0],a[i],a[i+1],i==2 ? Amber : Seal);
            RidgeClips(shore);
            SilhouetteLegs(shore,roof,cut,edge);
        }

        private void SilhouetteLegs(bool shore,Finish roof,Finish cut,Finish edge)
        {
            for(int s=-1;s<=1;s+=2)
            for(int end=-1;end<=1;end+=2)
            {
                Vector3 p=new(.175f*s,.84f,.185f*end);
                Vector3 q=new((shore ? .51f : .409f)*s,shore ? 1.008f : .939f,.311f*end);
                Vector3 r=new(.302f*s,shore ? .778f : .859f,(shore ? .546f : .457f)*end);
                Vector3 hinge=new(.479f*s,.667f,.343f*end);
                Vector3 knee=new(.448f*s,.425f,.556f*end);
                Vector3 root=new(.325f*s,.449f,.451f*end);
                Vector3 toe=new(.399f*s,0,.397f*end);
                // Orient the reflected faces outwards on all four corners.
                void Folded(Vector3 u,Vector3 v,Vector3 w,Finish f)
                {
                    if (s==end) Facet(u,w,v,f); else Facet(u,v,w,f);
                }
                Folded(p,q,r,roof);
                Folded(q,hinge,r,cut);
                Folded(p,hinge,q,cut);
                Folded(r,hinge,knee,edge);
                Folded(knee,hinge,root,cut);
                Folded(p,root,hinge,Carbon);
                Folded(root,toe,knee,roof);
                Folded(knee,toe,new Vector3(.479f*s,.045f,.478f*end),cut);
            }
        }
    }
}
#endif
