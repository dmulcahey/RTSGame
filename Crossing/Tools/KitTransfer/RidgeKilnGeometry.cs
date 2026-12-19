#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;
using static Crossing.RidgeKilnModel;

namespace Crossing
{
    // Offline masters for the Far Shore field equipment. All dimensions in
    // metres. Moving children start at their bearing, not their visual centre.
    public static class RidgeKilnGeometry
    {
        public static readonly string[] Keys =
        {
            Skid,Bay,Trolley,Case,Hatch,Vent,Yard,Bank,Flags,
            Apron,Stand,Arm,Lines,Hook,
            Cup,Fan,Chute,Ore,Rare,Thigh,Shin,Shoe,
            Post,Crown,Leaf,Comb,Bed,Reel,Drive,Tread,Tongue,Brace,
            Rim,Sector,Vanes,Hip,Shank,Pad
        };

        private static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
        private static Vector3 Y(float y)=>Vector3.up*y;
        private static Vector3 Ray(float a)=>new Vector3(Mathf.Sin(a),0,Mathf.Cos(a));
        private const float Turn=2*Mathf.PI;
        private const float Deck=.38f, Mast=3.4f, Collar=.79f, DrumAxis=1.584f;
        private static readonly Vector3 Lip=V(0,1.08f,.35f), Sight=V(.35f,1.014f,.364f),
            Shoulder=V(-2.148f,8.42f,0),Tip=V(12.64f,0,0),Bearing=V(-4.46f,.34f,0);
        private static readonly Vector3 CoolerSeat=V(0,-.058f,-.723f);
        private const float SmallLink=.321f,SmallShin=.393f,BigLink=.336f,BigShin=.613f;

        private static (string name,Vector3 point)[] WalkingFrame(bool small)
        {
            int count=small ? 3 : 6;
            var pins=new (string,Vector3)[2*count+(small ? 3 : 1)];
            for(int i=0;i<count;i++)
            {
                var ray=Ray(Turn*i/count);
                pins[2*i]=("Hip"+i,ray*(small ? .224f : 1.121f)+Y(small ? .381f : .508f));
                pins[2*i+1]=("Toe"+i,ray*(small ? .712f : 1.808f)+Y(.07f));
            }
            if(small)
            {
                pins[6]=("Lip",Lip);
                pins[7]=("Bowl",Y(.986f));
                pins[8]=("Sight",Sight);
            }
            else pins[12]=("Race",Y(.867f));
            return pins;
        }

        private static (string name,Vector3 point)[] PetalSeats()
        {
            var pins=new (string,Vector3)[Petals];
            pins[0]=("Collar",Y(.202f));
            for(int i=1;i<Petals;i++)pins[i]=("Pin"+(i-1),Ray(i*Turn/Petals)*Collar);
            return pins;
        }

        private static Vector3 HeatSeat(float side)=>V(side*2.85f,.345f,0);
        private static Vector3 DrumSeat(float side)=>V(side*.787f,DrumAxis,-.305f);
        private static Vector3 Axle(float side)=>V(0,TrackRadius,side*TrackHalf);
        public static (string name,Vector3 point)[] Sockets(string key) => key switch
        {
            Skid=>new[]{("Deck",Y(Deck))},
            Case=>new[]{("Hatch",V(5.4f,1.20f,0))},
            Bay=>new[]{("Rail",Y(4.465f))},
            Yard=>new[]{("East",HeatSeat(1)),("West",HeatSeat(-1)),("Monitor",V(0,.524f,0))},
            Apron=>new[]{("Bearing",Bearing)},
            Stand=>new[]{("Elbow",Shoulder)},
            Arm=>new[]{("Sheave",Tip)},
            Cup=>WalkingFrame(true), Rim=>WalkingFrame(false),
            Sector=>new[]{("Cooler",CoolerSeat)},
            Thigh=>new[]{("Knee",Vector3.forward*SmallLink)},
            Shin=>new[]{("Ankle",Vector3.forward*SmallShin)},
            Hip=>new[]{("Knee",Vector3.forward*BigLink)},
            Shank=>new[]{("Ankle",Vector3.forward*BigShin)},
            Post=>new[]{("Lift",Y(Mast))}, Crown=>PetalSeats(),
            Bed=>new[]{("Left",DrumSeat(-1)),("Right",DrumSeat(1)),("Front",Axle(1)),("Rear",Axle(-1)),
                ("ReturnRun",Y(2*TrackRadius-.022f)),("GroundRun",Y(.022f)),
                ("Feed",V(0,.855f,.98f)),("Jacks",Vector3.zero)},
            Trolley or Hatch or Vent or Bank or Flags or Lines or Hook or Fan or Chute or Ore or Rare or
                Shoe or Leaf or Comb or Reel or Drive or Tread or Tongue or Brace or Vanes or Pad=>
                Array.Empty<(string,Vector3)>(),
            _=>throw new ArgumentOutOfRangeException(nameof(key),key,null)
        };

        public static Mesh Take(string key,int lod)
        {
            if(lod<0 || lod>2)throw new ArgumentOutOfRangeException(nameof(lod));
            return new Master(lod).Build(key);
        }

        // The RidgeWorks reader selects its porous mineral family with alpha
        // byte 1. Foil alternates in value across real bent surfaces. Only
        // the recessed working lamps use an emissive paint byte.
        private const uint Rock=0x01595450,Coal=0x013c3a3b,Flint=0x01756e66,
            Iron=0x464344,Seal=0x242325,Steel=0x77716d,Rope=0x625953,
            Copper=0x9a6335,Brass=0xcf934f,Gold=0xe5a638,Polish=0xffce73,
            Auburn=0xac641e,Pearl=0xece0c9,Shell=0xd1c1a9,Bone=0xf6ecd9,
            Light=0x99ffb959;
        private static readonly Vector3 X=Vector3.right,Z=Vector3.forward;
        private static readonly int[] Signs={-1,1};

        private sealed class Master
        {
            private readonly ValleyMesh m=new();
            private readonly int lod,round,pin;
            private int Count(int close,int mid,int far)=>lod==0 ? close : lod==1 ? mid : far;
            internal Master(int level)
            {
                lod=level;
                round=Count(32,18,10);
                pin=Count(12,8,5);
            }

            internal Mesh Build(string key)
            {
                switch(key)
                {
                    case Skid: Rails();break;
                    case Bay: Workshop();break;
                    case Trolley: Lift();break;
                    case Case: PackedCase();break;
                    case Hatch: Door(false);break;
                    case Vent: Door(true);break;
                    case Yard: Radiator();break;
                    case Bank: HeatExchanger();break;
                    case Flags: Monitor();break;
                    case Apron: Landing();break;
                    case Stand: Derrick();break;
                    case Arm: Boom();break;
                    case Lines: Reeving();break;
                    case Hook: Block();break;
                    case Cup: SurveyCup();break;
                    case Fan: SightHead();break;
                    case Chute: Slide();break;
                    case Ore: Payload(false);break;
                    case Rare: Payload(true);break;
                    case Thigh: Link(SmallLink,true,true);break;
                    case Shin: Link(SmallShin,true,false);break;
                    case Shoe: Foot(true);break;
                    case Post: Column();break;
                    case Crown: Cap();break;
                    case Leaf: Petal();break;
                    case Comb: Cooling();break;
                    case Bed: Chassis();break;
                    case Reel: Bobbin();break;
                    case Drive: Sprocket();break;
                    case Tread: Cleats();break;
                    case Tongue: Magazine();break;
                    case Brace: Jacks();break;
                    case Rim: Eccentric();break;
                    case Sector: CuttingArc();break;
                    case Vanes: Recovery();break;
                    case Hip: Link(BigLink,false,true);break;
                    case Shank: Link(BigShin,false,false);break;
                    case Pad: Foot(false);break;
                    default:throw new ArgumentOutOfRangeException(nameof(key),key,null);
                }
                return m.Bake(key+"_LOD"+lod,true);
            }

