#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // FS-K03..05, U02..04, U13. Rigid kits and their sockets are authored by
    // RidgeKilnGeometry. Only the mechanisms move here, in local metres.
    internal sealed class RidgeKilnModel
    {
        internal const string Skid="WorksSkidFS", Bay="SatelliteBayFS", Trolley="BayTrolleyFS",
            Case="FreightCaseFS", Hatch="WorkshopHatchFS", Vent="RadiatorHatchFS",
            Yard="RadiatorYardFS", Bank="HeatBankFS", Flags="HeatTabsFS",
            Apron="CranePadFS", Stand="CraneStandFS", Arm="CraneBoomFS",
            Lines="CraneLinesFS", Hook="CraneHookFS",
            Cup="ThimbleFS", Fan="ThimbleSightFS", Chute="ThimbleChuteFS",
            Ore="ThimbleOreFS", Rare="ThimbleRareFS",
            Thigh="ThimbleLinkFS", Shin="ThimbleShinFS", Shoe="ThimbleShoeFS",
            Post="ParasolFS", Crown="ParasolCrownFS", Leaf="ParasolLeafFS", Comb="ParasolCombFS",
            Bed="ShuttleFS", Reel="ShuttleReelFS", Drive="ShuttleAxleFS", Tread="ShuttleTreadFS",
            Tongue="ShuttleTongueFS", Brace="ShuttleShoesFS",
            Rim="EccentricFS", Sector="StrikerFS", Vanes="SweepCoolerFS",
            Hip="SweepLinkFS", Shank="SweepShinFS", Pad="SweepShoeFS";

        internal const int Petals=16;
        internal const int TreadLinks=16;
        internal const float ReelRadius=.705f,TrackRadius=.278f,TrackHalf=1.38f,TreadPitch=2*TrackHalf/TreadLinks;
        internal const float PackedWidth=8f,PackedLength=12f,PackedHeight=3.5f;
        internal const float PackedRail=2.841f,PackedTie=3.431f,PackedClipY=.561f,PackedClipZ=3.668f,PackedClipRadius=.129f;
        // Both upper belt faces are 67 mm below the shipping envelope.
        internal const float BeltTop=PackedHeight-.067f;
        internal static readonly Vector3 Intake=new Vector3(0,1.3f,1.1f);
        private Transform? receiver;
        private Transform? feed,portFeed,starboardFeed;
        internal Transform? SkidFrame { get; private set; }
        internal Vector3? IntakePoint => receiver != null && receiver.gameObject.activeInHierarchy
            ? receiver.TransformPoint(Intake-receiver.parent.localPosition) : null;
        private readonly Action<Contact,float,float,float>? pose;
        private Action<FieldDetail,float>? lift;
        private Action<Vector3>? aim;
        private Action<Transform>? sling;
        private static readonly Contact Rest=new();

        public RidgeKilnModel(Transform root,Hull kind,Material surface,bool packed=false)
        {
            if(packed)
            {
                if(kind is not (Hull.Workshop or Hull.Radiator))
                    throw new ArgumentOutOfRangeException(nameof(kind));
                var skid=Place(root,Skid,surface);
                CloseCase(skid,kind,surface);
                return;
            }
            pose=kind switch
            {
                Hull.Workshop or Hull.Radiator => Factory(root,kind,surface),
                Hull.Crane => Crane(root,surface),
                Hull.Thimble => Surveyor(root,surface),
                Hull.Parasol => Shade(root,surface),
                Hull.Shuttle => Engineer(root,surface),
                Hull.Eccentric => Striker(root,surface),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            pose(Rest,0,0,0);
        }

        public void Pose(Contact unit,float clock,float travel)
        {
            bool moving=unit.Detail.Mode==FieldOp.Sweep || unit.State is Work.Move or Work.Return ||
                unit.State==Work.Gather && unit.WorkTicks==0 || unit.State==Work.Attack && unit.FiringAt<=0;
            PoseTravel(unit,clock,travel,moving ? 1 : 0);
        }

        // The view knows whether an observed hull actually moved, including
        // opponents for which no private work order is available.
        internal void PoseTravel(Contact unit,float clock,float travel,float weight) =>
            pose?.Invoke(unit,clock,travel,Mathf.Clamp01(weight));

        public void PoseLift(FieldDetail mover,float clock) => lift?.Invoke(mover,clock);
        internal void AimHook(Vector3 target) => aim?.Invoke(target);
        internal void Carry(Transform skid) => sling?.Invoke(skid);

        private static void Show(Transform t,bool value)
        {
            if(t.gameObject.activeSelf!=value)t.gameObject.SetActive(value);
        }

        private static Transform Place(Transform parent,string key,Material material) =>
            RidgeKit.Place(parent,key,Vector3.zero,material);

        private static Transform Socket(Transform body,string name)
        {
            var t=body.Find(name);
            if(!t)throw new InvalidOperationException(body.name+" missing "+name);
            t.gameObject.layer=body.gameObject.layer;
            return t;
        }

        private static Transform Mount(Transform body,string socket,string key,Material material) =>
            Place(Socket(body,socket),key,material);

        // The paired rope master runs one metre down. Both endpoints are
        // measured in the same mounting frame, including any deck tilt.
        private static void Tension(Transform rope,Vector3 from,Vector3 to,float gauge)
        {
            var run=to-from;
            rope.SetLocalPositionAndRotation(from,Quaternion.FromToRotation(Vector3.down,run));
            rope.localScale=new Vector3(gauge,run.magnitude,gauge);
            Show(rope,true);
        }

        private static float Done(FieldDetail d) => d.Total>0 ? Mathf.Clamp01(1f-(float)d.Left/d.Total) : 0;

        private static Transform CloseCase(Transform skid,Hull kind,Material surface)
        {
            var shell=Mount(skid,"Deck",Case,surface);
            Mount(shell,"Hatch",kind==Hull.Workshop ? Hatch : Vent,surface);
            return shell;
        }

        private Action<Contact,float,float,float> Factory(Transform root,Hull kind,Material surface)
        {
            var skid=Place(root,Skid,surface);
            SkidFrame=skid;
            var shell=CloseCase(skid,kind,surface);
            var works=Mount(skid,"Deck",kind==Hull.Workshop ? Bay : Yard,surface);
            var shop=kind==Hull.Workshop;
            var carriage=shop ? Mount(works,"Rail",Trolley,surface) : null;
            var east=shop ? null : Mount(works,"East",Bank,surface);
            var west=shop ? null : Mount(works,"West",Bank,surface);
            var tabs=shop ? null : Mount(works,"Monitor",Flags,surface);
            return (unit,clock,travel,weight)=>
            {
                var d=unit.Detail;
                bool reverse=d.Mode==FieldOp.Unload && d.Load==0;
                bool packing=d.Mode==FieldOp.Pack || reverse;
                float fold=reverse ? 1-Done(d) : packing ? (d.Total>0 ? Done(d) : 1) : 0;
                if(unit.WorldScale && packing && d.Total>0) fold=new RidgeLiftPose(d).Fold;
                // Reset the original skid on a reversal, concealment change
                // or pooled reuse. Only a paired report may lift it again.
                skid.SetLocalPositionAndRotation(Vector3.zero,Quaternion.identity);
                Show(shell,fold>=.86f);
                Show(works,fold<.86f);
                if(shop)
                {
                    // Travel follows paid work. A held queue also holds the hoist.
                    float cycle=d.Mode==FieldOp.Service ? (d.Total>0 ? Done(d) : clock*.25f) :
                        unit.QueueTotal>0 ? 2f*(1-(float)unit.QueueTicks/unit.QueueTotal) : 0;
                    float stroke=d.Offline ? 0 : Mathf.Sin(cycle*2*Mathf.PI);
                    carriage!.localPosition=Vector3.right*(packing ? -4*fold : 3.45f*stroke);
                }
                else
                {
                    // Lower the two end racks onto the cassette. Keep the
                    // outer corners and the service aisle clear throughout.
                    east!.localRotation=Quaternion.Euler(0,0,fold*5.3f);
                    west!.localRotation=Quaternion.Euler(0,0,-fold*5.3f);
                    tabs!.localPosition=Vector3.up*(packing || d.Offline ? 0 : .35f);
                }
            };
        }

        private Action<Contact,float,float,float> Crane(Transform root,Material surface)
        {
            var pad=Place(root,Apron,surface);
            var turn=Mount(pad,"Bearing",Stand,surface);
            var boom=Mount(turn,"Elbow",Arm,surface);
            var cable=Mount(boom,"Sheave",Lines,surface);
            var hook=Mount(boom,"Sheave",Hook,surface);
            var sheave=hook.parent;
            var port=Place(turn,Lines,surface);
            var starboard=Place(turn,Lines,surface);
            // Keep the tackle rigid and plumb while the existing lattice
            // reaches a new radius. The sheave stays on the moving boom.
            cable.SetParent(turn,false);
            hook.SetParent(turn,false);
            void Plumb(float drop)
            {
                var point=turn.InverseTransformPoint(sheave.position);
                cable.localPosition=point;
                cable.localScale=new Vector3(1,drop,1);
                hook.localPosition=point+Vector3.down*drop;
            }
            void Set(float progress)
            {
                Show(port,false);
                Show(starboard,false);
                float raise=Mathf.Sin(progress*Mathf.PI);
                float pitch=15+12*raise;
                turn.localRotation=Quaternion.Euler(0,16*Mathf.Sin(progress*2*Mathf.PI),0);
                boom.localRotation=Quaternion.Euler(0,0,pitch);
                boom.localScale=Vector3.one;
                Plumb(4.89f-1.25f*raise);
            }
            lift=(d,clock)=>Set(Done(d));
            aim=world=>
            {
                // Convert once through the placed (and possibly rotated)
                // foundation. All offsets below are in the stand frame.
                var end=turn.parent.InverseTransformPoint(world);
                var elbow=boom.parent.localPosition;
                var line=RidgeLiftPose.Reach(end,elbow,sheave.localPosition.x);
                turn.localRotation=Quaternion.Euler(0,line.Yaw,0);
                boom.localRotation=Quaternion.Euler(0,0,line.Pitch);
                boom.localScale=new Vector3(line.Extension,1,1);
                Plumb(line.Drop);
            };
            // Hang the two actual restraint belts from the hook. Reuse the
            // reeving master at lighter gauge. Its local run is one metre
            // straight down. Solve after both endpoints have been posed.
            sling=skid=>
            {
                AimHook(skid.TransformPoint(Vector3.up*(BeltTop+2.1f)));
                var eye=hook.localPosition+new Vector3(RidgeLiftPose.HookX,-1,0);
                void Stay(Transform rope,int side)
                {
                    var pin=skid.TransformPoint(new Vector3(side*PackedTie,BeltTop,0));
                    Tension(rope,eye,turn.InverseTransformPoint(pin),.38f);
                }
                Stay(port,-1);
                Stay(starboard,1);
            };
            return (unit,clock,travel,weight)=>
            {
                float progress=unit.QueueTotal>0 ? Mathf.Clamp01(1f-(float)unit.QueueTicks/unit.QueueTotal) : 0;
                Set(progress);
            };
        }

        // Each foot has an authored hip, knee pin, ankle and support face.
        // Solve in the vertical plane joining hip and toe. During stance the
        // shoe travels back exactly as far as the root travels forwards.
        private readonly struct Leg
        {
            private readonly Transform upper,lower,foot;
            private readonly Vector3 rest;
            private readonly float thigh,shin;

            public Leg(Transform body,int i,Material surface,bool small)
            {
                var pin=Socket(body,"Hip"+i);
                upper=Place(pin,small ? Thigh : Hip,surface);
                lower=Place(pin,small ? Shin : Shank,surface);
                foot=Place(pin,small ? Shoe : Pad,surface);
                thigh=Socket(upper,"Knee").localPosition.z;
                shin=Socket(lower,"Ankle").localPosition.z;
                var contact=Socket(body,"Toe"+i).localPosition;
                rest=contact-pin.localPosition;
                foot.localRotation=Quaternion.LookRotation(new Vector3(contact.x,0,contact.z));
            }

            public void Plant(float phase,float stance,float stride,float rise)
            {
                float swing=Mathf.InverseLerp(stance,1,phase);
                float step=phase<=stance ? .5f*stance-phase : stance*(Mathf.SmoothStep(0,1,swing)-.5f);
                var toe=rest+new Vector3(0,rise*Mathf.Sin(Mathf.PI*swing),step*stride);
                float distance=toe.magnitude;
                var axis=toe/distance;
                float along=(thigh*thigh-shin*shin+distance*distance)/(2*distance);
                var up=Vector3.ProjectOnPlane(Vector3.up,axis).normalized;
                var knee=axis*along+up*Mathf.Sqrt(Mathf.Max(0,thigh*thigh-along*along));
                var side=Vector3.Cross(Vector3.up,axis);
                upper.localRotation=Quaternion.LookRotation(knee,Vector3.Cross(knee,side));
                lower.SetLocalPositionAndRotation(knee,Quaternion.LookRotation(toe-knee,Vector3.Cross(toe-knee,side)));
                foot.localPosition=toe;
            }
        }

        private Action<Contact,float,float,float> Surveyor(Transform root,Material surface)
        {
            var body=Place(root,Cup,surface);
            var sight=Mount(body,"Sight",Fan,surface);
            var chute=Mount(body,"Lip",Chute,surface);
            receiver=chute;
            var raw=Mount(body,"Bowl",Ore,surface);
            var rare=Mount(body,"Bowl",Rare,surface);
            var legs=new Leg[3];
            for(int i=0;i<legs.Length;i++)legs[i]=new Leg(body,i,surface,true);
            return (unit,clock,travel,weight)=>
            {
                var d=unit.Detail;
                bool accepting=d.Mode==FieldOp.Transfer && d.Left>0;
                bool scanning=d.Mode==FieldOp.Survey;
                bool loaded=unit.Cargo>0;
                bool precious=unit.CargoKind==1;
                Show(raw,loaded && !precious);
                Show(rare,loaded && precious);
                Show(chute,accepting);
                chute.localRotation=Quaternion.Euler(77*(1-Mathf.SmoothStep(0,1,Done(d)*2)),0,0);
                float yaw=accepting || loaded ? 84 : scanning ? 39*Mathf.Sin(clock*4) : d.Deployed ? -24 : 0;
                sight.localRotation=Quaternion.Euler(0,yaw,0);
                if(accepting)weight=0;
                const float stride=.36f;
                for(int i=0;i<legs.Length;i++)
                    legs[i].Plant(Mathf.Repeat(travel/stride+i/3f,1),2f/3,stride*weight,.095f*weight);
            };
        }

        private static Action<Contact,float,float,float> Shade(Transform root,Material surface)
        {
            var post=Place(root,Post,surface);
            var head=Mount(post,"Lift",Crown,surface);
            var comb=Mount(head,"Collar",Comb,surface);
            // One missing segment gives the work party an entry scallop.
            var leaves=new Transform[Petals-1];
            var bearings=new Quaternion[leaves.Length];
            for(int i=0;i<leaves.Length;i++)
            {
                leaves[i]=Mount(head,"Pin"+i,Leaf,surface);
                bearings[i]=Quaternion.Euler(0,(i+1)*360f/Petals,0);
            }
            return (unit,clock,travel,weight)=>
            {
                var d=unit.Detail;
                float progress=d.Mode==FieldOp.Deploy ? (d.Total>0 ? Done(d) : .5f) : d.Deployed ? 1 : 0;
                bool swapping=d.Mode is FieldOp.Cooling or FieldOp.Cover;
                Show(comb,d.Fitted && !swapping);
                head.localPosition=Vector3.up*(d.Fitted ? -1f+.47f*progress : .35f*Mathf.SmoothStep(0,1,progress*3));
                for(int i=0;i<leaves.Length;i++)
                {
                    Show(leaves[i],!d.Fitted && !swapping);
                    // The rolled leading edge lifts first. Retain 18 degrees
                    // of lap when open so adjacent rigid leaves never cross.
                    float open=Mathf.SmoothStep(0,1,(progress-.18f-.02f*i)/.53f);
                    leaves[i].localRotation=bearings[i]*Quaternion.Euler(84-74*open,0,59-41*open);
                }
            };
        }

        private static bool Feeding(Contact u) =>
            u.State==Work.Engineer && u.WorkTicks>0 && u.WorkTicks<u.BuildTotal;

        internal static bool VisibleFeed(DuelView view,Contact u)
        {
            if(!u.WorldScale || u.Kind!=Hull.Shuttle || !view.Reports(u) || !Feeding(u) ||
               (uint)u.Span>=view.Passages.Length) return false;
            var site=view.Passages[u.Span];
            return !site.Open && site.Builder==u.Id && site.Side==u.Seat && site.Left>0 &&
                site.Left<site.Total && RidgeEffects.SiteVisible(site,view) && (!site.Built || site.Cable);
        }

        // Attach to the upper tangent of the live QuayReel winding, not
        // the flange or a fixed point orbiting with the payout animation.
        internal static Vector3 Winding(Vector3 from,float radius)
        {
            float sq=from.x*from.x+from.y*from.y;
            if(sq<=radius*radius) return Vector3.up*radius;
            float a=radius*radius/sq;
            float b=Mathf.Sign(from.x)*radius*Mathf.Sqrt(sq-radius*radius)/sq;
            return new Vector3(from.x*a-from.y*b,from.y*a+from.x*b,0);
        }

        internal void Feed(DuelView view,Contact u,ValleyScene valley,Material works)
        {
            var tongue=feed!;
            bool active=VisibleFeed(view,u);
            var a=active ? valley.ActiveSpool(u.Span,0) : null;
            var b=active ? valley.ActiveSpool(u.Span,1) : null;
            if(a==null || b==null)
            {
                if(portFeed!=null) Show(portFeed,false);
                if(starboardFeed!=null) Show(starboardFeed,false);
                return;
            }
            // The tender faces inwards on either bank. Match its two reels
            // to the nearer rollers in the moving magazine.
            if(tongue.InverseTransformPoint(a.position).x>tongue.InverseTransformPoint(b.position).x)
                (a,b)=(b,a);
            void Pay(Transform rope,Transform reel,int side)
            {
                // Top leading edge of the first magazine slat above each roller.
                var start=new Vector3(side*.235f,.087f,.6325f);
                var from=reel.parent.InverseTransformPoint(tongue.TransformPoint(start))-reel.localPosition;
                var pin=reel.parent.TransformPoint(reel.localPosition+Winding(from,.405f*reel.localScale.x));
                Tension(rope,start,tongue.InverseTransformPoint(pin),.16f);
            }
            Pay(portFeed??=Place(tongue,Lines,works),a,-1);
            Pay(starboardFeed??=Place(tongue,Lines,works),b,1);
        }

        private Action<Contact,float,float,float> Engineer(Transform root,Material surface)
        {
            var bed=Place(root,Bed,surface);
            var left=Mount(bed,"Left",Reel,surface);
            var right=Mount(bed,"Right",Reel,surface);
            var tongue=Mount(bed,"Feed",Tongue,surface);
            feed=tongue;
            var feet=Mount(bed,"Jacks",Brace,surface);
            var front=Mount(bed,"Front",Drive,surface);
            var rear=Mount(bed,"Rear",Drive,surface);
            var upper=Mount(bed,"ReturnRun",Tread,surface);
            var lower=Mount(bed,"GroundRun",Tread,surface);
            upper.localRotation=Quaternion.Euler(0,0,180);
            return (unit,clock,travel,weight)=>
            {
                // A reserved job may still be travelling. A decrement of paid
                // work is the same physical start used by the crossing.
                bool feeding=Feeding(unit);
                float paid=feeding ? (unit.BuildTotal-unit.WorkTicks)*.14f : 0;
                left.localRotation=right.localRotation=Quaternion.Euler(-Mathf.Rad2Deg*paid/ReelRadius,0,0);
                tongue.localPosition=Vector3.forward*(feeding ? .28f+.07f*Mathf.Sin(paid*6) : 0);
                feet.localPosition=Vector3.up*(feeding ? 0 : .21f);
                front.localRotation=rear.localRotation=Quaternion.Euler(Mathf.Rad2Deg*travel/TrackRadius,0,0);
                // Both straight runs share one repeated pair of shoes. Wrap
                // one pitch under the two end guards at the tangent points.
                float phase=Mathf.Repeat(travel+.5f*TreadPitch,TreadPitch)-.5f*TreadPitch;
                upper.localPosition=Vector3.forward*phase;
                lower.localPosition=Vector3.back*phase;
            };
        }

        private static Action<Contact,float,float,float> Striker(Transform root,Material surface)
        {
            var body=Place(root,Rim,surface);
            var sector=Mount(body,"Race",Sector,surface);
            var vanes=Mount(sector,"Cooler",Vanes,surface);
            var legs=new Leg[6];
            for(int i=0;i<legs.Length;i++)legs[i]=new Leg(body,i,surface,false);
            return (unit,clock,travel,weight)=>
            {
                var d=unit.Detail;
                bool sweep=d.Mode==FieldOp.Sweep;
                Show(vanes,!sweep && d.Charge>0);
                sector.localRotation=Quaternion.Euler(0,sweep ? (d.Total>0 ? Done(d)*(d.Returning ? -720 : 720) : clock*180) : 0,0);
                const float stride=.46f;
                for(int i=0;i<legs.Length;i++)
                    legs[i].Plant(Mathf.Repeat(travel/stride+i*.5f,1),.5f,stride*weight,.102f*weight);
            };
        }
    }
}
