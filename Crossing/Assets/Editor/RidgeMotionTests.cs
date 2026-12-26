#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class RidgeMotionTests
    {
        private static void Check(bool valid,string message)
        {
            if(!valid) throw new InvalidOperationException("Ridge motion: "+message);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Verify()
        {
            HeldFramesDistinguishReplacementsLateReadersAndRewinds();
            PicksUseTheDisplayedWalkerAndRampOverride();
            InputUsesOnlyTheSubmittedFrame();
            DensePicksPreserveDepthOrderAndRevocation();
            SelectionAndGroupsRetireWithTheirIdentity();
            KeyboardGroupsRespectDelegationAndCarriers();
            ReassignedAndRevealedWalkersLoseTheirStride(1,Hull.Worker,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Scout,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,(long)int.MaxValue+1,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,0,true);
            OnlyContinuousFerryAndBerthCanCarryAStance();
            FittingsRejectTransferredOwnersAndSkippedFrames();
        }

        // As in RidgeApertureTests, use level ground away from the origin.
        private static T Empty<T>() where T:class => (T)FormatterServices.GetUninitializedObject(typeof(T));
        private static readonly RidgeMap Map=RidgeMap.Reference.AtScale();
        private const int Tick=Duel.Rate;
        private static Contact Actor(int x=0,int seat=0,Hull kind=Hull.Worker,long sighting=0,int id=1) =>
            new() { Id=id,Seat=seat,Kind=kind,X=RidgeLayout.OriginX+3*RidgeLayout.Bank+x,Y=Map.MainY,
                WorldScale=true,Health=1,Maximum=1,Sighting=sighting };

        // Deliberately give both seats the same faction. ID, role, paint and
        // sighting alone cannot distinguish a transfer between these owners.
        private static DuelView Report(int tick,params Contact[] actors) =>
            new DuelView { Tick=tick,Map=Arena.Ridge,Layout=Map,Units=actors }.PairedView(Side.Custodians,Side.Custodians);

        private static void HeldFramesDistinguishReplacementsLateReadersAndRewinds()
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            RidgePresentationFrame Sample(DuelView report)
            {
                var delta=motion.Advance(report,valley,0,0,true);
                var frame=motion.Frame;
                Check(ReferenceEquals(report,frame.Report) && motion.Seconds==frame.Seconds && delta==frame.Delta,"Frame differs from sampled pose.");
                return frame;
            }
            var view=Report(Tick,Actor());
            var first=Sample(view);
            var repeated=Sample(view);
            Check(repeated.Follows(first) && !repeated.Follows(repeated),"Repeated tick or duplicated sample.");
            var events=view.WithEvents(Array.Empty<BattleEvent>());
            events.Layout=RidgeMap.Reference.AtScale();
            Check(motion.Visible(events,view.Units[0]),"Detached survey rejected an event-only update.");
            var attached=Sample(events);
            Check(attached.Follows(repeated) && !attached.Follows(first),"Reader missed a frame.");

            var replacement=Report(Tick,Actor(100));
            Check(!motion.Visible(replacement,replacement.Units[0]),"Replacement inherited a stale pick.");
            var corrected=Sample(replacement);
            Check(corrected.Follows(attached) && corrected.Delta==0 &&
                motion[1].Position.x==RidgeField.World(replacement.Units[0].X,Map.MainY,Map.Station).x,
                "Held position correction missed.");
            Check(!motion.Visible(view.Units[0]) && !motion.Visible(view,view.Units[0]),"Old row picked the new pose.");

            var viewer=Report(Tick,Actor());
            viewer.SwitchPairedViewer(1);
            Check(!motion.Visible(viewer,viewer.Units[0]),"Pose crossed viewers.");
            var switched=Sample(viewer);
            Check(!switched.Follows(corrected),"Viewer kept prior history.");
            var grants=viewer.WithEvents(Array.Empty<BattleEvent>());
            grants.ControlMask=0;
            var revoked=Sample(grants);
            Check(!revoked.Follows(switched),"Mask change kept prior history.");
            var rewind=grants.WithEvents(Array.Empty<BattleEvent>());
            rewind.Tick--;
            Check(!motion.Visible(rewind,rewind.Units[0]),"Rewind picked a future pose.");
            var earlier=Sample(rewind);
            Check(!earlier.Follows(revoked) && earlier.Session!=revoked.Session,"Rewind kept motion history.");
            motion.Clear();
            Check(motion.Frame.Report==null && !motion.Visible(1),"Clear retained the report or walker.");
            var resumed=Sample(rewind);
            Check(resumed.Sequence>earlier.Sequence && !resumed.Follows(earlier),"Reused session after clearing.");
            var faction=rewind.WithEvents(Array.Empty<BattleEvent>()).PairedView(Side.FarShore,Side.Custodians);
            faction.ControlMask=rewind.ControlMask;
            Check(!Sample(faction).Follows(resumed) && motion[1].Faction==Side.FarShore,"Seat faction was stale.");
            var lost=Actor();
            lost.Health=0;
            Sample(Report(Tick,lost));
            Check(!motion.Visible(1) && motion.Groups.Company.Count==0,"A casualty remained visible.");
        }

        private static void SelectionAndGroupsRetireWithTheirIdentity()
        {
            var selected=new HashSet<int>();
            var groups=new Dictionary<int,HashSet<int>>();
            var first=Report(Tick,Actor());
            bool Keep(DuelView next)
            {
                selected.Add(1);
                groups[1]=new HashSet<int>{1};
                bool same=RidgeSelection.Reconcile(first,next,selected,groups);
                Check(selected.Count==(groups.Count==0 ? 0 : groups[1].Count),"Stale selection or hotkey.");
                return same && selected.Contains(1);
            }
            Check(Keep(Report(Tick+1,Actor(100))) && Keep(Report(Tick,Actor(100))),"Ordinary continuity lost.");
            Check(!Keep(Report(Tick+1,Actor(sighting:1))) && !Keep(Report(Tick+1,Actor(kind:Hull.Scout))) &&
                !Keep(Report(Tick+1,Actor(seat:1))) && !Keep(Report(Tick+1)),"An ID survived replacement.");
            var revoked=Report(Tick+1,Actor());
            revoked.ControlMask=0;
            Check(!Keep(revoked) && groups.Count==0 && !Keep(Report(Tick-1,Actor())) && groups.Count==0,
                "A session cut kept a group.");
            var aboard=Report(Tick+1,Actor(kind:Hull.Ferry,id:2));
            aboard.Residents=new[]{new Resident{Id=1,Kind=Hull.Worker,Host=2,Health=1,Maximum=1,DeckSlot=1}};
            selected.Add(1);
            groups[1]=new HashSet<int>{1};
            Check(RidgeSelection.Reconcile(first,aboard,selected,groups) && selected.Count==0 && groups[1].Contains(1) &&
                RidgeSelection.Reconcile(aboard,Report(Tick+2,Actor()),selected,groups) && groups[1].Contains(1),
                "Boarding or landing retired the owner's saved crew.");
        }

        private static void KeyboardGroupsRespectDelegationAndCarriers()
        {
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,0,sight:2,control:2),
                new RidgeParticipant(1,0,Side.Custodians,RidgeController.Human,1),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human,1));
            var view=Report(Tick,Actor(),Actor(seat:1,id:2),Actor(seat:2,id:3),
                Actor(id:4,kind:Hull.Ferry),Actor(id:5,kind:Hull.Ferry,seat:1)).WithRoster(roster);
            // Deliberately include a bogus allied resident. A delegated
            // carrier cannot grant access to its owner's private roster.
            view.Residents=new[] {new Resident { Id=6,Host=4,Health=1,Kind=Hull.Worker },
                new Resident { Id=7,Host=5,Health=1,Kind=Hull.Worker }};
            var ids=new HashSet<int>{1,2,3,6,7,8};
            var selected=new HashSet<int>{4};
            var hosts=new HashSet<int>();
            var counts=RidgeSelection.Recall(view,ids,selected,hosts,false,false);
            Check(ids.SetEquals(new[]{1,2,6}) && selected.SetEquals(new[]{1,2}) &&
                counts==(1,1) && hosts.SetEquals(new[]{4}),"Group lost a delegated contact or exposed a resident.");
            hosts.Clear();
            RidgeSelection.Recall(view,ids,selected,hosts,true,true);
            Check(selected.SetEquals(new[]{1,2,4}),"Shift and Alt recall replaced the formation.");
            var revoked=view.WithEvents(Array.Empty<BattleEvent>());
            revoked.ControlMask=1;
            hosts.Clear();
            RidgeSelection.Recall(revoked,ids,selected,hosts,false,false);
            Check(selected.SetEquals(new[]{1}) && !ids.Contains(2),"Group retained a revoked contact.");
            var groups=new Dictionary<int,HashSet<int>>{{1,ids}};
            Check(!RidgeSelection.Reconcile(view,revoked,selected,groups) && groups.Count==0 && selected.Count==0,
                "A grant change retained a private group.");
        }

        private static RidgeField PickField(Camera lens,RidgeMotion motion,ValleyScene valley,RidgeCompany company)
        {
            lens.enabled=false;
            lens.pixelRect=new Rect(0,0,640,360);
            var rig=Empty<ViewRig>();
            var field=Empty<RidgeField>();
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            typeof(ViewRig).GetField(nameof(ViewRig.Tactical),fields)!.SetValue(rig,lens);
            typeof(ViewRig).GetField("valley",fields)!.SetValue(rig,valley);
            typeof(RidgeField).GetField("rig",fields)!.SetValue(field,rig);
            typeof(RidgeField).GetField("motion",fields)!.SetValue(field,motion);
            typeof(RidgeField).GetField("valley",fields)!.SetValue(field,valley);
            typeof(RidgeField).GetField("layout",fields)!.SetValue(field,Map);
            typeof(RidgeField).GetField("<Company>k__BackingField",fields)!.SetValue(field,company);
            typeof(RidgeField).GetField("<CameraPath>k__BackingField",fields)!.SetValue(field,
                new RidgeCamera(rig,lens.transform,lens.transform,motion));
            return field;
        }

        private static void Project(RidgeField field,RidgeMotion motion)
        {
            var company=field.Company;
            // The disabled mirror is ignored. Observe the real primary
            // commands through the Company's editor inspection hook.
            company.Begin(field.Lens,field.Lens,motion.Frame);
            foreach(var actor in motion.Groups.Company)
            {
                var pose=motion[actor.Id];
                company.Add(new RidgeActorKey(motion.Frame.Report,actor),pose.Position,pose.Rotation,
                    pose.Travel,pose.Weight,Vector4.zero,false,worldScale:true,snapshot:Map.Scale);
            }
            company.Draw();
        }

        private static void OutputPass(RidgeField field,int frame)
        {
            Check(field.InputPass.Begin(frame),"Missing tactical begin.");
            var sample=field.InputPass.Record(frame);
            field.InputPass.Execute(frame,sample);
            field.InputPass.Finish(frame);
        }

        // Exercise the two intervals bordering LateUpdate with real motion
        // and an independent camera pixel. Simulate URP callbacks only.
        private static void InputUsesOnlyTheSubmittedFrame()
        {
            var owner=new GameObject("Submitted frame picks");
            try
            {
                var motion=new RidgeMotion();
                var valley=Empty<ValleyScene>();
                var lens=owner.AddComponent<Camera>();
                using var company=new RidgeCompany((draw,mesh,n)=>{});
                var field=PickField(lens,motion,valley,company);
                var worker=Actor();
                worker.TargetX=worker.X;
                worker.TargetY=worker.Y;
                var first=Report(Tick,worker,Actor(40000,id:3));
                var next=Report(Tick+1,Actor(id:2),Actor(7000));
                var gone=Report(Tick+1,Actor(id:2));
                motion.Advance(first,valley,0,0,true);
                var pose=motion[1];
                // A pending marker may precede a submitted pose. Motion may not.
                var intent=new RidgeIntent();
                var march=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y);
                intent.Submit(Report(Tick-1,Actor(-1)),1,march,Tick-1,pose.Position-Vector3.right);
                intent.PaintedSummary(Tick-1);
                intent.Decide(1,march,new RidgeOrderResult(Tick-1,0,worker.Id,RidgeOrderStage.Accepted),Tick);
                Check(intent[0].PreviewAt==Tick-1 && intent[0].AcceptedAt==Tick,"Missing legal March feedback.");
                lens.transform.position=pose.Position-Vector3.forward*10;
                Vector2 pixel=lens.WorldToScreenPoint(pose.Position+Vector3.up*pose.Height);
                int Pick(DuelView current) => RidgeSelection.Pick(field,current,pixel);
                Project(field,motion);
                var other=new GameObject("Secondary camera");
                other.transform.SetParent(owner.transform,false);
                var mirror=other.AddComponent<Camera>();
                mirror.enabled=false;
                field.PrepareInput(1);
                OutputPass(field,1);
                Check(!field.SubmitInput(mirror,1,1) && !field.SubmitInput(lens,2,1),"Wrong lens or frame submitted.");
                field.PrepareInput(1);
                Check(field.InputPass.Begin(1) && !field.SubmitInput(lens,1,1),
                    "An aborted camera with only begin and end released a pick.");
                field.PrepareInput(1);
                Check(field.InputPass.Begin(1),"Missing camera start.");
                field.InputPass.Record(1);
                field.InputPass.Finish(1);
                Check(!field.SubmitInput(lens,1,1),"Cleanup without graph execution released a pick.");
                field.PrepareInput(1);
                Check(field.InputPass.Begin(1),"Missing camera start.");
                var stale=field.InputPass.Record(1);
                field.InputPass.Execute(1,stale+1);
                field.InputPass.Execute(2,stale);
                field.InputPass.Finish(1);
                Check(!field.SubmitInput(lens,1,1),"A different frame or sample released a pick.");
                field.PrepareInput(1);
                OutputPass(field,1);
                field.InputPass.Observe(LogType.Exception);
                Check(!field.SubmitInput(lens,1,1),"A failed graph with a marker released a pick.");
                field.PrepareInput(1);
                OutputPass(field,1);
                Check(!field.SubmitInput(lens,1,double.NaN),"An absent clock authorized a pick.");
                field.PrepareInput(1);
                Check(Pick(first)==-1,"A prepared pose was picked before submission.");
                Check(!new DuelDesk.MarchFrame(field,first).TryPose(worker,out _),
                    "A prepared pose supplied motion feedback.");
                field.InputPass.Observe(LogType.Error);
                OutputPass(field,1);
                field.InputPass.Observe(LogType.Warning);
                Check(field.SubmitInput(lens,1,1) && !field.SubmitInput(lens,1,2),"Duplicate camera submission.");
                Check(motion.Visible(3) && !field.PresentedPose(first,first.Units[1]),"Culled actor supplied a color hit.");
                var frame=new DuelDesk.MarchFrame(field,first);
                Check(!frame.TryPose(first.Units[1],out _) && RidgeSelection.Pixel(field,first,1).z<0,
                    "A culled actor supplied motion feedback or a highlight.");
                Check(frame.TryPose(worker,out var position) && position.Equals(pose.Position) &&
                    RidgeSelection.Pixel(field,first,0).z>0,"Presented pose lost motion feedback or a highlight.");
                intent.Movement(0,first,worker,position,true,Tick+1);
                Check(intent[0].MovementAt==Tick+1,"Presented motion was not acknowledged.");
                Check(!new DuelDesk.MarchFrame(field,next).TryPose(next.Units[1],out _),
                    "A replacement report borrowed the previous motion sample.");
                Check(Pick(first)==1 && Pick(next)==1,"An incoming reinforcement stole the rendered hit.");
                var input=new RidgeInputAcquisition { Submitted=field.Submitted };
                input.Capture(1,1,pixel,lens.targetDisplay,1,RidgeInputAcquisition.Button.Right,
                    RidgeInputAcquisition.Chord.None);
                Check(input.TryTake(out var edge) && field.AcceptsInput(next,edge,1) &&
                    !field.AcceptsInput(next,edge,.9) && !field.AcceptsInput(next,edge,double.NaN),
                    "A missing or reversed input clock supplied an order.");
                var selected=new HashSet<int>();
                RidgeSelection.Apply(field,next,pixel,pixel,false,selected);
                Check(selected.SetEquals(new[]{1}),"Click used the new roster.");
                var span=Vector2.one*12;
                RidgeSelection.Apply(field,next,pixel-span,pixel+span,false,selected);
                Check(selected.SetEquals(new[]{1}),"Drag used the new roster.");
                Check(Pick(gone)==-1 && Pick(Report(Tick+1))==-1,"Hidden contact supplied a hit or fell through.");
                Check(RidgeSelection.TargetAt(field,gone,pixel).What==RidgeSelection.Subject.Lost,
                    "Lost contact fell through to a campus pick.");
                Check(Pick(Report(Tick+1,Actor(sighting:1)))==-1 && Pick(Report(Tick+1,Actor(seat:1)))==-1,
                    "An owner or sighting change reused the hit.");
                var marker=new RidgeSelection.Target(RidgeSelection.Subject.Unit,2);
                RidgeSelection.Apply(field,next,pixel,pixel,false,selected,marker);
                Check(selected.Count==0,"A marker bypassed submission.");
                var revoked=next.WithEvents(Array.Empty<BattleEvent>());
                revoked.ControlMask=0;
                Check(Pick(revoked)==-1 && Pick(Report(Tick-1,Actor()))==-1,"Grant or history cut kept the pick.");
                field.CameraPath.Orbit(15);
                Check(Pick(next)==1,"Queued navigation changed the submitted lens.");
                var eye=lens.transform.position;
                lens.transform.position+=Vector3.right*.01f;
                Check(Pick(next)==-1,"An unsubmitted lens projected the old pose.");
                Check(!new DuelDesk.MarchFrame(field,first).TryPose(worker,out _),
                    "An unsubmitted lens supplied motion feedback.");
                lens.transform.position=eye;
                var spanRay=lens.ScreenPointToRay(lens.pixelRect.center);
                Check(RidgeSelection.InClip(lens,spanRay,1) && !RidgeSelection.InClip(lens,spanRay,lens.farClipPlane) &&
                    !RidgeSelection.InClip(lens,spanRay,-1),"Mounted hit outside the clip interval.");
                var original=lens.pixelRect;
                var prior=field.RetireInput(next) ??
                    throw new InvalidOperationException("Forward input lost a valid submitted frame.");
                Check(prior.Bodies.Count==1 && prior.Bodies[0].Id==1,"A culled actor was retained.");
                var corner=original.center+new Vector2(113,64);
                var ray=lens.ScreenPointToRay(corner);
                var saved=prior.ScreenRay(corner);
                Check(Vector3.Distance(ray.direction,saved.direction)<.0001f &&
                    Vector3.Distance(ray.origin,saved.origin)<.001f &&
                    Vector2.Distance(prior.Pixel(ray.GetPoint(5)),corner)<.1f,"Prior projection drift.");
                motion.Advance(next,valley,0,0,true);
                Check(Pick(next)==-1,"Changing poses reused the old submission.");
                Project(field,motion);
                field.PrepareInput(2);
                OutputPass(field,2);
                Check(field.SubmitInput(lens,2,2),"Next tactical submission missing.");
                Check(Pick(next)==2,"The replacement stayed unavailable after submission.");
                Check(field.BeginInput(next,edge,2) && Pick(next)==1,"A delayed press switched to a newer frame.");
                field.EndInput();
                input.Submitted=field.Submitted;
                input.Capture(1,1.5,pixel,lens.targetDisplay,1,RidgeInputAcquisition.Button.None,
                    RidgeInputAcquisition.Chord.None);
                Check(input.TryTake(out edge) && field.BeginInput(next,edge,2) && Pick(next)==1,
                    "A release after the input poll bound to the new frame.");
                RidgeSelection.Apply(field,next,pixel,pixel,false,selected);
                Check(selected.SetEquals(new[]{1}),"An older click selected the new arrival.");
                RidgeSelection.Apply(field,next,pixel-span,pixel+span,false,selected);
                Check(selected.SetEquals(new[]{1}),"An older drag selected the new arrival.");
                Check(RidgeSelection.TargetAt(field,gone,pixel).What==RidgeSelection.Subject.Lost &&
                    Pick(Report(Tick+2,Actor(sighting:2)))==-1 && !field.AcceptsInput(revoked,edge,2),
                    "A prior submission bypassed a retirement or cut.");
                field.EndInput();
                Check(Pick(next)==2,"History escaped dispatch.");
                var third=field.RetireInput(next);
                Check(ReferenceEquals(prior,third),"A second retirement allocated a new buffer.");
                motion.Advance(next,valley,0,0,true);
                lens.transform.position+=Vector3.right*12;
                Project(field,motion);
                field.PrepareInput(3);
                OutputPass(field,3);
                Check(field.SubmitInput(lens,3,3) && !field.AcceptsInput(next,edge,3) && Pick(next)!=2,
                    "The oldest interval was rebound or the camera did not move.");
                input.Submitted=field.Submitted;
                input.Capture(1,2.5,pixel,lens.targetDisplay,1,RidgeInputAcquisition.Button.Left,
                    RidgeInputAcquisition.Chord.None);
                Check(input.TryTake(out edge) && field.BeginInput(next,edge,3) && Pick(next)==2,
                    "A camera move reprojected the previous click.");
                field.EndInput();
                var surface=field.Surface;
                lens.pixelRect=new Rect(0,0,original.width/2,original.height);
                Check(!surface.Matches(lens) && !field.AcceptsInput(next,edge,3) && field.RetireInput(next)==null,
                    "Resize retained the previous drag.");
                lens.pixelRect=original;
                Check(field.SubmittedSequence==0 && !field.AcceptsInput(next,edge,3) && Pick(next)==-1,
                    "Restoring the viewport revived a retired submission.");
                lens.transform.position=eye;
                motion.Advance(next,valley,0,0,true);
                Project(field,motion);
                field.PrepareInput(4);
                OutputPass(field,4);
                Check(field.SubmitInput(lens,4,4) && Pick(next)==2 && field.RetireInput(next)!=null &&
                    !field.AcceptsInput(next,edge,4),"A fresh render did not restore picking after resize.");
                field.RevokeInput();
                Check(!field.AcceptsInput(next,edge,4) && !field.SubmitInput(lens,4,4) && Pick(next)==-1,
                    "An explicit cut kept the last pick.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        // Stage overlapping silhouettes to make both ties and click-through
        // observable. Use the real company projection, then move the camera
        // and swap the front ID before dispatching the old input.
        private static void DensePicksPreserveDepthOrderAndRevocation()
        {
            var owner=new GameObject("Projected candidate bins");
            try
            {
                var motion=new RidgeMotion();
                var valley=Empty<ValleyScene>();
                var lens=owner.AddComponent<Camera>();
                using var company=new RidgeCompany((draw,mesh,n)=>{});
                var field=PickField(lens,motion,valley,company);
                int count=RidgeSelection.History.IndexFrom(lens);
                var actors=new Contact[count];
                actors[0]=Actor(id:2);
                actors[1]=Actor(id:1);
                actors[2]=Actor(7000,id:3);
                actors[3]=Actor(7000,id:4);
                actors[3].Y+=1000;
                for(int i=4;i<count;i++) actors[i]=Actor(i%2==0 ? -14000 : 14000,id:i+1);
                var first=Report(Tick,actors);
                motion.Advance(first,valley,0,0,true);
                var pose=motion[1];
                lens.transform.position=pose.Position-Vector3.forward*40;
                Project(field,motion);
                field.PrepareInput(1);
                OutputPass(field,1);
                Check(field.SubmitInput(lens,1,1),"No dense submission.");
                var session=field.InputSession;
                var surface=field.Surface;
                Vector2 Pixel(int id) => lens.WorldToScreenPoint(motion[id].Position+Vector3.up*motion[id].Height);
                var point=Pixel(2);
                var front=Pixel(4);
                Check(RidgeSelection.Pick(field,first,point)==2 && RidgeSelection.Pick(field,first,front)==4,
                    "Projected candidates reversed an equal-depth tie or selected the rear walker.");
                var picks=field.PickRows(first)!;
                var local=picks.Candidates(first,point,point);
                Check(local!=null && local.Count>=2 && local.Count<picks.Bodies.Count && local[0]==0 && local[1]==1,
                    "Dense picks failed to restrict refinement to nearby projected candidates.");
                var selected=new HashSet<int>();
                var delta=Vector2.one*6;
                var box=picks.Candidates(first,point-delta,point+delta);
                Check(box!=null && box.Count==2 && box[0]==0 && box[1]==1,
                    "Box crossing a bin edge repeated a candidate or changed its priority.");
                RidgeSelection.Apply(field,first,point-delta,point+delta,false,selected);
                Check(selected.SetEquals(new[]{1,2}),"Box drag lost a coincident unit.");
                var next=Report(Tick+1,Actor(id:1),Actor(id:2,sighting:1),Actor(7000,id:3),Actor(id:4));
                var edge=new RidgeInputAcquisition.Edge(1,1.5,point,lens.targetDisplay,1,
                    RidgeInputAcquisition.Button.None,RidgeInputAcquisition.Button.Left,
                    RidgeInputAcquisition.Chord.None,field.SubmittedSequence);
                Check(ReferenceEquals(field.RetireInput(next),picks),"Retirement repeated the projected snapshot.");
                var label=new Rect(10,20,16,12);
                var empty=new List<(Rect,int)>();
                picks.SaveLabels(2,180,new List<(Rect,int)>{(label,1)},empty,empty);
                Check(picks.LabelAt(new Vector2(36,308))?.Id==1 && picks.LabelAt(label.center)==null,
                    "Saved keyboard marker ignored display scale or the Y origin.");
                motion.Advance(next,valley,0,0,true);
                lens.transform.position+=Vector3.right*3;
                Project(field,motion);
                field.PrepareInput(2);
                OutputPass(field,2);
                Check(field.SubmitInput(lens,2,2) && session==field.InputSession && surface.Matches(lens) &&
                    field.BeginInput(next,edge,2),"An ordinary pan cancelled the previous display interval.");
                Check(RidgeSelection.TargetAt(field,next,point).What==RidgeSelection.Subject.Lost &&
                    RidgeSelection.Pick(field,next,front)==4,"A replaced front slot clicked through or an old pick moved.");
                field.EndInput();
                field.RevokeInput();
                Check(session!=field.InputSession && surface.Matches(lens) && picks.Bodies.Count==0 &&
                    picks.LabelAt(new Vector2(36,308))==null && !field.BeginInput(next,edge,2),
                    "A same-size camera cut kept a drag, pick or private marker.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void PicksUseTheDisplayedWalkerAndRampOverride()
        {
            var valley=Empty<ValleyScene>();
            var motion=new RidgeMotion();
            var start=Report(Tick,Actor());
            var end=Report(Tick+1,Actor(1000));
            motion.Advance(start,valley,0,0,true);
            float x=motion[1].Position.x;
            Check(motion.Visible(end,end.Units[0]),"Continuous input lost its pick before the next render.");
            motion.Advance(end,valley,.5f/Duel.Rate,0,false);
            var pose=motion[1];
            Check(pose.Position.x>x && pose.Position.x<x+1 && pose.Travel>0,"Walker failed to interpolate.");
            var window=pose.Interpolation;
            Check(window.From.x==x && window.To.x==RidgeField.World(end.Units[0].X,Map.MainY,Map.Station).x &&
                window.Fraction>0 && window.Fraction<1 &&
                Vector2.Lerp(window.From,window.To,window.Fraction).Equals(new Vector2(pose.Position.x,pose.Position.z)),
                "Metal endpoints lost the pick's authorized samples or clock.");
            var owner=new GameObject("Sampled walker pick");
            try
            {
                var lens=owner.AddComponent<Camera>();
                lens.transform.position=pose.Position-Vector3.forward*10;
                using var company=new RidgeCompany((draw,mesh,n)=>{});
                var field=PickField(lens,motion,valley,company);
                Project(field,motion);
                field.PrepareInput(1);
                OutputPass(field,1);
                Check(field.SubmitInput(lens,1,1),"Missing interpolation frame.");
                Vector3 Pixel() => RidgeSelection.Pixel(field,end,0);
                Check(lens.WorldToScreenPoint(pose.Position+Vector3.up*pose.Height)==Pixel(),"Pick missed the interpolated walker.");
                var ramp=new RidgeMotion.Passenger { Pose=pose };
                ramp.Pose.Position+=Vector3.right;
                motion.Disembark(1,ramp);
                Check(motion[1].Interpolation.Fraction==0,"The ramp reused a ground interpolation.");
                Check(lens.WorldToScreenPoint(ramp.Pose.Position+Vector3.up*pose.Height)==Pixel(),"Pick missed the ramp override.");
                motion.Advance(end,valley,0,0,false);
                Check(pose.Position==motion[1].Position,"Override changed the interpolation track.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void ReassignedAndRevealedWalkersLoseTheirStride(int owner,Hull kind,long sighting,bool gap)
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            void Sample(DuelView view) => motion.Advance(view,valley,0,0,true);
            Sample(Report(Tick,Actor()));
            Sample(Report(Tick+1,Actor(100)));
            Check(motion[1].Travel>0,"Expected a moving walker.");
            if(gap) Sample(Report(Tick+1));
            var next=Actor(100,owner,kind,sighting);
            var view=Report(Tick+1,next);
            Check(!motion.Visible(view,next),"Previous body supplied a pick.");
            Sample(view);
            Check(motion.Visible(view,next) && motion.Actor(1) is RidgeActorKey key && key.Equals(new RidgeActorKey(view,next)) &&
                motion[1].Travel==0 && motion[1].ContactPlane==Vector4.zero && motion[1].Interpolation.Fraction==0,
                $"Stale stride after owner {owner}, {kind}, sighting {sighting}, gap {gap}.");
        }

        private static void OnlyContinuousFerryAndBerthCanCarryAStance()
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            var ship=Actor(kind:Hull.Ferry,id:2);
            void Sample(DuelView view) => motion.Advance(view,valley,0,0,true);
            RidgeMotion.Pose Deck(Contact boat,int slot,int tick=Tick+1,int ramp=0)
            {
                var view=Report(tick,boat);
                var rider=new Resident { Id=1,Host=boat.Id,Kind=Hull.Worker,DeckSlot=slot,Health=1,Maximum=1,Ramp=ramp };
                view.Residents=new[] {rider};
                Sample(view);
                Check(motion.Rider(boat.Id,1,out var pose) && !motion.Visible(1) &&
                    motion.Actor(1) is RidgeActorKey key && key.Equals(RidgeActorKey.Passenger(view,rider)),
                    "Passenger missing, exposed to picks or bound to the wrong ship.");
                return pose;
            }
            Sample(Report(Tick,Actor(),ship));
            Sample(Report(Tick+1,ship,Actor(100)));
            var stride=motion[1].Travel;
            Check(stride>0 && Deck(ship,1).Travel==stride,"Lost gait during boarding.");
            Sample(Report(Tick+1,Actor(100),ship));
            Check(stride==motion[1].Travel && !motion.Rider(ship.Id,1,out _) &&
                stride==Deck(ship,1).Travel,"Landing or reboarding interrupted the stance.");
            var replaced=Actor(kind:Hull.Ferry,id:ship.Id,sighting:1);
            Check(Deck(replaced,1).Travel==0 && Deck(replaced,1,Tick+2,100).Travel>0,
                "Ship sighting retained old motion or failed to resume.");
            Check(Deck(replaced,2,Tick+2).Travel==0 && Deck(replaced,2,Tick+3,100).Travel>0,
                "Berth change retained old motion or failed to resume.");
            var second=Actor(kind:Hull.Ferry,id:3,sighting:1);
            Check(Deck(second,2,Tick+3).Travel==0 && Deck(second,2,Tick+4,100).Travel>0,
                "Host change retained old motion or failed to resume.");
            Sample(Report(Tick+4,Actor(100)));
            Check(motion[1].Travel==0 && !motion.Rider(second.Id,1,out _),"A vanished host supplied a release pose.");
        }

        private static void FittingsRejectTransferredOwnersAndSkippedFrames()
        {
            var root=new GameObject("Fitting history");
            try
            {
                using var roles=new RidgeRoles(root.transform);
                var motion=new RidgeMotion();
                var valley=Empty<ValleyScene>();
                DuelView Present(int cargo)
                {
                    var actor=Actor();
                    actor.Cargo=cargo;
                    var view=Report(Tick,actor);
                    motion.Advance(view,valley,0,0,true);
                    roles.Begin(view,motion.Groups);
                    roles.Add(actor,view.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                    return view;
                }
                bool Unload(DuelView v) => roles.Handoff(v,v.Units[0],Vector3.up,false,2,Quaternion.identity);
                var loaded=Present(1);
                Check(roles.DamagePoint(loaded,loaded.Units[0]).HasValue,"Missing current equipment.");
                var transferred=Report(Tick+1,Actor(seat:1));
                Check(!roles.DamagePoint(transferred,transferred.Units[0]).HasValue,"Equipment crossed same-faction owners.");
                Check(Unload(Present(0)),"Lost a valid handoff.");
                Present(1);
                motion.Advance(Report(Tick),valley,0,0,true);
                Check(!Unload(Present(0)),"Handoff survived a missed frame.");
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