            private void Pivot(Vector3 p,Vector3 axis,float half,float radius)
            {
                m.Pipe(p-axis*half,p+axis*half,radius,Iron,pin);
                foreach(int s in Signs)
                {
                    var face=p+s*axis*half;
                    var offset=s*axis*radius;
                    m.Pipe(face,face+offset*.24f,radius*.88f,Brass,pin,.92f);
                    if(lod==0)m.Pipe(face+offset*.24f,face+offset*.32f,radius*.46f,Copper,6);
                }
            }

            // A closed cut section around an arbitrary axis. u and v form
            // the plane of the fan. Both faces, the folded rim and the two
            // ends are present even at command distance.
            private void Pleat(Vector3 origin,Vector3 u,Vector3 v,float start,float end,
                float inner,float outer,float depth,float relief,int folds)
            {
                var axis=Vector3.Cross(u,v);
                int count=folds*2;
                Vector3 Point(int i,float r)
                {
                    float a=Mathf.Lerp(start,end,(float)i/count);
                    var offset=axis*((i%2)*relief*(r/outer));
                    return origin+(u*Mathf.Cos(a)+v*Mathf.Sin(a))*r+offset;
                }
                var thickness=axis*depth;
                for(int i=0;i<count;i++)
                {
                    var a=Point(i,inner); var b=Point(i,outer);
                    var c=Point(i+1,outer); var d=Point(i+1,inner);
                    m.Quad(a,b,c,d,i%2==0 ? Polish : Gold);
                    m.Quad(d-thickness,c-thickness,b-thickness,a-thickness,i%2==0 ? Gold : Auburn);
                    m.Quad(b,b-thickness,c-thickness,c,Brass);
                    m.Quad(d,d-thickness,a-thickness,a,Auburn);
                    if(i==0 && end-start<Turn-.001f)m.Quad(a,a-thickness,b-thickness,b,Brass);
                    if(i==count-1 && end-start<Turn-.001f)m.Quad(c,c-thickness,d-thickness,d,Brass);
                }
            }

            private void Cast(Vector3 p,Vector3 size,float cut,uint paint,float yaw=0)
            {
                if(lod==2)m.Box(p.x,p.y,p.z,size.x,size.y,size.z,paint,yaw);
                else m.Housing(p,size,cut,lod==0 ? cut*.26f : 0,paint,yaw);
            }

            // FS-U02 and FS-U13 share the pin topology and open link pattern,
            // with different tooling lengths and shoe profiles.
            private void Link(float length,bool small,bool upper)
            {
                float w=small ? .083f : .124f;
                var end=Z*length;
                Pivot(Vector3.zero,X,.72f*w,.68f*w);
                if(!upper)Pivot(end,X,.65f*w,.55f*w);
                if(lod==2)
                {
                    m.Beam(Vector3.zero,end,w,w*1.1f,Rock);
                    return;
                }
                foreach(int s in Signs)
                {
                    var lip=Y(w*s*.39f);
                    m.Beam(lip,lip+end,w,.32f*w,s>0 ? Flint : Rock);
                }
                var tip=Y(w*.32f);
                m.Beam(tip+end*.08f,end*.29f-tip,w,.35f*w,Rock);
                m.Beam(end*.72f-tip,end*.93f+tip,w,.38f*w,Rock);
                if(!small)
                {
                    m.Beam(end*.32f+tip,end*.69f-tip,w,.33f*w,Rock);
                    if(lod==0)m.Pipe(end*.24f+Y(w*.58f),end*.79f+Y(w*.58f),.012f,Brass,6);
                }
            }

            private void Foot(bool small)
            {
                if(small)
                {
                    Cast(Y(-.045f),V(.316f,.05f,.274f),.081f,Brass);
                    Cast(Y(-.026f),V(.283f,.032f,.244f),.075f,Rock);
                }
                else
                {
                    m.Drum(Y(-.045f),.108f,.096f,.05f,Coal,pin);
                    m.Drum(Y(-.017f),.091f,.072f,.021f,Brass,pin);
                }
                m.Drum(Y(-.006f),.049f,.041f,.061f,Iron,pin);
            }

            private void SurveyCup()
            {
                m.Drum(Y(.419f),.145f,.219f,.078f,Copper,round);
                m.Drum(Y(.491f),.252f,.315f,.068f,Brass,round);
                m.Drum(Y(.547f),.295f,.308f,.052f,Coal,round);
                foreach(int i in new[]{0,1,2})
                {
                    var a=Ray(i*Turn/3);
                    m.Beam(a*.091f+Y(.451f),a*.224f+Y(.381f),.103f,.074f,Iron);
                }
                // Open cup. Continuous inside wall and a dark, recessed floor.
                var radii=new[]{.286f,.352f,.397f,.397f,.342f,.317f,.278f};
                var heights=new[]{.511f,.644f,.875f,1.045f,1.045f,.786f,.553f};
                for(int j=0;j<radii.Length-1;j++)
                for(int i=0;i<round;i++)
                {
                    var a=ValleyMesh.Radial(Turn*i/round);
                    var b=ValleyMesh.Radial(Turn*(i+1)/round);
                    m.Quad(a*radii[j]+Y(heights[j]),a*radii[j+1]+Y(heights[j+1]),
                        b*radii[j+1]+Y(heights[j+1]),b*radii[j]+Y(heights[j]),j<3 ? Rock : Coal);
                }
                m.Arc(Y(1.023f),.339f,.408f,.038f,Pearl,0,Turn,round);
                m.Arc(Y(1.065f),.333f,.392f,.052f,Brass,0,Turn,round);
                if(lod<2)m.Arc(Y(1.092f),.338f,.391f,.008f,Polish,0,Turn,round);
                var pinA=V(.246f,.726f,.312f);
                var cheek=Sight-V(.071f,.043f,.067f);
                m.Beam(pinA,cheek,.061f,.074f,Iron);
                m.Pipe(cheek,Sight-Y(.033f),.037f,Brass,pin);
                Pivot(pinA,X,.066f,.056f);
                m.Pipe(Sight-Y(.084f),Sight+Y(.052f),.05f,Copper,pin);
            }

            private void SightHead()
            {
                Pleat(X*.01f,Vector3.up,Z,0,Mathf.PI,.045f,.521f,.021f,.032f,Count(15,11,6));
                m.Pipe(Y(-.526f),Y(.56f),.024f,Brass,pin);
                m.Pipe(Y(.536f),Y(.60f),.042f,Seal,pin,.82f);
                Pivot(Vector3.zero,X,.064f,.07f);
                if(lod==0)
                {
                    m.Pipe(Y(.29f),Y(.516f),.029f,Copper,8);
                    m.Pipe(Y(.582f),Y(.614f),.033f,Steel,8,.48f);
                }
            }

            private void Slide()
            {
                // Receiver target is shared with the Sifter presentation.
                var end=Intake-Lip;
                var tip=end*(1+.10f/end.z);
                m.Beam(Vector3.zero,tip,.45f,.029f,Steel);
                foreach(int s in Signs)
                {
                    var edge=X*(.221f*s)+Y(.025f);
                    m.Beam(edge,edge+tip,.025f,.079f,Brass);
                }
                Pivot(Vector3.zero,X,.23f,.033f);
            }

            private void Payload(bool precious)
            {
                m.Drum(Vector3.zero,.323f,.318f,.118f,precious ? Copper : Coal,pin);
                if(!precious)
                {
                    // FS-Y02. Keep a broken crown above the brass lip even
                    // at command distance, with each chip seated in the fill.
                    int chips=Count(15,10,6);
                    for(int i=0;i<chips;i++)
                    {
                        float t=i/(float)chips;
                        var p=Ray(i*2.4f)*(.224f*Mathf.Sqrt(t))+Y(.097f-.028f*t);
                        RidgeCollectors.AlloyChip(m,p,.121f-.039f*t,i);
                    }
                    return;
                }
                int lumps=Count(10,6,3);
                for(int i=0;i<lumps;i++)
                {
                    var t=i/(float)lumps;
                    var p=Ray(i*2.4f)*(.24f*Mathf.Sqrt(t))+Y(.153f-.069f*t);
                    Cast(p,V(.138f,.13f,.151f),.043f,i%2==0 ? Polish : Gold,i*71);
                }
            }

