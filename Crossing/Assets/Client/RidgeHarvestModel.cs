#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.RidgeCollectors;

namespace Crossing
{
    // CU-U06 and FS-U07 face +Z. All poses come from the current report and
    // simulation clock so a paused game or a newly visible unit needs no replay.
    internal sealed class RidgeHarvestModel
    {
        private readonly Action<Contact,float,float> pose;
        private static readonly Contact Rest=new();
        private static readonly MaterialPropertyBlock RareOre=new();
        private readonly List<Renderer> cargo=new();
        private bool rare;
        private Transform edge=null!;
        private Transform? other;
        private bool lowered;
        private Action<Vector3?>? discharge;
        private float flow, batch;

        // Resolve after the recipient has been posed, even when the Sifter
        // occurs first in the report. Concealment leaves no ghost stream.
        internal void Pour(Vector3? intake) => discharge?.Invoke(intake);

        // Sample after Pose. The contact follows both the graded chassis and
        // the articulated tool. A lifted edge cannot throw grit.
        internal UnityEngine.Pose? CuttingPoint(bool right)
        {
            var tip=right && other!=null ? other : edge;
            return lowered && tip.gameObject.activeInHierarchy
                ? new UnityEngine.Pose(tip.position,tip.rotation) : null;
        }

        static RidgeHarvestModel() => RareOre.SetFloat("_RareCargo",1);

