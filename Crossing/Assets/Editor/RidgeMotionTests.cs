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
            Capacity();
            SurveyMetresUseTheMapStation();
            HeldFramesDistinguishReplacementsLateReadersAndRewinds();
            MarchSeekUsesTheReportedStep();
            DenseMotionRetainsOnlyContinuousOccupants();
            MissingOwnerCannotRenewADeckRow();
            IncompletePoseCannotSupplyAPickOrRetry(false);
            IncompletePoseCannotSupplyAPickOrRetry(true);
            PicksUseDisplayedWalkerThroughLanding();
            CameraClearsPublicRelief();
            FollowUsesCurrentSighting();
            InputUsesOnlyTheSubmittedFrame();
            DensePicksPreserveDepthOrderAndRevocation();
            DeployedSweepPicksSurviveRetirement();
            SelectionAndGroupsRetireWithTheirIdentity();
            KeyboardGroupsRespectDelegationAndCarriers();
            ReassignedAndRevealedWalkersLoseTheirStride(1,Hull.Worker,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Scout,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,(long)int.MaxValue+1,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,0,true);
            OnlyContinuousFerryAndBerthCanCarryAStance();
            FittingsRejectTransferredOwnersAndSkippedFrames();
        }

        internal static void SurveyMetresUseTheMapStation()
        {
            // The expected axes and metres are independent of the inverse
            // picker. A second scale or a swapped axis must fail here.
            const int origin=RidgeLayout.OriginX, south=RidgeLayout.SouthY;
            foreach(int station in new[]{-RidgeMap.StationStep,0,RidgeMap.StationStep})
            foreach(int sign in new[]{-1,1})
            {
                int y=south-station;
                var xAxis=RidgeField.World(origin+sign*1000,y,station);
                var zAxis=RidgeField.World(origin,y+sign*1000,station);
                Check((xAxis-new Vector3(sign,0,0)).sqrMagnitude<1e-10f &&
                    (zAxis-new Vector3(0,0,-sign)).sqrMagnitude<1e-10f,
                    "A signed one-metre displacement changed scale, elevation or axis.");
            }
        }

        // Flat ground isolates the pointer adapter from terrain generation and
        // collider availability. Unity still projects each physical pixel.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyInverseSurveyPointer()
        {
            var parameters=new int[RidgeMap.Fields];
            for(int i=0;i<parameters.Length;i++) parameters[i]=Map[i];
            parameters[RidgeMap.LandFields-1]=2;
            var layout=new RidgeMap(parameters);
            Check(layout.Station==2*RidgeMap.StationStep,"Inverse fixture lost its nonzero station.");

            var owner=new GameObject("Inverse survey pointer");
            try
            {
                var lens=owner.AddComponent<Camera>();
                lens.orthographic=true;
                lens.orthographicSize=8;
                lens.aspect=640f/360f;
                lens.transform.SetPositionAndRotation(new Vector3(4,20,7),Quaternion.Euler(90,0,0));
                var valley=Empty<ValleyScene>();
                typeof(ValleyScene).GetField("ridges",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .SetValue(valley,new List<(MeshCollider,Rect)>());
                using var company=new RidgeCompany((draw,mesh,count)=>{});
                var field=PickField(lens,new RidgeMotion(),valley,company,layout);

                const int centreX=4000,centreZ=7000;
                RidgeSelection.Target Pick(Vector3 world) =>
                    RidgeSelection.SiteAt(field,lens.WorldToScreenPoint(world));
                void CheckPoint(Vector3 world,int offsetX,int offsetZ)
                {
                    var hit=Pick(world);
                    int expectedX=RidgeLayout.OriginX+offsetX;
                    int expectedY=RidgeLayout.SouthY-layout.Station-offsetZ;
                    Check(hit.What==RidgeSelection.Subject.Ground && hit.X==expectedX && hit.Y==expectedY,
                        $"Pointer expected ({expectedX},{expectedY}), saw {hit.What} ({hit.X},{hit.Y}).");
                }
                foreach(int sign in new[]{-1,1})
                {
                    CheckPoint(new Vector3(4+sign,0,7),centreX+sign*1000,centreZ);
                    CheckPoint(new Vector3(4,0,7+sign),centreX,centreZ+sign*1000);
                }

                // A changed lens must give the same answer for the same
                // ground point. Compare with the independent mm oracle above.
                var world=RidgeField.World(RidgeLayout.OriginX+5000,
                    RidgeLayout.SouthY-layout.Station-6000,layout.Station);
                lens.orthographicSize=10;
                lens.transform.position+=new Vector3(2,0,-1);
                CheckPoint(world,5000,6000);

                var rect=lens.pixelRect;
                Check(RidgeSelection.SiteAt(field,new Vector2(rect.xMax+1,rect.center.y)).What==
                    RidgeSelection.Subject.None,"A pixel outside the lens picked ground.");
                lens.transform.rotation=Quaternion.Euler(-90,0,0);
                Check(RidgeSelection.SiteAt(field,rect.center).What==RidgeSelection.Subject.None,
                    "An upward pointer picked a ground coordinate.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        // Exercise real reservation arithmetic without allocating a roster.
        // Retain this control while field and housed actors share pose rows.
        internal static void Capacity()
        {
            int last=RidgeCapacity.Render.Contacts;
            Check(RidgeMotion.StorageRows(0,last,0)==last &&
                RidgeMotion.StorageRows(last-1,last-1,1)==last &&
                RidgeMotion.StorageRows(last,0,0)==last,"last contact, resident or held reserve");
            void Reject(int contacts,int residents)
            {
                try { RidgeMotion.StorageRows(last,contacts,residents); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Oversized contact or resident count accepted.");
            }
            Reject(last,1);
            Reject(last+1,0);
            Reject(1,int.MaxValue);
        }

        // Test the command lens at a standard wide aspect and a square crop.
        private const float CameraField=39,WideAspect=16f/9;

        // Camera owner. Use one public survey, no scene raycast or private
        // contacts. A clear eye on the far slope used to pass the endpoint
        // test even when the subject was hidden by an intervening crest.
        private const float ReliefStep=RidgeMap.ReliefPitch*.001f/16;
        private static float ReliefGap(RidgeMap map,Vector3 pivot,Vector3 eye)
        {
            // Include the eye and intermediate terrain. A ground-level
            // pivot may itself touch the surface.
            int segments=Mathf.Max(1,Mathf.CeilToInt(Vector3.Distance(eye,pivot)/ReliefStep));
            float gap=float.PositiveInfinity;
            for(int i=0;i<segments;i++)
            {
                var p=Vector3.Lerp(eye,pivot,(float)i/segments);
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                gap=Mathf.Min(gap,p.y-map.Grade(x,y)*.001f);
            }
            return gap;
        }

        private static void VerifyReliefOrbit(RidgeMap map,Vector3 pivot,float range,float pitch,
            float yaw,float ceiling)
        {
            var raw=pivot+Quaternion.Euler(pitch,yaw,0)*Vector3.back*range;
            Check(ReliefGap(map,pivot,raw)<=0,"The buried camera control no longer intersects the bank.");
            foreach(float distance in new[]{5.9f,35f})
            {
                float tilt=RidgeCamera.TerrainPitch(map,pivot,distance,pitch,yaw,ceiling,CameraField,WideAspect);
                var eye=pivot+Quaternion.Euler(tilt,yaw,0)*Vector3.back*distance;
                Check(ReliefGap(map,pivot,eye)>0,"A corrected close or command camera lost its subject behind the bank.");
            }
        }

        // A grazing angle can see the pivot while the bank covers almost
        // everything below it. Independently project a lower screen ray
        // across the near half of a real slope on the same public survey.
        private static void CheckForeground(RidgeMap map,Vector3 pivot,float range,float pitch,float ceiling)
        {
            bool Clear(float angle,float down,float across=0,float yaw=-90)
            {
                Quaternion view=Quaternion.Euler(angle,yaw,0);
                Vector3 eye=pivot+view*Vector3.back*range;
                Vector3 ray=view*new Vector3(across,-down,1);
                for(int i=0;i<=8;i++)
                {
                    var p=eye+ray*(range*i/16);
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                    int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                    if(p.y<=map.Grade(x,y)*.001f) return false;
                }
                return true;
            }
            const float lower=.15f;
            Check(Clear(pitch,0) && !Clear(pitch,lower),"The grazing control needs a visible centre and blocked foreground.");
            float tilt=RidgeCamera.TerrainPitch(map,pivot,range,pitch,-90,ceiling,CameraField,WideAspect);
            Check(tilt>pitch && tilt<90 && Clear(tilt,lower),"The centre clears but the foreground still hides the subject.");
            Check(RidgeCamera.TerrainPitch(map,pivot,range,tilt,-90,ceiling,CameraField,WideAspect)==tilt,
                "Reapplying the corrected view changed its framing.");
            var elevated=pivot+Vector3.up*range;
            Check(RidgeCamera.TerrainPitch(map,elevated,range,pitch,-90,ceiling,CameraField,WideAspect)==pitch &&
                  RidgeCamera.TerrainPitch(map,pivot,range,pitch,-90,ceiling,CameraField,WideAspect)==tilt,
                "Leaving the ridge or returning changed the requested perspective.");

            // Sweep the uphill quadrant. The first steep survey triangle
            // can face a different way after a fresh roll. Test the actual
            // inner half of each projection, including both shoulders.
            const float requested=14;
            float rim=.5f*Mathf.Tan(.5f*CameraField*Mathf.Deg2Rad);
            bool clipped=false;
            for(int bearing=-90;bearing<0;bearing+=5)
            {
                float square=RidgeCamera.TerrainPitch(map,pivot,range,requested,bearing,ceiling,CameraField,1);
                float wide=RidgeCamera.TerrainPitch(map,pivot,range,requested,bearing,ceiling,CameraField,WideAspect);
                Check(Clear(square,0,0,bearing) && Clear(wide,0,0,bearing),
                    "A corrected orbit crossed the hillside.");
                for(int side=-1;side<=1;side+=2)
                {
                    float edge=side*rim;
                    Check(Clear(square,rim,edge,bearing) && Clear(wide,rim,edge*WideAspect,bearing),
                        "The projected inner half lost a foreground corner.");
                    if(!Clear(square,rim,edge*WideAspect,bearing))
                    {
                        Check(wide>square && wide<90,"A wide shoulder did not lift the view.");
                        clipped=true;
                    }
                }
                Check(RidgeCamera.TerrainPitch(map,pivot,range,requested,bearing,ceiling,CameraField,1)==square,
                    "Changing aspect lost the previous camera.");
            }
            Check(clipped,"Need a clear square lens with a blocked wide shoulder.");
        }

        private static void CameraClearsPublicRelief()
        {
            var map=Map;
            const int reach=4*RidgeMap.ReliefPitch;
            const float half=reach*.001f;
            float ceiling=RidgeLensFit.PublicHeight(RidgeIndustry.PadHeight,map.Scale,map.HighGround);
            // Find both a grazing bank and a steep bank on the public
            // survey. Use only the terrain and projected rays to choose
            // them. A changed coastline can turn one into the other.
            const float closeRange=5.9f,requested=28,towards=-40;
            const float limit=requested+CameraField*.5f;
            float BankGap(Vector3 pivot,float angle,float bearing,bool shoulders)
            {
                var rotation=Quaternion.Euler(angle,bearing,0);
                var eye=pivot+rotation*Vector3.back*closeRange;
                float gap=ReliefGap(map,pivot,eye);
                if(!shoulders || gap<=0) return gap;
                float rim=.5f*Mathf.Tan(.5f*CameraField*Mathf.Deg2Rad);
                for(int side=-1;side<=1;side++)
                {
                    var corner=eye+rotation*new Vector3(side*rim*WideAspect,-rim,1)*(closeRange*.5f);
                    gap=Mathf.Min(gap,ReliefGap(map,eye,corner));
                }
                return gap;
            }
            bool grazing=false,steep=false;
            for(int y=map.ShelfTop-reach;y>=map.Coast.BaseY && !(grazing && steep);y-=RidgeMap.ReliefPitch)
            for(int x=RidgeLayout.OriginX-map.LandMargin+reach;x<RidgeLayout.OriginX+map.LandMargin-reach;
                x+=RidgeMap.ReliefPitch)
            {
                if(map.Coast.Wet(x,y)) continue;
                var bank=RidgeField.World(x,y,map.Station);
                bank.y=map.Grade(x,y)*.001f+.69f;
                if(BankGap(bank,requested,towards,false)>-ReliefStep ||
                    BankGap(bank,requested,towards+180,true)<ReliefStep) continue;
                bool local=BankGap(bank,requested+CameraField*.25f,towards,true)>=ReliefStep;
                if(local ? grazing : steep || BankGap(bank,limit,towards,false)>-ReliefStep) continue;
                VerifyReliefOrbit(map,bank,closeRange,requested,towards,ceiling);
                float Tilt(float yaw)=>RidgeCamera.TerrainPitch(map,bank,closeRange,requested,yaw,ceiling,CameraField,WideAspect);
                float corrected=Tilt(towards);
                Check(local ? corrected>requested && corrected<limit : corrected>limit && corrected<90,
                    $"Bank at {x},{y} needs a {(local ? "local" : "steep")} lift, got {corrected} degrees.");
                Check(Tilt(towards+180)==requested && Tilt(towards)==corrected,
                    "Reversing or returning to the bank changed the requested direction.");
                if(local) grazing=true; else steep=true;
                if(grazing && steep) break;
            }
            Check(grazing && steep,"The survey must exercise both a grazing and a steep coastal obstruction.");
            bool crest=false,close=false,woods=false,opening=false,fold=false,belt=false;
            for(int y=map.MainY;y>map.ShelfTop;y-=reach)
            for(int x=RidgeLayout.OriginX-map.LandMargin+reach;x<RidgeLayout.OriginX+map.LandMargin-reach;
                x+=RidgeMap.ReliefPitch)
            {
                var point=RidgeField.World(x,y,map.Station);
                // During a low inspection the first blocked sample can
                // fall within a single survey cell. A retreat to the old
                // endpoint alone would leave the shortened arm underground.
                const int shortArm=RidgeMap.ReliefPitch/8;
                if(!close && map.Grade(x+shortArm,y)-map.Grade(x,y)>shortArm/2)
                {
                    point.y=map.Grade(x,y)*.001f;
                    float arm=shortArm*.001f;
                    float angle=RidgeCamera.TerrainPitch(map,point,arm,14,-90,ceiling,CameraField,WideAspect);
                    var eye=point+Quaternion.Euler(angle,-90,0)*Vector3.back*arm;
                    float floor=.001f*map.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(1000*eye.x),y);
                    Check(angle>14 && eye.y>floor,"Inspection tilted but the eye stayed underground.");
                    VerifyReliefOrbit(map,point,arm,14,-90,ceiling);
                    float slope=Mathf.Atan2(map.Grade(x+shortArm,y)-map.Grade(x,y),shortArm)*Mathf.Rad2Deg;
                    CheckForeground(map,point,arm,slope+4,ceiling);
                    close=true;
                }
                if(!woods || !opening)
                {
                    var down=new Ray(point+Vector3.up*half,Vector3.down);
                    int canopy=map.WoodlandDensity(x,y),light=map.MeadowLight(x,y);
                    if(canopy>light && !woods)
                    {
                        Check(!RidgeCamera.OpenApproach(map,down,half),"Dense canopy treated as an opening.");
                        woods=true;
                    }
                    if(light>canopy && !opening)
                    {
                        Check(RidgeCamera.OpenApproach(map,down,half),"A clearing lost its inspection bearing.");
                        opening=true;
                    }
                }
                // Place a sharp survey fold halfway between the old stride's
                // probes. The independent check projects the sight ray onto
                // the crest, rather than counting the solver's samples.
                if(!fold)
                {
                    const int cell=RidgeMap.ReliefPitch,run=cell*7/8;
                    int edge=x+cell/2,start=edge-run;
                    int top=map.Grade(edge,y),ground=map.Grade(start,y);
                    if(top-ground>run && top>map.Grade(edge+cell,y))
                    {
                        var pivot=RidgeField.World(start,y,map.Station);
                        pivot.y=(ground+cell/4)*.001f;
                        const float length=5.9f;
                        float tilt=RidgeCamera.TerrainPitch(map,pivot,length,28,-90,ceiling,CameraField,WideAspect);
                        Check(tilt>28 && tilt<90 && (length*Mathf.Cos(tilt*Mathf.Deg2Rad)<run*.001f ||
                            pivot.y+run*.001f*Mathf.Tan(tilt*Mathf.Deg2Rad)>top*.001f),
                            "An intervening fold still hides an elevated inspection target.");
                        fold=true;
                    }
                }
                // Midpoint and eye are clear, but the approach out of the
                // subject passes through a belt of public woodland.
                if(!belt && x+2*reach<RidgeLayout.OriginX+map.LandMargin &&
                    map.WoodlandDensity(x,y)<map.MeadowLight(x,y) &&
                    map.WoodlandDensity(x+reach/2,y)>map.MeadowLight(x+reach/2,y) &&
                    map.WoodlandDensity(x+reach,y)<map.MeadowLight(x+reach,y) &&
                    map.WoodlandDensity(x+2*reach,y)<map.MeadowLight(x+2*reach,y))
                {
                    var ray=new Ray(point,Quaternion.Euler(28,-90,0)*Vector3.back);
                    Check(!RidgeCamera.OpenApproach(map,ray,2*half/ray.direction.x),
                        "A tree belt before a clear midpoint was reported open.");
                    belt=true;
                }
                if(!crest)
                {
                    float peak=map.Grade(x,y)*.001f;
                    float low=Mathf.Max(map.Grade(x-reach,y),map.Grade(x+reach,y))*.001f;
                    if(peak-low<1 || peak>=ceiling) continue;
                    var pivot=point-Vector3.right*half;
                    pivot.y=low+.25f;
                    float angle=Mathf.Atan2(.5f,2*half)*Mathf.Rad2Deg;
                    float range=2*half/Mathf.Cos(angle*Mathf.Deg2Rad);
                    float tilt=RidgeCamera.TerrainPitch(map,pivot,range,angle,-90,ceiling,CameraField,WideAspect);
                    Check(tilt>angle && tilt<90 && (range*Mathf.Cos(tilt*Mathf.Deg2Rad)<half ||
                        pivot.y+half*Mathf.Tan(tilt*Mathf.Deg2Rad)>peak),
                        "An intervening ridge hid the aim despite two clear endpoints.");
                    VerifyReliefOrbit(map,pivot,range,angle,-90,ceiling);
                    pivot.y=ceiling+1;
                    Check(RidgeCamera.TerrainPitch(map,pivot,range,angle,-90,ceiling,CameraField,WideAspect)==angle,
                        "A clear view changed the requested pitch.");
                    crest=true;
                }
                if(woods && opening && crest && close && fold && belt) return;
            }
            Check(false,"The reference survey no longer exercises the ridge and woodland camera controls.");
        }

        private static string Difference(object? a,object? b,string name="")
        {
            if(a is float x && b is float y)
            {
                int from=BitConverter.SingleToInt32Bits(x),to=BitConverter.SingleToInt32Bits(y);
                return from==to ? "" : $" {name}={x:R}[{from:X8}]>{y:R}[{to:X8}]";
            }
            if(a==null || b==null || a.GetType().IsPrimitive || a.GetType().IsEnum)
                return Equals(a,b) ? "" : $" {name}={a}>{b}";
            string delta="";
            foreach(var item in a.GetType().GetFields(BindingFlags.Public|
                BindingFlags.NonPublic|BindingFlags.Instance))
                delta+=Difference(item.GetValue(a),item.GetValue(b),name+"."+item.Name);
            return delta;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyStrokes()
        {
            // Square the next float above one. The tiny product residue
            // survives subtraction only if host expressions stay wider.
            int one=BitConverter.SingleToInt32Bits(1f);
            float adjacent=BitConverter.Int32BitsToSingle(one+1);
            float rounded=BitConverter.Int32BitsToSingle(one+2);
            float residue=adjacent*adjacent-rounded;
            Check(RidgeArithmetic.WideExpressions==(residue!=0),
                "Host arithmetic witness disagrees with a live product.");

            // Staged motion isolates the same owner used by RidgeField.
            // The direct path and the unavailable-worker control must both
            // agree with every scheduled row before the next report binds.
            using var scheduled=RidgeMotion.ForField();
            using var fallback=RidgeMotion.ForField();
            using var direct=new RidgeMotion();
            fallback.WithoutWorkers=true;
            var valley=Empty<ValleyScene>();
            const int width=2*RidgeMotion.StrokeBatch+1;
            DuelView Moving(int tick,int offset,bool reverse=false,bool single=false,int length=width,int active=int.MaxValue)
            {
                var contacts=new Contact[length];
                for(int i=0;i<length;i++)
                {
                    var kind=(i/2%4) switch {0=>Hull.Worker,1=>Hull.Scout,2=>Hull.Heavy,_=>Hull.Patrol};
                    int travel=i<active ? offset : 0;
                    var unit=Actor(travel+i,i%2,kind,id:single && i>0 ? i : int.MaxValue-i);
                    if(single && i==0) unit.X+=300;
                    unit.Y+=i%2==0 ? travel/2 : -travel/2;
                    contacts[reverse ? length-1-i : i]=unit;
                }
                return new DuelView { Tick=tick,Map=Arena.Ridge,Layout=Map,Units=contacts }.PairedView();
            }

            void Compare(DuelView report,bool sampled=true)
            {
                float expected=direct.Advance(report,valley,.5f/Tick,0,sampled);
                Check(scheduled.Advance(report,valley,.5f/Tick,0,sampled)==expected &&
                    fallback.Advance(report,valley,.5f/Tick,0,sampled)==expected,"Worker changed the pose clock.");
                Check(!scheduled.Working && !fallback.HasStrokes && fallback.ScheduledStrokes==0 &&
                    scheduled.SubmittedStrokes==direct.SubmittedStrokes &&
                    fallback.SubmittedStrokes==direct.SubmittedStrokes &&
                    scheduled.LeadOriented+scheduled.TailOriented==scheduled.ScheduledStrokes &&
                    scheduled.ScheduledStrokes<=scheduled.SubmittedStrokes,
                    "A reader crossed the join or a disabled worker acquired storage.");
                foreach(var unit in report.Contacts)
                {
                    var pose=direct[unit.Id];
                    if(!pose.Equals(scheduled[unit.Id]) || !pose.Equals(fallback[unit.Id]))
                        throw new InvalidOperationException($"Pose differed at frame {scheduled.Frame.Sequence}, "+
                            $"tick {report.Tick}, actor {unit.Id}, dt {expected:R}, "+
                            $"Burst {scheduled.BurstStrokes}/{scheduled.ScheduledStrokes}, "+
                            $"transfers {pose.Transfers}/{scheduled[unit.Id].Transfers}/{fallback[unit.Id].Transfers}. "+
                            "Direct to job"+Difference(pose,scheduled[unit.Id])+
                            ". Direct to disabled"+Difference(pose,fallback[unit.Id]));
                }
            }
            Compare(Moving(Tick,0));
            Check(!scheduled.HasStrokes,"A cold report scheduled animation.");
            var turn=Moving(Tick+2,600,true);
            Compare(turn,false);
            Check(scheduled.ScheduledStrokes==width && scheduled.BurstStrokes==width &&
                scheduled.LeadOriented==width && scheduled.TailOriented==0,
                "The full motion partition and tail must execute through Burst.");
            Compare(turn,false);
            Compare(turn);
            Compare(turn);
            Check(scheduled.SubmittedStrokes==0 && scheduled.ScheduledStrokes==0 && scheduled.HasStrokes,
                "A settled hold dispatched or dropped its workspace.");
            Compare(Moving(Tick+3,-100));
            Check(scheduled.ScheduledStrokes==width && scheduled.BurstStrokes==width,"A reversal skipped the joint solver.");

            // Interrupt after Schedule. No partial stance may reach the
            // owner, and the live reader must complete before scratch release.
            bool interrupted=false;
            scheduled.AfterSchedule=() =>
            {
                Check(scheduled.Working && scheduled.HasStrokes,"No active motion reader to interrupt.");
                throw new OperationCanceledException();
            };
            var retry=Moving(Tick+4,500,true);
            try { scheduled.Advance(retry,valley,0,0,true); }
            catch(OperationCanceledException) { interrupted=true; }
            finally { scheduled.AfterSchedule=null; }
            Check(interrupted && !scheduled.Working && !scheduled.HasStrokes && scheduled.Frame.Report==null &&
                !scheduled.Visible(int.MaxValue),"Cancellation left borrowed storage or an exposed frame.");
            direct.Clear();
            fallback.Clear();
            Compare(retry);
            Compare(Moving(Tick+5,0));
            Check(scheduled.BurstStrokes==width,"A cold retry lost its jobs.");

            // Keep the dense enrollment but move just one continuing ID.
            // The remaining new occupants start at rest. The queued serial
            // path must ignore every stale result behind the first entry.
            var prior=scheduled[int.MaxValue].ContactPlane;
            Compare(Moving(Tick+6,0,single:true));
            Check(scheduled.HasStrokes && scheduled.ScheduledStrokes==0 && scheduled.BurstStrokes==0 &&
                !scheduled[int.MaxValue].ContactPlane.Equals(prior) && scheduled[1].ContactPlane==Vector4.zero,
                "A sparse step dispatched or consumed a stale stroke.");

            // Grow the live roster beyond one dispatch. Reverse the input
            // order across the boundary and keep an odd tail. Only a full
            // second partition should create another scheduled reader.
            const int prefix=2*RidgeMotion.StrokeBatch, dense=2*prefix+1;
            void StartDense()
            {
                scheduled.Clear();
                direct.Clear();
                fallback.Clear();
                Compare(Moving(Tick,0,length:dense));
            }
            StartDense();
            var standing=new RidgeMotion.Pose[dense];
            for(int i=0;i<dense;i++) standing[i]=scheduled[int.MaxValue-i];
            int dispatches=0;
            scheduled.AfterSchedule=() =>
            {
                ++dispatches;
                Check(scheduled.Working && scheduled.Frame.Report==null &&
                    scheduled.ScheduledStrokes==(dispatches==1 ? prefix : dense),
                    "A stroke partition crossed publication or ran with a stale range.");
            };
            var moved=Moving(Tick+1,500,true,length:dense);
            try { Compare(moved); }
            finally { scheduled.AfterSchedule=null; }
            Check(dispatches==2 && scheduled.BurstStrokes==dense && scheduled.SubmittedStrokes==dense &&
                scheduled.LeadOriented==prefix && scheduled.TailOriented==dense-prefix,
                "Missing orientation or Burst solve on the lead or tail.");
            // Plant independently resolves the authored fit without the
            // ground survey. Compare each signed contact, including turns.
            for(int i=0;i<dense;i++)
            {
                int id=int.MaxValue-i;
                var before=standing[i];
                ref readonly var after=ref scheduled[id];
                var delta=after.Position-before.Position;
                if(after.Incline.w!=0) delta=Quaternion.Inverse(after.Incline)*delta;
                delta.y=0;
                float yaw=Mathf.LerpAngle(before.Heading,after.Heading,.5f);
                float travel=before.Travel+Vector3.Dot(delta,Quaternion.Euler(0,yaw,0)*Vector3.forward);
                Check(Difference(travel,after.Travel)=="","Travel axis changed signed distance for "+id);
                var rig=RidgeCompany.Armoured(after.Kind,after.Faction) ? RidgeMotion.Rig.Heavy : RidgeMotion.Rig.Light;
                RidgeMotion.Plant(ref before.ContactPlane,ref before.Flight,ref before.Transfers,delta,
                    before.Heading,after.Heading,scheduled.Frame.Delta,id,rig,0,after.Kind,after.Faction,Map.Scale);
                Check(before.Transfers==after.Transfers && Difference(before.ContactPlane,after.ContactPlane)=="" &&
                    Difference(before.Flight,after.Flight)=="","Ground fit changed the signed stroke for "+id);
            }
            Compare(moved);
            Check(scheduled.ScheduledStrokes==0 && scheduled.BurstStrokes==0,"Held tick scheduled a stale partition.");

            // Exercise the direct path for a single active suffix row, then
            // interrupt with both handles owned. Neither may survive the cut.
            StartDense();
            Compare(Moving(Tick+1,500,length:dense,active:prefix+1));
            Check(scheduled.SubmittedStrokes==prefix+1 && scheduled.ScheduledStrokes==prefix &&
                scheduled.BurstStrokes==prefix && scheduled.LeadOriented==prefix && scheduled.TailOriented==0,
                "A single-row suffix scheduled or reused a previous launch.");
            interrupted=false;
            dispatches=0;
            scheduled.AfterSchedule=() =>
            {
                if(++dispatches==2) throw new OperationCanceledException();
            };
            var reverse=Moving(Tick+2,-100,true,length:dense);
            try { scheduled.Advance(reverse,valley,0,0,true); }
            catch(OperationCanceledException) { interrupted=true; }
            finally { scheduled.AfterSchedule=null; }
            Check(interrupted && !scheduled.Working && !scheduled.HasStrokes &&
                scheduled.Frame.Report==null && !scheduled.Visible(int.MaxValue),
                "A cancelled second partition exposed a pose or retained a reader.");
            direct.Clear();
            fallback.Clear();
            Compare(reverse);
            Compare(Moving(Tick+3,0,length:dense));
            Check(scheduled.BurstStrokes==dense,"A cancelled partition poisoned a later frame.");
            // Fail between the tail's prerequisite and its dependent solve.
            // The page still owns the first handle when the second is absent.
            interrupted=false;
            dispatches=0;
            scheduled.AfterOrientSchedule=() =>
            {
                if(++dispatches==2)
                {
                    Check(scheduled.Working && scheduled.SubmittedStrokes==dense &&
                        scheduled.ScheduledStrokes==prefix,"The unscheduled tail claimed a solved row.");
                    throw new OperationCanceledException();
                }
            };
            var retryAngles=Moving(Tick+4,400,true,length:dense);
            try { scheduled.Advance(retryAngles,valley,0,0,true); }
            catch(OperationCanceledException) { interrupted=true; }
            finally { scheduled.AfterOrientSchedule=null; }
            Check(interrupted && !scheduled.Working && !scheduled.HasStrokes && scheduled.Frame.Report==null,
                "A failed dependency left a live reader or a published pose.");
            direct.Clear();
            fallback.Clear();
            Compare(retryAngles);
            Compare(Moving(Tick+5,0,length:dense));
            Check(scheduled.BurstStrokes==dense && scheduled.LeadOriented==prefix &&
                scheduled.TailOriented==dense-prefix,"Retry failed to orient both partitions.");
            Debug.Log($"MOTION submitted={scheduled.SubmittedStrokes} lead={scheduled.LeadOriented} "+
                $"tail={scheduled.TailOriented} scheduled={scheduled.ScheduledStrokes} Burst={scheduled.BurstStrokes}");

            // Staged straight lanes share a heading pair but have different
            // displacements. A reversal changes only the new heading first.
            // Recompute the uncached baseline independently for every pose.
            DuelView Lane(int tick,int offset) => Report(tick,Actor(offset),
                Actor(1000+2*offset,id:2),Actor(2000+3*offset,id:3));
            Compare(Lane(Tick,0));
            void CheckLane(int tick,int offset)
            {
                var priorLane=new[] { direct[1],direct[2],direct[3] };
                var report=Lane(tick,offset);
                Compare(report);
                Check(scheduled.TravelDirections==1 && direct.TravelDirections==1 &&
                    fallback.TravelDirections==1,"A straight lane recomputed or retained its travel axis.");
                foreach(var unit in report.Contacts)
                {
                    var before=priorLane[unit.Id-1];
                    ref readonly var after=ref scheduled[unit.Id];
                    var delta=after.Position-before.Position;
                    if(after.Incline.w!=0) delta=Quaternion.Inverse(after.Incline)*delta;
                    delta.y=0;
                    float yaw=Mathf.LerpAngle(before.Heading,after.Heading,.5f);
                    float travel=before.Travel+Vector3.Dot(delta,Quaternion.Euler(0,yaw,0)*Vector3.forward);
                    Check(Difference(travel,after.Travel)=="","Lane changed signed travel for "+unit.Id);
                }
                Compare(report);
                Check(scheduled.TravelDirections==0,"A held frame sampled a direction.");
            }
            CheckLane(Tick+1,100);
            CheckLane(Tick+2,200);
            CheckLane(Tick+3,-100);

            // A moving worker faces travel. At rest the visible firing
            // contact outranks the attack order. A lost target supplies no turn.
            DuelView Facing(int tick,int x,int fire,bool show)
            {
                var worker=Actor(x);
                worker.FiringAt=fire;
                worker.AttackId=3;
                var north=Actor(100,1,id:2);
                north.Y-=500;
                var west=Actor(-400,1,id:3);
                return show ? Report(tick,worker,north,west) : Report(tick,worker);
            }
            Compare(Facing(Tick,0,2,true));
            Compare(Facing(Tick+1,100,2,true));
            Check(Mathf.Abs(direct[1].Facing-90)<.001f,"A target displaced the moving actor's heading.");
            Compare(Facing(Tick+2,100,2,true));
            Check(direct[1].Facing==0,"A stopped actor ignored its current firing target.");
            Compare(Facing(Tick+3,100,0,true));
            Check(Mathf.Abs(direct[1].Facing+90)<.001f,"A stopped actor ignored its attack order.");
            Compare(Facing(Tick+4,100,2,false));
            Check(Mathf.Abs(direct[1].Facing+90)<.001f && !scheduled.Visible(2),
                "A hidden target steered an old presentation.");
            scheduled.Dispose();
            scheduled.Dispose();
            bool rejected=false;
            try { scheduled.Advance(retry,valley,0,0,true); }
            catch(ObjectDisposedException) { rejected=true; }
            Check(rejected && !scheduled.HasStrokes && !scheduled.Working && !scheduled.Visible(int.MaxValue),
                "A disposed owner kept a reader or accepted a new frame.");
            Debug.Log("MOTION joint solver exact, Burst rows="+width+", cancellation joined and retry clean.");
        }

        // As in RidgeApertureTests, use level ground away from the origin.
        private static T Empty<T>() where T:class => (T)FormatterServices.GetUninitializedObject(typeof(T));
        private static readonly RidgeMap Map=RidgeMap.Reference;
        private const int Tick=Duel.Rate;
        private static Contact Actor(int x=0,int seat=0,Hull kind=Hull.Worker,long sighting=0,int id=1) =>
            new() { Id=id,Seat=seat,Kind=kind,X=RidgeLayout.OriginX+37500+x,Y=Map.MainY,
                Health=1,Maximum=1,Sighting=sighting };

        // Deliberately give both seats the same faction. ID, role, paint and
        // sighting alone cannot distinguish a transfer between these owners.
        private static DuelView Report(int tick,params Contact[] actors) =>
            new DuelView { Tick=tick,Map=Arena.Ridge,Layout=Map,Units=actors }.PairedView(Side.Custodians,Side.Custodians);

        private static void FollowUsesCurrentSighting()
        {
            var pivot=new Vector3(0,1,0);
            var foot=new Vector3(0,0,-6);
            float pitch=RidgeCamera.RoofPitch(pivot,Vector3.back,14,12,foot,0,2,1,6);
            Check(pitch>44 && pitch<60 &&
                RidgeCamera.RoofPitch(pivot,Vector3.back,14,pitch,foot,0,2,1,6)==pitch &&
                RidgeCamera.RoofPitch(pivot,Vector3.forward,14,12,foot,0,2,1,6)==12 &&
                RidgeCamera.RoofPitch(pivot,Vector3.back,4,12,foot,0,2,1,6)==12 &&
                RidgeCamera.RoofPitch(pivot,Vector3.back,14,12,foot+Vector3.right*5,0,2,1,6)==12,
                "Follow rose through a roof or reacted to a clear arm.");
            float lift=RidgeCamera.EaseClearance(0,pitch-12,.02f);
            float released=RidgeCamera.EaseClearance(lift,0,.02f);
            Check(lift==pitch-12 && released>0 && released<lift &&
                RidgeCamera.EaseClearance(released,0,2)==0,"Follow clearance snapped or stuck.");

            var owner=new GameObject("Follow sighting control");
            try
            {
                using var motion=new RidgeMotion();
                using var company=new RidgeCompany((_,_,_)=>{},false);
                var valley=Empty<ValleyScene>();
                var lens=owner.AddComponent<Camera>();
                var field=PickField(lens,motion,valley,company);
                var path=field.CameraPath;
                var actor=Actor();
                actor.State=Work.Move;
                var seat=Report(Tick,actor,Actor(2000,1,sighting:1,id:2));
                motion.Advance(seat,valley,0,0,true);
                path.Start(seat);
                float start=path.Distance;
                field.Focus(1);
                field.ApplyFocus(seat);
                path.Advance(3);
                Check(path.FocusId==1 && Mathf.Abs(path.Distance-start)<.001f,"Follow forced a descent.");
                var group=new HashSet<int> { 1 };
                var before=new RidgeCamera.ReturnView(path);
                path.Tilt(-24);
                path.Orbit(83);
                path.Zoom(15,lens.pixelRect.center+Vector2.right*90);
                for(int i=0;i<50;i++) path.Advance(.02f);
                var close=new RidgeCamera.ReturnView(path);
                Check(close.Pitch<before.Pitch && close.Yaw==before.Yaw+83 &&
                    close.Range<start*.25f && close.Centre==before.Centre && close.Id==1,
                    "A tilted off-centre zoom lost the unit.");
                path.Zoom(-15,lens.pixelRect.center);
                for(int i=0;i<65;i++) path.Advance(.02f);
                path.Cutaway(seat,group);
                Check(path.FocusId==1 && Mathf.Abs(path.Distance-start)<.01f &&
                    group.Count==1 && group.Contains(1) && actor.State==Work.Move,
                    "Pullback changed selection, order, or follow.");
                field.Focus(2);
                var rival=Report(Tick+1,Actor(),Actor(2500,1,sighting:2,id:2));
                path.Observe(rival);
                motion.Advance(rival,valley,0,0,true);
                field.ApplyFocus(rival);
                Check(path.FocusId==1,"Queued follow jumped to a replacement contact.");
                field.Focus(2);
                field.ApplyFocus(rival);
                Check(path.FocusId==2,"Visible rival failed to bind.");
                var lost=Report(Tick+2,Actor());
                path.Observe(lost);
                Check(path.FocusId==0,"Lost contact remained followed until the next pose.");
                motion.Advance(lost,valley,0,0,true);
                path.Advance(.02f);
                Check(path.FocusId==0,"An absent actor renewed a tether.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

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
            events.Layout=RidgeMap.Reference;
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

        // Staged authorized contacts. Afloat rows need no terrain or live
        // rendering device. Exercise a dense pass, churn at full occupancy,
        // and an old reader while an interpolated sample is still displayed.
        private static void DenseMotionRetainsOnlyContinuousOccupants()
        {
            var motion=new RidgeMotion();
            int width=Math.Min(RidgeCapacity.Render.Contacts,RidgeCapacity.Render.DrawBatch);
            int Id(int i)=>i%2==0 ? int.MaxValue-i : i;
            Contact HullAt(int i,int offset=0)=>Actor(offset,kind:Hull.Cutter,id:Id(i));
            void Sample(DuelView report) => motion.Advance(report,null!,0,0,true);
            var opening=new Contact[width];
            var fresh=new Contact[width];
            for(int i=0;i<width;i++)
            {
                opening[i]=HullAt(i);
                fresh[i]=HullAt(i,100+i);
            }
            var start=Report(Tick,opening);
            var next=Report(Tick+2,fresh);
            Sample(start);
            var anchor=motion[Id(0)].Position;
            Check(motion.Visible(next,fresh[0]) && !motion.Visible(next,opening[0]),
                "A delayed reader accepted a stale contact.");
            motion.Advance(next,null!,.5f/Tick,0,false);
            float dx=motion[Id(0)].Position.x-anchor.x;
            var partial=motion.Frame;
            motion.Advance(next,null!,.5f/Tick,0,false);
            Check(dx>0 && motion[Id(0)].Position.x>anchor.x+dx && motion.Frame.Follows(partial) &&
                !motion.Visible(start,opening[0]),"A held report reused a prior frame or restored an old reader.");
            Sample(next);
            float travel=motion[Id(width-1)].Travel;
            Check(travel>0 && motion.Storage==(width,width,width),"Expected a dense authorized range.");
            var changed=(Contact[])fresh.Clone();
            Array.Reverse(changed);
            // The last old occupant comes late. Claiming the new ID first
            // must not evict its predecessor's still-visible neighbour.
            changed[0]=HullAt(width);
            changed[1]=fresh[width-1];
            var replacement=Report(next.Tick,changed);
            Sample(replacement);
            Check(motion[Id(width-1)].Travel==travel && motion[Id(width)].Travel==0 &&
                !motion.Visible(Id(width-2)) && motion.Actor(Id(width-2))==null &&
                motion.Storage==(width,width,width),"An insertion displaced a continuing ID or grew the row store.");
            for(int i=0;i<width;i++)
                Check(ReferenceEquals(motion.Groups.Fleet[i],changed[i]) && motion.Visible(replacement,changed[i]),
                    "Dense reorder changed publication priority.");

            // Only two rows survive. The compacted tail must carry its own
            // observations and release every absent occupant immediately.
            var shortView=Report(next.Tick,changed[1],changed[0]);
            Sample(shortView);
            Check(motion.Storage==(2,width,2) && motion[Id(width-1)].Travel==travel && !motion.Visible(Id(0)),
                "Compaction kept a stale slot or lost a continuing pose.");
            var rolling=Report(next.Tick+2,HullAt(width,300),HullAt(width-1,500+width));
            motion.Advance(rolling,null!,.5f/Tick,0,false);
            Check(motion[Id(width-1)].Travel>travel && motion[Id(width)].Travel>0 &&
                motion.Groups.Fleet[0].Id==Id(width),"Animation followed a moved slot instead of the published order.");

            // Invalid publication. A partial rebuild must never be picked,
            // and a retry with the same IDs must start from a cold pose.
            bool rejected=false;
            try { Sample(Report(rolling.Tick,HullAt(width),HullAt(width))); }
            catch(InvalidOperationException) { rejected=true; }
            Check(rejected && motion.Storage==(0,width,0) && motion.Frame.Report==null &&
                !motion.Visible(Id(width)) && motion.Groups.Fleet.Count==0,"A repeated occupant left a readable row.");
            Sample(rolling);
            Check(motion.NewSession && motion[Id(width)].Travel==0 && motion.Storage==(2,width,2),
                "A retry resumed a partial motion history.");
        }

        private static void MissingOwnerCannotRenewADeckRow()
        {
            var motion=new RidgeMotion();
            var ship=Actor(kind:Hull.Ferry,id:2);
            var rider=new Resident { Id=1,Host=ship.Id,Kind=Hull.Worker,DeckSlot=1,Health=1,Maximum=1 };
            void Sample(params Contact[] actors)
            {
                var view=Report(Tick,actors);
                view.Residents=new[] { rider };
                motion.Advance(view,null!,0,0,true);
            }
            Sample(ship);
            Check(motion.Rider(ship.Id,1,out _) && !motion.Visible(1) && !motion.Rider(0,ship.Id,out _),
                "A stored passenger and a field actor shared an access path.");
            Sample();
            Check(!motion.Rider(ship.Id,1,out _) && motion.Actor(1)==null && motion.Actor(ship.Id)==null,
                "An absent ferry renewed a crew.");
            Sample(Actor(seat:1,kind:Hull.Ferry,id:ship.Id));
            Check(motion.Visible(ship.Id) && motion.Actor(1)==null,"A visible foreign ferry supplied a private crew.");
            Sample(ship);
            Check(motion.Rider(ship.Id,1,out var reset) && reset.Travel==0,"A restored ferry kept an old gait.");
            bool rejected=false;
            try { Sample(ship,Actor(kind:Hull.Cutter)); }
            catch(InvalidOperationException) { rejected=true; }
            Check(rejected && motion.Actor(1)==null && !motion.Visible(ship.Id),"An ID occupied a field and a berth.");
        }

        // Invalid control after a warm bind. A missing terrain owner fails
        // only when a moving body needs its next support point, after the
        // report has been accepted. Also fail a later frame of that report.
        private static void IncompletePoseCannotSupplyAPickOrRetry(bool held)
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            var start=Report(Tick,Actor());
            var next=Report(Tick+1,Actor(100));
            motion.Advance(start,valley,0,0,true);
            if(held) motion.Advance(next,valley,0,0,false);
            var prior=motion.Frame;
            bool failed=false;
            try { motion.Advance(next,null!,0,0,true); }
            catch(NullReferenceException) { failed=true; }
            Check(failed && motion.Frame.Report==null && motion.Actor(1)==null &&
                !motion.Visible(1) && motion.Groups.Company.Count==0,"An unfinished pose escaped.");
            var retry=Report(Tick+2,Actor(200));
            motion.Advance(retry,valley,0,0,true);
            Check(motion.NewSession && !motion.Frame.Follows(prior) && motion.Visible(retry,retry.Units[0]) &&
                motion[1].Travel==0 && motion[1].Interpolation.Fraction==0,"A retry reused a partial sample.");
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
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:2,control:2),
                new RidgeParticipant(1,0,Side.Custodians,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human));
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

        private static RidgeField PickField(Camera lens,RidgeMotion motion,ValleyScene valley,RidgeCompany company,
            RidgeMap? layout=null)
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
            typeof(RidgeField).GetField("layout",fields)!.SetValue(field,layout??Map);
            typeof(RidgeField).GetField("<Company>k__BackingField",fields)!.SetValue(field,company);
            typeof(RidgeField).GetField("<CameraPath>k__BackingField",fields)!.SetValue(field,
                new RidgeCamera(rig,lens.transform,lens.transform,motion));
            return field;
        }

        private static void Project(RidgeField field,RidgeMotion motion,RidgeRoles? fittings=null)
        {
            var company=field.Company;
            // The disabled mirror is ignored. Observe the real primary
            // commands through the Company's editor inspection hook.
            fittings?.Begin(motion.Frame.Report,motion.Groups);
            company.Begin(field.Lens,field.Lens,motion.Frame);
            foreach(var actor in motion.Groups.Company)
            {
                var pose=motion[actor.Id];
                var deck=fittings?.Add(actor,pose.Faction,pose.Position,pose.Rotation,pose.Travel,pose.Weight) ?? Vector4.zero;
                company.Add(new RidgeActorKey(motion.Frame.Report,actor),pose.Position,pose.Rotation,
                    pose.Travel,pose.Weight,deck,snapshot:Map.Scale);
            }
            company.Draw();
            fittings?.Draw();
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

        // Deliberate maintenance-height shot through the outer shoe, beyond
        // the 510 mm body and every stock Sweep shin. All three native LODs
        // contain this pixel. Pack it before dispatching the submitted edge.
        private static void DeployedSweepPicksSurviveRetirement()
        {
            var owner=new GameObject("Sweep fitting picks");
            try
            {
                using var motion=new RidgeMotion();
                var valley=Empty<ValleyScene>();
                var lens=new GameObject("Sweep lens").AddComponent<Camera>();
                lens.transform.SetParent(owner.transform,false);
                lens.fieldOfView=39;
                using var company=new RidgeCompany((draw,mesh,n)=>{});
                using var fittings=new RidgeRoles(owner.transform);
                var field=PickField(lens,motion,valley,company);
                typeof(RidgeField).GetField("roles",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(field,fittings);
                DuelView Sample(int tick,bool deployed,long sight=1)
                {
                    var guard=Actor(kind:Hull.Patrol,sighting:sight);
                    guard.FaceY=-1000;
                    guard.Detail=new FieldDetail { Deployed=deployed };
                    return new DuelView { Tick=tick,Map=Arena.Ridge,Layout=Map,Units=new[]{guard} }.PairedView(Side.FarShore,Side.Custodians);
                }
                void Show(DuelView sample,int frame)
                {
                    motion.Advance(sample,valley,0,0,true);
                    lens.transform.SetPositionAndRotation(motion[1].Position+new Vector3(.56f,.035f,3),Quaternion.Euler(0,180,0));
                    Project(field,motion,fittings);
                    field.PrepareInput(frame);
                    OutputPass(field,frame);
                    Check(field.SubmitInput(lens,frame,frame),"Sweep pick lacks submitted pose.");
                }
                var up=Sample(Tick,true);
                Show(up,1);
                Vector2 Pixel(float x,float y) => lens.WorldToScreenPoint(motion[1].Position+new Vector3(x,y,0));
                var toe=Pixel(.56f,.035f);
                var outside=Pixel(.60f,.035f);
                var head=Pixel(.34f,.88f);
                var body=Pixel(0,.30f);
                Check(RidgeSelection.Pick(field,up,toe)==1 && RidgeSelection.Pick(field,up,outside)==-1 &&
                    RidgeSelection.Pick(field,up,head)==1 && RidgeSelection.Pick(field,up,body)==1,"Missed a deployed shoe, filled a gap or lost the head.");
                var edge=new RidgeInputAcquisition.Edge(1,1.5,toe,lens.targetDisplay,1,
                    RidgeInputAcquisition.Button.None,RidgeInputAcquisition.Button.Left,
                    RidgeInputAcquisition.Chord.None,field.SubmittedSequence);
                var down=Sample(Tick+1,false);
                Check(field.RetireInput(down)!=null,"No outgoing shoe pose.");
                Show(down,2);
                Check(RidgeSelection.Pick(field,down,toe)==-1 && RidgeSelection.Pick(field,down,head)==1 &&
                    field.BeginInput(down,edge,2),"Packed shoe stayed selectable or retired input was lost.");
                Check(RidgeSelection.Pick(field,down,toe)==1 && RidgeSelection.Pick(field,down,outside)==-1 &&
                    RidgeSelection.Pick(field,down,head)==1 && RidgeSelection.Pick(field,down,body)==1 &&
                    RidgeSelection.TargetAt(field,Sample(Tick+2,true,2),toe).What==RidgeSelection.Subject.Lost,
                    "Stale fitting missed its original surface or selected a replacement.");
                field.EndInput();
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
                RidgeProjectionTests.DigitalOverlap(field,first,point);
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
                int frame=2;
                RidgeInputAcquisitionTests.TacticalWake(field,next,at=>
                {
                    field.RevokeInput();
                    motion.Advance(next,valley,0,0,true);
                    Project(field,motion);
                    field.PrepareInput(++frame);
                    OutputPass(field,frame);
                    Check(field.SubmitInput(lens,frame,at),"No tactical wake submission.");
                });
                // Use the same real motion samples to validate a return to
                // the command pose and to a still-visible following subject.
                var path=field.CameraPath;
                path.Start(next);
                var saved=new RidgeCamera.ReturnView(path);
                Check(!path.Restore(default,true),"An uninitialized return camera changed the field.");
                path.InspectIncident(next.Units[0].X,next.Units[0].Y,true);
                Check(path.Restore(saved,true) && path.SurveyCentre==saved.Centre &&
                    path.Distance==saved.Range && path.FocusId==0,"Incident return lost the command camera.");
                path.Focus(1);
                var followed=new RidgeCamera.ReturnView(path);
                Check(followed.Id==1,"Incident return lacks a followed subject.");
                path.InspectIncident(next.Units[1].X,next.Units[1].Y,true);
                Check(path.Restore(followed,true) && path.FocusId==1,
                    "Incident return failed to reattach the original subject.");
                var leader=Report(Tick+2,Actor(id:1,kind:Hull.Lead,sighting:1));
                motion.Advance(leader,valley,0,0,true);
                path.Observe(leader);
                path.Focus(1);
                var movingLead=new RidgeCamera.ReturnView(path);
                Check(movingLead.Offset.sqrMagnitude>0 && path.Restore(movingLead,true),
                    "Missing asymmetric lead framing control");
                var settled=new RidgeCamera.ReturnView(path);
                path.InspectIncident(next.Units[1].X,next.Units[1].Y,true);
                Check(path.Restore(settled,true) && path.FocusId==1 && path.SurveyCentre==settled.Centre &&
                    new RidgeCamera.ReturnView(path).Offset==settled.Offset,"Return dropped lead tool framing.");
                var replacement=Report(Tick+3,Actor(id:1,sighting:2));
                motion.Advance(replacement,valley,0,0,true);
                path.Observe(replacement);
                Check(path.Restore(followed,true) && path.FocusId==0 && path.SurveyCentre==followed.Centre,
                    "Incident return attached to a different sighting of the same actor.");
                RidgeIncidentTests.Submitted(field,next,(v,at)=>
                {
                    field.RevokeInput();
                    motion.Advance(v,valley,0,0,true);
                    path.Observe(v);
                    Project(field,motion);
                    field.PrepareInput(++frame);
                    OutputPass(field,frame);
                    Check(field.SubmitInput(lens,frame,at),"No incident input submission.");
                });
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void PicksUseDisplayedWalkerThroughLanding()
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
                // Use the reported deck transition. No field pick or stale
                // dry interpolation can be inherited by the stored rider.
                var ship=Actor(kind:Hull.Ferry,id:2);
                var aboard=Report(Tick+2,ship);
                aboard.Residents=new[]{new Resident{Id=1,Host=ship.Id,Kind=Hull.Worker,
                    DeckSlot=1,Health=1,Maximum=1,Ramp=100}};
                motion.Advance(aboard,valley,0,0,true);
                Check(motion.Rider(ship.Id,1,out var rider) && !motion.Visible(1) &&
                    rider.Interpolation.Fraction==0,"A deck resident kept a dry pick or interval.");
                var landed=Report(Tick+3,Actor(2000),ship);
                motion.Advance(landed,valley,0,0,true);
                Project(field,motion);
                field.PrepareInput(2);
                OutputPass(field,2);
                Check(field.SubmitInput(lens,2,2),"Missing landing frame.");
                var released=motion[1];
                Check(!motion.Rider(ship.Id,1,out _) && motion.Visible(1) &&
                    released.Position.x!=pose.Position.x && released.Interpolation.Fraction==0 &&
                    lens.WorldToScreenPoint(released.Position+Vector3.up*released.Height)==RidgeSelection.Pixel(field,landed,0),
                    "Landing retained the old ground or passenger pick.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        // Stage a walker with a +50 mm step. Scouts steer from their path.
        // A Guard instead presents the reported chassis axis, even in reverse.
        // A cut must not invent a half-turn, borrow a hidden stride or snap a real turn.
        private static void MarchSeekUsesTheReportedStep()
        {
            const int east=1, step=50;
            var valley=Empty<ValleyScene>();
            using var motion=new RidgeMotion();
            Contact Scout(int x=0,int dx=step,int dy=0,Work state=Work.Move)
            {
                var actor=Actor(x,east,Hull.Scout);
                // Public appearance has a bearing even when no last
                // movement vector was retained for this contact.
                actor.Heading=2700;
                actor.State=state;
                actor.FaceX=dx;
                actor.FaceY=dy;
                return actor;
            }
            void Sample(int tick,Contact? actor,int viewer=east)
            {
                var report=actor==null ? Report(tick) : Report(tick,actor);
                report.SwitchPairedViewer(viewer);
                motion.Advance(report,valley,0,0,true);
            }
            bool Faces(float degrees) => Mathf.Abs(Mathf.DeltaAngle(motion[1].Heading,degrees))<.01f &&
                Mathf.Abs(Mathf.DeltaAngle(motion[1].Facing,degrees))<.01f;

            Sample(Tick,Scout());
            Check(Faces(90) && motion[1].Travel==0,"March seek started at the bank default or inherited a stride.");
            Sample(Tick+1,Scout(step));
            Check(Faces(90) && motion[1].Travel>0,"First forward step spun a marching Scout.");
            Sample(Tick+2,Scout(0,-step));
            Check(Mathf.Approximately(motion[1].Facing,-90) && !Faces(-90),"A real reversal skipped turning.");
            Sample(Tick+3,null);
            Check(!motion.Visible(1),"An absent Scout kept its track.");
            Sample(Tick+4,Scout(dx:0));
            Check(Faces(-90) && motion[1].Travel==0,"Missing face reused the hidden heading.");
            Sample(Tick,Scout(dx:0,dy:-step));
            Check(Faces(0),"A rewind lost the map-to-world bearing.");
            Sample(Tick-1,Scout(dx:0,state:Work.Idle));
            Check(Faces(-90),"A stationary cut used a stale march.");
            Sample(0,Scout(dx:-step,state:Work.Idle));
            Check(Faces(-90),"Deployment lost its reported chassis bearing.");
            // A visible foreign row carries pose but no private order. The
            // public face may agree with or differ from the static heading.
            Sample(Tick,Scout(state:Work.Idle),viewer:0);
            Check(Faces(90) && motion[1].Travel==0,"A fresh foreign contact lost its public bearing.");
            Sample(Tick+1,null,viewer:0);
            var forged=Scout(dx:0);
            forged.TargetX=forged.X+step;
            Sample(Tick+2,forged,viewer:0);
            Check(Faces(-90) && motion[1].Travel==0,"An unreported order supplied the initial bearing.");

            // Keep the original Patrol case. Its hull is independent of motion,
            // order and gun aim. Interpolation must reach the sampled bearing
            // at the committed tick without introducing a second damped turn.
            Contact Guard(int x,int dx)
            {
                var actor=Actor(x,east,Hull.Patrol);
                actor.State=Work.Move;
                actor.FaceX=dx;
                actor.FaceY=0;
                return actor;
            }
            bool HullFaces(float degrees) => Mathf.Abs(Mathf.DeltaAngle(motion[1].Heading,degrees))<.01f &&
                Mathf.Abs(Mathf.DeltaAngle(motion[1].Facing,degrees))<.01f;
            Sample(Tick,Guard(0,step));
            Check(HullFaces(90) && motion[1].Travel==0,"A Guard inherited its predecessor's heading or stride.");
            Sample(Tick+1,Guard(step,step));
            Check(HullFaces(90) && motion[1].Travel>0,"First forward step spun a marching Guard.");
            Sample(Tick+2,Guard(0,-step));
            Check(HullFaces(-90),"A committed Guard reversal lagged its reported armor.");
            Sample(Tick+3,Guard(step,-step));
            Check(HullFaces(-90),"Backing up turned the Guard away from its reported armor.");
            Sample(Tick+4,Guard(step,step));
            Check(HullFaces(90),"A stationary Guard ignored a reported hull turn.");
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
