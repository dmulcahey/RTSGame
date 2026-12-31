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

        // Synthetic command-layout controls. The marker pass runs before
        // the actual cards, so check a card's hit, snapped ink and adjacent
        // field separately. This uses the production local contact search.
        private static void FieldCardBounds()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var grid=new DuelDesk.MarkerLayout();
            var labels=new List<(Rect Box,int Id)>();
            Rect tall=DuelDesk.SiteGridCard(true),shorter=DuelDesk.SiteGridCard(false);
            Rect row=DuelDesk.OperationsCard(1),rows=DuelDesk.OperationsCard(2);
            Check(row==DuelDesk.OperationsCard(0) && row.yMax<rows.yMax && tall.yMax>shorter.yMax &&
                DuelDesk.OrdersCard.xMax<DuelDesk.IntentCard.x && DuelDesk.ServicesCard.xMax<tall.x &&
                DuelDesk.CampusSiteCard.yMax<DuelDesk.AimCard(false,true,false,true).y &&
                DuelDesk.OperationSiteCard.yMax<DuelDesk.AimCard(false,false,true,true).y,
                "a dynamic card retained stale rows or obscured adjacent commands");
            foreach(var (w,h) in new[]{(1280,720),(1440,810),(1920,1080),(3440,1440)})
            {
                void Paint(Rect card)
                {
                    hud.BeginLayout(w,h,default);
                    grid.Begin(new Rect(0,0,hud.W,hud.H),hud.PixelScale);
                    grid.Control(hud,card);
                    grid.EndControls();
                    hud.Card(card);
                }
                foreach(var card in new[]{DuelDesk.OrdersCard,DuelDesk.IntentCard,DuelDesk.RosterCard,DuelDesk.TacticsCard,
                    DuelDesk.CampusCard,DuelDesk.CampusSiteCard,DuelDesk.ServicesCard,tall,shorter,row,rows,
                    DuelDesk.OperationSiteCard,DuelDesk.AimCard(false,false,false,false),DuelDesk.AimCard(false,true,false,true),
                    DuelDesk.CoordinateCard(w/FieldHud.LayoutScale(w,h),h/FieldHud.LayoutScale(w,h))})
                {
                    Paint(card);
                    var ink=hud.Actual(card);
                    var inside=DuelDesk.MarchMark(card.center,true);
                    var outside=DuelDesk.MarchMark(card.center+Vector2.right*(card.width*.5f+20),false);
                    Check(hud.Hit(card.center*hud.PixelScale,false) && !grid.OnField(inside) && !grid.Fits(inside) &&
                        !grid.OnField(new Rect((ink.xMax-.25f)/hud.PixelScale,card.center.y,.1f,1)) &&
                        !hud.Hit(outside.center*hud.PixelScale,false) && grid.Fits(outside),
                        $"command hit, paint and field exclusion disagreed at {w} on {card}");
                }
                var released=new Vector2(tall.center.x,(tall.yMax+shorter.yMax)/2);
                Paint(tall);
                Check(!grid.OnField(DuelDesk.MarchMark(released,false)),"working priority commands exposed a target");
                Paint(shorter);
                Check(grid.Fits(DuelDesk.MarchMark(released,false)),"a shorter priority card hid a playable target");

                var p=new Vector2(shorter.xMax+5,shorter.center.y);
                Check(grid.OnField(grid.Bounds(hud,DuelDesk.MarchMark(p,true))) &&
                    !grid.OnField(grid.Bounds(hud,DuelDesk.MarchMark(p,false))),
                    "a clear destination centre allowed a refused order mark across a control");
                labels.Clear();
                Check(RidgeSelection.CoverMarker(shorter.center,hud,grid,labels,out _)==null,
                    "a covered contact escaped through the edge of a command card");
                Rect? first=RidgeSelection.CoverMarker(p,hud,grid,labels,out var stem);
                Check(first is Rect tag && tag.center.x>p.x && !hud.Actual(tag).Overlaps(hud.Actual(shorter)) &&
                    stem.width>0 && !stem.Overlaps(shorter),"a visible edge contact lost its next valid identity marker");
                DuelDesk.BindMarker(hud,labels,first!.Value,7);
                Check(RidgeSelection.CoverMarker(p,hud,grid,labels,out _) is Rect second &&
                    !hud.Actual(second).Overlaps(hud.Actual(first.Value)) && labels[0].Id==7,
                    "coincident contacts reused a painted target or changed identity");

                // An HQ's enclosing box includes empty space beneath a gun.
                // Use its front plate, yielding to occupied cells and controls.
                var a=new Vector2(240,462);
                var b=new Vector2(592,462);
                var broad=Rect.MinMaxRect(216,140,624,469);
                Paint(shorter);
                grid.Body(broad,7);
                Check(grid.Apron(7,a,b,56,25) is Rect plate && plate.center.x==(a.x+b.x)/2 &&
                    plate.y>a.y && plate.y-a.y<6,"HQ marker lost its projected plate");
                Check(grid.Apron(7,a,b,56,25) is Rect corner && corner.center.x==a.x,
                    "an apron marker covered a neighbouring target");
                Paint(new Rect(a.x-30,a.y-2,b.x-a.x+60,40));
                grid.Body(broad,7);
                Check(!grid.Apron(7,a,b,56,25).HasValue,"an apron marker claimed a command card");

                // The first free box now fits across a narrow obstruction,
                // but its connector would paint over that control.
                labels.Clear();
                var strip=new Rect(p.x-6,p.y-32,2,64);
                Paint(strip);
                Check(RidgeSelection.CoverMarker(p,hud,grid,labels,out var line) is Rect clear &&
                    clear.center.x>p.x && !line.Overlaps(strip),"a contact stem crossed a reserved control");
            }
        }

        // A translucent command surface cannot hide an uncut paid dock
        // outline. Exercise the real field reflow and snapped HUD controls
        // without a camera or profile writes. Revisit if Line changes caps.
        private static void FootprintStrokes()
        {
            var owner=new GameObject("Projected site strokes");
            owner.SetActive(false);
            try
            {
                var desk=owner.AddComponent<DuelDesk>();
                const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|
                    System.Reflection.BindingFlags.NonPublic;
                T Get<T>(string name)=>(T)typeof(DuelDesk).GetField(name,flags)!.GetValue(desk)!;
                var hud=Get<FieldHud>("ui");
                var display=Get<RidgeHudSettings>("hudSettings");
                var grid=Get<DuelDesk.MarkerLayout>("ridgePins");
                hud.LayoutOnly=true;
                hud.Display=display;
                foreach(int percent in new[]{100,85,90})
                {
                    if(display.ScalePercent!=percent)
                    {
                        // First setting after the card and profile choices.
                        hud.BeginLayout(1440,900,default);
                        display.Draw(hud,new RidgeBindings(),false,()=>{},()=>{});
                        var hits=new List<FieldHud.HitKey>();
                        hud.SaveHits(hits);
                        Check(hud.Hit(hits[1+Enum.GetValues(typeof(HudProfile)).Length].Pixels.center,true) &&
                            display.ScalePercent==percent,"HUD scale choice for projected site");
                    }
                    foreach(var (w,h) in new[]{(1440,900),(1920,1080)})
                    {
                        hud.BeginLayout(w,h,default);
                        var field=(Rect)typeof(DuelDesk).GetProperty("MarkerArea",flags)!.GetValue(desk)!;
                        var card=DuelDesk.CoordinateCard(hud.W,hud.H);
                        var strip=new Rect(card.x-80,card.y,20,card.height);
                        var a=new Vector2(field.x+40,card.center.y);
                        var b=new Vector2(field.xMax-40,a.y);
                        string at=$" at {w}×{h}, {percent}%";
                        grid.Begin(field,hud.PixelScale);
                        grid.Control(hud,card);
                        grid.Control(hud,new Rect(card.x+12,card.y,20,card.height));
                        grid.Control(hud,strip);
                        grid.EndControls();
                        grid.Body(new Rect(a.x-2,a.y-2,100,20),7);
                        var spans=grid.ClipStroke(a,b,4).ToArray();
                        Check(spans.Length==3 && spans[0].From==a && spans[2].To==b &&
                            spans[0].To.x<strip.x-2 && spans[1].From.x>strip.xMax+2 &&
                            spans[1].To.x<card.x-2 && spans[1].To.x-spans[1].From.x>30 &&
                            spans[2].From.x>card.xMax+2,"control crossing or lost open gap"+at);
                        var reverse=grid.ClipStroke(b,a,4);
                        Check(reverse.Count==spans.Length,"reverse clipping count"+at);
                        for(int i=0;i<spans.Length;i++)
                            Check(reverse[i].From==spans[spans.Length-1-i].To &&
                                reverse[i].To==spans[spans.Length-1-i].From,"reverse clipping extent"+at);
                        Check(grid.ClipStroke(card.center,b,4).Count==1 && grid.ClipStroke(b,card.center,4).Count==1 &&
                            grid.ClipStroke(card.center,card.center+Vector2.right,4).Count==0 &&
                            grid.ClipStroke(a,a,4).Count==0,"covered or degenerate endpoint"+at);
                        var edge=new Vector2(card.center.x,card.y-1);
                        Check(grid.ClipStroke(edge,edge+Vector2.right*10,4).Count==0,
                            "stroke centre cleared a card but its ink crossed text"+at);
                        edge.y-=5;
                        Check(grid.ClipStroke(edge,edge+Vector2.right*10,2).Count==1 &&
                            grid.ClipStroke(edge,edge+Vector2.right*10,12).Count==0 &&
                            grid.ClipStroke(a,b,0).Count==0 && grid.ClipStroke(a,Vector2.positiveInfinity,4).Count==0,
                            "stroke width or invalid projection was ignored"+at);

                        grid.Begin(field,hud.PixelScale);
                        grid.EndControls();
                        Check(grid.ClipStroke(a,b,4).Count==1,"closed card retained an exclusion"+at);
                        // The inspection view projects a dock corner below the
                        // field. Retain the diagonal right up to the HUD.
                        var corner=new Vector2(1133,578);
                        var outside=new Vector2(868,904);
                        var dock=grid.ClipStroke(corner,outside,4);
                        Check(dock.Count==1 && dock[0].From==corner && dock[0].To.y<field.yMax-2 &&
                            dock[0].To.y>field.yMax-10 &&
                            Vector2.Distance(dock[0].To,Vector2.Lerp(corner,outside,
                                (dock[0].To.y-corner.y)/(outside.y-corner.y)))<.001f,
                            "dock covered the order receipt or moved off the surveyed edge"+at);
                        var cross=grid.ClipStroke(new Vector2(a.x,-1000000),new Vector2(a.x,1000000),4);
                        Check(cross.Count==1 && cross[0].From.y>field.y+2 && cross[0].From.y<field.y+10 &&
                            cross[0].To.y<field.yMax-2 && cross[0].To.y>field.yMax-10,
                            "both offscreen endpoints hid or extended a visible edge"+at);
                    }
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        // An oblique dock's long open slip used to place its HP bar over
        // empty fog. Stage the two separate projections from that command
        // view. Check the live label reservation without consulting a camera
        // cache or making the meter into another selectable entity.
        private static void SiteCondition()
        {
            var hud=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            var grid=new DuelDesk.MarkerLayout();
            var dock=new Contact { Id=21,Kind=Hull.Dock,Health=590,Maximum=600 };
            Check(!RidgeStats.Mobile(dock.Kind) && DuelDesk.Damaged(dock) &&
                !DuelDesk.Damaged(new Contact { Health=600,Maximum=600 }) &&
                !DuelDesk.Damaged(new Contact()),"unavailable or repaired site acquired a damage cue");
            hud.BeginLayout(1920,1080,default);
            float s=hud.PixelScale;
            var field=Rect.MinMaxRect(5,74,hud.W-5,hud.H-160);
            // The projected half-length was 140 HUD units before the
            // four-unit ring allowance, far above the shed roof.
            var old=DuelDesk.PlaceHealth(hud,s,new List<Rect>(),hud.Actual(field),
                new Vector2(593.15f,461.60f)/s,144,true);
            var observed=new Rect(600,472,84,30);
            Check(old.HasValue && hud.Actual(old.Value).yMax<observed.y-180,
                "the old point and radius did not reproduce the detached meter");
            var anchor=new Vector2(observed.center.x,observed.yMax)/s+Vector2.up*4;
            grid.Begin(field,s);
            grid.EndControls();
            grid.Body(new Rect(340,323,325,170),dock.Id);
            var tag=grid.Place(anchor,4,70,25,attached:dock.Id)!.Value;
            var frame=grid.SiteMeter(tag,anchor,dock.Id);
            var ink=hud.Actual(frame);
            var fill=hud.Actual(DuelDesk.MeterFill(frame,dock.Health/(float)dock.Maximum));
            Check(hud.Actual(tag)==observed && ink.center.x==observed.center.x && ink.yMax==observed.y &&
                ink.width==60 && ink.height>=6 && fill.x>ink.x && fill.xMax<ink.xMax &&
                grid.SiteMeter(tag,anchor,dock.Id)==default,"dock bar moved its tag, overfilled or duplicated");

            // A building edge can be on either side of the caption. Leave
            // the direction tick free. Keep the original body and hit box
            // authoritative even when a control forces the thinner inset.
            foreach(var (w,h) in new[]{(960,540),(1440,900),(1920,1080),(3440,1440)})
            foreach(bool below in new[]{false,true})
            foreach(bool blocked in new[]{false,true})
            {
                hud.BeginLayout(w,h,default);
                var label=new Rect(440,244,70,25);
                var pin=new Vector2(label.center.x,below ? label.y-4 : label.yMax+4);
                var other=new Rect(label.x,below ? label.yMax+1 : label.y-7,70,6);
                grid.Begin(new Rect(0,0,hud.W,hud.H),hud.PixelScale);
                if(blocked) grid.Control(hud,other);
                grid.EndControls();
                Check(grid.SiteMeter(label,pin,0)==default,"absent label left a stray meter");
                grid.Add(label);
                var pixels=hud.Actual(grid.SiteMeter(label,pin,0));
                var box=hud.Actual(label);
                Check(pixels.width>0 && pixels.height>0 && pixels.x>box.x && pixels.xMax<box.xMax &&
                    (!blocked || !pixels.Overlaps(hud.Actual(other))) && (blocked ? box.Contains(pixels.center) :
                        below ? pixels.y==box.yMax : pixels.yMax==box.y),
                    $"site meter crossed a target or left its label at {w}/{below}/{blocked}");
            }
        }

        // Compare the final painter at every dot pixel with a direct report
        // scan. Unscaled, fractional and large layouts cross mask word edges.
        // Synthetic marker controls. Keep relation colours separate from the
        // owner's shape, and reserve the whole painted meter in report order.
        private static void FieldMarkers()
        {
            FieldCardBounds();
            FootprintStrokes();
            SiteCondition();
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,neutral:1<<3),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human),
                new RidgeParticipant(3,2,Side.FarShore,RidgeController.Human,neutral:1<<0));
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

        // Staged grant cuts exercise the exact command groups without a scene.
        // IDs are independent of the classifier. A matching count alone could
        // silently substitute a visible rival for a delegated worker.
        private static void MobileRecipients()
        {
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:2,control:2),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human));
            Contact Actor(int id,int seat,Hull kind,int health=30) =>
                new Contact { Id=id, Seat=seat, Kind=kind, Health=health, Sighting=1 };
            DuelView Report(params Contact[] rows) =>
                new DuelView { Map=Arena.Ridge, Tick=1, Units=rows }.WithRoster(roster);
            var selected=new HashSet<int>();
            void Verify(DuelView view,int[] all,int[] workers,int[] army,int[] scouts)
            {
                var panel=new RidgeSeatOverview(view);
                void Expect(RidgeSeatOverview.MobileGroup group,int shown,int[] expected)
                {
                    RidgeSeatOverview.SelectMobile(view,group,selected);
                    Check(shown==expected.Length && selected.SetEquals(expected),
                        $"{group} showed {shown} and selected [{string.Join(",",selected)}], expected [{string.Join(",",expected)}]");
                }
                Expect(RidgeSeatOverview.MobileGroup.All,panel.SelectableMobile,all);
                Expect(RidgeSeatOverview.MobileGroup.Army,panel.SelectableArmy,army);
                Expect(RidgeSeatOverview.MobileGroup.Scouts,panel.SelectableScouts,scouts);
                Expect(RidgeSeatOverview.MobileGroup.Workers,panel.SelectableWorkers,workers);
            }
            var mine=Actor(3,0,Hull.Worker);
            var ally=Actor(4,1,Hull.Worker);
            var report=Report(ally,mine,Actor(5,0,Hull.Scout),Actor(6,1,Hull.Scout),
                Actor(7,0,Hull.Patrol),Actor(8,1,Hull.Patrol),Actor(9,2,Hull.Worker),
                Actor(10,1,Hull.Base),Actor(11,1,Hull.Worker,0),Actor(12,1,Hull.Ferry));
            Verify(report,new[]{3,4,5,6,7,8,12},new[]{3,4},new[]{7,8},new[]{5,6});
            var owner=new RidgeSeatOverview(report);
            Check(owner.Roster.Mobile==3 && owner.Workers==1 && owner.Scouts==1 && owner.Army==1 &&
                owner.Idle==1 && owner.AvailableWorkers==1 && owner.PreferredWorker==mine.Id,
                "delegation changed owner recruitment or opening guidance");
            var groups=new Dictionary<int,HashSet<int>> { [1]=new HashSet<int>(selected) };
            var revoked=report.WithEvents(Array.Empty<BattleEvent>());
            revoked.ControlMask=1;
            Check(!RidgeSelection.Reconcile(report,revoked,selected,groups) && selected.Count==0 && groups.Count==0,
                "grant cut retained stale recipients");
            Verify(revoked,new[]{3,5,7},new[]{3},new[]{7},new[]{5});
            var none=Array.Empty<int>();
            Verify(Report(ally),new[]{4},new[]{4},none,none);
            Verify(Report(mine),new[]{3},new[]{3},none,none);
            Verify(Report(Actor(13,0,Hull.Worker,0)),none,none,none,none);
            Verify(DuelView.EditorAudience(roster,0,new[]{ Actor(14,0,Hull.Worker),Actor(15,1,Hull.Worker) }),
                none,none,none,none);
        }

        // Field labels share one local reservation order. Synthetic controls
        // exercise its exact boundary, the worker/deposit clash and a change
        // in audience without requiring a camera or an additional recording.
        private static void FieldCaptions()
        {
            var grid=new DuelDesk.MarkerLayout();
            var area=Rect.MinMaxRect(5,74,1435,738);
            var cursor=new Vector2(795,605);
            var deposit=new Rect(787,616,16,16);
            grid.Begin(area,1);
            grid.Add(deposit);
            grid.Add(new Rect(753,520,78,78)); // HQ
            grid.Add(new Rect(770,601,47,8)); // crew
            var inspect=grid.Place(cursor,10,132,25);
            Check(inspect is Rect detail && detail.x>=deposit.xMax && !detail.Overlaps(deposit),
                "an inspection readout hid the nearby alloy marker");
            var group=grid.Place(cursor,10,106,25);
            Check(group is Rect count && !count.Overlaps(inspect!.Value) && !count.Overlaps(deposit),
                "a lower-priority count displaced the inspection readout or deposit");

            // Exactly one local position fits. The next request must give up
            // instead of covering its neighbour or creating an invisible hit.
            var last=new Rect(170,150,60,24);
            grid.Begin(last,1);
            Check(grid.Place(new Vector2(200,184),10,60,24)==last &&
                !grid.Place(new Vector2(200,184),10,60,24).HasValue,"an occupied slot was reused");
            grid.Begin(last,1);
            Check(!grid.Place(new Vector2(200,184),10,61,24).HasValue &&
                grid.Place(new Vector2(200,184),10,60,24)==last,"a clipped caption reserved a hit");
            grid.Begin(area,.5f);
            grid.Add(new Rect(61,120,8,17)); // x=69, on the cell edge
            Check(!grid.Fits(new Rect(72,120,64,17)) && grid.Fits(new Rect(73,120,64,17)),
                "a cross-cell candidate consumed the spacing needed for pixel rounding");

            var groups=new DuelDesk.SurveyGroups();
            groups.Add(0,Hull.Worker,new Vector2(90,90));
            groups.Add(0,Hull.Worker,new Vector2(38,90));
            groups.Add(0,Hull.Worker,new Vector2(58,90)); // both eligible, first wins
            groups.Add(1,Hull.Worker,new Vector2(90,90));
            groups.Add(0,Hull.Patrol,new Vector2(90,90));
            groups.Add(0,Hull.Worker,new Vector2(90,123));
            Check(groups.Rows.Count==5 && groups.Rows[0].Count==2 && groups.Rows[0].ShowCount &&
                !groups.Rows[1].ShowCount && groups.Rows[0].Low.x==58,
                "a singleton became a label or a survey group changed role, seat, extent or precedence");
            groups.Clear();
            groups.Add(1,Hull.Patrol,new Vector2(90,90));
            Check(groups.Rows.Count==1 && !groups.Rows[0].ShowCount,"a prior report contributed to a count");

            groups.Add(1,Hull.Patrol,new Vector2(91,90),true);
            Check(groups.Rows.Count==1 && groups.Rows[0].Count==2 && !groups.Rows[0].ShowCount,
                "a named member was lost or counted again beside its selection card");

            // An oblique boat uses the near side, even when this point
            // falls inside its own rectangular silhouette. Never relocate
            // that sign over another unit, a minimap or a target.
            var edge=new Vector2(526,381);
            grid.Begin(area,1);
            grid.Body(new Rect(420,260,220,160),7);
            Check(grid.Foot(7,edge,edge,30,20) is Rect boat && boat.center.x==edge.x &&
                boat.y==edge.y+2 && grid.Foot(8,edge,edge,30,20)==null,
                "a role mark detached from its hull or displaced another role");
            grid.Begin(area,1);
            grid.Add(new Rect(510,350,44,62));
            grid.EndControls();
            grid.Body(new Rect(420,260,220,160),7);
            Check(!grid.OnField(new Rect(514,381,30,20)) && grid.Foot(7,edge,edge,30,20)==null,
                "a body overrode the control rectangle or silently moved its sign");

            var hud=new FieldHud { LayoutOnly=true };
            hud.BeginLayout(1280,720,default);
            var normal=DuelDesk.MarkerType(hud,true);
            hud.TextSize=150;
            var large=DuelDesk.MarkerType(hud,true);
            Check(large.Scaled==Mathf.RoundToInt(normal.Scaled*1.5f) && large.Height>normal.Height &&
                hud.Actual(new Rect(0,0,80,large.Height)).height>=large.Scaled*hud.PixelScale+4,
                "enlarged type outgrew its marker");
            double Luma(Color c)
            {
                double Linear(double channel) => channel<=.04045 ? channel/12.92 : Math.Pow((channel+.055)/1.055,2.4);
                return .2126*Linear(c.r)+.7152*Linear(c.g)+.0722*Linear(c.b);
            }
            Check(FieldHud.Ink.a==1 && (Luma(FieldHud.White)+.05)/(Luma(FieldHud.Ink)+.05)>=4.5 &&
                (Luma(FieldHud.Quiet)+.05)/(Luma(FieldHud.Ink)+.05)>=4.5,
                "world text lost its opaque contrast backing");
        }

        // Staged oblique apron. Both badge slots land inside its screen
        // rectangle, but only the lower one intersects the solid projection.
        // Use both ownership shapes and mirror the exposed shore corner.
        private static void DockBadgeClearance(Camera lens,FieldHud hud)
        {
            var eye=lens.transform.position;
            var facing=lens.transform.rotation;
            try
            {
                var tilt=Quaternion.Euler(35,0,0);
                lens.transform.SetPositionAndRotation(tilt*eye,tilt);
                var turn=Quaternion.Euler(0,45,0);
                var size=new Vector3(2,.5f,2);
                var apron=DuelDesk.ProjectBody(lens,hud,Vector3.zero,turn,size)!.Value;
                var field=new Rect(0,0,hud.W,hud.H);
                var grid=new DuelDesk.MarkerLayout();
                void Dock()=>grid.DockBody(lens,hud,Vector3.zero,turn,size,21);
                grid.Begin(field,hud.PixelScale);
                grid.EndControls();
                Dock();
                var face=grid.Place(apron.center,4,70,25,attached:21)!.Value;
                var bar=grid.SiteMeter(face,apron.center,21);
                Check(hud.Actual(bar).yMax==hud.Actual(face).y && !grid.Fits(bar),
                    "oblique dock meter detached from the badge or lost its reservation");
                foreach(var (width,height) in new[]{(30,20),(12,5)})
                foreach(float x in new[]{apron.x+apron.width/16,apron.xMax-apron.width/16})
                {
                    var top=new Vector2(x,apron.y+apron.height/8);
                    var bottom=new Vector2(x,apron.center.y);
                    Rect? Badge()=>grid.Foot(6,bottom,top,width,height);
                    grid.Begin(field,hud.PixelScale);
                    grid.EndControls();
                    grid.Body(apron,21);
                    Check(!Badge().HasValue,"plain rectangle failed to reproduce the blocked shore");

                    grid.Begin(field,hud.PixelScale);
                    grid.EndControls();
                    Dock();
                    var cover=new Rect(x-20,top.y-height-4,40,height+6);
                    Check(!grid.Fits(cover),"ordinary labels lost their apron reservation");
                    grid.Body(new Rect(x-8,top.y,16,bottom.y-top.y),6);
                    Check(Badge() is Rect clear && Mathf.Approximately(clear.center.x,x) && clear.yMax<top.y &&
                        !Badge().HasValue,
                        "badge lost a clear upper edge, crossed the apron or duplicated another mark");

                    grid.Begin(field,hud.PixelScale);
                    grid.Control(hud,cover);
                    grid.EndControls();
                    Dock();
                    Check(!Badge().HasValue,"dock edge fit overrode a control");
                    grid.Begin(field,hud.PixelScale);
                    grid.EndControls();
                    Dock();
                    grid.Body(cover,8);
                    Check(!Badge().HasValue,"dock edge fit overrode another actor");
                }
            }
            finally { lens.transform.SetPositionAndRotation(eye,facing); }
        }

        private static void RoleProjection(Camera lens)
        {
            var hud=new FieldHud { LayoutOnly=true };
            hud.BeginLayout(lens.pixelWidth,lens.pixelHeight,default);
            var ground=new Vector3(0,0,0);
            var size=new Vector3(1,1,3);
            var straight=DuelDesk.ProjectBody(lens,hud,ground,Quaternion.identity,size);
            var turned=DuelDesk.ProjectBody(lens,hud,ground,Quaternion.Euler(0,90,0),size);
            var moved=DuelDesk.ProjectBody(lens,hud,Vector3.right,Quaternion.identity,size);
            // The existing orthographic fixture spans eight metres. Rotation
            // exchanges beam and length. A camera cut cannot reuse old bounds.
            Check(straight is Rect a && turned is Rect b && moved is Rect c &&
                Mathf.Abs(b.width-3*a.width)<.1f && Mathf.Abs(c.center.x-a.center.x-a.width)<.1f &&
                DuelDesk.ProjectBody(lens,hud,lens.transform.position,Quaternion.identity,size)==null,
                "a marker used the turning radius or stale projection instead of the live hull");
            DockBadgeClearance(lens,hud);

            var hits=new List<(Rect Box,int Id)>();
            var empty=new List<(Rect Box,int Id)>();
            foreach(int width in new[] { 960,1280,1440,2560 })
            {
                hud.BeginLayout(width,width*9/16,default);
                hits.Clear();
                var box=new Rect(510.75f,383.4f,30,20);
                DuelDesk.BindMarker(hud,hits,box,7);
                var ink=hud.Actual(box);
                var saved=new RidgeSelection.History();
                saved.SaveLabels(hud.PixelScale,hud.H,hits,empty,empty);
                float y=width*9/16-ink.center.y;
                var left=saved.LabelAt(new Vector2(ink.x+.5f,y));
                var right=saved.LabelAt(new Vector2(ink.xMax-.5f,y));
                Check(hits.Count==1 && hits[0].Id==7 && left?.What==RidgeSelection.Subject.Unit &&
                    left?.Id==7 && right?.Id==7 && saved.LabelAt(new Vector2(ink.xMax+.5f,y))==null &&
                    saved.LabelAt(new Vector2(ink.x-.5f,y))==null,
                    "a role sign and its saved target disagreed at width "+width);
            }
        }

        // The Tactics forecast used to measure smaller type in a wider
        // rectangle than CommandTab paints. Exercise the real OS face, the
        // eight-pixel floor and enlarged text before admitting a capture.
        private static void CommandForecast()
        {
            var hud=new FieldHud { LayoutOnly=true };
            hud.Begin(default);
            bool rejected=false;
            foreach(var (w,h) in new[]{(640,480),(960,540),(1280,720),(1440,900),(1920,1080),(3440,1440)})
            {
                hud.BeginLayout(w,h,default);
                const DuelDesk.CommandTool tab=DuelDesk.CommandTool.Tactics;
                var hit=DuelDesk.ToolArea(tab,hud);
                var (inner,detail)=DuelDesk.ToolText(tab,hud);
                Check(detail.x==inner.x && detail.width==inner.width && detail.x>hit.x && detail.xMax<hit.xMax &&
                    detail.y>hit.y && detail.yMax<=hit.yMax,"Tactics detail escaped its tab");
                float available=hud.Actual(detail).width/hud.PixelScale;
                foreach(int percent in new[]{100,115,130,150})
                {
                    hud.TextSize=percent;
                    for(int stage=0;stage<4;stage++)
                    foreach(int seconds in new[]{0,1,15,16})
                    {
                        string sky=RidgeTactics.Sky(stage),next=RidgeTactics.Sky((stage+1)%4);
                        string caption=DuelDesk.TacticsStatus(hud,sky,100,next,seconds);
                        Check(hud.LabelWidth(caption,DuelDesk.ToolDetailSize,false)<=available,
                            $"clipped Tactics detail at {w} and {percent}%: {caption}");
                        if(seconds==0 || seconds>15)
                        {
                            Check(caption==sky+" 100%","weather forecast outlived the countdown");
                            continue;
                        }
                        string forecast=$"→{next} {seconds}s";
                        Check(caption.EndsWith(forecast,StringComparison.Ordinal),"weather or change time was dropped");
                        int size=Mathf.RoundToInt(DuelDesk.ToolDetailSize*percent*.01f);
                        if(hud.LabelWidth(sky+" 100%"+forecast,size,false)>available)
                        {
                            rejected=true;
                            bool briefFits=hud.LabelWidth(sky+forecast,size,false)<=available;
                            Check(caption==(briefFits ? sky+forecast : forecast),
                                "weather or time was clipped, or the current sky was dropped prematurely");
                        }
                        else Check(caption==sky+" 100%"+forecast,"a fitting forecast lost its light level");
                    }
                }
            }
            Check(rejected,"Tactics control never exercised an oversized subtitle");
        }

        // Guard both lines at the actual snapped scale. The old underline
        // overlapped the descender rows of pending counts and Works hints.
        // Keep a live hit on the marker, without spilling into the field.
        private static void StackedCommands()
        {
            var hud=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            hud.Begin(default);
            foreach(var (w,h) in new[]{(640,480),(960,540),(1440,900),(1920,1080),(3440,1440)})
            foreach(int type in new[]{100,115,130,150})
            foreach(bool plan in new[]{true,false})
            {
                hud.TextSize=type;
                hud.BeginLayout(w,h,-Vector2.one);
                float scale=hud.PixelScale;
                const DuelDesk.CommandTool works=DuelDesk.CommandTool.Works;
                var cell=plan ? new DuelDesk.HeaderControls(hud.W,true,scale).Plan : DuelDesk.ToolArea(works,hud);
                var (title,detail)=plan ? DuelDesk.KeyText(cell,scale,0,true) : DuelDesk.ToolText(works,hud);
                var box=hud.Actual(cell);
                var old=hud.Actual(FieldHud.CellRule(cell,false));
                var rule=hud.Actual(FieldHud.CellRule(cell,true));
                var first=hud.Actual(title);
                var last=hud.Actual(detail);
                float rail=FieldHud.StackRail(scale);
                bool Clear(Rect line)=>line.x>=box.x+rail+1 && line.xMax<=box.xMax-rail-1 &&
                    line.y>=box.y && line.yMax<=box.yMax;
                string text=plan ? "0 pending" : "Pick supply";
                Check(last.yMax>=old.y && old.yMax==box.yMax && old.x>box.x,
                    "missing old underline collision control");
                Check(Clear(first) && Clear(last) && rule.width>0 && rule.height>0 &&
                    rule.x>=box.x && rule.xMax<=box.x+rail && rule.y>box.y && rule.yMax<box.yMax &&
                    hud.LabelWidth(text,13,false)*scale<=last.width,
                    $"stacked label or focus clipped {text} at {w} and {type}%");
                int calls=0;
                hud.Cell(cell,()=>calls++,current:plan,warning:!plan,
                    binding:new FieldHud.HudTarget(1),stacked:true);
                Check(hud.Traverse(1),"stacked focus unavailable");
                hud.DrawFocus();
                Check(hud.Activate() && hud.Hit(rule.center,true) && hud.Hit(box.max-Vector2.one*.5f,true) &&
                    !hud.Hit(box.max-Vector2.right*.5f,true) && calls==3,"stacked target or focus changed");
            }
        }

        // The former second row intercepted the upper hull in a matched
        // 1920x1080 command view. Use that measured patch as a negative
        // control. Exercise pointer and marker reservations independently.
        private static void AdvisoryDock()
        {
            var hud=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            var pins=new DuelDesk.MarkerLayout();
            var hull=new Rect(1620,96,24,8);
            foreach(var (w,h) in new[]{(960,540),(1440,900),(1920,1080),(3440,1440)})
            foreach(bool solo in new[]{false,true})
            {
                hud.BeginLayout(w,h,-Vector2.one);
                var rail=new DuelDesk.HeaderControls(hud.W,solo,hud.PixelScale);
                var last=DuelDesk.ToolArea(DuelDesk.CommandTool.Operations,hud);
                var notice=rail.Advisory;
                bool raised=notice.y<last.y;
                var edge=new DuelDesk.HeaderControls(1440,solo,1);
                Check(raised==(w>=1920) && notice.size==edge.Advisory.size &&
                    notice.xMax==hud.W-16 && !notice.Overlaps(DuelDesk.CompanySlot) &&
                    !notice.Overlaps(last) && rail.View.xMax==rail.Settings.x,
                    "advisory shrank or covered an expanded badge or command");
                var field=Rect.MinMaxRect(0,74,hud.W,hud.H);
                pins.Begin(field,hud.PixelScale);
                rail.Reserve(pins,hud);
                pins.EndControls();
                hud.Block(notice);
                foreach(var key in new[]{rail.Admin,rail.View,rail.Settings,rail.Plan})
                {
                    if(key.width==0) continue;
                    Check(!key.Overlaps(last) && !key.Overlaps(notice) && !key.Overlaps(DuelDesk.CompanySlot) &&
                        key.xMax<=hud.W && !hud.Hit(hud.Actual(key).center,false),
                        "utility target obscures the ledger, alert or another control");
                    hud.Block(key);
                    if(raised) Check(!pins.OnField(new Rect(key.center,Vector2.one)),
                        "world marker can occupy a utility target");
                }
                if(w!=1920) continue;
                var old=new DuelDesk.HeaderControls(hud.W,solo,.9f);
                var patch=new Rect(hull.position/hud.PixelScale,hull.size/hud.PixelScale);
                Check(hud.Actual(old.Advisory).Overlaps(hull) && !hud.Hit(hull.center,false) &&
                    pins.OnField(patch) && hud.Hit(hud.Actual(notice).center,false),
                    "alert or its stale reservation still covers the upper hull");
            }
        }

        // Client geometry, independent of rendering and report contents. Keep
        // this cheap guard with the hit tests until map layout is replaced.
        // A height-only chart stole Stop/Surrender on the wide coastal board.
        private static void SurveyContainment()
        {
            var original=new DuelDesk.HeaderControls(1440,false,1);
            var view=original.View;
            var settings=original.Settings;
            var notice=original.Advisory;
            foreach(float width in new[]{1440,1600,1920,2560})
            foreach(bool solo in new[]{false,true})
            {
                var rail=new DuelDesk.HeaderControls(width,solo,.9f);
                Check(rail.Advisory.xMax==width-16 && rail.Settings.xMax==rail.Advisory.xMax &&
                    rail.Admin.x>932 && rail.Admin.xMax<(solo ? rail.Plan.x : rail.View.x) &&
                    rail.View.xMax==rail.Settings.x && rail.View.yMax<rail.Advisory.y &&
                    rail.Advisory.width==notice.width && rail.Advisory.xMin>=notice.xMin,
                    "The advisory left its edge or stole another control.");
            }
            foreach(float surface in new[]{.40f,.50f,.55f,1f})
            {
                float target=surface<1 ? surface+.2f : 1f;
                float ink=DuelDesk.LabelBacking(surface,target);
                Check(ink>=0 && ink<=1 && Mathf.Approximately(surface+(1-surface)*ink,target),
                    "Local backing ignored the chosen contrast.");
            }
            Check(FieldHud.RequestedSize(18,100,90)==20 && FieldHud.RequestedSize(18,150,100)==27,
                "A smaller panel shrank requested type or ignored the text setting.");
            var headerHud=new FieldHud { LayoutOnly=true };
            headerHud.BeginLayout(1440,810,default);
            float edge=16;
            foreach (DuelDesk.CommandTool tab in System.Enum.GetValues(typeof(DuelDesk.CommandTool)))
            {
                var hit=DuelDesk.ToolArea(tab,headerHud);
                Check(hit.x==edge && !notice.Overlaps(hit) && hit.y==notice.y && hit.yMax==notice.yMax &&
                    !view.Overlaps(hit) && !settings.Overlaps(hit),"A command obscures the notice or presentation switch.");
                edge=hit.xMax;
            }
            Check(view.x>1178 && view.xMax==settings.x && settings.xMax==notice.xMax && edge<notice.x &&
                notice.xMax<=1440-16 && view.yMax<notice.y && settings.yMax<notice.y,
                "The presentation controls cover a live command.");
            var compact=new Rect(1178,536,246,348);
            const float coast=10f/9;
            bool Contained(Rect frame,Rect chart) =>
                chart.xMin>=frame.xMin+7.99f && chart.xMax<=frame.xMax-7.99f &&
                chart.yMin>=frame.yMin+33.99f && chart.yMax<=frame.yMax-7.99f;
            float span=(compact.height-42)*coast;
            var old=new Rect(compact.center.x-span*.5f,compact.y+34,span,compact.height-42);
            var commands=new Rect(360,764,800,120);
            Check(!Contained(compact,old) && commands.Overlaps(old),"Missing map overlap control.");
            foreach(var bounds in new[]{compact,new Rect(1058,225,366,500),new Rect(964,300,460,220)})
            foreach(float aspect in new[]{.32f,.6f,1,coast,1.5f,3.25f})
            {
                var chart=DuelDesk.SurveyChart(bounds,aspect);
                Check(Contained(bounds,chart) && Mathf.Abs(chart.center.x-bounds.center.x)<.01f &&
                    chart.height>0 && Mathf.Abs(chart.width-aspect*chart.height)<.01f &&
                    (Mathf.Abs(chart.width-bounds.width+16)<.01f || Mathf.Abs(chart.height-bounds.height+42)<.01f),
                    $"Survey chart escaped or distorted {bounds} at {aspect}: {chart}.");
                if(bounds==compact) Check(!commands.Overlaps(chart),"Map takes a command hit.");
            }
        }

        // Focus is a sighting, never an ID-only order. Deliberately stage a
        // co-projected pair, a competing marker and an expired grant.
        private static void DigitalContactControls()
        {
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:2,control:2),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human));
            Contact Actor(int id,int seat,long sighting=1) =>
                new Contact { Id=id, Seat=seat, Kind=Hull.Worker, Health=30, Sighting=sighting };
            DuelView Report(params Contact[] actors) =>
                new DuelView { Tick=1, Map=Arena.Ridge, Units=actors }.WithRoster(roster);
            var mine=Actor(5,0);
            var ally=Actor(7,1);
            var foe=Actor(9,2);
            var shown=Report(mine,ally,foe);
            var focus=new DuelDesk.ContactAim(shown,ally,1);
            var friend=new RidgeSelection.Target(RidgeSelection.Subject.Unit,ally.Id);
            var other=new RidgeSelection.Target(RidgeSelection.Subject.Unit,mine.Id);
            var node=new RidgeSelection.Target(RidgeSelection.Subject.Node,ally.Id);
            Check(focus.Matches(shown,ally,1) && focus.Marker(null,false,out var direct) &&
                direct?.Id==ally.Id && direct?.What==RidgeSelection.Subject.Unit,"delegated overlap lost its identity");
            Check(!focus.Marker(other,false,out _) && !focus.Marker(node,false,out _) &&
                !focus.Marker(null,true,out _) && focus.Marker(friend,true,out var tagged) && tagged?.Id==ally.Id,
                "digital aim stole a marker or exposed an unmarked covered contact");
            var enemy=new DuelDesk.ContactAim(shown,foe,1);
            Check(enemy.Marker(null,false,out var raw) && !raw.HasValue && !enemy.Mobile,
                "digital focus manufactured a hostile hit");
            var revoked=shown.WithEvents(Array.Empty<BattleEvent>());
            revoked.ControlMask=1;
            Check(!focus.Matches(revoked,ally,1) && !focus.Matches(shown,ally,2) &&
                !focus.Matches(shown,mine,1) && !focus.Matches(Report(mine),ally,1) &&
                !focus.Matches(Report(Actor(7,1,2)),ally,1),"withdrawn, missing or recycled focus survived");
            var hud=new FieldHud { LayoutOnly=true };
            hud.BeginLayout(1280,720,default);
            var point=new Vector2(640,305);
            foreach (var (width,height) in new[]{(1440,900),(1920,1080),(3440,1440),(3840,2160),(1280,720)})
            {
                hud.BeginLayout(width,height,point);
                var ring=DuelDesk.ContactAim.Ring(hud,point);
                var scale=FieldHud.LayoutScale(width,height);
                float radius=DuelDesk.ContactAim.Radius*scale;
                float left=Mathf.Round(point.x-radius), top=Mathf.Round(height-point.y-radius);
                float right=Mathf.Round(point.x+radius), bottom=Mathf.Round(height-point.y+radius);
                var last=new Vector2(right-1,bottom-1);
                if(width==3840) Check(left+Mathf.Ceil(2*radius)>right,
                    "missing expanded aim edge control");
                Check(ring==Rect.MinMaxRect(left,top,right,bottom) && ring.Contains(hud.HudPixel(point)) &&
                    ring.Contains(ring.min) && ring.Contains(last) && !ring.Contains(ring.max) &&
                    !ring.Contains(last+Vector2.right) && !ring.Contains(last+Vector2.up) &&
                    hud.HudPixel(hud.HudPixel(last))==last && !ring.Contains(point),
                    $"digital focus ring diverged at {width}x{height} {ring} for {point}");
            }
            hud.Block(new Rect(700,455,40,26));
            Check(hud.Hit(hud.HudPixel(point),false) && !hud.Hit(point,false),
                "digital focus used desktop dimensions instead of the registered HUD");
        }

        // Borrow the coincident primary-colour bodies from the motion check.
        // Keep the desk inactive. No input devices, live session or real press.
        internal static void DigitalOverlap(RidgeField field,DuelView report,Vector2 point)
        {
            var owner=new GameObject("Digital contact control");
            owner.SetActive(false);
            var desk=owner.AddComponent<DuelDesk>();
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|
                System.Reflection.BindingFlags.NonPublic;
            void Set(string name,object? value)=>typeof(DuelDesk).GetField(name,flags)!.SetValue(desk,value);
            T Get<T>(string name)=>(T)typeof(DuelDesk).GetField(name,flags)!.GetValue(desk)!;
            object? Call(string name,params object[] args)=>typeof(DuelDesk).GetMethod(name,flags)!.Invoke(desk,args);
            try
            {
                Set("ridge",field);
                Set("view",report);
                Set("keyboardAim",true);
                Set("aimPixel",point);
                Set("labelSubmission",field.SubmittedSequence);
                var hud=Get<FieldHud>("ui");
                hud.LayoutOnly=true;
                hud.BeginLayout(field.Lens.pixelWidth,field.Lens.pixelHeight,default);
                var pins=Get<DuelDesk.MarkerLayout>("ridgePins");
                var selected=Get<HashSet<int>>("selected");
                RidgeSelection.Target Hit()=>(RidgeSelection.Target)Call("RidgeTarget",report,Get<Vector2>("aimPixel"))!;
                void Pick(int expected)
                {
                    int before=selected.Count;
                    Call("AimNext",report);
                    Check(selected.Count==before && Get<int>("nextContact")==expected &&
                        Hit().What==RidgeSelection.Subject.Lost,"unpainted keyboard focus picked a contact");
                    pins.Begin(new Rect(0,0,hud.W,hud.H),hud.PixelScale);
                    pins.EndControls();
                    Call("DrawKeyboardAim");
                    Check(Get<bool>("contactPainted") && (bool)Call("ValidateContactAim")!,
                        "overlap member had no actionable keyboard identity");
                    var target=Hit();
                    var pixel=Get<Vector2>("aimPixel");
                    RidgeSelection.Apply(field,report,pixel,pixel,false,selected,target);
                    Check(target.What==RidgeSelection.Subject.Unit && target.Id==expected &&
                        selected.SetEquals(new[]{expected}),$"digital overlap expected {expected}, got {target.Id}");
                }
                Pick(2);
                Pick(1);
                Check(RidgeSelection.Pick(field,report,point)==2,"digital focus changed ordinary pointer priority");
                var labels=Get<List<(Rect Box,int Id)>>("ridgeContacts");
                var key=hud.HudPixel(Get<Vector2>("aimPixel"))/hud.PixelScale;
                labels.Add((new Rect(key.x-5,key.y-5,10,10),2));
                Check(Hit().What==RidgeSelection.Subject.Lost && !(bool)Call("ValidateContactAim")! &&
                    !Get<bool>("keyboardAim") && selected.SetEquals(new[]{1}),
                    "replacement marker inherited an order or cleared selection");
                labels.Clear();
                Set("keyboardAim",true);
                Set("aimPixel",point);
                Pick(2);
                Pick(1);
                Call("AimNext",report);
                Check(Get<int>("nextContact")>2 && selected.SetEquals(new[]{1}),
                    "keyboard aim stayed trapped in the same cluster or changed selection");
            }
            finally
            {
                Set("ridge",null);
                Set("view",null);
                Object.DestroyImmediate(owner);
            }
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
            Check(all.Seat==seat.Seat && all.IsAllSeatsObserver && !seat.IsAllSeatsObserver && marks.Projected>0 &&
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
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:2,control:2),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human));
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
            // Numeric feature and passage IDs overlap. Retiring a hidden
            // high-slot crossing must not remove a low slot or a relay.
            var decks=default(PassageSet);
            int last=RidgeMap.MaxPassages-1;
            foreach(int id in new[]{32,64,128,RidgeFeature.WoodLimit,last}) decks=decks.With(id);
            Check(RidgeEffects.LostSite((uint)last,0,0,decks) &&
                RidgeEffects.LostSite(32,0,0,decks) && RidgeEffects.LostSite(64,0,0,decks) &&
                RidgeEffects.LostSite(128,0,0,decks) && RidgeEffects.LostSite(RidgeFeature.WoodLimit,0,0,decks) &&
                !RidgeEffects.LostSite(0,0,0,decks) && !RidgeEffects.LostSite((uint)(last%32),0,0,decks) &&
                !RidgeEffects.LostSite((uint)last,0,0,decks.Without(last)) &&
                !RidgeEffects.LostSite(RidgeMap.MaxPassages,0,0,decks) &&
                RidgeEffects.LostSite(RidgeFeature.WoodLimit,0,1,default),
                "Spray culling mixed bridge slots or treated a deck as a signal.");
            Reject<ArgumentOutOfRangeException>(()=>new DeckShelter(RidgeMap.MaxPassages+1));
            Reject<ArgumentOutOfRangeException>(()=>new RidgeEffects.CrestSheet(RidgeMap.MaxPassages+1));
            using(var shelter=new DeckShelter(RidgeMap.MaxPassages))
            using(var wakes=new RidgeEffects.CrestSheet(RidgeMap.MaxPassages))
            {
                Check(shelter.Capacity==checked(RidgeMap.MaxPassages*ValleyCollapse.Sections) &&
                    wakes.Capacity==checked(RidgeMap.MaxPassages*ValleyCollapse.CrestsPerSpan),
                    "Presentation cannot address every reported panel or rail.");
            }
            using(var dry=new DeckShelter(0))
            using(var quiet=new RidgeEffects.CrestSheet(0))
            {
                Check(dry.Capacity==0 && quiet.Capacity==0,"Dry terrain reserved bridge rows.");
                Reject<InvalidOperationException>(()=>dry.Add(Vector3.zero,Vector3.right,1));
                Reject<InvalidOperationException>(()=>quiet.Emit(Vector4.one));
            }
            // Exercise the production factory. A Light keeps its authored bias
            // even when URP ignores it, so checking the two floats alone misses this.
            static bool LocalBias(Light key) =>
                key.TryGetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalLightData>(out var data) &&
                !data.usePipelineSettings;
            var lighting = new GameObject("Shadow binding control");
            try
            {
                var ridge = ValleyScene.Sunlight(lighting.transform, true);
                var rescue = ValleyScene.Sunlight(lighting.transform, false);
                var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(
                    "Assets/Settings/PC_RPAsset.asset");
                Check(LocalBias(ridge) && !LocalBias(rescue), "Only the Ridge sun should bind local shadow bias.");
                Check(ridge.intensity>rescue.intensity &&
                    Mathf.Approximately(ridge.intensity,rescue.intensity*RidgeWeather.Lighting.ClearGain),
                    "Clear Ridge key must leave the rescue exposure unchanged.");
                // Independent angular expectations. A stuck daylight key can
                // otherwise masquerade as a successful calibration image.
                var day = -ridge.transform.forward;
                var low = RidgeWeather.LandscapeRotation("Low")*Vector3.back;
                var angled = RidgeWeather.LandscapeRotation("Angled")*Vector3.back;
                var high = RidgeWeather.LandscapeRotation("High")*Vector3.back;
                static float Bearing(Vector3 d) => Mathf.Atan2(d.x,d.z)*Mathf.Rad2Deg;
                Check(Mathf.Abs(Bearing(day)-34)<.001f &&
                    Mathf.Abs(day.y-Mathf.Sin(26*Mathf.Deg2Rad))<.0001f &&
                    Vector3.Distance(low,new Vector3(.0177f,.2849f,.9584f))<.0001f &&
                    Mathf.Abs(Bearing(angled)-52)<.001f && Mathf.Abs(angled.y-low.y)<.0001f &&
                    Mathf.Abs(Bearing(high)-52)<.001f &&
                    Mathf.Abs(high.y-Mathf.Sin(38*Mathf.Deg2Rad))<.0001f,
                    "Ridge daylight or a fixed directional control drifted.");
                Check(asset != null && ridge.shadowBias > 0 && ridge.shadowBias < asset.shadowDepthBias &&
                    ridge.shadowNormalBias > 0 && ridge.shadowNormalBias < asset.shadowNormalBias,
                    "Ridge sun contact bias must stay positive and below PC defaults.");
                // Keep the actual projection error small even with the
                // widest 7x7 PCF and the registered low daylight angle.
                float inset = 3.5f*ridge.shadowNormalBias;
                Check(inset/Mathf.Min(day.y,low.y) < 1 && 15*ridge.shadowBias <= .251f,
                    "Ridge caster inset or slope offset loses low-sun contact.");
            }
            finally { Object.DestroyImmediate(lighting); }

            using var primary = new Lens(512);
            using var reflection = new Lens(128);
            var a = primary.Camera;
            var b = reflection.Camera;
            MobileRecipients();
            FieldMarkers();
            FieldCaptions();
            RoleProjection(a);
            SurveyContainment();
            CommandForecast();
            StackedCommands();
            AdvisoryDock();
            DigitalContactControls();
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
            var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Worker);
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
            void Show(int reused,int first=1,long sighting=1,int viewer=0,RidgeScaleSnapshot? snapshot=null)
            {
                Contact Worker(int id,long stamp) => new Contact {
                    Id=id,Kind=Hull.Worker,Health=1,Maximum=1,Sighting=stamp };
                var view=DuelView.EditorAudience(roster,viewer,new[]{Worker(first,sighting),Worker(3-first,1)});
                direct=reflected=0;
                frame=new RidgePresentationFrame(view,++sequence,1,sequence,1);
                company.Begin(a,b,frame);
                for (int i=0;i<2;++i)
                {
                    var actor=new RidgeActorKey(view,view.Units[i]);
                    company.Add(actor,i==0 ? point : Vector3.forward+Vector3.right*32,
                        i==0 ? turn : Quaternion.identity,0,0,i==0 ? deck : default,snapshot:snapshot);
                }
                Reject<InvalidOperationException>(()=>company.WorldSweep(0));
                company.Draw();
                Check(company.ReusedPoses==reused && direct==1 && reflected==1,
                    $"Fresh sweep {sequence} reused {company.ReusedPoses}/{reused}, cameras {direct}/{reflected}.");
                var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Worker,snapshot);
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
            var scale=RidgeScale.Default;
            var worker=scale.For(Side.Custodians,Hull.Worker);
            var resized=scale.With(new RidgeScaleEdit(worker.Key,worker.Width*95/100,worker.Depth,worker.Height));
            Show(0,2,2,1,resized);
            Show(2,2,2,1,resized);
            Reject<InvalidOperationException>(()=>company.Begin(a,b,frame));
            company.Clear();
            Reject<InvalidOperationException>(()=>company.WorldSweep(0));
            Show(0,2,2,1,resized);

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
                new Vector3(lens.transform.position.x,0,1),Quaternion.identity,0,0,default);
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

        // One staged patrol reproduces the command-distance inspection band.
        // The second camera independently straddles its ordinary mesh cut.
        private static void FrozenReturn(DuelView report,bool retain)
        {
            using var main=new Lens(512);
            using var river=new Lens(512);
            using var jobs=new Jobs(1);
            var a=main.Camera;
            var b=river.Camera;
            var body=new RidgeCompany.Chassis(false,false,"PatrolCU");
            var row=new Row { Actor=new RidgeActorKey(1,0,Side.Custodians,Hull.Patrol,1),
                Body=body,Direct=-1,Mirror=-1,Motion=-1 };
            float keep=RidgeCompany.AssistHysteresis;
            var projection=new RidgeProjection(a,false);
            float pixels=projection.detailedHeight*(1+keep)/2;
            float size=pixels/projection.focalPixels;
            var box=new Bounds(Vector3.zero,Vector3.one*size);
            float start=a.orthographicSize;
            float reflected=start*pixels/((body.Policy.rise[0]+body.Policy.fall[0])/2);
            b.transform.position-=Vector3.right*(size/2);
            ulong sequence=0;
            float seconds=0;
            void Run(float zoom,int primary,int mirror,bool advance=false,bool replace=false)
            {
                a.orthographicSize=start/zoom;
                b.orthographicSize=reflected/zoom;
                if(advance) seconds++;
                var sample=new RidgePresentationFrame(report,++sequence,1,seconds,advance ? 1 : 0);
                jobs.Begin(sample,a,b);
                var prior=row;
                if(replace) row.Actor=new RidgeActorKey(1,0,Side.Custodians,Hull.Patrol,2);
                if(retain && sequence>1 && !advance && !replace) jobs.Retain(0,prior);
                else jobs.Add(0,box,size,row,prior);
                jobs.Schedule();
                jobs.Complete();
                var direct=jobs.Read(sample,0,row.Actor,false);
                var water=jobs.Read(sample,0,row.Actor,true);
                // A single visible inspection candidate always wins the budget.
                row.Direct=direct.Pass==Pass.Inspection ? 0 : direct.Level;
                row.Mirror=water.Level;
                var input=jobs.GpuInput(sample,0,row.Actor,direct.Pass==Pass.Inspection,out _,out _);
                Check(direct.Pass==(primary==0 ? Pass.Inspection : Pass.Color) && water.Pass==Pass.Color &&
                    row.Direct==primary && row.Mirror==mirror &&
                    input.DirectMask==(1u<<primary) && input.MirrorMask==(1u<<mirror),
                    $"Frozen return {sequence} retain={retain} expected {primary}/{mirror}, got {row.Direct}/{row.Mirror}.");
            }
            float near=2-keep,far=keep;
            Run(1,1,1);
            Run(near,0,0);
            Run(1,1,1); // A close-up must not promote the original view.
            Run(1,1,1);
            Run(near,0,0);
            Run(1,0,0,advance:true); // New time keeps normal hysteresis.
            Run(far,1,1);
            Run(1,0,0); // A distant view must not demote the original view.
            Run(far,1,1);
            a.transform.position+=Vector3.right*size;
            Run(1,1,0); // Same tick and size, only the reflection returned.
            Run(near,0,0);
            b.transform.position-=Vector3.right*(size/2);
            Run(1,1,0); // Only the primary returned.
            Run(near,0,0);
            Run(1,0,0,advance:true);
            Run(far,1,1);
            Run(1,1,1,replace:true); // A new sighting must not inherit the old promotion.
        }

        private static void RetainedRoster(Camera a,Camera b)
        {
            var watch=new RidgeWatch(Side.Custodians,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var view=watch.Observe(RidgeWatch.All);
            var worker=view.Units.Find(c=>c.Kind==Hull.Worker && c.Health>0) ??
                throw new InvalidOperationException("Missing worker in public roster.");
            FrozenReturn(view,false);
            FrozenReturn(view,true);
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
            void Add() => company.Add(key,Vector3.forward,Quaternion.identity,0,0,default);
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
                new Vector3(x,0,1),Quaternion.Euler(0,45,0),0,0,Vector4.zero);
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
            mirror.Prepare(RiverMirrorFormatTests.WaterAt(Vector3.up * ValleyFall.Water));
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
                for(int j=stub ? 2 : 1;j<cover.Capacity;j++)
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

        // Exercise a fifth mask word through both uploaders, independently
        // of the landscape sampling bound and the device row limit.
        private const int WideSurveySlots=257;

        // Exercise the same point-loaded texture used by the water pass.
        // A shrinking survey and the first row beyond the grant must
        // neither preserve an old viewer's pulse nor alias another slot.
        private static void ReportedCrests()
        {
            int key=RidgeEffects.WaterHits;
            int age=Shader.PropertyToID("_RidgeWaterLifetime");
            var saved=Shader.GetGlobalTexture(key);
            float count=Shader.GetGlobalFloat(RidgeEffects.WaterCount),lifetime=Shader.GetGlobalFloat(age);
            try
            {
                foreach(int slots in new[]{WideSurveySlots,1})
                {
                    using var waves=new RidgeEffects.CrestSheet(slots);
                    int limit=2*slots;
                    Check(waves.Capacity==limit,"Two distinct wet rails per span were not retained.");
                    var hit=new Vector4(-17,23,.5f,1);
                    waves.Begin();
                    waves.Emit(hit);
                    waves.Publish();
                    Check(((Texture2D)Shader.GetGlobalTexture(key)).height==1,
                        "Inactive crossings allocated wet rail rows.");
                    waves.Begin();
                    for(int i=0;i<limit;i++) waves.Emit(hit);
                    Reject<InvalidOperationException>(()=>waves.Emit(Vector4.one));
                    waves.Publish();
                    var field=(Texture2D)Shader.GetGlobalTexture(key);
                    Check(field.width==1 && field.height==limit &&
                        ((Vector4)field.GetPixel(0,limit-1)).Equals(hit) &&
                        Shader.GetGlobalFloat(RidgeEffects.WaterCount)==limit,"Last wet rail not exposed.");
                    waves.Begin();
                    waves.Emit(Vector4.one);
                    waves.Publish();
                    Check(field.GetPixel(0,limit-1)==Color.clear &&
                        Shader.GetGlobalFloat(RidgeEffects.WaterCount)==1,"Lost crossing kept a water pulse.");
                    waves.Begin();
                    waves.Publish();
                    Check(Shader.GetGlobalTexture(key)==null && Shader.GetGlobalFloat(RidgeEffects.WaterCount)==0,
                        "Water pulse survived loss of sight.");
                }
            }
            finally
            {
                Shader.SetGlobalTexture(key,saved);
                Shader.SetGlobalFloat(RidgeEffects.WaterCount,count);
                Shader.SetGlobalFloat(age,lifetime);
            }
        }

        // Check the shared allocator above the current survey's passage count.
        // The shader still addresses each row at fixed columns.
        private static void PassageRowAllocation()
        {
            const int requestedRows=257, columns=2;
            int deviceRows=SystemInfo.maxTextureSize;
            Check(deviceRows>=requestedRows,"The test device cannot exercise crossing row growth.");
            Reject<ArgumentOutOfRangeException>(()=>new PassageTextureRows(-1,columns,"Invalid row capacity"));
            Reject<ArgumentOutOfRangeException>(()=>new PassageTextureRows(1,0,"Invalid row width"));
            using var rows=new PassageTextureRows(deviceRows+1,columns,"Crossing row allocation control");
            Check(rows.Data.Length==0 && rows.Texture==null && rows.TryReserve(0) && !rows.TryReserve(-1),
                "Passage rows reserved storage before an active contribution or accepted a negative count.");
            Check(rows.TryReserve(1) && rows.Data.Length==columns,"First crossing row overallocated storage.");
            var first=new Vector4(1,2,3,4);
            rows.Data[0]=first;
            Check(rows.Upload().height==1,"Single crossing row uploaded unrelated geometry.");
            var last=new Vector4(5,6,7,8);
            for(int count=2;count<=requestedRows;count++)
            {
                Check(rows.TryReserve(count),"Passage row growth refused an active contribution.");
                rows.Data[count*columns-1]=last;
            }
            var field=rows.Upload();
            Check(field.width==columns && field.height>=requestedRows && field.height<2*requestedRows &&
                ((Vector4)field.GetPixel(0,0)).Equals(first) &&
                ((Vector4)field.GetPixel(columns-1,requestedRows-1)).Equals(last),
                "Growth lost an existing crossing row, omitted the last row or allocated unused geometry.");
            Check(rows.TryReserve(deviceRows),"Passage row allocation rejected the device's last legal row.");
            rows.Data[deviceRows*columns-1]=last;
            var boundary=rows.Upload();
            Check(!rows.TryReserve(deviceRows+1) && rows.Texture==boundary && boundary.height==deviceRows &&
                ((Vector4)boundary.GetPixel(columns-1,deviceRows-1)).Equals(last),
                "Device overflow changed the last legal passage texture.");
            using var tooWide=new PassageTextureRows(1,deviceRows+1,"Invalid crossing texture width");
            Check(!tooWide.TryReserve(1) && tooWide.Data.Length==0 && tooWide.Texture==null,
                "Passage row allocation accepted a texture wider than the device allows.");
        }

        // Every seat can report every panel separately. Check the actual
        // point-loaded bytes at both ends and after losing the last grant.
        private static void ReportedShelter()
        {
            var saved=Shader.GetGlobalTexture(DeckShelter.RowsId);
            var bounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
            var cover=new DeckShelter(WideSurveySlots);
            var root=new GameObject("Reported shelter test");
            try
            {
                cover.Begin();
                cover.Add(Vector3.zero,Vector3.right,1);
                cover.Publish();
                Check(((Texture2D)Shader.GetGlobalTexture(DeckShelter.RowsId)).height==1,
                    "Unbuilt crossing opportunities allocated physical roof rows.");
                cover.Begin();
                // The first row of a new pose was gathered before an
                // invalid next section aborted publication. Poses now match.
                var retry=new Vector3(4,5,6);
                cover.Add(retry,Vector3.right,2);
                Reject<ArgumentException>(()=>cover.Add(retry,Vector3.zero,2));
                Check(cover.Pending && Shader.GetGlobalTexture(DeckShelter.RowsId)==null &&
                    Shader.GetGlobalVector(DeckShelter.BoundsId)==Vector4.zero,
                    "An interrupted report kept the outgoing seat's shelter.");
                cover.Begin();
                cover.Add(retry,Vector3.right,2);
                cover.Publish();
                Check(!cover.Pending && cover.Count==1 &&
                    ((Texture2D)Shader.GetGlobalTexture(DeckShelter.RowsId)).GetPixel(0,0)==new Color(retry.x,retry.y,retry.z,2),
                    "Unchanged bridge poses failed to republish after an interrupted gather.");
                cover.Begin();
                int limit=WideSurveySlots*ValleyCollapse.Sections;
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
            PassageRowAllocation();
            ReportedShelter();
            ReportedCrests();
            River(false);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyBurst()
        {
            CompareSweeps(false,true);
            River(true);
        }
    }
}