            // FS-U03. The lower piston and upper sleeve overlap at both
            // travel limits. A single leaf repeats around an interrupted ring.
            private void Column()
            {
                m.Drum(Y(.337f),.48f,.46f,.33f,Coal,round);
                m.Drum(Y(.551f),.464f,.436f,.12f,Brass,round);
                m.Drum(Y(1.199f),.365f,.318f,1.25f,Rock,round);
                m.Drum(Y(1.779f),.374f,.378f,.152f,Copper,round);
                m.Drum(Y(1.879f),.351f,.324f,.059f,Brass,round);
                for(int i=0;i<4;i++)
                {
                    float yaw=45+90*i;
                    var ray=Ray(yaw*Mathf.Deg2Rad);
                    var foot=ray*1.404f;
                    var knee=foot+Y(.225f);
                    m.Drum(foot+Y(.075f),.236f,.213f,.15f,Iron,pin);
                    m.Drum(foot+Y(.161f),.184f,.123f,.054f,Brass,pin);
                    m.Beam(ray*.364f+Y(.332f),knee,.224f,.196f,Rock);
                    Pivot(knee,Vector3.Cross(Vector3.up,ray),.138f,.105f);
                    if(lod<2)
                    {
                        m.Pipe(ray*.599f+Y(.434f),knee+Y(.097f),.036f,Steel,pin);
                        Cast(ray*.496f+Y(.308f),V(.296f,.269f,.245f),.058f,Flint,yaw);
                    }
                }
            }

            private void Cap()
            {
                m.Drum(Y(-1.047f),.245f,.258f,2.095f,Steel,round);
                m.Drum(Y(-.236f),.269f,.551f,.287f,Copper,round);
                m.Drum(Y(-.041f),.633f,.69f,.225f,Iron,round);
                m.Drum(Y(.102f),.721f,.672f,.106f,Brass,round);
                m.Drum(Y(.169f),.565f,.398f,.078f,Copper,round);
                if(lod<2)m.Drum(Y(.211f),.291f,.262f,.023f,Polish,round);
                for(int i=1;i<Petals;i++)
                {
                    var r=Ray(i*Turn/Petals);
                    m.Beam(r*.541f,r*Collar,.13f,.131f,Copper);
                    if(lod<2)Pivot(r*Collar,Vector3.Cross(Vector3.up,r),.088f,.081f);
                }
            }

            // A pressed petal is a stack of sections with a creased spine.
            // Top, return edge and underside use the same boundary.
            private void Scale(float z,float length,float width,float elevation,uint paint)
            {
                int n=Count(7,4,3);
                Vector3 Station(int i,int col)
                {
                    float t=(float)i/n;
                    float breadth=width*(.09f+.91f*Mathf.Pow(Mathf.Clamp01(Mathf.Sin(Mathf.PI*t)),.62f))*(.457f+.835f*t);
                    return V(col*breadth,elevation+.034f*Mathf.Sin(Mathf.PI*t)-.042f*Mathf.Abs(col)*breadth,
                        z+length*t);
                }
                var skin=Y(.026f);
                for(int i=0;i<n;i++)
                {
                    var a=Station(i,-1);var b=Station(i+1,-1);
                    var c=Station(i+1,1);var d=Station(i,1);
                    var e=Station(i,0);var f=Station(i+1,0);
                    m.Quad(a,b,f,e,paint);
                    m.Quad(e,f,c,d,paint);
                    m.Quad(d-skin,c-skin,b-skin,a-skin,Shell);
                    m.Quad(a,a-skin,b-skin,b,Brass);
                    m.Quad(c,c-skin,d-skin,d,Brass);
                    if(i==0)m.Quad(d,d-skin,a-skin,a,Shell);
                    if(i==n-1)m.Quad(b,b-skin,c-skin,c,Shell);
                }
            }

            private void Petal()
            {
                m.Pipe(Vector3.zero,Z*2.53f,.067f,Copper,pin,.41f);
                m.Pipe(Vector3.zero,Z*.288f,.093f,Brass,pin,.84f);
                // The folded foil is slightly wider than the porcelain.
                Pleat(Y(-.045f)-Z*.47f,Z,X,-.216f,.216f,.72f,3.36f,.018f,.036f,Count(9,6,3));
                Scale(.203f,2.735f,.678f,.032f,Pearl);
                Scale(.145f,1.821f,.412f,.103f,Shell);
                if(lod==0)m.Pipe(Z*.415f+Y(.129f),Z*1.44f+Y(.129f),.015f,Bone,6);
            }

            private void Cooling()
            {
                m.Drum(Y(.058f),.413f,.479f,.128f,Brass,round);
                m.Drum(Y(.147f),.383f,.401f,.077f,Iron,round);
                for(int i=0;i<12;i++)
                {
                    float yaw=i*30;
                    var ray=Ray(yaw*Mathf.Deg2Rad);
                    m.Beam(ray*.36f+Y(.113f),ray*1.307f+Y(.092f),.117f,.109f,Copper);
                    Cast(ray*1.17f+Y(.637f),V(.142f,1.022f,.721f),.049f,Coal,yaw);
                    if(lod<2)
                    {
                        m.Beam(ray*.83f+Y(1.144f),ray*1.50f+Y(1.144f),.143f,.039f,Flint);
                        m.Pipe(ray*1.438f+Y(.11f),ray*1.536f+Y(.303f),.034f,Brass,pin);
                    }
                }
            }

            // FS-U13. The offset boss rides across two open-ended spokes.
            // The strike ring travels above the walking gear on its own race.
            private void Eccentric()
            {
                int sides=Count(48,30,18);
                m.Arc(Y(.699f),1.011f,1.214f,.143f,Rock,0,Turn,sides);
                m.Arc(Y(.776f),1.066f,1.17f,.022f,Brass,0,Turn,sides);
                for(int i=0;i<6;i++)
                {
                    var r=Ray(Turn*i/6);
                    var p=r*1.121f;
                    m.Beam(p+Y(.497f),p+Y(.668f),.192f,.152f,Copper);
                    if(lod<2)
                    {
                        m.Drum(p+r*.077f+Y(.767f),.047f,.04f,.014f,Brass,pin);
                        m.Beam(p+Y(.612f)-r*.117f,p+Y(.612f)+r*.11f,.196f,.049f,Iron);
                    }
                }
            }

            private void CuttingArc()
            {
                // Hub, spokes and cutting segment ride together. No swivel
                // torque is transmitted into the six planted hip sockets.
                var hub=V(0,-.117f,-.405f);
                m.Drum(hub-Y(.057f),.295f,.35f,.166f,Coal,round);
                m.Drum(hub+Y(.043f),.356f,.308f,.095f,Rock,round);
                m.Drum(hub+Y(.105f),.301f,.275f,.039f,Brass,round);
                m.Drum(hub+Y(.14f),.266f,.172f,.052f,Coal,round);
                m.Drum(hub+Y(.17f),.155f,.13f,.037f,Brass,round);
                foreach(int s in Signs)
                {
                    var target=V(s*.726f,-.021f,s*.779f);
                    var dir=(target-hub).normalized;
                    var side=Vector3.Cross(Vector3.up,dir)*.054f;
                    foreach(int j in Signs)
                        m.Beam(hub+j*side+dir*.217f,target+j*side,.055f,.09f,j>0 ? Brass : Copper);
                    m.Drum(target,.093f,.087f,.094f,Copper,pin);
                    if(lod==0)
                    {
                        m.Drum(target+Y(.051f),.053f,.05f,.019f,Polish,pin);
                        m.Beam(hub+dir*.307f,hub+dir*.36f,.164f,.121f,Iron);
                    }
                }
                Cast(CoolerSeat-Y(.036f),V(.653f,.089f,.167f),.044f,Copper);
                m.Arc(Y(-.047f),1.015f,1.108f,.062f,Steel,0,Turn,Count(48,30,18));
                const float a=1.13f;
                int n=Count(25,16,9);
                m.Arc(Y(-.019f),1.106f,1.237f,.067f,Iron,Mathf.PI*.5f-a,Mathf.PI*.5f+a,n);
                Pleat(Vector3.zero,Z,X,-a,a,1.174f,1.586f,.055f,.049f,n);
                foreach(int s in Signs)
                {
                    var r=Ray(s*a);
                    m.Beam(r*1.083f,r*1.577f,.057f,.082f,Brass);
                    m.Drum(r*1.133f,.074f,.062f,.117f,Copper,pin);
                }
            }