        public RidgeHarvestModel(Transform root,Hull kind,Material surface)
        {
            pose=kind switch
            {
                Hull.Sluice => Excavator(root,surface),
                Hull.Sifter => Separator(root,surface),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            Pose(Rest,0,0);
        }

        // Bind all LOD children once, including the inactive scoop and falling
        // pieces. The same reported batch moves between them during a pour.
        private Transform Pile(Transform root)
        {
            cargo.AddRange(root.GetComponentsInChildren<Renderer>(true));
            return root;
        }

        public void Pose(Contact unit,float clock,float travel)
        {
            bool gold=unit.Cargo>0 && unit.CargoKind==1;
            if(rare!=gold)
            {
                foreach(var part in cargo) part.SetPropertyBlock(gold ? RareOre : null);
                rare=gold;
            }
            pose(unit,clock,travel);
        }

        private static float Ease(float t) => Mathf.SmoothStep(0,1,t);
        private static bool Cutting(Contact u) => u.State==Work.Gather && u.WorkTicks>0 && u.Cargo==0;
        private static float Cut(Contact u) => 1f-u.WorkTicks/(float)Mathf.Max(1,u.Detail.Total);
        private static float Since(float clock,int tick,float duration) =>
            tick>0 ? Mathf.Clamp01((clock-tick/(float)Duel.Rate)/duration) : 1;

        // A returning Sluice can acquire its road bearing one tick after cutting.
        // Use the reported seam while turning away, never a cached previous
        // frame. A redacted, exhausted or released assignment gives no offset.
        internal static Quaternion Departure(DuelView view,Contact unit,float heading,float clock)
        {
            if(!unit.WorldScale || unit.State!=Work.Return || unit.Cargo<=0 ||
                (uint)unit.NodeId>=(uint)view.Layout.SiteTotal) return Quaternion.identity;
            float turn=Since(clock,unit.Detail.Charge,.4f);
            if(turn>=1) return Quaternion.identity;
            var seam=view.Layout.Site(unit.NodeId);
            float cut=Mathf.Atan2(seam.X-unit.X,unit.Y-seam.Y)*Mathf.Rad2Deg;
            return Quaternion.AngleAxis(Mathf.DeltaAngle(heading,cut)*(1-Ease(turn)),Vector3.up);
        }

        // The model sees only the cargo in its filtered report. Scale a
        // partial final batch about the floor, leaving even one unit visible.
        private float Volume(Contact u)
        {
            if(u.Cargo<=0) return 0;
            int capacity=(u.ActorStats??RidgeConfig.Default).Load(rare);
            return Mathf.Lerp(.12f,1f,u.Cargo/(float)Mathf.Max(1,capacity));
        }

        private static float Ore(Transform pile,float volume,float floor=0)
        {
            bool loaded=volume>0;
            if(pile.gameObject.activeSelf!=loaded) pile.gameObject.SetActive(loaded);
            if(!loaded) return 0;
            float scale=Mathf.Pow(volume,1f/3f);
            pile.localScale=Vector3.one*scale;
            // The lower ring of the ore sits just above its pivot. Seat that
            // ring on the receiver floor even for the last partial load.
            if(floor>0) pile.localPosition=Vector3.up*(-floor*scale);
            return scale;
        }

        // Reuse the authored fractured ore, including all its lower levels.
        // The three pieces are local to the machine, so sockets, grade and
        // changes of scale apply to the whole path, even on a direct seek.
        private Transform[] Stream(Transform body,string key,Material surface)
        {
            var pieces=new Transform[3];
            for(int i=0;i<pieces.Length;i++)
                pieces[i]=Pile(RidgeKit.Place(body,key,Vector3.zero,surface));
            return pieces;
        }

        private static Vector3 Arc(Vector3 start,Vector3 end,float t,float rise) =>
            Vector3.Lerp(start,end,t)+Vector3.up*(4*rise*t*(1-t));

        private Action<Contact,float,float> Excavator(Transform root,Material surface)
        {
            var body=RidgeKit.Place(root,Sluice,Vector3.zero,surface);
            RidgeGlass.Place(body,Canopy);
            var front=Mount(body,"FrontAxle",Axle,surface);
            var middle=Mount(body,"CentreAxle",Axle,surface);
            var rear=Mount(body,"RearAxle",Axle,surface);
            float radius=front.parent.localPosition.y;
            var bowl=Mount(body,"BowlPivot",Bowl,surface);
            edge=Socket(bowl,"CuttingEdge");
            var scoop=Pile(Mount(bowl,"ScoopLoad",Bite,surface));
            var hopper=Pile(Mount(body,"Hopper",HopperLoad,surface));
            var spill=Stream(body,Bite,surface);
            return (unit,clock,travel)=>
            {
                front.localRotation=middle.localRotation=rear.localRotation=
                    Quaternion.AngleAxis(travel*Mathf.Rad2Deg/radius,Vector3.right);

                // Lower the edge at the seam. No ore appears until the debit.
                // Charge records the extraction tick, including a stopped load.
                float volume=Volume(unit);
                // Curl to the hopper, then bring the empty tool back to
                // road clearance. Both halves use the reported pickup tick.
                const float pourSeconds=.75f, dumpAngle=97, travelAngle=9;
                float phase=volume>0 ? 2*Since(clock,unit.Detail.Charge,2*pourSeconds) : 2;
                float curl=Mathf.Min(phase,1);
                float lift=Cutting(unit) ? 1-Ease(Cut(unit)*3) : 1;
                lowered=Cutting(unit) && lift<=.001f;
                float angle=phase<1 ? dumpAngle*Ease(curl)
                    : Mathf.Lerp(dumpAngle,travelAngle,Ease(phase-1))*lift;
                bowl.localRotation=Quaternion.Euler(-angle,0,0);
                float lifted=Ease(Mathf.InverseLerp(.55f,1,curl));
                float bite=Mathf.SmoothStep(.15f,1,curl*4);
                float size=Ore(scoop,volume*(1-lifted)*bite*bite*bite);
                // A smaller bite nests deeper in the curved liner. Local
                // offsets in metres fitted against all three bucket levels.
                if(size>0) scoop.localPosition=Vector3.up*(size*(.024f+.040f*size)-.14f);
                // The first stones must cross the rim before the mound grows.
                float heap=Ore(hopper,volume*Ease(Mathf.InverseLerp(.78f,1,curl)),.012f);
                for(int i=0;i<spill.Length;i++)
                {
                    float t=(curl-.46f-.11f*i)/.32f;
                    var piece=spill[i];
                    if(curl>=1 || t<=0 || t>=1) { Ore(piece,0); continue; }
                    float lane=i-1;
                    float scale=Ore(piece,volume*.018f*Ease(t*5)*Ease((1-t)*5));
                    var start=bowl.parent.localPosition+bowl.localRotation*
                        (scoop.parent.localPosition+new Vector3(lane*.47f,.24f,.07f));
                    var end=hopper.parent.localPosition+new Vector3(lane*.21f,.56f*heap,.15f);
                    piece.localRotation=Quaternion.Euler(-135*t,35*lane,24*lane*t);
                    piece.localPosition=Arc(start,end,t,.62f)-piece.localRotation*Vector3.up*(.18f*scale);
                }
            };
        }

        // Each rigid lateral beam sweeps about its hip. During stance the
        // roller travels back the distance advanced by the chassis. The rear
        // roller faces along the road and supports the trailing yoke.
        private static void Beam(Transform beam,int side,Vector3 foot,float travel,bool walking)
        {
            const float stride=.54f, stance=2f/3f;
            float cycle=walking ? Mathf.Repeat(travel/stride+(side+1)/3f,1) : 0;
            float swing=Mathf.InverseLerp(stance,1,cycle);
            float pitch=-5*Mathf.Sin(Mathf.PI*swing);
            float yaw=180;
            if(side!=0)
            {
                float step=cycle<stance ? stance*.5f-cycle : stance*(Ease(swing)-.5f);
                float reach=foot.z*Mathf.Cos(pitch*Mathf.Deg2Rad)+foot.y*Mathf.Sin(pitch*Mathf.Deg2Rad);
                yaw=side*(walking ? Mathf.Acos(step*stride/reach)*Mathf.Rad2Deg : 90);
            }
            beam.localRotation=Quaternion.Euler(pitch,yaw,0);
        }

        private Action<Contact,float,float> Separator(Transform root,Material surface)
        {
            var body=RidgeKit.Place(root,Sifter,Vector3.zero,surface);
            var left=Mount(body,"LeftBeam",Step,surface);
            var right=Mount(body,"RightBeam",Step,surface);
            var rear=Mount(body,"RearBeam",Step,surface);
            var foot=Socket(left,"Foot").localPosition;
            var rake=Mount(body,"CrescentPivot",Rake,surface);
            edge=Socket(rake,"LeftTip");
            other=Socket(rake,"RightTip");
            var screen=Mount(body,"ScreenPivot",RidgeCollectors.Screen,surface);
            var lift=Mount(body,"LiftPivot",Lift,surface);
            var bin=Mount(lift,"TipPivot",Bin,surface);
            var load=Pile(Mount(bin,"BinLoad",BinLoad,surface));
            var outlet=Socket(bin,"Discharge");
            var stream=Stream(body,BinLoad,surface);
            // Preserve the fixed centre stand for historical recordings.
            int spacing=RidgeConvoy.Door(new RidgeSite(0,0,Hull.Sifter,0,0),Hull.Thimble,0).X;
            var intake=RidgeKilnModel.Intake-Vector3.forward*(spacing*.001f);
            bool world=false;
            discharge=receiver=>
            {
                Vector3 start=world ? outlet.position : body.InverseTransformPoint(outlet.position);
                Vector3 end=receiver.GetValueOrDefault();
                for(int i=0;i<stream.Length;i++)
                {
                    float t=flow*2-i*.5f;
                    var chunk=stream[i];
                    bool falling=receiver.HasValue && t>0 && t<1;
                    Ore(chunk,falling ? batch*.012f : 0);
                    if(!falling) continue;
                    chunk.localRotation=Quaternion.identity;
                    // Gravity remains vertical on a grade. The two endpoints
                    // already include their own heading, grade and scale.
                    var point=Vector3.Lerp(start,end,t);
                    point.y=Mathf.Lerp(start.y,end.y,t*t);
                    var offset=Vector3.right*((i-1)*.06f);
                    if(world) chunk.position=point+body.TransformVector(offset);
                    else chunk.localPosition=point+offset;
                }
            };
            return (unit,clock,travel)=>
            {
                var d=unit.Detail;
                bool cutting=Cutting(unit);
                bool walking=unit.State==Work.Move ||
                    unit.State==Work.Gather && !cutting && unit.Cargo==0 &&
                    (unit.X!=unit.TargetX || unit.Y!=unit.TargetY);
                Beam(left,-1,foot,travel,walking);
                Beam(right,1,foot,travel,walking);
                Beam(rear,0,foot,travel,walking);

                float dig=cutting ? Cut(unit) : 0;
                // Ease out of the final sieve crest before the paid handoff.
                // The Sifter has a cutting timer but no pickup timestamp.
                const float crest=11f/12;
                float down=cutting ? Ease(dig*4)*(1-Ease(Mathf.InverseLerp(crest,1,dig))) : 0;
                float raised=1-down;
                lowered=cutting && raised<=.001f;
                float shake=down*Mathf.Abs(Mathf.Sin(Mathf.Min(dig,crest)*6*Mathf.PI));
                rake.localRotation=Quaternion.Euler(-8*raised,0,0);
                screen.localRotation=Quaternion.Euler(-8*raised-5*shake,0,0);

                // A travel reservation alone cannot raise the bin. The server
                // starts the timer at contact and credits the Thimble once.
                float volume=Volume(unit);
                bool tipping=volume>0 && d.Mode==FieldOp.Transfer && d.Left>0 && d.Total>0;
                float phase=tipping ? 1f-d.Left/(float)d.Total :
                    volume==0 ? 1-Since(clock,d.Charge,.75f) : 0;
                float raise=55*Ease(phase/.62f);
                float tip=27*Ease(Mathf.InverseLerp(.34f,.70f,phase));
                lift.localRotation=Quaternion.Euler(-raise,0,0);
                bin.localRotation=Quaternion.Euler(raise-tip,0,0);

                batch=volume;
                flow=tipping ? Mathf.Clamp01(1-d.Left/Mathf.Min(.30f*d.Total,.60f*Duel.Rate)) : 0;
                Ore(load,volume*(1-Ease(flow)),.014f);
                world=unit.WorldScale;
                // Reuse the discharge pieces for loose gravel on the working
                // face only. Never fill the paid bin early or share a stream
                // with the Thimble. Both stops and reseeks resolve in one pose.
                if(cutting) Sift(stream,rake,screen,body.InverseTransformPoint(load.parent.position),dig);
                else if(!world) Pour(intake);
                else if(!tipping) Pour(null);
            };
        }

        private static void Sift(Transform[] stream,Transform rake,Transform screen,Vector3 bin,float dig)
        {
            for(int i=0;i<stream.Length;i++)
            {
                var piece=stream[i];
                float t=(dig-.50f-.05f*i)/.40f;
                if(t<=0 || t>=1) { Ore(piece,0); continue; }
                float lane=i==1 ? .56f : i==0 ? -.56f : -.39f;
                float size=Ore(piece,(.026f+.008f*i)*Ease(t*10));
                // Roll over the tooth line and up the two pierced leaves.
                float bed=Mathf.InverseLerp(.15f,.4f,t);
                var lip=rake.parent.localPosition+rake.localRotation*new Vector3(lane,-.23f,1.31f);
                var deck=screen.parent.localPosition+screen.localRotation*
                    new Vector3(lane,-.14f+.11f*bed,.94f-.68f*bed);
                float roll=Mathf.Clamp01(t/.15f);
                var point=Arc(lip,deck,roll,.18f)+Vector3.up*(.39f*size);
                // The last throw reaches the mouth as the committed load
                // appears. Earlier pieces fall below the near wall.
                float flight=Mathf.InverseLerp(.4f,1,t);
                var mouth=bin+new Vector3(lane*.18f,i==2 ? .64f : .34f,.05f*lane);
                piece.localRotation=Quaternion.Euler(-210*flight,lane*38,35*flight);
                piece.localPosition=Arc(point,mouth,flight,1.13f)-piece.localRotation*Vector3.up*(.39f*size);
            }
        }
    }
}
