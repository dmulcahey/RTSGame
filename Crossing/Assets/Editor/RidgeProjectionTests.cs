#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using Jobs = Crossing.RidgeProjectionJobs;
using Pass = Crossing.RidgeProjectionJobs.Pass;
using Row = Crossing.RidgeCompany.Continuity.Row;

namespace Crossing.Editor
{
    public static class RidgeProjectionTests
    {
        private static void Check(bool value,string message)
        {
            if (!value) throw new InvalidOperationException("Company projection: " + message);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Projection accepted invalid input, expected " + typeof(T).Name);
        }

        private sealed class Lens : IDisposable
        {
            internal readonly Camera Camera;
            private readonly RenderTexture target;
            internal Lens(int size)
            {
                Camera = new GameObject("Projection check").AddComponent<Camera>();
                target = new RenderTexture(size,size,0);
                Camera.targetTexture = target;
                Camera.orthographic = true;
                Camera.orthographicSize = 4;
                Camera.aspect = 1;
                Camera.nearClipPlane = .1f;
                Camera.farClipPlane = 256;
                Camera.transform.position = new Vector3(0,0,-10);
            }
            public void Dispose()
            {
                Camera.enabled = false;
                Camera.targetTexture = null;
                Object.DestroyImmediate(Camera.gameObject);
                Object.DestroyImmediate(target);
            }
        }

        private static RidgePresentationFrame Sample(ulong sequence,ulong session=1) =>
            new(new DuelView().PairedView(),sequence,session,sequence,1);

        private static Row Walker(RidgeCompany.Chassis body,int id) =>
            new() { Actor=new RidgeActorKey(id,0,Side.Custodians,Hull.Worker,(long)int.MaxValue+1), Body=body,
                    Direct=-1,Mirror=-1,Motion=-1 };

        // Compare each job separately with Unity's camera frustum and the
        // managed policy. A matching result from the other job is no oracle.
        private static (Pass Pass,int Level) Reference(Camera camera,bool mirror,Plane[] planes,
                                                      Bounds bounds,RidgeCompany.Chassis body)
        {
            bool visible = GeometryUtility.TestPlanesAABB(planes,bounds);
            if (!visible)
            {
                bounds.Expand(RidgeProjection.ShadowPadding);
                if (!GeometryUtility.TestPlanesAABB(planes,bounds)) return (Pass.Hidden,-1);
            }
            var view = new RidgeProjection(camera,mirror);
            var profile = body.Policy;
            float depth = view.Depth(bounds.center);
            float size = view.Height(bounds.size.y,profile.Pixels,depth);
            int level = profile.Select(size,-1,!visible,mirror);
            if (level == profile.Count) return (Pass.Hidden,level);
            if (!visible) return (Pass.Shadow,level);
            bool detail = !mirror && profile.Pixels &&
                view.Assist(ref level,body.Articulated,-1,size,bounds.size.x,depth);
            return (detail ? Pass.Inspection : Pass.Color,level);
        }

        private static void Pair(Camera primary,Camera reflection,List<Bounds> boxes,bool requireBurst)
        {
            var body = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var first = GeometryUtility.CalculateFrustumPlanes(primary);
            var second = GeometryUtility.CalculateFrustumPlanes(reflection);
            using var jobs = new Jobs(boxes.Count);
            var sample = Sample(1);
            jobs.Begin(sample,primary,reflection);
            for (int i = 0; i < boxes.Count; ++i)
                jobs.Add(i,boxes[i],boxes[i].size.x,Walker(body,i+1),default);
            Reject<InvalidOperationException>(() => jobs.Add(boxes.Count,boxes[0],1,Walker(body,1),default));
            jobs.Schedule();
            Reject<InvalidOperationException>(() => jobs.Begin(Sample(2),primary,reflection));
            Reject<InvalidOperationException>(() => jobs.Read(sample,0,Walker(body,1).Actor,false));
            jobs.Complete();
            int different = 0;
            var actualOrder = new List<(float cost,int serial)>();
            var expectedOrder = new List<(float cost,int serial)>();
            var burst = new int[2];
            var colors = new int[2];
            var shadows = new int[2];
            var edges = new int[2];
            for (int i = 0; i < boxes.Count; ++i)
            {
                var actor = Walker(body,i+1).Actor;
                Jobs.Decision Validate(int lens,Camera camera,Plane[] frustum)
                {
                    var result = jobs.Read(sample,i,actor,lens != 0);
                    var expected = Reference(camera,lens != 0,frustum,boxes[i],body);
                    Check((result.Pass,result.Level) == expected,
                        $"lens {lens} row {i} expected {expected}, saw {result.Pass}/{result.Level}");
                    if (result.Burst) burst[lens]++;
                    if (result.Boundary) edges[lens]++;
                    if (result.Pass != Pass.Hidden)
                    {
                        var center = boxes[i].center;
                        Check(result.X == Mathf.FloorToInt(center.x / 12) && result.Z == Mathf.FloorToInt(center.z / 12),
                            "Grouping cell changed.");
                    }
                    if (result.Pass == Pass.Shadow) shadows[lens]++;
                    if (result.Pass == Pass.Color || result.Pass == Pass.Inspection) colors[lens]++;
                    return result;
                }
                var direct = Validate(0,primary,first);
                var river = Validate(1,reflection,second);
                if (direct.Pass == Pass.Inspection)
                {
                    // Independent original managed ranking, including the
                    // oblique river fixture where row 199 differed by one ULP.
                    var eye = primary.transform.position;
                    var forward = primary.transform.forward;
                    var delta = boxes[i].center - eye;
                    float depth = primary.orthographic ? 1 : Mathf.Max(RidgeProjection.MinimumDepth,Vector3.Dot(forward,delta));
                    float expected = (delta - forward * depth).sqrMagnitude + .04f * depth * depth;
                    Check(direct.Priority == expected,$"Inspection key changed at {i}: {direct.Priority:G9} vs {expected:G9}.");
                    Check(jobs.Read(sample,i,actor,false).Priority == expected,"Repeated inspection read changed rank.");
                    // Reverse the serials so a symmetric pair must break a
                    // cost tie against the incoming order.
                    actualOrder.Add((direct.Priority,boxes.Count-i));
                    expectedOrder.Add((expected,boxes.Count-i));
                }
                if (direct.Pass != river.Pass || direct.Level != river.Level) different++;
                Check(river.Pass != Pass.Inspection,"Reflection competed for primary detail.");
            }
            Check(different > 0,"Duplicate result streams.");
            actualOrder.Sort();
            expectedOrder.Sort();
            bool tied = false;
            for (int i = 0; i < actualOrder.Count; ++i)
            {
                Check(actualOrder[i] == expectedOrder[i],"Inspection order changed.");
                if (i > 0 && actualOrder[i].cost == actualOrder[i-1].cost)
                {
                    tied = true;
                    Check(actualOrder[i].serial > actualOrder[i-1].serial,"Inspection tie lost stable actor order.");
                }
            }
            if (!primary.orthographic) Check(tied,"Missing equal-cost inspection pair.");
            for (int i = 0; i < 2; ++i)
            {
                Check(colors[i] > 0 && shadows[i] > 0,"Missing color or shadow controls on lens " + i);
                Check(!requireBurst || burst[i] == boxes.Count,"Burst unverified for lens " + i);
            }
            if (primary.orthographic && Environment.GetEnvironmentVariable("CROSSING_PROJECTION_CHECK") != "managed")
                Check(edges[0] >= 2 && edges[1] >= 2,"Tangent controls missed the Unity boundary path.");
            var work=jobs.NativeWork;
            Check(!work.Pending,"Completed camera retained a stream.");
            if(Environment.GetEnvironmentVariable("CROSSING_PROJECTION_CHECK") != "managed")
                Check(work.Partitions>=2 && work.Merged>=edges[0]+edges[1] &&
                    (work.Merged>0 || actualOrder.Count==0),"Missing partition events or unmerged boundary.");
            Debug.Log($"PROJECTION rows={boxes.Count} partitions={work.Partitions} merged={work.Merged} distinct={different} direct={colors[0]} shadow={shadows[0]} " +
                      $"reflected={colors[1]} riverShadow={shadows[1]} directBurst={burst[0]} riverBurst={burst[1]} directBoundary={edges[0]} riverBoundary={edges[1]}");
        }