            private void Recovery()
            {
                for(int i=-3;i<=3;i++)
                {
                    var basePin=V(i*.085f,0,0);
                    var tip=V(i*.177f,.548f-i*i*.010f,-.058f);
                    var p=Vector3.Lerp(basePin,tip,.19f);
                    m.Pipe(basePin,p,.022f,Brass,pin);
                    var side=Vector3.Cross(tip-p,Z).normalized;
                    var shoulder=Vector3.Lerp(p,tip,.70f);
                    var crown=tip+Y(.029f);
                    m.Beam(p,shoulder,.091f,.086f,Coal);
                    m.Beam(shoulder,crown,.104f,.086f,Coal);
                    if(lod<2)
                    {
                        Pivot(p,Z,.051f,.029f);
                        foreach(int s in Signs)
                        {
                            m.Pipe(p+side*(s*.044f),shoulder+side*(s*.072f),.011f,Iron,5);
                            m.Pipe(shoulder+side*(s*.072f),crown+side*(s*.046f),.011f,Brass,5);
                        }
                        for(int j=0;j<Count(8,4,0);j++)
                        {
                            var point=Vector3.Lerp(p,crown,(j+.5f)/Count(8,4,1));
                            m.Beam(point-side*.052f,point+side*.052f,.105f,.014f,Flint);
                        }
                    }
                }
            }

            // FS-U04. There is daylight between the spools. The slats leave
            // through the central frame, independently of the drum bearings.
            private void Chassis()
            {
                foreach(int s in Signs)
                {
                    float x=.998f*s;
                    Track(x);
                    Cast(V(x,.61f,0),V(.336f,.097f,3.57f),.067f,Rock);
                    foreach(int end in Signs)
                        Cast(V(x,.586f,end*TrackHalf),V(.515f,.088f,.432f),.046f,Steel);
                    var hub=DrumSeat(s);
                    foreach(int k in Signs)
                    {
                        float cheek=hub.x+.391f*k;
                        var a=V(cheek,.641f,-1.005f);
                        var b=V(cheek,.641f,.458f);
                        var top=V(cheek,hub.y,hub.z);
                        m.Beam(a,top,.082f,.151f,Rock);
                        m.Beam(b,top,.082f,.151f,Rock);
                        m.Beam(a,b,.114f,.148f,Iron);
                        m.Beam(a,V(x,.655f,a.z),.144f,.148f,Copper);
                        m.Beam(b,V(x,.655f,b.z),.144f,.148f,Copper);
                        if(lod<2)
                        {
                            Pivot(a,X,.077f,.078f);
                            Pivot(b,X,.077f,.078f);
                            m.Beam(top-Y(.084f),V(cheek,.641f,-.29f),.056f,.075f,Flint);
                        }
                    }
                    m.Beam(V(.324f*s,.724f,-1.876f),V(.324f*s,.724f,1.586f),.091f,.137f,Rock);
                    var cable=hub-Y(ReelRadius);
                    var feed=V(.315f*s,.876f,1.165f);
                    var guide=V(cable.x,cable.y,.783f);
                    m.Pipe(cable,guide,.029f,Rope,pin);
                    m.Pipe(guide,feed,.029f,Rope,pin);
                    m.Pipe(feed,V(.315f*s,.876f,1.596f),.029f,Rope,pin);
                    m.Beam(guide-Y(.074f),V(x,.633f,guide.z),.088f,.114f,Iron);
                    Pivot(guide-Y(.064f),X,.085f,.083f);
                    Pivot(feed-Y(.059f),X,.085f,.079f);
                    m.Beam(V(.296f*s,.675f,1.349f),V(x,.613f,1.349f),.134f,.152f,Brass);
                    if(lod<2)Pivot(V(.318f*s,.806f,1.517f),X,.086f,.079f);
                }
                foreach(int j in Signs)m.Beam(V(-1,.568f,j*1.29f),V(1,.568f,j*1.29f),.252f,.143f,Iron);
                Cast(V(0,.704f,-1.602f),V(.826f,.173f,.703f),.049f,Coal);
                for(int i=0;i<Count(7,4,2);i++)
                    m.Box(0,.83f+.084f*i,-1.682f,.732f,.073f,.398f,i%2==0 ? Shell : Steel);
            }

            private void Track(float x)
            {
                foreach(int s in Signs)
                {
                    float y=TrackRadius+s*.221f;
                    m.Box(x,y,0,.451f,.058f,2*TrackHalf,Iron);
                    var c=V(x,TrackRadius,s*TrackHalf);
                    int steps=Count(7,5,4);
                    for(int i=0;i<steps;i++)
                    {
                        float angle=(i+.5f)*Mathf.PI/steps;
                        var p=c+.222f*(Y(Mathf.Cos(angle))+Z*(s*Mathf.Sin(angle)));
                        m.Prism(p,V(.465f,.074f,.791f/steps),i%2==0 ? Rock : Steel,
                            Quaternion.Euler(s*angle*Mathf.Rad2Deg,0,0));
                    }
                }
                m.Box(x,.276f,0,.363f,.398f,2.31f,Seal);
                if(lod<2)foreach(int j in new[]{-2,-1,0,1,2})
                {
                    var p=V(x,.242f,j*.434f);
                    Pivot(p,X,.194f,.172f);
                }
            }

            private void Cleats()
            {
                foreach(int s in Signs)
                for(int i=0;i<TreadLinks;i++)
                {
                    float z=(i+.5f)*TreadPitch-TrackHalf;
                    float x=s*.998f;
                    m.Box(x,lod==0 ? .003f : 0,z,.491f,lod==0 ? .038f : .044f,.142f,Rock);
                    if(lod<2)m.Box(x+s*.222f,.002f,z,.061f,.042f,.101f,Steel);
                    if(lod==0)m.Box(x,-.009f,z,.512f,.026f,.041f,Flint);
                }
            }

            private void Sprocket()
            {
                foreach(int s in Signs)
                {
                    var p=X*(s*.998f);
                    m.Pipe(p-.179f*X,p+.179f*X,.214f,Iron,round);
                    m.Pipe(p+s*.18f*X,p+s*.221f*X,.192f,Copper,pin,.88f);
                    m.Pipe(p+s*.22f*X,p+s*.242f*X,.09f,Brass,pin);
                    for(int i=0;i<Count(5,3,2);i++)
                    {
                        float a=Turn*i/Count(5,3,2);
                        var spoke=Y(Mathf.Sin(a))+Z*Mathf.Cos(a);
                        var hub=p+s*.222f*X;
                        m.Pipe(hub+spoke*.082f,hub+spoke*.162f,.018f,Steel,5);
                    }
                }
            }

            private void Bobbin()
            {
                m.Pipe(X*-.246f,X*.246f,ReelRadius,Rope,round);
                if(lod<2)
                {
                    int n=Count(12,6,3);
                    for(int i=0;i<n;i++)
                    {
                        float x=(i/(float)n-.5f)*.473f;
                        m.Pipe(X*x,X*(x+.424f/n),ReelRadius+.009f,i%2==0 ? Steel : Iron,round,1,false);
                    }
                }
                foreach(int s in Signs)
                {
                    m.Pipe(s*X*.244f,s*X*.269f,.887f,Copper,round);
                    Pleat(s*X*.27f,Vector3.up,s*Z,0,Turn,.149f,.873f,.019f,.056f,Count(18,12,8));
                    m.Pipe(s*X*.245f,s*X*.326f,.211f,Shell,round,.91f);
                    m.Pipe(s*X*.325f,s*X*.418f,.155f,Iron,pin);
                    m.Pipe(s*X*.417f,s*X*.456f,.122f,Brass,pin,.77f);
                    if(lod<2)for(int i=0;i<3;i++)
                    {
                        var p=.237f*(Z*Mathf.Cos(i*Turn/3)+Y(Mathf.Sin(i*Turn/3)));
                        m.Pipe(p+s*X*.268f,p+s*X*.331f,.038f,Copper,pin);
                    }
                }
            }

            private void Magazine()
            {
                foreach(int s in Signs)
                {
                    m.Beam(V(s*.235f,-.025f,-.733f),V(s*.235f,-.025f,.611f),.073f,.073f,Steel);
                    Pivot(V(s*.235f,0,.581f),X,.05f,.054f);
                }
                for(int i=0;i<Count(7,5,3);i++)
                    m.Box(0,.057f,.57f-i*.144f,.554f,.06f,.125f,i%2==0 ? Pearl : Shell);
            }

            private void Jacks()
            {
                foreach(int s in Signs)
                foreach(int k in Signs)
                {
                    var p=V(s*.969f,0,k*1.817f);
                    Cast(p+Y(.047f),V(.401f,.094f,.283f),.061f,Rock);
                    m.Pipe(p+Y(.076f),p+Y(.596f),.072f,Steel,pin);
                    m.Drum(p+Y(.169f),.118f,.101f,.162f,Brass,pin);
                    m.Beam(p+Y(.593f),p+V(0,.595f,k*-.196f),.17f,.126f,Rock);
                }
            }

            // The same lifting chassis sits on the ground and on the Mover.
            // The cassette runs along X here and along Z on the carrier.
            private void Rails()
            {
                foreach(int s in Signs)
                {
                    Cast(V(0,.118f,s*PackedRail),V(PackedLength-.18f,.236f,.852f),.129f,Coal);
                    foreach(int k in Signs)
                        Cast(V(k*4.53f,.104f,s*1.947f),V(.822f,.208f,1.566f),.109f,Iron);
                    if(lod<2)
                    {
                        for(int i=-3;i<=3;i++)
                        {
                            var p=V(i*1.628f,.066f,s*3.654f);
                            m.Beam(p-X*.302f,p+X*.302f+Y(.186f),.158f,.117f,Steel);
                            m.Beam(p+X*.302f,p+X*.872f+Y(.186f),.158f,.117f,Steel);
                        }
                        m.Box(0,.043f,s*3.654f,11.416f,.079f,.216f,Iron);
                    }
                }
                Cast(Y(.279f),V(PackedLength,.202f,PackedWidth),.427f,Rock);
                foreach(int s in Signs)
                {
                    m.Box(0,.297f,s*3.982f,10.92f,.071f,.036f,Copper);
                    foreach(int k in Signs)
                    {
                        var p=V(k*PackedTie,.282f,s*3.869f);
                        m.Beam(p-Z*(s*.249f),p,.452f,.232f,Steel);
                        Pivot(p,X,.219f,.102f);
                    }
                }
            }

            private void PackedCase()
            {
                Cast(Y(1.127f),V(10.81f,2.245f,6.793f),.261f,Coal);
                Cast(Y(2.249f),V(10.905f,.203f,6.873f),.202f,Rock);
                foreach(int s in Signs)
                {
                    foreach(int k in Signs)
                    {
                        var p=V(5.14f*k,.119f,3.381f*s);
                        m.Beam(p,p+Y(2.154f),.167f,.192f,Copper);
                        Pivot(p+Y(2.04f),Z,.131f,.119f);
                    }
                    // Four pressed panels with canted faces and corner folds.
                    for(int i=0;i<4;i++)
                    {
                        float x=(i-1.5f)*2.484f;
                        var centre=V(x+.241f,.963f,s*3.571f);
                        var a=V(x-s*1.207f,.251f,s*3.407f);
                        var b=V(x+s*1.207f,.251f,s*3.407f);
                        var c=b+Y(1.792f);var d=a+Y(1.792f);
                        m.Triangle(a,b,centre,Coal);
                        m.Triangle(b,c,centre,Rock);
                        m.Triangle(c,d,centre,Flint);
                        m.Triangle(d,a,centre,Rock);
                    }
                    var patch=V(4.296f,.984f,s*3.605f);
                    var a1=patch-X*(s*.469f)-Y(.286f);
                    var a2=patch+X*(s*.469f)-Y(.286f);
                    var apex=patch+Y(.547f);
                    m.Triangle(a1,a2,apex,Pearl);
                    foreach(var point in new[]{a1,a2,apex})
                    {
                        var bolt=Vector3.Lerp(point,patch,.158f);
                        m.Pipe(bolt-Z*(s*.181f),bolt+Z*(s*.025f),.046f,Brass,pin);
                    }
                    m.Box(0,2.121f,s*3.469f,10.355f,.159f,.229f,Rock);
                    m.Box(0,.174f,s*3.443f,10.355f,.164f,.169f,Iron);
                }
                Foil();
            }