        private static void Continuity(Camera camera,Camera reflection)
        {
            using var jobs = new Jobs(1);
            var body = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var row = Walker(body,1);
            var previous = row;
            previous.Direct = 0;
            float upper = body.Policy.thresholds[0], lower = body.Policy.fall[0];
            Check(body.Policy.Count > 1 && lower < upper,"Expected a hysteresis band.");
            float pixels = new RidgeProjection(camera,false).Height(1,true,1);
            var bounds = new Bounds(Vector3.zero,new Vector3(1,(lower + upper) / (2 * pixels),1));
            void Run(RidgePresentationFrame frame,Row current,bool retained)
            {
                jobs.Begin(frame,camera,null);
                jobs.Add(0,bounds,1,current,previous);
                jobs.Schedule();
                jobs.Complete();
                var result = jobs.Read(frame,0,current.Actor,false);
                Check((result.Level == 0) == retained,"Unexpected history across an actor or session cut.");
                Reject<InvalidOperationException>(() => jobs.Read(frame,0,current.Actor,true));
                Reject<InvalidOperationException>(() => jobs.Read(Sample(frame.Sequence),0,current.Actor,false));
                Reject<InvalidOperationException>(() => jobs.Read(frame,0,Walker(body,2).Actor,false));
                Reject<InvalidOperationException>(() => jobs.Read(frame,1,current.Actor,false));
            }
            Run(Sample(1),row,false);
            Run(Sample(2),row,true);
            var owner = row;
            owner.Actor = new RidgeActorKey(row.Actor.Id,1,row.Actor.Faction,row.Actor.Kind,row.Actor.Sighting);
            Run(Sample(3),owner,false);
            var rider = row;
            rider.Actor = new RidgeActorKey(row.Actor.Id,0,row.Actor.Faction,row.Actor.Kind,row.Actor.Sighting,9,1);
            Run(Sample(4),rider,false);
            Run(Sample(6),row,false);
            Run(Sample(7,2),row,false);
            jobs.Begin(Sample(8,2),camera,reflection);
            jobs.Add(0,bounds,1,row,previous);
            jobs.Schedule();
            jobs.Clear(); // An interrupted draw still owns both readers.
            jobs.Begin(Sample(9,2),camera,null);
            jobs.Schedule();
            jobs.Complete();
            jobs.Begin(Sample(10,2),camera,reflection);
            jobs.Add(0,bounds,1,row,previous);
            jobs.Schedule();
            jobs.Dispose();
            Reject<ObjectDisposedException>(() => jobs.Begin(Sample(11,2),camera,null));
        }

        // An independent count of selection enumeration catches a return
        // to scanning every unselected owner while checking the Stop button.
        private sealed class OneSelection : IReadOnlyCollection<int>
        {
            internal int Reads;
            internal int Id;
            public int Count => 1;
            public IEnumerator<int> GetEnumerator() { Reads++; yield return Id; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // Compare the final painter at every dot pixel with a direct report
        // scan. Unscaled, fractional and large layouts cross mask word edges.
        // Synthetic marker controls. Keep relation colours separate from the
        // owner's shape, and reserve the whole painted meter in report order.
        private static void FieldMarkers()
        {
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,0,neutral:1<<3),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human,1),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human,0),
                new RidgeParticipant(3,2,Side.FarShore,RidgeController.Human,1,neutral:1<<0));
            var report=DuelView.EditorAudience(roster,0,Array.Empty<Contact>());
            var own=DuelDesk.ContactMarker(report,0);
            var ally=DuelDesk.ContactMarker(report,1);
            var rival=DuelDesk.ContactMarker(report,2);
            var neutral=DuelDesk.ContactMarker(report,3);
            Check(own.Own && own.Tint==FieldHud.Mint && !ally.Own && ally.Tint==FieldHud.White &&
                !rival.Own && rival.Tint==new Color(1,.59f,.34f) && !neutral.Own && neutral.Tint==FieldHud.Quiet,
                "survey or cutaway marker misrepresented the viewer's relationship");