            // Sections of folded foil under two tensioned belts. The belt
            // and its seat sample the same arch. Release the folds towards
            // the free edges and turn them down over the rolled hem.
            private void Foil()
            {
                const float half=3.506f;
                float Arch(float z)
                {
                    float t=z/half;
                    return PackedHeight-Deck-.173f-.226f*t*t-.138f*t*t*t*t;
                }
                var stations=new[]{-5.394f,-5.13f,-4.244f,-PackedTie-.254f,-PackedTie,-PackedTie+.254f,
                    -2.36f,-1.097f,-.346f,.424f,1.985f,PackedTie-.254f,PackedTie,PackedTie+.254f,
                    4.267f,5.008f,5.394f};
                int n=Count(24,16,8);
                Vector3 Ripple(int i,int j)
                {
                    float t=(float)i/n,x=stations[j];
                    float loose=Mathf.SmoothStep(0,1,(Mathf.Abs(Mathf.Abs(x)-PackedTie)-.206f)*2.77f);
                    float z=(2*t-1)*half;
                    float seam=Mathf.Sin(t*13.57f+x*.934f);
                    if(i!=0 && i!=n)
                        z+=loose*(.153f*seam+.048f*Mathf.Cos(x*1.57f+t*17.373f));
                    float hem=Mathf.Pow(Mathf.Abs(z/half),4);
                    float fold=.075f*seam+.059f*Mathf.Sin(t*32.17f-x*1.527f)
                        +.106f*Mathf.Sin(t*57.54f+x*.763f)-.104f;
                    return V(x,Arch(z)+loose*fold*(1-.436f*hem),z);
                }
                for(int i=0;i<n;i++)
                {
                    for(int j=0;j<stations.Length-1;j++)
                    {
                        var a=Ripple(i,j);var b=Ripple(i+1,j);var c=Ripple(i+1,j+1);var d=Ripple(i,j+1);
                        uint front=a.y<b.y ? Gold : Brass;
                        uint back=d.y<c.y ? Polish : Gold;
                        if((i+j)%3==0)
                        {
                            m.Triangle(a,b,d,front);
                            m.Triangle(d,b,c,back);
                        }
                        else
                        {
                            m.Triangle(a,b,c,front);
                            m.Triangle(a,c,d,back);
                        }
                        if(i==0)Hem(a,d,-1);
                        if(i==n-1)Hem(c,b,1);
                    }
                    foreach(int s in Signs)
                    {
                        int edge=s>0 ? stations.Length-1 : 0;
                        var a=Ripple(i,edge);var b=Ripple(i+1,edge);
                        var lowA=V(a.x,2.244f,a.z);var lowB=V(b.x,2.244f,b.z);
                        var p=V(a.x+s*.128f,Mathf.Lerp(2.244f,a.y,.51f),a.z);
                        var q=V(b.x+s*.128f,Mathf.Lerp(2.244f,b.y,.51f),b.z);
                        if(s>0)
                        {
                            m.Quad(a,b,q,p,Gold);
                            m.Quad(p,q,lowB,lowA,Brass);
                        }
                        else
                        {
                            m.Quad(b,a,p,q,Gold);
                            m.Quad(q,p,lowA,lowB,Brass);
                        }
                    }
                }
                void Hem(Vector3 a,Vector3 b,float s)
                {
                    var priorA=a;var priorB=b;
                    int layers=Count(5,3,1);
                    Vector3 Gather(Vector3 top,float u)
                    {
                        float wrinkle=.038f*Mathf.Sin(top.x*1.634f+u*6.02f);
                        float depth=(u==1 ? -.04f : .071f*Mathf.Sin(u*8.41f))+wrinkle;
                        return V(top.x,Mathf.Lerp(top.y,2.178f,u),s*(half+depth));
                    }
                    for(int l=1;l<=layers;l++)
                    {
                        float t=(float)l/layers;
                        var nextA=Gather(a,t);var nextB=Gather(b,t);
                        m.Triangle(priorA,priorB,nextB,l%2==0 ? Copper : Gold);
                        m.Triangle(priorA,nextB,nextA,l%2==0 ? Auburn : Brass);
                        priorA=nextA;priorB=nextB;
                    }
                }
                foreach(int k in Signs)
                foreach(int s in Signs)
                {
                    var top=V(PackedTie*k,Arch(0)+.044f,0);
                    int spans=Count(8,5,3);
                    for(int i=1;i<=spans;i++)
                    {
                        float z=s*half*i/spans;
                        var next=V(top.x,Arch(z)+.044f,z);
                        m.Beam(top,next,.432f,.124f,Iron);
                        top=next;
                    }
                    var bend=V(top.x,2.444f,3.619f*s);
                    var clip=V(top.x,PackedClipY-Deck,PackedClipZ*s);
                    m.Beam(top,bend,.432f,.136f,Iron);
                    m.Beam(bend,clip,.432f,.136f,Iron);
                    Pivot(clip,X,.265f,PackedClipRadius);
                    m.Beam(clip,clip-Y(.253f),.276f,.152f,Brass);
                    if(lod==0)
                    foreach(int j in Signs)
                    {
                        m.Beam(bend+X*(j*.197f),clip+X*(j*.197f),.027f,.147f,Steel);
                        m.Beam(clip+X*(j*.248f),clip+X*(j*.248f)+Y(.531f),.084f,.163f,Copper);
                    }
                }
            }

            private void Door(bool vents)
            {
                var c=X*.124f;
                m.Pipe(-X*.029f,c,1.159f,Iron,round);
                m.Pipe(c,c+X*.09f,1.075f,Brass,round,.976f);
                m.Pipe(c+X*.09f,c+X*.126f,.995f,Pearl,round);
                foreach(int s in Signs)
                foreach(int k in Signs)
                {
                    var p=c+V(.158f,.457f*k,.921f*s);
                    m.Beam(p-Z*.164f,p+Z*.164f,.134f,.102f,Copper);
                }
                if(vents)
                {
                    for(int i=-3;i<=3;i++)
                        m.Box(.297f,0,i*.174f,.123f,1.33f-i*i*.052f,.083f,Coal);
                }
                else
                {
                    m.Pipe(X*.247f,X*.296f,.409f,Copper,round,.91f);
                    m.Pipe(X*.295f,X*.354f,.302f,Brass,round);
                    m.Pipe(X*.337f,X*.38f,.142f,Steel,pin);
                }
                if(lod<2)
                {
                    Cast(V(.297f,-1.141f,0),V(.404f,.121f,1.581f),.055f,Steel);
                    foreach(int s in Signs)
                    {
                        var foot=V(.342f,-1.171f,.743f*s);
                        m.Beam(foot,foot+V(-.179f,.481f,0),.074f,.118f,Copper);
                    }
                }
            }

            private void Workshop()
            {
                // Paired running rails and the free centre of the repair bay.
                foreach(int s in Signs)
                {
                    m.Box(0,.076f,1.376f*s,11.611f,.149f,.266f,Iron);
                    m.Box(0,.159f,1.376f*s,11.638f,.062f,.113f,Brass);
                    m.Box(0,.247f,3.252f*s,10.831f,.471f,.422f,Rock);
                    m.Box(0,3.962f,3.241f*s,10.81f,.318f,.488f,Shell);
                    m.Box(0,4.833f,1.994f*s,10.851f,.215f,.283f,Iron);
                    m.Box(0,5.337f,.431f*s,9.285f,.135f,.141f,Copper);
                    for(int i=0;i<4;i++)
                    {
                        var p=V(-5.173f+i*3.448f,.254f,s*3.219f);
                        var q=p+Y(3.702f);
                        var shoulder=q+V(0,1.056f,-s*1.024f);
                        m.Beam(p,q,.331f,.395f,Shell);
                        m.Beam(q,shoulder,.372f,.397f,Pearl);
                        m.Beam(shoulder,V(shoulder.x,5.011f,0),.349f,.37f,Shell);
                        Cast(p,V(.635f,.503f,.703f),.114f,Brass);
                        Pivot(q,X,.213f,.226f);
                        if(i==0 || i==3)
                        {
                            var outboard=X*(i==0 ? -.233f : .233f);
                            m.Beam(p+outboard,q+outboard,.212f,.643f,Pearl);
                            m.Beam(q+outboard,shoulder+outboard,.223f,.427f,Pearl);
                            m.Beam(shoulder+outboard,V((shoulder+outboard).x,5.011f,0),.221f,.408f,Pearl);
                            if(lod<2)
                            {
                                var face=outboard*1.64f;
                                foreach(float h in new[]{.786f,2.672f})
                                {
                                    var bolt=p+face+Y(h);
                                    m.Beam(bolt-Z*.218f,bolt+Z*.218f,.081f,.108f,Copper);
                                    foreach(int j in Signs)
                                    {
                                        var lockPoint=bolt+Z*(j*.177f);
                                        m.Beam(lockPoint-Y(.184f),lockPoint+Y(.184f),.105f,.117f,Brass);
                                    }
                                }
                                // Open web across the lintel and two shoulder gussets.
                                float front=(shoulder+face).x;
                                var duct=V(front,4.523f,0);
                                m.Beam(duct,duct+Z*(s*2.426f),.145f,.163f,Shell);
                                m.Beam(duct+Z*(s*2.426f),V(front,3.842f,s*2.988f),.159f,.152f,Shell);
                                for(int j=0;j<4;j++)
                                {
                                    var near=duct+V(0,(j%2)*.448f,s*j*.579f);
                                    var far=duct+V(0,((j+1)%2)*.448f,s*(j+1)*.579f);
                                    m.Beam(near,far,.11f,.109f,Bone);
                                    if(lod==0)Pivot(far,X,.095f,.063f);
                                }
                            }
                        }
                        if(i==3)continue;
                        var opposite=p+X*3.439f;
                        m.Beam(p,q+X*3.439f,.213f,.185f,Pearl);
                        m.Beam(opposite+Z*(s*.136f),q+Z*(s*.136f),.211f,.191f,Shell);
                        // Enclosed benches between two open truss bays.
                        if(i==1)m.Box(0,2.133f,s*2.992f,3.466f,3.386f,.121f,Shell);
                        else m.Box((i-1)*3.448f,1.13f,s*2.992f,3.466f,1.571f,.121f,Shell);
                        if(lod<2)
                        {
                            m.Beam(p+Y(.866f),opposite+Y(.866f),.106f,.134f,Brass);
                            Pivot((p+q)*.5f+X*1.715f,Z,.189f,.156f);
                        }
                    }
                    // Working side benches, paired tool chests and folded partition.
                    Cast(V(0,.791f,s*2.579f),V(5.73f,1.25f,.799f),.088f,Iron);
                    Cast(V(0,1.449f,s*2.579f),V(5.907f,.141f,.896f),.066f,Brass);
                    if(lod<2)
                    {
                        for(int k=0;k<3;k++)for(int i=0;i<4;i++)
                        {
                            m.Box((k-1)*1.857f,.371f+i*.283f,s*2.172f,1.788f,.247f,.057f,
                                i==3 ? Shell : Steel);
                            if(lod==0)m.Box((k-1)*1.857f,.429f+i*.283f,s*2.114f,.782f,.039f,.079f,Brass);
                        }
                        for(int k=-1;k<=1;k++)
                            Cast(V(k*1.791f,1.698f,s*2.558f),V(.966f,.383f,.601f),.096f,k==0 ? Copper : Rock);
                    }
                    for(int j=0;j<3;j++)
                    {
                        var roll=V(0,2.338f+.451f*j,2.636f*s);
                        m.Pipe(roll-X*1.386f,roll+X*1.386f,.208f,Pearl,pin);
                        foreach(int k in Signs)Pivot(roll+X*(k*1.138f),X,.068f,.235f);
                    }
                    for(int i=0;i<6;i++)
                    {
                        float x=(i-2.5f)*1.802f;
                        var edge=V(x,4.142f,s*3.369f);
                        var ridge=V(x,5.215f,s*2.312f);
                        m.Beam(edge,ridge,1.761f,.197f,Shell);
                    }
                }
                m.Box(0,4.875f,0,10.193f,.287f,.434f,Iron);
                m.Box(0,5.078f,0,10.791f,.16f,4.563f,Steel);
                for(int i=0;i<6;i++)
                    Cast(V((i-2.5f)*1.802f,5.242f,0),V(1.769f,.223f,4.681f),.104f,i%3==0 ? Shell : Pearl);
                foreach(int k in Signs)
                {
                    var lamp=V(k*5.582f,4.973f,0);
                    m.Beam(lamp-Z*.71f,lamp+Z*.71f,.123f,.153f,Light);
                    foreach(int s in Signs)
                    {
                        var mount=V(k*PackedTie,5.321f,s*1.775f);
                        m.Beam(mount,mount+Y(.235f),.196f,.347f,Iron);
                        Pivot(mount+Y(.143f),X,.152f,.106f);
                    }
                }
            }

            private void Lift()
            {
                Cast(Vector3.zero,V(.783f,.332f,1.473f),.096f,Copper);
                // The top carriage and its four lower pick points translate
                // on matching track centres on either side of the roof.
                Cast(Y(.866f),V(1.356f,.193f,1.225f),.141f,Iron);
                Cast(Y(1.015f),V(.901f,.167f,1.071f),.083f,Brass);
                m.Box(0,1.097f,0,.472f,.064f,.896f,Shell);
                foreach(int s in Signs)
                {
                    Pivot(V(s*.278f,.084f,0),Z,.831f,.134f);
                    m.Beam(V(.301f*s,.083f,0),V(.301f*s,.841f,0),.136f,.208f,Steel);
                    m.Beam(V(.298f*s,-1.199f,-.736f),V(.298f*s,-1.199f,.736f),.06f,.067f,Brass);
                    foreach(int k in Signs)
                    {
                        var line=V(.231f*s,-.086f,.562f*k);
                        m.Pipe(line,line-Y(1.651f),.027f,Rope,pin);
                        var upright=V(.298f*s,-1.199f,.702f*k);
                        m.Beam(upright,upright-Y(.513f),.071f,.073f,Brass);
                    }
                }
                Cast(Y(-1.731f),V(.774f,.162f,1.578f),.064f,Iron);
                foreach(int s in Signs)
                {
                    m.Beam(V(0,-1.76f,s*.675f),V(0,-2.259f,s*.89f),.156f,.173f,Brass);
                    m.Beam(V(0,-2.259f,s*.89f),V(0,-2.428f,s*.572f),.149f,.122f,Steel);
                }
            }

            // FS-K03. Service aisle between two independent rows of finned
            // exchangers. Light passes between every panel, including LOD2.
            private void Radiator()
            {
                foreach(int s in Signs)
                {
                    foreach(int k in Signs)
                    {
                        var p=V(2.85f*s,.227f,2.432f*k);
                        Cast(p,V(5.131f,.413f,.376f),.096f,Rock);
                        var feed=V(2.85f*s,.273f,3.222f*k);
                        m.Pipe(feed-X*2.369f,feed+X*2.369f,.114f,Brass,pin);
                        m.Pipe(feed-X*2.368f,feed-X*2.368f+Y(.657f),.117f,Copper,pin);
                    }
                    m.Pipe(V(.283f*s,.283f,-3.198f),V(.283f*s,.283f,3.198f),.116f,Copper,pin);
                    m.Pipe(V(-5.216f,.278f,3.224f*s),V(5.216f,.278f,3.224f*s),.079f,Copper,pin);
                }
                Cast(Y(.411f),V(1.074f,.647f,3.829f),.139f,Coal);
                if(lod<2)Cast(Y(.743f),V(.831f,.097f,3.622f),.081f,Copper);
            }

            private void HeatExchanger()
            {
                for(int i=-3;i<=3;i++)
                {
                    float x=i*.667f;
                    var lower=V(x,.151f,0);
                    var mid=V(x,2.053f,0);
                    Cast(mid,V(.184f,3.849f,4.821f),.069f,i%2==0 ? Coal : Rock);
                    m.Box(x,3.991f,0,.197f,.054f,4.681f,Copper);
                    foreach(int s in Signs)
                    {
                        var edge=lower+Z*(2.405f*s);
                        m.Beam(edge,edge+Y(3.828f),.124f,.108f,Brass);
                        m.Beam(edge+Y(.61f),edge+Z*(.674f*s)-Y(.177f),.188f,.147f,Brass);
                        Pivot(edge,X,.174f,.141f);
                        if(lod==0)m.Pipe(edge+Y(.75f),edge+Y(3.732f),.047f,Polish,6);
                    }
                    if(lod==0)
                    for(int j=-2;j<=2;j++)
                        m.Box(x,2.038f,j*.851f,.203f,3.752f,.028f,Flint);
                }
            }

            private void Monitor()
            {
                // One capacity tab per yard, sliding inside the fixed plinth.
                Cast(Y(.169f),V(.461f,.493f,2.582f),.072f,Iron);
                Cast(Y(.441f),V(.643f,.148f,2.742f),.157f,Brass);
                m.Box(0,.528f,0,.488f,.043f,1.44f,Pearl);
                if(lod==0)foreach(int s in Signs)
                    m.Drum(V(0,.524f,s*1.022f),.104f,.101f,.035f,Steel,pin);
            }