            var hud=new FieldHud { LayoutOnly=true };
            var frames=new List<Rect>();
            var area=Rect.MinMaxRect(5,74,1435,150);
            hud.BeginLayout(1440,810,default);
            Rect? Place(float x,float y,bool landmark=false,float radius=5)
            {
                var bounds=hud.Actual(area);
                if(DuelDesk.PlaceHealth(hud,hud.PixelScale,frames,bounds,new Vector2(x,y),radius,landmark)
                    is not Rect frame) return null;
                Rect ink=hud.Actual(frame), fill=hud.Actual(DuelDesk.MeterFill(frame,1));
                Check(frames.Contains(ink) && ink.x>=bounds.x && ink.xMax<=bounds.xMax &&
                    ink.y>=bounds.y && ink.yMax<=bounds.yMax && fill.x>=ink.x && fill.xMax<=ink.xMax &&
                    fill.y>=ink.y && fill.yMax<=ink.yMax,"meter ink or fill escaped its reserved pixels");
                return ink;
            }
            // The third bar initially hits only the second. Its first move
            // used to land back on the first, which had already been visited.
            var first=Place(100,117);
            var second=Place(100,123);
            var third=Place(100,124);
            Check(first is Rect a && second is Rect b && third is Rect c && b.y==a.yMax && c.yMax<a.y &&
                frames.Count==3 && frames[0]==c && frames[1]==a && frames[2]==b,
                "a displaced damage meter hid an earlier contact");
            Check(Place(area.x,92,true) is Rect left && left.x==area.x && left.y==area.y &&
                Place(area.xMax,162,true) is Rect right && right.xMax==area.xMax && right.yMax==area.yMax,
                "a corner cropped the damage meter");
            Check(Place(area.x,92,true)==null && Place(100,163)==null && frames.Count==5,
                "a crowded or out-of-bounds damage meter claimed space");
            frames.Clear();
            Check(Place(1439,117,radius:6.625f)?.xMax==area.xMax,"fractional meter width crossed the edge");
            // At 720p these pairs touch in HUD units but round into the same
            // pixel row or column before placement.
            hud.BeginLayout(1280,720,default);
            frames.Clear();
            Check(Place(100,117) is Rect top && Place(100,123) is Rect bottom && !bottom.Overlaps(top),
                "damage meters shared a rounded pixel row");
            frames.Clear();
            Check(Place(100.5f,117) is Rect west && Place(115.5f,117) is Rect east && !east.Overlaps(west),
                "damage meters shared a rounded pixel column");
        }

        private static void RepaintedInset(Camera lens)
        {
            var hud=new FieldHud();
            var marks=new DuelDesk.InsetMarks();
            var map=RidgeMap.Reference;
            Contact Dot(int id,int seat,int shift=0) => new Contact { Id=id,Seat=seat,Health=1,
                Kind=Hull.Worker,X=RidgeLayout.OriginX+shift,Y=(map.Top+map.Bottom)/2 };
            var view=DuelView.EditorAudience(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false),0,
                new[] { Dot(6,1),Dot(3,0),Dot(7,1),Dot(2,0,map.Margin/16) });
            var selected=new HashSet<int>();
            var box=new Rect(0,0,128,96);
            void Paint(DuelView report,float scale=1,bool large=false,bool solid=true)
            {
                hud.BeginLayout(1440*scale,810*scale,default);
                marks.Observe(report,selected);
                marks.Prepare(report,hud,box,scale,large,solid);
            }
            void Compare(float scale,bool large=false)
            {
                Paint(view,scale,large);
                var reference=new Dictionary<Vector2Int,int>();
                var actual=new Dictionary<Vector2Int,int>();
                void Stamp(Dictionary<Vector2Int,int> image,int i,Vector2 p,float size)
                {
                    var a=view.Units[i];
                    void Fill(Rect area,int value)
                    {
                        Rect r=hud.Actual(area);
                        for(int y=(int)r.y;y<r.yMax;y++)
                        for(int x=(int)r.x;x<r.xMax;x++) image[new Vector2Int(x,y)]=value;
                    }
                    Fill(new Rect(p.x-(size+1)/2,p.y-(size+1)/2,size+1,size+1),-a.Id);
                    if(a.Seat==view.Seat) Fill(new Rect(p.x-size/2,p.y-size/2,size,size),a.Id);
                    else
                    {
                        Fill(new Rect(p.x-size/2,p.y-1,size,2),a.Id);
                        Fill(new Rect(p.x-1,p.y-size/2,2,size),a.Id);
                    }
                }
                for(int layer=0;layer<2;layer++)
                for(int i=0;i<view.Units.Length;i++)
                {
                    var actor=view.Units[i];
                    if(actor.Seat!=layer) continue;
                    var p=new Vector2(box.center.x+box.width*((actor.X-RidgeLayout.OriginX)/(2f*map.Margin)),
                        box.y+box.height*((actor.Y-map.Top)/(float)(map.Bottom-map.Top)));
                    Stamp(reference,i,p,(large ? 4 : 3)+(layer==0 ? 0 : 3));
                }
                for(int j=marks.Marks.Count-1;j>=0;j--)
                {
                    var m=marks.Marks[j];
                    if(m.Paint) Stamp(actual,m.Row,m.Point,m.Size);
                }
                Check(reference.Count==actual.Count,"inset pixel count");
                foreach(var pair in reference)
                    Check(actual.TryGetValue(pair.Key,out int got) && got==pair.Value,"inset overlap order");
            }
            Compare(1);
            Check(marks.Projected==4 && marks.Marks.Count==2,"covered and partially visible dots");
            Compare(1);
            Check(marks.Rows.Visits==0 && marks.Projected==0,"inset repeated work");
            Compare(.5f);
            Compare(.75f);
            Compare(2,true);
            Compare(1,true);
            Compare(1);
            // Fractional rounding leaves the first glyph one column wider
            // on the right even though the two ink rectangles coincide.
            var spill=DuelView.EditorAudience(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false),0,
                new[] { Dot(1,0),Dot(2,0,-3*map.Margin/256) });
            Paint(spill,.75f);
            Check(marks.Marks.Count==2 && marks.Marks.TrueForAll(m=>m.Paint),"fractional glyph overhang");
            Paint(view,solid:false);
            Check(marks.Marks.Count==4,"translucent or transformed controls");
            selected.Add(3);
            Paint(view);
            Check(marks.Marks.Exists(m=>m.Row==1 && m.Selected && !m.Paint),"covered selection outline");
            selected.Clear();
            selected.Add(2);
            Paint(view);
            Check(!marks.Marks.Exists(m=>m.Row==1) && marks.Marks.Exists(m=>m.Row==3 && m.Selected),
                "same-count selection replacement");
            box.x+=8;
            Paint(view);
            Check(marks.Projected==4,"inset camera layout change");
            var position=lens.transform.position;
            var rotation=lens.transform.rotation;
            try
            {
                lens.transform.SetPositionAndRotation(Vector3.up*10,Quaternion.Euler(90,0,0));
                var corners=new Vector2[4];
                DuelDesk.InsetFootprint(map,box,lens,0,corners);
                float before=corners[0].x;
                lens.transform.position+=Vector3.right*10;
                DuelDesk.InsetFootprint(map,box,lens,0,corners);
                Paint(view);
                Check(corners[0].x>before && marks.Projected==0,"lens moved without stale footprint or reprojection");
            }
            finally { lens.transform.SetPositionAndRotation(position,rotation); }
            selected.Clear();
            var watch=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var all=watch.Display(RidgeWatch.All);
            Paint(all);
            var seat=watch.Display(0);
            marks.Transition(all,seat,false);
            Check(marks.Rows.Report==null && marks.Marks.Count==0,"public marks retained before private repaint");
            Paint(seat);
            Check(all.Seat==seat.Seat && all.PublicAudience && !seat.PublicAudience && marks.Projected>0 &&
                marks.Marks.TrueForAll(m=>seat.Units[m.Row].Seat==seat.Seat),"public to private inset");
            Check(watch.Advance((1000000L+Duel.Rate-1)/Duel.Rate)==1,"Watch inset tick");
            var forward=watch.Display(0);
            marks.Transition(seat,forward,false);
            Check(ReferenceEquals(marks.Rows.Report,seat),"ordinary Watch tick discarded inset basis");
            Paint(forward);
            var held=watch.Display(0);
            marks.Transition(forward,held,false);
            Paint(held);
            Check(marks.Rows.Visits==0 && marks.Projected==0,"held Watch tick repeated inset projection");
            marks.Transition(held,seat,false);
            Check(marks.Rows.Report==null && marks.Marks.Count==0,"rewind kept a future report");
            Paint(held);
            marks.Transition(held,held,true);
            Check(marks.Rows.Report==null && marks.Marks.Count==0,"same-tick seek kept its previous inset");
            var draft=new DuelView { Units=new[] { Dot(3,0) } }.PairedView();
            Paint(draft);
            draft.Units=Array.Empty<Contact>();
            Paint(draft);
            Check(marks.Marks.Count==0,"unsealed inset reused mutable contacts");
            Paint(view);
            marks.Clear();
            Check(marks.Rows.Report==null && marks.Marks.Count==0,"inset revoke");

            // Synthetic selection and delayed activation controls. A visible
            // ally appears first but cannot supply owner-only actions.
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,0,sight:2,control:2),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human,1),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human,1));
            var mine=Dot(3,0);
            var ally=Dot(4,1);
            var report=new DuelView { Map=Arena.Ridge,Tick=1,Units=new[] { ally,mine,Dot(5,2) } }.WithRoster(roster);
            var positions=new List<int>();
            var overview=new RidgeSeatOverview(report);
            selected.Add(ally.Id);
            var group=overview.SelectedRows(selected,positions);
            Check(group.Count==1 && group.Allied==1 && group.CanMarch && positions.Count==0 && !RidgeOrders.CanStop(report,selected) &&
                DuelDesk.FollowTarget(report,report,group,ally)==ally.Id,"delegated follow or owner-only Stop");
            selected.Add(mine.Id);
            group=overview.SelectedRows(selected,positions);
            Check(group.Count==2 && group.Owned==1 && positions.Count==1 && positions[0]==1 &&
                RidgeOrders.CanStop(report,selected) && DuelDesk.FollowTarget(report,report,group,null)==ally.Id,
                "mixed report order or private ownership");
            var revoked=report.WithEvents(Array.Empty<BattleEvent>());
            revoked.ControlMask=1;
            var limited=new RidgeSeatOverview(revoked).SelectedRows(selected,positions);
            Check(limited.Count==1 && limited.Allied==0 && DuelDesk.FollowTarget(revoked,revoked,limited,null)==mine.Id &&
                DuelDesk.FollowTarget(report,revoked,group,ally)==0,"revoked follow activation");
            var replacement=Dot(ally.Id,1);
            replacement.Sighting=ally.Sighting+1;
            var later=report.WithEvents(Array.Empty<BattleEvent>());
            later.Units=new[] { replacement,mine };
            var swapped=new RidgeSeatOverview(later).SelectedRows(selected,positions);
            Check(DuelDesk.FollowTarget(report,later,swapped,ally)==0 &&
                DuelDesk.FollowTarget(later,later,swapped,replacement)==replacement.Id,"replacement inherited a click");
            later.Units=new[] { mine };
            var alone=new RidgeSeatOverview(later).SelectedRows(selected,positions);
            Check(DuelDesk.FollowTarget(report,later,alone,ally)==0 && alone.Count==1,"lost sight rebound Follow");

            var foundation=Dot(9,0);
            foundation.Kind=Hull.Depot;
            foundation.BuildTicks=1;
            var tail=Dot(10,0);
            later.Units=new[] { mine,ally,foundation,tail };
            var one=new OneSelection { Id=tail.Id };
            Check(RidgeOrders.CanStop(later,one) && one.Reads==1,"Stop checked every owner");
            selected.Clear();
            selected.Add(foundation.Id);
            var panel=new RidgeSeatOverview(later);
            Check(!panel.SelectedRows(selected,positions).CanMarch && !RidgeOrders.CanStop(later,selected),
                "A foundation enabled field orders");
            selected.Add(ally.Id);
            Check(panel.SelectedRows(selected,positions).CanMarch && !RidgeOrders.CanStop(later,selected) &&
                RidgeOrders.Stop(later,selected,_=>true)==0,
                "Stop accepted a foundation or delegated ally");
            selected.Add(tail.Id);
            selected.Add(mine.Id);
            var sent=new List<int>();
            Check(RidgeOrders.CanStop(later,selected) && RidgeOrders.Stop(later,selected,
                d=>{ sent.Add(d.Unit); return true; })==2 && sent[0]==mine.Id && sent[1]==tail.Id,
                "Stop issued outside owner report order");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyManaged()
        {
            using var primary = new Lens(512);
            using var reflection = new Lens(128);
            var a = primary.Camera;
            var b = reflection.Camera;
            FieldMarkers();
            RepaintedInset(a);
            Reject<ArgumentOutOfRangeException>(() => new Jobs(0));
            using var jobs = new Jobs(1);
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,a));
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,b));
            b.transform.position += 32 * Vector3.right;
            b.enabled = false;
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,b));
            b.enabled = true;
            var boxes = new List<Bounds>();
            foreach (float x in new[] { 0,6,32,38,90 }) boxes.Add(new Bounds(Vector3.right * x,Vector3.one));
            // The last visible and shadow-only boxes meet different planes.
            // Include each tangent and both adjacent floating-point centers.
            foreach (Camera camera in new[] { a,b })
            foreach (float padding in new[] { 0,RidgeProjection.ShadowPadding.x })
            {
                float x = camera.transform.position.x + camera.orthographicSize * camera.aspect + .5f * (1 + padding);
                for (int delta = -1; delta <= 1; ++delta)
                {
                    float edge = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(x) + delta);
                    boxes.Add(new Bounds(Vector3.right * edge,Vector3.one));
                }
            }
            Pair(a,b,boxes,false);
            Continuity(a,b);
            ScheduleFailure(a,b);
            CompletedCameras(a,b);
            RetainedRoster(a,b);
            FreshSweeps(a,b);
            VerifySweeps();
            VerifyReceipts();
            LastSlot(a,b);
        }

        // Staged clock and authorized reports drive the real load, arc and
        // receipt. No effect may observe a partial roster or an earlier viewer.
        public static void VerifyReceipts()
        {
            var root=new GameObject("Worker receipt");
            int field=Shader.PropertyToID("_FieldTime");
            float saved=Shader.GetGlobalFloat(field);
            try
            {
                using var roles=new RidgeRoles(root.transform);
                var groups=new RidgeMotion.ReportGroups();
                var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
                DuelView Report(int cargo,int viewer=0) => DuelView.EditorAudience(roster,viewer,new[]{
                    new Contact { Id=1,Kind=Hull.Worker,Health=1,Maximum=1,Sighting=1,Cargo=cargo } });
                var full=Report(1);
                var empty=Report(0);
                ulong sequence=0;
                int tick=0;
                void Begin(DuelView view)
                {
                    float now=tick/(float)Duel.Rate;
                    Shader.SetGlobalFloat(field,now);
                    groups.Clear();
                    groups.Add(view,view.Units[0],true);
                    groups.Frame=new RidgePresentationFrame(view,++sequence,1,now,0);
                    roles.Begin(view,groups);
                }
                void Present(DuelView view,bool finish=true)
                {
                    Begin(view);
                    var worker=view.Units[0];
                    roles.Add(worker,view.FactionOf(worker.Seat),Vector3.zero,Quaternion.identity,0,0);
                    Check(!roles.HasReceipts && !roles.TakeReceipt(view,worker).HasValue,"Receipt before roster seal.");
                    if (finish) roles.Draw();
                }
                void Arrive()
                {
                    Present(full);
                    Present(empty);
                    Check(roles.Handoff(empty,empty.Units[0],Vector3.up,false,2,Quaternion.identity) &&
                        !roles.HasReceipts,"Receipt before arrival or missing unload.");
                    // Advance one tick at a time through the three-tick pickup
                    // window. The one-metre transfer must land within two seconds.
                    int stop=tick+2*Duel.Rate;
                    while (!roles.HasReceipts && tick<stop) { ++tick; Present(empty); }
                    Check(roles.HasReceipts,"A landed unload was skipped.");
                }
                Check(!roles.HasReceipts,"Cold equipment reported an unload.");
                Arrive();
                Begin(empty);
                Check(roles.CanRetain && roles.HasReceipts,"A held frame lost a queued receipt.");
                var next=Report(0);
                ++tick;
                Present(next);
                Check(roles.HasReceipts && roles.TakeReceipt(next,next.Units[0]) is { Site:2 } &&
                    !roles.HasReceipts && !roles.TakeReceipt(next,next.Units[0]).HasValue,"Receipt was lost or repeated.");
                Arrive();
                Present(empty,false);
                Present(empty);
                Check(!roles.HasReceipts && !roles.CanRetain,"Interrupted enrollment kept an unload.");
                Arrive();
                Present(Report(0,1));
                Check(!roles.HasReceipts && !roles.TakeReceipt(empty,empty.Units[0]).HasValue,"Receipt crossed viewers.");
            }
            finally { Shader.SetGlobalFloat(field,saved); Object.DestroyImmediate(root); }
        }

        // The original managed expression is the oracle, including its
        // intermediate precision. Probe both sides of each frustum tangent.
        public static void VerifySweeps()
        {
            CompareSweeps(true,false);
            CompareSweeps(false,false);
        }

        private static void CompareSweeps(bool managed,bool requireBurst)
        {
            using var main=new Lens(512);
            using var river=new Lens(128);
            river.Camera.transform.position+=32*Vector3.right;
            var views=new[]{main.Camera,river.Camera};
            var planes=new[]{GeometryUtility.CalculateFrustumPlanes(views[0]),GeometryUtility.CalculateFrustumPlanes(views[1])};
            var body=new RidgeCompany.Chassis(false,false,"WorkerCU");
            var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Worker,true);
            var local=body.Sweep;
            var size=local.size;
            Bounds Original(Matrix4x4 p) => new Bounds(p.MultiplyPoint3x4(local.center),new Vector3(
                Mathf.Abs(p.m00)*size.x+Mathf.Abs(p.m01)*size.y+Mathf.Abs(p.m02)*size.z,
                Mathf.Abs(p.m10)*size.x+Mathf.Abs(p.m11)*size.y+Mathf.Abs(p.m12)*size.z,
                Mathf.Abs(p.m20)*size.x+Mathf.Abs(p.m21)*size.y+Mathf.Abs(p.m22)*size.z));
            var expected=new List<Bounds>();
            var poses=new List<Matrix4x4>();
            // A moving ferry uses the deck's rotation and a translated
            // socket. Tilt the local center into both horizontal axes too.
            foreach(bool tilted in new[]{false,true})
            foreach(var camera in views)
            for(int yaw=0;yaw<360;yaw++)
            {
                var facing=Quaternion.Euler(0,yaw,0);
                if(tilted) facing=Quaternion.Euler(7,0,-4)*facing;
                var pose=Matrix4x4.TRS(tilted ? new Vector3(0,fit.Body.y,fit.Body.z) : Vector3.forward,facing,fit.Body);
                var box=Original(pose);
                float edge=camera.transform.position.x+camera.aspect*camera.orthographicSize-box.min.x;
                for(int step=-1;step<=1;step++)
                {
                    pose.m03=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(edge)+step);
                    poses.Add(pose);
                    expected.Add(Original(pose));
                }
            }
            using var input=new Unity.Collections.NativeArray<RidgeCompany.Walker>(poses.Count,Unity.Collections.Allocator.Persistent);
            var writable=input;
            using var jobs=new Jobs(poses.Count) { ManagedPreparation=managed };
            var frame=Sample(1);
            jobs.Begin(frame,views[0],views[1]);
            for(int i=0;i<poses.Count;i++)
            {
                writable[i]=new RidgeCompany.Walker { Pose=poses[i] };
                jobs.AddPose(i,false,expected[i].size.x,Walker(body,i+1),default);
            }
            jobs.Schedule(input);
            jobs.Complete();
            int centers=0,extents=0,primary=0,reflected=0,bursts=0,prepared=0;
            for(int i=0;i<poses.Count;i++)
            {
                var actual=jobs.WorldBounds(i);
                if(jobs.PreparedBurst(i)) prepared++;
                if(!actual.center.Equals(expected[i].center)) centers++;
                if(!actual.extents.Equals(expected[i].extents)) extents++;
                for(int j=0;j<views.Length;j++)
                {
                    var hit=jobs.Read(frame,i,Walker(body,i+1).Actor,j!=0);
                    if(hit.Burst) bursts++;
                    if((hit.Pass,hit.Level)==Reference(views[j],j!=0,planes[j],expected[i],body)) continue;
                    if(j==0) primary++; else reflected++;
                }
            }
            string info=$"Sweep preimage rows={poses.Count} lensBurst={bursts} centers={centers} extents={extents} primary={primary} river={reflected} serial={managed} prepareBurst={prepared} wide={RidgeArithmetic.WideExpressions}";
            Debug.Log(info);
            Check(centers+extents+primary+reflected==0 && (!managed || prepared==0) &&
                (!requireBurst || prepared==poses.Count && bursts==2*poses.Count),info);
        }

        private static void FreshSweeps(Camera a,Camera b)
        {
            // Independently project all eight corners. Reusing a rigid pose
            // must never suppress other row changes or either lens reader.
            var local=new RidgeCompany.Chassis(false,false,"WorkerCU").Sweep;
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var point=Vector3.forward;
            var turn=Quaternion.Euler(0,37,0);
            Vector4 deck=default;
            int direct=0,reflected=0;
            ulong sequence=0;
            using var company=new RidgeCompany((draw,mesh,count)=>{
                if (draw.camera==a) direct+=count;
                if (draw.camera==b) reflected+=count;
            });
            RidgePresentationFrame frame=default;
            void Show(int reused,int first=1,long sighting=1,int viewer=0,bool scaled=false)
            {
                Contact Worker(int id,long stamp) => new Contact {
                    Id=id,Kind=Hull.Worker,Health=1,Maximum=1,Sighting=stamp,WorldScale=scaled };
                var view=DuelView.EditorAudience(roster,viewer,new[]{Worker(first,sighting),Worker(3-first,1)});
                direct=reflected=0;
                frame=new RidgePresentationFrame(view,++sequence,1,sequence,1);
                company.Begin(a,b,frame);
                for (int i=0;i<2;++i)
                {
                    var actor=new RidgeActorKey(view,view.Units[i]);
                    company.Add(actor,i==0 ? point : Vector3.forward+Vector3.right*32,
                        i==0 ? turn : Quaternion.identity,0,0,i==0 ? deck : default,false,worldScale:scaled);
                }
                Reject<InvalidOperationException>(()=>company.WorldSweep(0));
                company.Draw();
                Check(company.ReusedPoses==reused && direct==1 && reflected==1,
                    $"Fresh sweep {sequence} reused {company.ReusedPoses}/{reused}, cameras {direct}/{reflected}.");
                var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Worker,scaled);
                var pose=Matrix4x4.TRS(point,turn,fit.Body);
                var expected=new Bounds(pose.MultiplyPoint3x4(local.center),Vector3.zero);
                for (int i=0;i<8;++i)
                {
                    var signs=new Vector3((i&1)==0 ? -1 : 1,(i&2)==0 ? -1 : 1,(i&4)==0 ? -1 : 1);
                    expected.Encapsulate(pose.MultiplyPoint3x4(local.center+Vector3.Scale(local.extents,signs)));
                }
                var actual=company.WorldSweep(0);
                Check(expected.min==actual.min && expected.max==actual.max,"World sweep missed an animated corner.");
            }
            Show(0);
            deck=Vector4.one;
            Show(2);
            Check(company.Diagnostics.DirtyRows==1,"Rigid pose reuse dropped socket motion.");
            point.x=1e-6f; // Equal under Unity's approximate vector comparison.
            Show(1);
            turn=Quaternion.identity;
            Show(1);
            Show(0,2);
            Show(1,2,2);
            Show(0,2,2,1);
            Show(2,2,2,1);
            Show(RidgeWalkerFit.For(Side.Custodians,Hull.Worker,true).Body.Equals(
                RidgeWalkerFit.For(Side.Custodians,Hull.Worker,false).Body) ? 2 : 0,2,2,1,true);
            Reject<InvalidOperationException>(()=>company.Begin(a,b,frame));
            company.Clear();
            Reject<InvalidOperationException>(()=>company.WorldSweep(0));
            Show(0,2,2,1,true);

            // A missing or undersized producer cannot publish local bounds.
            using var jobs=new Jobs(2);
            var body=new RidgeCompany.Chassis(false,false,"WorkerCU");
            var row=Walker(body,1);
            jobs.Begin(Sample(1),a,b);
            Reject<InvalidOperationException>(()=>jobs.AddPose(0,true,1,row,row));
            jobs.AddPose(0,false,1,row,default);
            jobs.AddPose(1,false,1,Walker(body,2),default);
            using var shortInput=new Unity.Collections.NativeArray<RidgeCompany.Walker>(1,Unity.Collections.Allocator.TempJob);
            Reject<InvalidOperationException>(()=>jobs.Schedule(shortInput));
            Check(jobs.Count==0 && !jobs.NativeWork.Pending,"An undersized producer left live readers.");
        }

        private static void ScheduleFailure(Camera a,Camera b)
        {
            int failures = 0;
            void FailMirror()
            {
                failures++;
                throw new ApplicationException("Deliberate mirror schedule failure.");
            }
            // Exercise the scheduling owner independently of company cleanup.
            using var jobs = new Jobs(1);
            var row = Walker(new RidgeCompany.Chassis(false,false,"WorkerCU"),1);
            void Prepare(RidgePresentationFrame sample)
            {
                jobs.Begin(sample,a,b);
                jobs.Add(0,new Bounds(Vector3.zero,Vector3.one),1,row,default);
            }
            Prepare(Sample(1));
            jobs.BeforeMirrorSchedule = FailMirror;
            Reject<ApplicationException>(()=>jobs.Schedule());
            Check(failures == 1 && jobs.Count == 0 && !jobs.NativeWork.Pending,"Failed mirror left a primary reader or partial sample.");
            Reject<InvalidOperationException>(jobs.Complete);
            jobs.BeforeMirrorSchedule = null;
            var recovered = Sample(2);
            Prepare(recovered);
            jobs.Schedule();
            jobs.Complete();
            Check(jobs.Read(recovered,0,row.Actor,false).Pass != Pass.Hidden &&
                jobs.Read(recovered,0,row.Actor,true).Pass == Pass.Hidden,"Cannot reuse the drained projection.");

            // A new Begin would itself clear an abandoned company, so prove
            // retirement and rejected reuse before requesting another frame.
            int direct = 0, reflected = 0;
            using var company = new RidgeCompany((draw,mesh,count) =>
            {
                if (draw.camera == a) direct += count;
                else if (draw.camera == b) reflected += count;
            });
            void Add(int id,Camera lens) => company.Add(new RidgeActorKey(id,0,Side.Custodians,Hull.Worker,1),
                new Vector3(lens.transform.position.x,0,1),Quaternion.identity,0,0,default,false);
            company.Begin(a,b,Sample(1));
            Add(1,a);
            company.BeforeMirrorSchedule = FailMirror;
            Reject<ApplicationException>(company.Draw);
            Check(failures == 2 && direct == 0 && reflected == 0 && company.Diagnostics.Rows == 0,
                "A failed schedule published or retained company rows.");
            Reject<InvalidOperationException>(() => Add(2,b));
            Reject<InvalidOperationException>(company.Draw);
            company.BeforeMirrorSchedule = null;
            company.Begin(a,b,recovered);
            Add(1,a);
            Add(2,b);
            company.Draw();
            Check(direct == 1 && reflected == 1 && company.Diagnostics.DirtyRows == 2,
                "Recovery inherited a failed reader or lost a lens.");
        }

        private static void RetainedRoster(Camera a,Camera b)
        {
            var watch=new RidgeWatch(Side.Custodians,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var view=watch.Observe(RidgeWatch.All);
            var worker=view.Units.Find(c=>c.Kind==Hull.Worker && c.Health>0) ??
                throw new InvalidOperationException("Missing worker in public roster.");
            var key=new RidgeActorKey(view,worker);
            int direct=0,mirror=0;
            using var company=new RidgeCompany((draw,mesh,n)=>{
                if(draw.camera==a) direct+=n;
                if(draw.camera==b) mirror+=n;
            });
            ulong sequence=0;
            void Begin(DuelView report,float time=0,float delta=0)
            {
                direct=mirror=0;
                company.Begin(a,b,new RidgePresentationFrame(report,++sequence,1,time,delta));
            }
            void Add() => company.Add(key,Vector3.forward,Quaternion.identity,0,0,default,false);
            Begin(view);
            Check(view.IsPublished && !company.TryRetain(1),"A cold sample reused a pose.");
            Add();
            company.Draw();
            Check(direct==1 && mirror==0,"Incorrect initial visibility.");
            var left=a.transform.position;
            var right=b.transform.position;
            try
            {
                a.transform.position=right;
                b.transform.position=left;
                Begin(view);
                Check(!company.TryRetain(2) && company.TryRetain(1),"Held pose lost its exact extent.");
                company.Draw();
                Check(direct==0 && mirror==1 && company.Diagnostics.DirtyRows==0,
                    "Retained pose reused old visibility or dirtied a transform.");
                Begin(view,1,1);
                Check(!company.TryRetain(1),"Animation advanced on an old transform.");
                Add();
                company.Draw();
                Begin(view.WithEvents(view.Events),1);
                Check(!company.TryRetain(1),"A same-tick replacement retained another report.");
                Add();
                company.Draw();
                var mutable=new DuelView { Units=new[] {worker} }.PairedView();
                Begin(mutable);
                Add();
                company.Draw();
                Begin(mutable);
                Check(!company.TryRetain(1),"Mutable fixture retained an unsealed pose.");
            }
            finally { a.transform.position=left; b.transform.position=right; }
        }

        private static void CompletedCameras(Camera a,Camera b)
        {
            var readers = new RidgeCompany.CameraReaders();
            var data = new RidgeCompany.MetalDiagnostics();
            string first = a.GetEntityId().ToString(), second = b.GetEntityId().ToString();
            readers.Issue(1,a,b);
            readers.Rendered(0,b,ref data);
            Check(data.MainRendered == 0 && data.MirrorRendered == 0 &&
                data.MainCamera == null && data.MirrorCamera == null,"Unfinished cameras were counted.");
            readers.Rendered(1,b,ref data);
            readers.Rendered(1,b,ref data);
            readers.Rendered(1,a,ref data);
            readers.Issue(2,a,null);
            readers.Rendered(2,b,ref data);
            readers.Rendered(2,a,ref data);
            Check(first != second && data.MainCamera == first && data.MirrorCamera == second &&
                data.MainRendered == 2 && data.MirrorRendered == 1,"Inactive mirror lost or duplicated its reader.");
            readers.Issue(3,b,a);
            readers.Rendered(3,b,ref data);
            Check(data.MainCamera == second && data.MirrorCamera == second && data.MirrorRendered == 1,
                "Issuing a replacement lens rewrote a completed camera identity.");
            readers.Rendered(3,a,ref data);
            Check(data.MirrorCamera == first && data.MainRendered == 3 && data.MirrorRendered == 2,
                "Replacement mirror failed to publish its completed identity.");
        }

        // Drive the real submission path to the last slot without filling
        // a draw. Only the final, rotated body is inside either lens.
        private static void LastSlot(Camera a,Camera b)
        {
            int capacity = new RidgeCompany.Continuity().Current.Length;
            int calls = 0;
            using var company = new RidgeCompany((draw,mesh,count) =>
            {
                Check(draw.camera == b && count == 1 && draw.matProps!.GetFloatArray("_UnitSerial")[0] == capacity-1,
                    "Last slot changed camera, count or identity.");
                calls++;
            });
            company.Begin(a,b,Sample(1));
            void Add(int i,float x) => company.Add(new RidgeActorKey(i,0,Side.Custodians,Hull.Worker,1),
                new Vector3(x,0,1),Quaternion.Euler(0,45,0),0,0,Vector4.zero,false);
            for (int i = 1; i < capacity; ++i) Add(i,100);
            Add(capacity,b.transform.position.x);
            Reject<InvalidOperationException>(() => Add(capacity+1,0));
            company.Draw();
            Check(calls == 1 && company.Culled == capacity && company.MirrorOnly == 1 && company.ShadowOnly == 0,
                "Hidden prefix, winding or reflection classification changed.");
        }

        private static void River(bool requireBurst)
        {
            using var source = new Lens(1024);
            var camera = source.Camera;
            camera.orthographic = false;
            camera.fieldOfView = 48;
            camera.transform.position = new Vector3(0,ValleyFall.Water+8,-15);
            camera.transform.LookAt(new Vector3(0,ValleyFall.Water,5));
            using var mirror = new RiverMirror(camera,"ProjectionCheck",wideRiver:true);
            mirror.Prepare();
            var reflected = mirror.Lens;
            Check(mirror.WaterInView && reflected.enabled && reflected.targetTexture != null,"River camera not prepared.");
            Check(reflected.transform.position.y < ValleyFall.Water &&
                  camera.worldToCameraMatrix.determinant * reflected.worldToCameraMatrix.determinant > 0 &&
                  reflected.projectionMatrix.m21 != 0,"Expected an oblique river camera with normal winding.");
            var boxes = new List<Bounds>();
            // Span both banks, the clip plane and the lateral caster margins.
            for (int x = -32; x <= 32; ++x)
                foreach (int y in new[] { -3,1,6 })
                    foreach (int z in new[] { -4,5,32 })
                        boxes.Add(new Bounds(new Vector3(x,ValleyFall.Water+y,z),Vector3.one));
            Pair(camera,reflected,boxes,requireBurst);
        }

        // A raised repair leaf hides part of the sky from BOTH banks.
        // Compare the actual Metal function with a cosine-weighted area
        // integral. Only the upward hemisphere contributes to a floor.
        private static void CheckPanelLight(DeckShelter cover)
        {
            const string path="Assets/Editor/DeckLightTest.compute";
            var shader=UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            if (shader == null || !shader.HasKernel("Probe"))
                throw new InvalidOperationException("Missing deck light probe.");
            int kernel=shader.FindKernel("Probe");
            using var sample=new ComputeBuffer(1,2*sizeof(float));
            var result=new Vector2[1];
            void Probe(Vector3 position,Vector3 centre,Vector3 u,Vector3 v,bool dry,Vector3? receiver=null,bool stub=false)
            {
                cover.Begin();
                // Make the last legal row the only one near this receiver.
                for(int j=stub ? 2 : 1;j<DeckShelter.Capacity;j++)
                    cover.Add(Vector3.forward*(4*ValleyCollapse.HalfSteel+j),Vector3.right,1);
                Vector3 stubCentre=new Vector3(-6,0,0);
                Vector3 stubAxis=Vector3.right*4;
                if(stub) cover.Add(stubCentre,stubAxis,v.magnitude);
                cover.Add(centre,u,v.magnitude);
                cover.Publish();
                shader.SetTexture(kernel,DeckShelter.RowsId,Shader.GetGlobalTexture(DeckShelter.RowsId));
                shader.SetVector(DeckShelter.BoundsId,Shader.GetGlobalVector(DeckShelter.BoundsId));
                shader.SetVector("_Receiver",position);
                var facing=receiver ?? Vector3.up;
                shader.SetVector("_Direction",facing);
                shader.SetBuffer(kernel,"_Sample",sample);
                shader.Dispatch(kernel,1,1,1);
                sample.GetData(result);
                const int grid=128;
                double loss=0;
                // The oracle intersects each ray with the fixed bed.
                // A leaf point behind it cannot remove the same light twice.
                void Integrate(Vector3 origin,Vector3 half,bool testBed)
                {
                    var normal=Vector3.Cross(v,half);
                    for(int a=0;a<grid;a++)
                    for(int b=0;b<grid;b++)
                    {
                        var r=origin-position+half*((2*a+1f)/grid-1)+v*((2*b+1f)/grid-1);
                        if(testBed && r.y>0)
                        {
                            var hit=position-r*(position.y/r.y);
                            if(Math.Abs(hit.x-stubCentre.x)<=stubAxis.x && Math.Abs(hit.z)<=v.magnitude)
                                continue;
                        }
                        double r2=r.sqrMagnitude;
                        loss+=Math.Max(0,Vector3.Dot(facing,r))*Math.Abs(Vector3.Dot(r,normal))/(r2*r2);
                    }
                }
                if(stub) Integrate(stubCentre,stubAxis,false);
                Integrate(centre,u,stub);
                double expected=1-loss*4/(Math.PI*grid*grid);
                // Includes Metal's real precision and finite quadrature error.
                Check(Math.Abs(result[0].x-expected)<.005 && result[0].y==(dry ? 0 : 1),
                      $"Deck shelter at {position} gave {result[0]:F5}, expected sky {expected:F5}, dry {dry}.");
            }
            float half=ValleyWorks.PanelWidth*.5f;
            var yaw=Quaternion.Euler(0,36,0);
            var along=yaw*(Vector3.right*ValleyCollapse.HalfSteel);
            var across=yaw*(Vector3.forward*half);
            Probe(Vector3.down*2,Vector3.zero,along,across,true);
            Probe(Vector3.down*2+across*1.25f,Vector3.zero,along,across,false);
            Probe(Vector3.up,Vector3.zero,along,across,false);
            var x=Vector3.right*ValleyCollapse.HalfSteel;
            var z=Vector3.forward*half;
            foreach(float offset in new[]{-.002f,.002f,ValleyCollapse.HalfSteel})
                Probe(Vector3.down*4-x+Vector3.right*offset,Vector3.zero,x,z,true,Vector3.right);
            foreach(var facing in new[]{new Vector3(1,-.6f,.4f),new Vector3(-1,.6f,-.4f),
                                        new Vector3(.4f,-.6f,1),new Vector3(-.4f,.6f,-1)})
                Probe(Vector3.down*4,Vector3.zero,x,z,true,facing.normalized);
            var raised=Quaternion.AngleAxis(77,Vector3.forward)*Vector3.right*2;
            foreach(var p in new[]{new Vector3(-6,-4,0),new Vector3(-4,-2.5f,0),new Vector3(-6,-4,6)})
                Probe(p,Vector3.left*2+raised,raised,z,p.z==0,stub:true);
            foreach(float bank in new[]{-1f,1f})
            {
                Vector3 hinge=Vector3.right*(bank*2);
                var axis=Quaternion.AngleAxis(-bank*69,Vector3.forward)*(Vector3.right*2);
                Vector3 centre=hinge-axis*bank;
                Probe(hinge+Vector3.right*bank,centre,axis,Vector3.forward*half,false);
                Probe(centre+Vector3.down*2,centre,axis,Vector3.forward*half,true);
            }
        }

        // Every seat can report every panel separately. Check the actual
        // point-loaded bytes at both ends and after losing the last grant.
        private static void ReportedShelter()
        {
            var saved=Shader.GetGlobalTexture(DeckShelter.RowsId);
            var bounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
            var cover=new DeckShelter();
            var root=new GameObject("Reported shelter test");
            try
            {
                cover.Begin();
                int limit=RidgeMap.MaxPassages*ValleyCollapse.Sections;
                for(int i=0;i<limit;i++) cover.Add(new Vector3(1,2,i),Vector3.right,4);
                bool rejected=false;
                try { cover.Add(Vector3.zero,Vector3.right,1); }
                catch(InvalidOperationException) { rejected=true; }
                Check(rejected && cover.Count==limit,"Deck overflow overwrote a visible passage.");
                cover.Publish();
                var field=(Texture2D)Shader.GetGlobalTexture(DeckShelter.RowsId);
                Vector4 Load(int column,int row) => field.GetPixel(column,row);
                Check(field.width==2 && field.height==limit &&
                    Load(0,limit-1).Equals(new Vector4(1,2,limit-1,4)) &&
                    Load(1,limit-1).Equals(new Vector4(1,0,0,1)) &&
                    Shader.GetGlobalVector(DeckShelter.BoundsId).x==limit,
                    "Last reported panel was not uploaded.");
                var parts=new Transform[ValleyCollapse.Sections];
                var yaw=Quaternion.Euler(0,33,0);
                var pivot=new Vector3(3,2,-8);
                for(int i=0;i<parts.Length;i++)
                {
                    var part=parts[i]=new GameObject("Visible bed").transform;
                    part.SetParent(root.transform,false);
                    part.SetPositionAndRotation(pivot+yaw*(ValleyCollapse.Center(i)*2),yaw);
                    part.localScale=new Vector3(2,1,.5f);
                }
                void Bind()
                {
                    cover.Begin();
                    cover.Gather(parts);
                    cover.Publish();
                }
                Bind();
                Check(cover.Count==1 && (Vector3)Load(0,0)==pivot &&
                    (Vector3)Load(1,0)==yaw*(Vector3.right*(2*ValleyCollapse.HalfSteel)) &&
                    Load(0,0).w==ValleyWorks.PanelWidth*.25f && Load(1,limit-1)==Vector4.zero,
                    "Installed diagonal did not merge, or retained the previous viewer.");
                var generation=field.updateCount;
                Bind();
                Check(field.updateCount==generation,"Held panels repeated a texture upload.");
                var partway=parts[parts.Length/2];
                partway.gameObject.SetActive(false);
                Bind();
                Check(cover.Count==2 && Load(0,0).x<pivot.x && Load(0,1).x>pivot.x,
                    "A missing leaf still occludes the breach.");
                partway.gameObject.SetActive(true);
                partway.rotation=yaw*Quaternion.AngleAxis(77,Vector3.forward);
                Bind();
                Check(cover.Count==3 && Load(1,1).y>0 &&
                    Shader.GetGlobalVector(DeckShelter.BoundsId).y>pivot.y,
                    "Moving hinge flattened or lost the raised edge.");
                foreach(var t in parts)t.gameObject.SetActive(false);
                Bind();
                Check(cover.Count==0 && Load(0,0)==Vector4.zero && Load(1,2)==Vector4.zero &&
                    Shader.GetGlobalTexture(DeckShelter.RowsId)==null &&
                    Shader.GetGlobalVector(DeckShelter.BoundsId)==Vector4.zero,
                    "Closed deck retained seat lighting.");
                CheckPanelLight(cover);
                cover.Dispose();
                Check(Shader.GetGlobalTexture(DeckShelter.RowsId)==null &&
                    Shader.GetGlobalVector(DeckShelter.BoundsId)==Vector4.zero,
                    "Released panel buffer remains bound.");
            }
            finally
            {
                cover.Dispose();
                Shader.SetGlobalVector(DeckShelter.BoundsId,bounds);
                Shader.SetGlobalTexture(DeckShelter.RowsId,saved);
                Object.DestroyImmediate(root);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen river target")]
#endif
        public static void Verify()
        {
            VerifyManaged();
            ArcadeSkyBake.Verify();
            ReportedShelter();
            River(false);
        }

        public static void VerifyBurst()
        {
            CompareSweeps(false,true);
            River(true);
        }
    }
}