            // FS-L01. Freestanding eight-point base at the edge of its
            // circular apron. The heel, elbow and sheave all share Z axes.
            private void Landing()
            {
                int n=Count(64,40,24);
                var centre=V(1.313f,.152f,0);
                m.Drum(centre,7.632f,7.564f,.304f,Steel,n);
                m.Arc(centre+Y(.141f),7.21f,7.612f,.103f,Iron,0,Turn,n);
                if(lod<2)
                {
                    m.Arc(centre+Y(.151f),7.038f,7.136f,.049f,Brass,0,Turn,n);
                    for(int j=1;j<=3;j++)
                        m.Arc(centre+Y(.151f),j*1.59f,j*1.59f+.043f,.018f,Rope,0,Turn,n);
                }
                for(int j=0;j<14;j++)
                {
                    var p=centre+Y(.161f)+Ray(j*Turn/14)*6.733f;
                    if((p-Bearing).sqrMagnitude<9)continue;
                    m.Drum(p,.313f,.264f,.059f,Copper,pin);
                    m.Drum(p+Y(.032f),.163f,.122f,.052f,Light,pin);
                }
                var foot=Bearing-Y(.34f);
                m.Drum(foot+Y(.552f),2.426f,2.306f,1.104f,Coal,round);
                m.Drum(foot+Y(1.203f),2.297f,2.283f,.201f,Shell,round);
                m.Drum(foot+Y(1.337f),2.102f,1.981f,.201f,Copper,round);
                for(int i=0;i<8;i++)
                {
                    float angle=i*Turn/8+.191f;
                    var r=Ray(angle);
                    var p=foot+3.015f*r;
                    Cast(p+Y(.213f),V(.816f,.426f,.669f),.115f,Iron,angle*Mathf.Rad2Deg);
                    m.Beam(foot+1.927f*r+Y(.986f),p+Y(.424f),.628f,.493f,Rock);
                    if(lod<2)
                    {
                        Pivot(p+Y(.423f),Vector3.Cross(Vector3.up,r),.414f,.17f);
                        m.Beam(foot+2.244f*r+Y(1.073f),p+Y(.643f),.148f,.058f,Brass);
                    }
                }
                if(lod==2)return;
                var b=foot+V(.548f,.323f,3.176f);
                var h=foot+V(.548f,1.366f,2.221f);
                foreach(int s in Signs)m.Pipe(b+X*(.293f*s),h+X*(.293f*s),.032f,Brass,6);
                for(int i=0;i<7;i++)
                {
                    var p=Vector3.Lerp(b,h,(i+.5f)/7);
                    m.Pipe(p-X*.301f,p+X*.301f,.029f,Brass,6);
                }
            }

            private void Derrick()
            {
                m.Drum(Y(1.207f),1.884f,1.757f,.274f,Brass,round);
                m.Drum(Y(1.486f),1.708f,1.594f,.329f,Iron,round);
                Cast(Y(1.991f),V(2.44f,.743f,2.725f),.286f,Coal);
                // Rear stack of cut corners and a warm compression band.
                m.Beam(Y(1.887f),V(-2.168f,2.21f,0),.796f,.617f,Brass);
                for(int j=0;j<3;j++)
                    Cast(V(-2.773f+j*.478f,2.435f,0),V(.432f,2.324f,2.891f),.173f,j==1 ? Coal : Rock);
                Cast(V(-2.12f,2.442f,0),V(.101f,2.381f,2.962f),.045f,Brass);
                var heel=V(.813f,2.275f,0);
                var axis=(Shoulder-heel).normalized;
                var edge=Vector3.Cross(axis,Z);
                foreach(int s in Signs)
                {
                    var a=heel+Z*(s*1.029f);
                    var b=Shoulder+Z*(s*1.029f);
                    foreach(int k in Signs)
                    {
                        m.Beam(a+edge*(k*.856f),b+edge*(k*.676f),.287f,.36f,Pearl);
                        m.Beam(a,a+edge*(k*.886f),.238f,.413f,Pearl);
                        m.Beam(b,b+edge*(k*.709f),.242f,.381f,Pearl);
                    }
                    for(int j=0;j<5;j++)
                    {
                        float t=j/5f;
                        var p=Vector3.Lerp(a,b,t)+edge*((j%2==0 ? 1 : -1)*(.852f-.176f*t));
                        var q=Vector3.Lerp(a,b,t+.2f)-edge*((j%2==0 ? 1 : -1)*(.817f-.176f*t));
                        m.Beam(p,q,.216f,.239f,Pearl);
                        if(lod<2)Pivot(p,Z,.175f,.167f);
                    }
                    var foot=heel+V(.527f,0,.298f*s);
                    var strut=Shoulder+V(.41f,-1.023f,.298f*s);
                    var piston=Vector3.Lerp(foot,strut,.604f);
                    m.Pipe(foot,piston,.174f,Iron,pin);
                    m.Pipe(piston,strut,.121f,Brass,pin);
                    m.Beam(piston-Z*(s*.315f),piston,.234f,.312f,Rock);
                    // Protective bellows. Both outer faces show raised folds.
                    float start=s>0 ? .152f : Mathf.PI-3.488f;
                    Pleat(Shoulder+Z*(1.334f*s),s*X,Vector3.up,start,start+3.336f,.328f,1.986f,
                        .165f,.227f,Count(18,10,6));
                    if(lod<2)
                    {
                        var basePlate=V(-.217f,1.664f,1.423f*s);
                        var rail=basePlate+Y(.697f);
                        m.Beam(basePlate-X*.617f,basePlate+X*.662f,.327f,.136f,Rock);
                        m.Pipe(rail-X*.567f,rail+X*.617f,.029f,Brass,6);
                        foreach(int j in Signs)
                            m.Pipe(basePlate+X*(.568f*j),rail+X*(.568f*j),.03f,Brass,6);
                    }
                }
                Pivot(heel,Z,1.402f,.419f);
                Pivot(Shoulder,Z,1.586f,.407f);
            }

            private void Boom()
            {
                Vector3 Point(float t,float s,float sign)=>X*(t*(Tip.x-1.066f))+
                    Y(.287f*t+sign*(1.055f-.551f*t))+Z*(s*(.676f-.361f*t));
                foreach(int s in Signs)
                {
                    foreach(int k in Signs)
                        m.Beam(Point(0,s,k),Point(1,s,k),.235f,.259f,Pearl);
                    m.Beam(Point(0,s,-1),Point(0,s,1),.275f,.356f,Shell);
                    for(int i=0;i<7;i++)
                    {
                        int side=i%2==0 ? 1 : -1;
                        var a=Point(i/7f,s,side);
                        var b=Point((i+1)/7f,s,-side);
                        m.Beam(a,b,.175f,.206f,Shell);
                        if(lod<2)
                        {
                            Pivot(b,Z,.148f,.148f);
                            if(i%2==1)m.Beam(a,V(a.x,a.y,0),.155f,.175f,Copper);
                        }
                    }
                    m.Beam(Point(1,s,1),Tip+Z*(s*.298f),.191f,.26f,Pearl);
                    m.Beam(Point(1,s,-1),Tip+Z*(s*.298f),.191f,.26f,Iron);
                }
                Pivot(X*(Tip.x-1.066f)+Y(.787f),Z,.459f,.277f);
                Pivot(Tip,Z,.413f,.321f);
            }

            private void Reeving()
            {
                foreach(int s in Signs)
                {
                    var p=Z*(s*.206f);
                    m.Pipe(p,p-Y(1),.046f,Rope,pin);
                    if(lod==0)m.Pipe(p+X*.132f,p+X*.132f-Y(1),.027f,Brass,6);
                }
            }

            private void Block()
            {
                Cast(Vector3.zero,V(.701f,.784f,.76f),.133f,Iron);
                Pivot(Vector3.zero,Z,.391f,.221f);
                m.Pipe(Y(-.257f),Y(-.704f),.161f,Brass,pin);
                Pivot(Y(-.583f),Z,.172f,.207f);
                int n=Count(13,9,6);
                Vector3 Curve(int i)
                {
                    float a=(i/(float)n)*Mathf.PI*1.297f;
                    return V(.452f-.452f*Mathf.Cos(a),-.704f-.452f*Mathf.Sin(a),0);
                }
                for(int i=0;i<n;i++)
                    m.Pipe(Curve(i),Curve(i+1),.181f-i*.081f/n,Brass,pin,i==n-1 ? .37f : 1);
            }
        }
    }
}
#endif
