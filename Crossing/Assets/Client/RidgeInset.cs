#nullable enable
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using static Crossing.RidgeLayout;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Only the public land plan and the roads to ALL legal aprons go in
        // the texture. Contacts, deposits and passage reports are drawn from
        // the current seat packet. Never paint a private choice into the cache.
        private readonly InsetMarks insetMarks=new();
        private readonly MarkerLayout insetNotes=new();
        private readonly HashSet<((int X,int Y) Outer,(int X,int Y) Inner)> fixedWorksLanes=new();
        private Texture2D? insetLand;
        private InsetLandKey insetKey;
        private bool insetLarge;
        private SurveyBounds insetBounds;
        private RidgeMap? insetSurvey;
        private readonly Vector2[] insetCorners = new Vector2[4];
        private static readonly Color SurveyLens=new Color32(177,228,255,255);
        private static readonly Color SurveyWater = new Color(.085f,.325f,.403f);
        // Shallow inland cuts must remain distinct from a blocked shoulder
        // and the muted marine chart at the compact survey scale.
        private static readonly Color SurveyShallows = new Color(.105f,.485f,.575f);
        private static readonly Color SurveyRidge = new Color(.085f,.16f,.195f);
        private static readonly Color SurveyRoad = new Color(.46f,.525f,.49f);

        private void ReleaseInset()
        {
            if (insetLand) Destroy(insetLand);
            ridge?.Survey.Forget();
            insetLand = null;
            insetKey = default;
            insetLarge = false;
            insetBounds = default;
            insetSurvey = null;
        }

        // One float step on a compact, right-aligned chart can span several
        // millimetres. Round only at the final screen or survey coordinate.
        internal static Vector2 InsetPoint(RidgeMap map, Rect box, int x, int y) =>
            new Vector2((float)(box.x + (x - (double)OriginX + map.Margin) * box.width / (2 * map.Margin)),
                (float)(box.y + (y - (double)map.Top) * box.height / (map.Bottom - map.Top)));

        // Actual snaps the drawn extent outwards at fractional scale. The
        // last painted pixel must still aim inside the survey.
        internal static Vector2Int InsetTarget(RidgeMap map, Rect box, Vector2 point)
        {
            // Use the same stored float endpoints as the projected corner.
            // A wider start+size intermediate can put that corner inside.
            var end=box.max;
            static int Offset(float at,float start,float size,float limit,int spanMm) =>
                at<=start ? 0 : at>=limit ? spanMm :
                    (int)System.Math.Round(((double)at-start)*spanMm/size);
            return new Vector2Int(OriginX-map.Margin+Offset(point.x,box.x,box.width,end.x,2*map.Margin),
                map.Top+Offset(point.y,box.y,box.height,end.y,map.Bottom-map.Top));
        }

        private static Vector2 InsetWorld(RidgeMap map,Rect box,Vector3 p) =>
            InsetPoint(map,box,OriginX+Mathf.RoundToInt(1000*p.x),map.MainY-Mathf.RoundToInt(1000*p.z));

        // Project the lens onto the horizontal plane of its aim. Raycasts
        // against units or structures would turn the outline into a sensor.
        internal static void InsetFootprint(RidgeMap map,Rect box,Camera lens,float altitude,Vector2[] corners)
        {
            for(int i=0;i<4;i++)
            {
                var ray=lens.ViewportPointToRay(new Vector3(i==1 || i==2 ? 1 : 0,i>=2 ? 1 : 0,0));
                float distance=ray.direction.y>=0 ? lens.farClipPlane :
                    Mathf.Clamp((altitude-ray.origin.y)/ray.direction.y,0,lens.farClipPlane);
                corners[i]=InsetWorld(map,box,ValleyScene.RayPoint(ray, distance));
            }
        }

        // Clip each span, not its corners. Clamping both far corners to
        // the rim would invent a visible edge when the lens covers the map.
        internal static bool ClipInset(Rect box,ref Vector2 a,ref Vector2 b)
        {
            float enter=0,exit=1;
            bool Axis(float start,float travel,float low,float high)
            {
                if(Mathf.Abs(travel)<.0001f) return start>=low && start<=high;
                float first=(low-start)/travel,last=(high-start)/travel;
                enter=Mathf.Max(enter,Mathf.Min(first,last));
                exit=Mathf.Min(exit,Mathf.Max(first,last));
                return enter<exit;
            }
            Vector2 d=b-a;
            if(!Axis(a.x,d.x,box.xMin,box.xMax) || !Axis(a.y,d.y,box.yMin,box.yMax)) return false;
            b=a+exit*d;
            a+=enter*d;
            return (b-a).sqrMagnitude>=1;
        }

        private void InsetView(RidgeMap map,Rect box)
        {
            if(Event.current.type!=EventType.Repaint) return;
            var scene=ridge!;
            InsetFootprint(map,box,scene.Lens,scene.CameraPath.SurveyCentre.y,insetCorners);
            // Landmarks must remain legible under the view outline. The
            // light blue trapezoid is the lens, white squares are selection.
            if((insetCorners[2]-insetCorners[0]).sqrMagnitude<18*18) return;
            for(int i=0;i<4;i++)
            {
                var a=insetCorners[i];
                var b=insetCorners[(i+1)%4];
                if(ClipInset(box,ref a,ref b)) Line(a,b,SurveyLens,1.5f);
            }
        }

        // One interval on both axes, in metres. Choose the first 1/2/5
        // interval with room for a short scale label. This is a ruler on
        // the public board extent, never an inference about hidden land.
        internal static int SurveyInterval(RidgeMap map,Rect box)
        {
            float metres=2*map.Margin*.001f*36/Mathf.Max(1,box.width);
            int decade=1;
            while(10*decade<metres) decade*=10;
            return metres<=decade ? decade : metres<=2*decade ? 2*decade :
                metres<=5*decade ? 5*decade : 10*decade;
        }

        private float SurveyGrid(RidgeMap map,Rect box,int metres)
        {
            float span=metres*1000f*box.width/(2*map.Margin);
            var grid=new Color(.42f,.65f,.75f,hudSettings.HighContrast ? .20f : .085f);
            var tick=new Color(.53f,.73f,.81f,.60f);
            for(float x=box.x+span;x<box.xMax-2;x+=span)
            {
                ui.Fill(new Rect(x,box.y,1,box.height),grid);
                ui.Fill(new Rect(x,box.y,1,4),tick);
                ui.Fill(new Rect(x,box.yMax-4,1,4),tick);
            }
            for(float y=box.y+span;y<box.yMax-2;y+=span)
            {
                ui.Fill(new Rect(box.x,y,box.width,1),grid);
                ui.Fill(new Rect(box.x,y,4,1),tick);
                ui.Fill(new Rect(box.xMax-4,y,4,1),tick);
            }
            return span;
        }

        // Camera motion is independent of scouting. The chevron follows
        // the actual projected forward vector, including a reversed orbit.
        internal static Vector2 SurveyHeading(Vector3 forward)=>new Vector2(forward.x,-forward.z).normalized;

        private void InsetAim(Rect box,Vector2 focus)
        {
            var ahead=SurveyHeading(ridge!.Lens.transform.forward);
            if(ahead!=Vector2.zero)
            {
                var side=new Vector2(-ahead.y,ahead.x);
                for(int sign=-1;sign<=1;sign+=2)
                {
                    var a=focus+ahead*10+side*(sign*4);
                    var b=focus+ahead*15;
                    if(ClipInset(box,ref a,ref b)) Line(a,b,SurveyLens,2);
                }
            }
            for(int sx=-1;sx<=1;sx+=2)
            for(int sy=-1;sy<=1;sy+=2)
            {
                Vector2 corner=focus+new Vector2(sx*7,sy*7);
                ui.Fill(new Rect(corner.x-(sx>0 ? 3 : 0),corner.y,4,1),SurveyLens);
                ui.Fill(new Rect(corner.x,corner.y-(sy>0 ? 3 : 0),1,4),SurveyLens);
            }
        }

        // Start from the public survey so a reported bridge, building or
        // remembered obstruction cannot leak into another seat's ground.
        internal static RidgeMap InsetGround(RidgeMap source)
        {
            var map=source.Survey;
            if(source.FreePlacement) map=map.WithSites(System.Array.Empty<RidgeSite>());
            return map.ClearedMask==source.ClearedMask ? map : map.WithClearings(source.ClearedMask);
        }

        // This texture samples Blocked on the neutral survey. Losing a
        // fixed crown leaves its stone, while felling a grove opens land.
        // The full seat mask still drives shroud, plants and target picks.
        internal readonly struct InsetLandKey
        {
            private readonly RidgeMap? survey;
            private readonly ulong groves;
            private readonly bool free;
            internal InsetLandKey(RidgeMap source)
            {
                survey=source.Survey;
                groves=source.ClearedMask>>RidgeFeature.Fixed;
                free=source.FreePlacement;
            }
            internal bool Matches(RidgeMap source) => source.SameSurvey(survey) &&
                free==source.FreePlacement && groves==(source.ClearedMask>>RidgeFeature.Fixed);
        }

        private void CacheSurvey(RidgeMap source)
        {
            if (insetLand && insetKey.Matches(source)) return;
            if (insetLand) Destroy(insetLand);
            var pixels=SurveyPixels(source,out int w,out int h);
            insetLand = new Texture2D(w,h,TextureFormat.RGBA32,false)
                { name="Ridge public survey", filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp };
            insetLand.SetPixels32(pixels);
            insetLand.Apply(false,true);
            insetKey=new InsetLandKey(source);
        }

        internal static Color32[] SurveyPixels(RidgeMap source,out int w,out int h)
        {
            // Use the original neutral survey even when the first frame we
            // paint happens to be after demolition. Paths below are public.
            var map = source.Survey;
            // Never cache a visible or remembered building in the shared
            // land texture. Retain the seat's observed woodland clearances.
            var ground=InsetGround(source);
            w = 2 * map.Margin / 1000;
            h = (map.Bottom-map.Top)/1000;
            int WireX(int col) => OriginX - map.Margin + col*1000 + 500;
            int WireY(int row) => map.Top + row*1000 + 500;
            var coast=map.Coast;
            var pixels = new Color32[w*h];
            int top = (h-1)*w;
            for (int col=0;col<w;col++)
            {
                int x = WireX(col);
                for (int row=0;row<h;row++)
                {
                    int y = WireY(row);
                    Color32 tint;
                    if (y<=coast.ShelfTop || Mathf.Abs(x-OriginX)>map.LandMargin)
                    {
                        if (coast.Wet(x,y))
                            tint=Color.Lerp(new Color(.14f,.45f,.495f),SurveyWater,
                                            coast.Depth(x,y)/(float)RidgeCoast.Draft*.28f);
                        else if (ground.Blocked(x,y)) tint=SurveyRidge;
                        else tint=Color.Lerp(new Color(.31f,.36f,.265f),new Color(.2f,.31f,.27f),
                            Mathf.InverseLerp(RidgeCoast.BankHeight,map.HighGround,coast.Grade(x,y)));
                    }
                    else if (map.RiverWet(x,y)) tint = SurveyShallows;
                    else if (ground.Blocked(x,y)) tint = SurveyRidge;
                    else
                    {
                        float grade = map.Grade(x,y) / (float)map.HighGround;
                        tint = Color.Lerp(new Color(.14f,.255f,.258f),new Color(.25f,.355f,.30f),grade);
                    }
                    pixels[top-row*w+col] = tint;
                }
            }
            return pixels;
        }

        // One chart for drawing, hit testing and inverse projection. A wide
        // coast must shrink vertically before it can cover a command or run
        // past the display. Tall maps keep a full-width compass and team row.
        private const float SurveyHeader=34, SurveyPad=8;
        internal static Rect SurveyChart(Rect frame,float aspect)
        {
            float width=frame.width-SurveyPad*2;
            float height=Mathf.Min(frame.height-SurveyHeader-SurveyPad,width/aspect);
            width=Mathf.Min(width,height*aspect);
            return new Rect(frame.center.x-width*.5f,frame.y+SurveyHeader,width,height);
        }

        private static float SurveyAspect(RidgeMap map)=>2f*map.Margin/(map.Bottom-map.Top);

        // Reserve the real command surfaces first. Try the requested side
        // and move only when a panel takes the space the chart needs. The
        // overview raises a low chart clear of the starting banks using the
        // public lens distance alone. No unit or event can move the map.
        internal static Rect SurveyFrame(float width,float bottom,float aspect,int percent,
            HudAnchor anchor,bool leftHanded,bool distant,bool large,MarkerLayout controls,
            Rect selection,Rect actions,Rect projects)
        {
            const float top=225; // Clear the Metal overlay and Watch controls.
            bool left=anchor==HudAnchor.UpperLeft || anchor==HudAnchor.LowerRight && leftHanded;
            bool upper=anchor!=HudAnchor.LowerRight || distant || large;
            float w=large ? Mathf.Clamp(2*SurveyPad+312*aspect,366,460) : 246*percent*.01f;
            float compactLimit=SurveyHeader+SurveyPad+306*percent*.01f;
            float limit=large ? 500 : compactLimit;
            float height=SurveyChart(new Rect(0,0,w,limit),aspect).yMax+SurveyPad;
            Rect Fit(bool west)
            {
                float x=west ? FieldMargin : width-FieldMargin-w;
                float low=top,high=bottom;
                void Avoid(Rect panel)
                {
                    if(panel.width<=0 || panel.x>=x+w+SurveyPad || panel.xMax<=x-SurveyPad ||
                        panel.y>=high+SurveyPad || panel.yMax<=low-SurveyPad) return;
                    float above=panel.y-SurveyPad-low,below=high-panel.yMax-SurveyPad;
                    if(above>=height && below>=height ? upper : above>=below)
                        high=panel.y-SurveyPad;
                    else low=panel.yMax+SurveyPad;
                }
                Avoid(selection);
                Avoid(actions);
                Avoid(projects);
                foreach(var panel in controls) Avoid(panel);
                float h=Mathf.Min(height,high-low);
                return h<=SurveyHeader+SurveyPad ? default : new Rect(x,upper ? low : high-h,w,h);
            }
            var preferred=Fit(left);
            // On wide screens an expanded chart can grow above the selected
            // card. Keep its chosen side even if the opposite side is taller.
            if(preferred.height>=Mathf.Min(height,compactLimit)) return preferred;
            var other=Fit(!left);
            return other.height>preferred.height ? other : preferred;
        }

        // A tall map needs a wider legend than chart. Only painted areas
        // exclude field gestures and labels, including at fractional scale.
        internal readonly struct SurveyBounds
        {
            internal readonly Rect Frame,Header,Body,Chart,Resize;
            internal SurveyBounds(Rect frame,float aspect,bool large)
            {
                Frame=frame;
                Header=new Rect(frame.x,frame.y,frame.width,SurveyHeader);
                Chart=SurveyChart(frame,aspect);
                Body=new Rect(Chart.x-SurveyPad,Chart.y,Chart.width+2*SurveyPad,Chart.height+SurveyPad);
                float w=large ? 88 : Mathf.Clamp(frame.width-150,60,76);
                Resize=new Rect(frame.xMax-w-4,frame.y+2,w,SurveyHeader-4);
            }

            internal void Reserve(FieldHud hud,MarkerLayout controls)
            {
                controls.Control(hud,Header);
                controls.Control(hud,Body);
            }

            internal void Surface(FieldHud hud,Color backing)
            {
                // A second layer behind the terrain would defeat the
                // requested opacity. Snap each rail inside the body hit.
                hud.Fill(Header,backing);
                hud.Fill(new Rect(Header.x,Header.y,Header.width,1),Rule);
                var pixels=hud.Actual(Chart);
                var trim=hud.Actual(Body);
                hud.FillPixels(Rect.MinMaxRect(trim.x,trim.y,pixels.x,pixels.yMax),backing);
                hud.FillPixels(Rect.MinMaxRect(pixels.xMax,trim.y,trim.xMax,pixels.yMax),backing);
                hud.FillPixels(Rect.MinMaxRect(trim.x,pixels.yMax,trim.xMax,trim.yMax),backing);
                hud.Block(Header);
                hud.Block(Body);
            }
        }

        private void ReserveInset(DuelView v,Rect projects)
        {
            var map=v.Layout;
            insetSurvey=map.Survey;
            // The Watch rail, timeline and its hover text are all left-aligned.
            // Keep this space stable while hovering and switching perspectives.
            var footer=watch==null ? ActionArea : new Rect(WatchLeft,ui.H-214,1066,214);
            bool large=insetLarge && !planning;
            var frame=SurveyFrame(ui.W,watch==null ? footer.yMax : ui.H-FieldMargin,SurveyAspect(map),
                hudSettings.MapPercent,hudSettings.MapAnchor,hudSettings.LeftHanded,
                ridge!.CameraPath.Distance>=map.Margin*.001f,large,ridgePins,
                watch==null ? SelectionArea : default,footer,projects);
            insetBounds=frame.width>0 ? new SurveyBounds(frame,SurveyAspect(map),large) : default;
            if(frame.width>0) insetBounds.Reserve(ui,ridgePins);
        }

        // Hit handlers and offscreen diagnostics read the same reservation.
        // Never report the old chart after a cut, a tab or a clean switch.
        private Rect InsetFrame(RidgeMap map) => crossingsOpen || painted is not (Sheet.Command or Sheet.Watch) ||
            !map.SameSurvey(insetSurvey) ? default : insetBounds.Frame;

        private static Rect InsetArm(Vector2 p,float size,bool vertical) => vertical ?
            new Rect(p.x-1,p.y-size*.5f,2,size) : new Rect(p.x-size*.5f,p.y-1,size,2);

        private void InsetTeam(Vector2 point,bool own,float size,Color? tint=null)
        {
            if (own) ui.Fill(Center(point,size),tint??Mint);
            else
            {
                ui.Fill(InsetArm(point,size,false),Coral);
                ui.Fill(InsetArm(point,size,true),Coral);
            }
        }

        // The survey above never owns private pixels. Compile the dots in
        // reverse painter order so only a later, opaque ink rectangle can
        // hide a dot. Keep every bearing and selection in its original slot.
        internal sealed class InsetMarks
        {
            internal readonly RidgeHudRows Rows=new();
            internal readonly List<(int Row,Vector2 Point,float Size,bool Selected,bool Paint)> Marks=new();
            private readonly HashSet<int> selection=new();
            private Rect area, pixels;
            private float scale;
            private bool ready, large, opaque;
            private ulong[] covered=System.Array.Empty<ulong>();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal int Projected { get; private set; }
#endif
            internal void Clear()
            {
                Rows.Clear();
                selection.Clear();
                System.Array.Clear(covered,0,covered.Length);
                Invalidate();
            }

            private void Invalidate()
            {
                Marks.Clear();
                ready=false;
            }

            // Forward Watch reads may arrive between repaints. Retire the
            // previous viewer immediately on a seek, lost grant or new session.
            internal void Transition(DuelView? prior,DuelView next,bool cut)
            {
                if(cut || prior==null || !prior.IsPublished || !next.IsPublished ||
                    !RidgeSelection.SameSession(prior,next)) Clear();
            }

            // Share the exact selection check with command totals. A changed
            // order within the set has no effect on report-ordered painting.
            internal bool Observe(DuelView view,HashSet<int> selected)
            {
                if(Rows.Report is { } prior) Transition(prior,view,false);
                if(Rows.Read(view)) Invalidate();
                if(!view.IsParticipantSeat(view.Seat)) { selection.Clear(); return true; }
                if(selection.SetEquals(selected)) return false;
                selection.Clear();
                foreach(int id in selected) selection.Add(id);
                Invalidate();
                return true;
            }

            // Reuse the opaque contact mask for captions without another
            // actor scan. Never mutate coverage during a clearance query.
            internal bool ClearForLabel(Rect ink) => ready && opaque && Contains(pixels,ink) &&
                Scan(ink,mark:false);

            // Integer pixel extents from FieldHud.Actual. Keep edge marks
            // outside the scratch rectangle and use no fixed display limit.
            private bool Scan(Rect ink,bool mark)
            {
                if(ink.x<pixels.x || ink.xMax>pixels.xMax || ink.y<pixels.y || ink.yMax>pixels.yMax) return true;
                int start=(int)(ink.x-pixels.x), end=start+(int)ink.width;
                int row=(int)(ink.y-pixels.y), bottom=row+(int)ink.height;
                int stride=((int)pixels.width+63)/64;
                bool visible=false;
                for(int x=start;x<end;)
                {
                    int width=System.Math.Min(64-(x&63),end-x);
                    ulong mask=(ulong.MaxValue>>(64-width))<<(x&63);
                    for(int y=row;y<bottom;y++)
                    {
                        ref ulong word=ref covered[y*stride+(x>>6)];
                        if(!mark)
                        {
                            if((word&mask)!=0) return false;
                            continue;
                        }
                        visible|=(word&mask)!=mask;
                        word|=mask;
                    }
                    x+=width;
                }
                return !mark || visible;
            }

            // Compare actual pixel bounds. Never elide an arm where
            // even a single snapped pixel extends beyond the ink.
            private static bool Contains(Rect outer,Rect inner) =>
                outer.x<=inner.x && outer.y<=inner.y && outer.xMax>=inner.xMax && outer.yMax>=inner.yMax;

            internal void Prepare(DuelView view,FieldHud hud,Rect box,float zoom,bool enlarged,bool solid)
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                Projected=0;
#endif
                if(ready && ReferenceEquals(Rows.Report,view) && box.Equals(area) && zoom==scale &&
                    enlarged==large && opaque==solid) return;
                Invalidate();
                if(!view.IsParticipantSeat(view.Seat) || view.IsPublished && !ReferenceEquals(Rows.Report,view))
                { Clear(); return; }
                area=box;
                scale=zoom;
                large=enlarged;
                opaque=solid;
                pixels=hud.Actual(box);
                if(solid)
                {
                    int words=checked((((int)pixels.width+63)/64)*(int)pixels.height);
                    if(covered.Length<words) covered=new ulong[words];
                    else System.Array.Clear(covered,0,words);
                }
                var map=view.Layout;
                for(int layer=0;layer<2;layer++)
                {
                    bool own=layer!=0;
                    var rows=Rows.Layer(own);
                    for(int j=rows.Count-1;j>=0;j--)
                    {
                        int i=rows[j];
                        var actor=view.Units[i];
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                        Projected++;
#endif
                        var position=actor.Kind==Hull.Dock ?
                            RidgeFleetView.FootprintCentre(map,actor) : (actor.X,actor.Y);
                        var at=InsetPoint(map,box,position.X,position.Y);
                        bool mobile=RidgeStats.Mobile(actor.Kind);
                        float size=mobile ? (large ? 4 : 3) : (large ? 8 : 6);
                        if(!own) size+=3;
                        bool selected=selection.Contains(actor.Id);
                        var ink=hud.Actual(Center(at,size+1));
                        bool paint=!solid || Scan(ink,mark:true);
                        if(!paint)
                            paint=view.Hostile(actor.Seat) ?
                                !Contains(ink,hud.Actual(InsetArm(at,size,false))) ||
                                !Contains(ink,hud.Actual(InsetArm(at,size,true))) :
                                !Contains(ink,hud.Actual(Center(at,size)));
                        if(paint || selected || !mobile)
                            Marks.Add((i,at,size,selected,paint));
                    }
                }
                ready=ReferenceEquals(Rows.Report,view);
            }
        }

        private void InsetBearing(DuelView report,Rect box,Contact actor,Vector2 at,bool own,bool chosen)
        {
            var map=report.Layout;
            bool mobile=RidgeStats.Mobile(actor.Kind);
            if(mobile && !chosen) return;
            var tint=chosen ? White : own ? Mint : Coral;
            float angle=ridge!.CameraPath.Bearing(report,actor)*Mathf.Deg2Rad;
            Vector2 forward=new Vector2(Mathf.Sin(angle),-Mathf.Cos(angle));
            Vector2 right=new Vector2(-forward.y,forward.x);
            if(!mobile)
            {
                var size=map.Scale.Site(actor.Kind);
                Vector2 side=right*(size.Width*box.width/(4f*map.Margin));
                Vector2 front=forward*(size.Depth*box.height/(2f*(map.Bottom-map.Top)));
                if(side.sqrMagnitude+front.sqrMagnitude<15 && !chosen) return;
                var a=at-side-front;
                var b=at-side+front;
                var c=at+side+front;
                var d=at+side-front;
                Stroke(a,b); Stroke(b,c); Stroke(c,d); Stroke(d,a);
                if(!chosen) return;
                at+=front;
            }
            Stroke(at+forward*4-right*3,at+forward*8);
            Stroke(at+forward*8,at+forward*4+right*3);
            void Stroke(Vector2 a,Vector2 b)
            {
                if(ClipInset(box,ref a,ref b)) Line(a,b,tint,1.3f);
            }
        }

        // A prospect is a public search tile, never a deposit or a hit target.
        // Discard it on discovery, including a dated or depleted reading.
        internal static bool InsetDeposit(DuelView view,int id,out (int Bank,int Type,int X,int Y) site) =>
            RidgeSelection.KnownPosition(view,id,out site) && view.Remaining[id]!=0;

        internal static bool InsetProspect(DuelView view,int id,Rect box,out Vector2 point)
        {
            point=default;
            if(!view.IsParticipantSeat(view.Seat) || view.KnownSeam(id) || !view.TryProspect(id,out var area)) return false;
            point=InsetPoint(view.Layout,box,area.X,area.Y);
            return true;
        }

        // A spaced ellipsis stays distinct from a contact, resource or route.
        // Snap the whole mark in device pixels so the gaps survive small HUDs.
        internal static Rect ProspectDots(Rect pixels,Vector2 point,float scale)
        {
            float dot=Mathf.Max(1,Mathf.Round(1.25f*scale));
            float width=5*dot;
            if(pixels.width<width || pixels.height<dot) return default;
            return new Rect(Mathf.Clamp(Mathf.Round(point.x*scale-width*.5f),pixels.x,pixels.xMax-width),
                Mathf.Clamp(Mathf.Round(point.y*scale-dot*.5f),pixels.y,pixels.yMax-dot),width,dot);
        }

        private bool InsetProspects(DuelView view,Rect box,Rect pixels,bool large)
        {
            bool any=false;
            float scale=Scale;
            Color tint=hudSettings.HighContrast ? White : new Color32(116,146,157,255);
            for(int i=0;i<view.Layout.SiteTotal;i++)
            {
                if(!InsetProspect(view,i,box,out var point)) continue;
                if(large)
                {
                    const int size=14;
                    point.x=Mathf.Clamp(point.x,box.x+size/2f,box.xMax-size/2f);
                    point.y=Mathf.Clamp(point.y,box.y+size/2f,box.yMax-size/2f);
                    var marker=Center(point,size);
                    ui.Fill(marker,Ink);
                    ui.Fit(marker,"?",size,Quiet,true,TextAnchor.MiddleCenter,minimum:10);
                    insetNotes.Add(marker);
                }
                else
                {
                    var dots=ProspectDots(pixels,point,scale);
                    if(dots.height==0) continue;
                    for(int j=0;j<3;j++)
                        ui.FillPixels(new Rect(dots.x+2*j*dots.height,dots.y,dots.height,dots.height),tint);
                }
                any=true;
            }
            return any;
        }

        private void InsetOre(Vector2 at,bool rare,float size,Color tint,bool observed)
        {
            // The diamond repeats the rare-material silhouette on the stock
            // bar. Keep a hollow centre on last reports.
            ui.Fill(Center(at,size+2),Ink);
            if(!rare)
            {
                ui.Edge(Center(at,size),tint,1);
                if(observed) ui.Fill(Center(at,2),tint);
            }
            else
            {
                var half=Vector2.one*(size*.35f);
                Line(at-half,at+half,tint,size*.7f);
                if(!observed) ui.Fill(Center(at,2),Ink);
            }
        }

        // A hollow broken footprint never registers a hit. It has no
        // contact, health, occupancy or selectable identity behind it.
        private void OldFootprint(Vector2 p,float radius)
        {
            float dash=radius*.45f;
            for(int dir=-1;dir<=1;dir+=2)
            for(int step=-1;step<=1;step++)
            {
                float across=step*radius*.76f-dash*.5f;
                ui.Fill(new Rect(p.x+across,p.y+dir*radius,dash,1.5f),Quiet);
                ui.Fill(new Rect(p.x+dir*radius,p.y+across,1.5f,dash),Quiet);
            }
        }

        private void LastReports(DuelView v,Rect box,bool large)
        {
            var scene=ridge!;
            var pointer=Pointer/Scale;
            foreach(var record in scene.Survey.Reports(v))
            {
                if(!record.Known || record.VisibleNow) continue;
                var dot=InsetPoint(v.Layout,box,record.X,record.Y);
                OldFootprint(dot,large?6:4);
                insetNotes.Add(Center(dot,large?14:10));
                var world=scene.Ground(record.X,record.Y);
                bool inFrame=ui.Project(scene.Lens,world,out var anchor) && ridgePins.Fits(Center(anchor,22));
                if(inFrame)
                {
                    OldFootprint(anchor,10);
                    ridgePins.Add(Center(anchor,22));
                }
                bool inspect=(pointer-dot).sqrMagnitude<=100;
                if(!inspect && (!inFrame || (pointer-anchor).sqrMagnitude>225)) continue;
                string age=RidgeExploration.Building.LastSeen(v.Tick,record.LastSeenTick);
                string label=$"{RidgeTitle(record.Kind,v.FactionOf(record.ObservedOwnerSeat))} · {age}";
                float width=Mathf.Min(300,ui.LabelWidth(label,16,true)+24);
                var tip=inspect ? new Rect(box.center.x-width*.5f,box.y-SurveyHeader-40,width,30) :
                    new Rect(anchor.x-width*.5f,anchor.y-50,width,30);
                tip.x=Mathf.Clamp(tip.x,MarkerArea.x,MarkerArea.xMax-width);
                if (!ridgePins.Fits(tip))
                {
                    tip.y=inspect ? box.yMax+18 : anchor.y+20;
                    if(!ridgePins.Fits(tip)) continue;
                }
                ridgePins.Add(tip);
                Plate(tip,Enamel);
                ui.Fit(tip,label,16,Snow,true,TextAnchor.MiddleCenter);
            }
        }

        // The compass and resize target have their own columns. Split only
        // the remaining space between the authorized seat and resource keys.
        internal static (Rect Own,Rect Foes) TeamLegend(Rect header,Rect resize,bool large)
        {
            const float gap=6;
            float start=header.x+4;
            float span=(resize.x-26-start)*(large ? .51f : 1);
            float own=(span-gap)*(large ? .5f : .45f);
            return (new Rect(start,header.y,own,header.height),
                new Rect(start+own+gap,header.y,span-gap-own,header.height));
        }

        private void InsetLegend(DuelView v,Rect header,Rect resize,bool large)
        {
            float row=header.center.y,left=header.x+4,north=resize.x-13;
            float span=north-13-left;
            var legend=TeamLegend(header,resize,large);
            float teams=legend.Foes.xMax-left;
            void Key(Rect seat,bool friendly,string title)
            {
                InsetTeam(new Vector2(seat.x+5,row),friendly,friendly ? 7 : 9);
                ui.Fit(new Rect(seat.x+12,row-13,seat.width-12,26),title,16,White);
            }
            Key(legend.Own,true,watch==null ? "You" : SeatName(v.Seat));
            Key(legend.Foes,false,v.SeatCount!=RidgeCapacity.PairedSeats ? "Foes" :
                watch==null ? "Rival" : SeatName(v.Hostile(0) ? 0 : 1));
            if(large)
            {
                float slot=(span-teams)*.5f;
                InsetOre(new Vector2(left+teams+6,row),false,7,White,true);
                ui.Fit(new Rect(left+teams+14,row-13,slot-14,26),"Alloy",16,White);
                InsetOre(new Vector2(left+teams+slot+6,row),true,7,Amber,true);
                ui.Fit(new Rect(left+teams+slot+14,row-13,slot-14,26),"Rare",16,White);
            }
            Line(new Vector2(north-4,row-4),new Vector2(north,row-11),Snow,1.5f);
            Line(new Vector2(north,row-11),new Vector2(north+4,row-4),Snow,1.5f);
            ui.Fit(new Rect(north-10,row-4,20,19),"N",13,Snow,true,TextAnchor.MiddleCenter,minimum:10);
        }

        private partial void DrawIncidentMarks(DuelView v,Rect box);

        // These are passive notes on a map, never a selection surface.
        // Make room for the camera, known deposits, passages and structures
        // before annotating a few high-value contacts. A dense area keeps
        // its original dots and precise camera target.
        private bool InsetClear(Rect note)
        {
            var padded=Rect.MinMaxRect(note.x-3,note.y-3,note.xMax+3,note.yMax+3);
            if(!insetNotes.Fits(note) || !insetMarks.ClearForLabel(ui.Actual(padded))) return false;
            for(int i=0;i<4;i++)
            {
                var a=insetCorners[i];
                var b=insetCorners[(i+1)%4];
                if(ClipInset(padded,ref a,ref b)) return false;
            }
            return true;
        }

        internal static Rect InsetTag(Vector2 at,float width,int side)
        {
            const float gap=23,height=21;
            return side switch
            {
                0=>new Rect(at.x+gap,at.y-height*.5f,width,height),
                1=>new Rect(at.x-gap-width,at.y-height*.5f,width,height),
                2=>new Rect(at.x-width*.5f,at.y-gap-height,width,height),
                3=>new Rect(at.x-width*.5f,at.y+gap,width,height),
                _=>new Rect((side&1)==0 ? at.x+16 : at.x-16-width,
                    side<6 ? at.y-16-height : at.y+16,width,height)
            };
        }

        private void InsetLabel(DuelView v,int index)
        {
            if(index<0) return;
            var mark=insetMarks.Marks[index];
            var actor=v.Units[mark.Row];
            string name=RidgeTitle(actor.Kind,v.FactionOf(actor.Seat));
            float width=ui.LabelWidth(name,15,true)+25;
            for(int side=0;side<8;side++)
            {
                Rect tag=InsetTag(mark.Point,width,side);
                if(!InsetClear(tag)) continue;
                var tint=v.Hostile(actor.Seat) ? Coral : ReportTint(v,actor.Seat);
                var edge=Vector2.Min(tag.max,Vector2.Max(tag.min,mark.Point));
                Vector2 direction=(edge-mark.Point).normalized;
                var from=mark.Point+direction*(mark.Size*.5f+4);
                var stem=Rect.MinMaxRect(Mathf.Min(from.x,edge.x)-1,Mathf.Min(from.y,edge.y)-1,
                    Mathf.Max(from.x,edge.x)+1,Mathf.Max(from.y,edge.y)+1);
                if(!insetMarks.ClearForLabel(ui.Actual(stem))) continue;
                insetNotes.Add(tag);
                insetNotes.Add(stem);
                Line(from,edge,tint,1);
                ui.Fill(tag,Ink);
                SignAt(Insignia(actor.Kind),new Vector2(tag.x+10,tag.center.y),19,tint);
                ui.Fit(new Rect(tag.x+20,tag.y,width-22,tag.height),name,15,tint,true);
                return;
            }
        }

        internal static string InsetState(bool fog,bool covered,int state) => !fog ? "Full map" :
            !covered ? "No sight report" : state switch
            {
                0=>"Unscouted", 1=>"Last seen", 2=>"In sight", _=>"Dark = unseen"
            };

        private void InsetKey(Rect box,int metres,float span,string state)
        {
            // A ruler is exactly one cell wide. On very narrow surveys
            // leave it out instead of misrepresenting distance.
            float width=ui.LabelWidth(state,15,false)+10;
            var key=new Rect(box.xMax-width-6,box.y+6,width,21);
            if(InsetClear(key))
            {
                ui.Fill(key,Ink);
                ui.Fit(key,state,15,Steel,align:TextAnchor.MiddleCenter);
                insetNotes.Add(key);
            }
            for(int corner=0;corner<4;corner++)
            {
                var ruler=new Rect((corner&1)==0 ? box.x+6 : box.xMax-6-span,
                    corner==0 || corner==3 ? box.y+6 : box.yMax-28,span,22);
                if(!InsetClear(ruler)) continue;
                ui.Fill(ruler,Ink);
                ui.Fill(new Rect(ruler.x,ruler.yMax-1,span,1),Steel);
                ui.Fill(new Rect(ruler.x,ruler.yMax-6,1,6),Steel);
                ui.Fill(new Rect(ruler.xMax-1,ruler.yMax-6,1,6),Steel);
                ui.Fit(new Rect(ruler.x,ruler.y,span,18),metres+" m",14,Snow,
                    align:TextAnchor.MiddleCenter);
                insetNotes.Add(ruler);
                break;
            }
        }

        private string? DrawInset(DuelView v)
        {
            if(!v.IsParticipantSeat(v.Seat)) { insetMarks.Clear(); return null; }
            var frame=InsetFrame(v.Layout);
            if(frame.width<=0) return null;
            var map = v.Layout;
            CacheSurvey(map);
            var box=insetBounds.Chart;
            bool large = insetLarge && !planning;
            var resize=insetBounds.Resize;
            var backing=Enamel;
            backing.a=hudSettings.Opacity(HudSurface.Map);
            insetBounds.Surface(ui,backing);
            InsetLegend(v,insetBounds.Header,resize,large);
            int code = map.Fingerprint, rev = v.ConfigRevision, seat = v.Seat, pov=watchPov;
            var survey=new HudTarget(seat,pov,code,large ? 1 : 0,rev);
            bool Fresh() => (CanCommand && CurrentSheet()==Sheet.Command || watch!=null && painted==Sheet.Watch) && !crossingsOpen &&
                view!=null && view.Seat==seat && watchPov==pov && view.Layout.Fingerprint==code &&
                view.ConfigRevision==rev && RidgeSelection.SameSession(v,view) &&
                InsetFrame(view.Layout)==frame && large==(insetLarge && !planning);
            Divider(resize);
            CommandKey(resize,large ? "Smaller" : "Larger","",()=>
            {
                if (!Fresh() || planning) return;
                insetLarge = !insetLarge;
                painted = Sheet.None;
            },enabled:!planning,binding:survey);
            ui.Block(box,()=>
            {
                if (!Fresh() || ridge==null || view==null) return;
                var point = InsetTarget(view.Layout,box,ui.PressPoint);
                ridge.CameraPath.SurveyFocus(point.x,point.y);
            },survey);
            if(ui.LayoutOnly) return null;
            // Keep the seat mask, icons and camera independent of the land
            // opacity. Unknown cells stay concealed even on a faint survey.
            var pixels=ui.Actual(box);
            var prior=GUI.color;
            GUI.color=new Color(prior.r,prior.g,prior.b,prior.a*backing.a);
            GUI.DrawTexture(pixels,insetLand!);
            GUI.color=prior;
            insetNotes.Begin(box,Scale);
            // Fixed tributary decks belong to the survey. Draw below the
            // seat mask and keep the existing field click target intact.
            foreach(ref readonly var deck in map.TidalSpans)
            {
                // Slot-backed steel is drawn only from this seat's report,
                // including surviving ends. Permanent spurs remain public.
                if (map.DeckSection(deck)>=0) continue;
                var from=InsetPoint(map,box,deck.X,deck.Y);
                var to=InsetPoint(map,box,deck.TX,deck.TY);
                float across=deck.X==deck.TX ? box.width/(2*map.Margin) : box.height/(map.Bottom-map.Top);
                float thickness=Mathf.Max(2,2*deck.HalfWidth*across);
                Line(from,to,SurveyRoad,thickness);
                float half=thickness*.5f;
                insetNotes.Add(Rect.MinMaxRect(Mathf.Min(from.x,to.x)-half,Mathf.Min(from.y,to.y)-half,
                    Mathf.Max(from.x,to.x)+half,Mathf.Max(from.y,to.y)+half));
            }
            bool fog=!v.IsAllSeatsObserver && v.Config.Fog;
            bool covered=ridge!.Survey.DrawOverlay(v,pixels);
            if(!covered && fog) ui.Fill(box,RidgeShroud.Unknown);
            // Keep indications beneath tactical information. Only the larger
            // map reserves room for individual search labels.
            bool prospect=InsetProspects(v,box,pixels,large);
            int metres=SurveyInterval(map,box);
            float pitch=SurveyGrid(map,box,metres);
            InsetView(map,box);
            ui.EdgePixels(pixels,Hair,1);
            var focus=InsetWorld(map,box,ridge.CameraPath.SurveyCentre);
            focus.x=Mathf.Clamp(focus.x,box.x+1,box.xMax-1);
            focus.y=Mathf.Clamp(focus.y,box.y+1,box.yMax-1);
            insetNotes.Add(Center(focus,30));
            LastReports(v,box,large);
            // A muted deck is the seat's last report, never a query into a
            // hidden current layout. Retain an actual gap for a closed route.
            for (int i=0;i<v.Passages.Length;i++)
            {
                var span = v.Passages[i];
                bool pending=span.Builder>0 && (span.Side==v.Seat || span.Seen);
                if(!span.Built && !pending && (!planning || PlannedEngineer(i)==0)) continue;
                var (west,east)=ReportedSpan(v,i);
                var from=InsetPoint(map,box,map.BridgeAnchor(i,0).X,west);
                var to=InsetPoint(map,box,map.BridgeAnchor(i,1).X,east);
                float thickness=Mathf.Max(2,box.height*2*span.ReportedClearance(v,i)/(map.Bottom-map.Top));
                insetNotes.Add(Rect.MinMaxRect(from.x,Mathf.Min(from.y,to.y)-thickness,
                    to.x,Mathf.Max(from.y,to.y)+thickness));
                var ink=span.Warning>0 ? Amber : span.Seen ? White : Quiet;
                if(span.Open) Line(from,to,ink,thickness);
                else
                {
                    // Keep the surveyed gap, enlarged only when too small
                    // to read at chart scale. Leave both ends visible.
                    float gap=2f*map.GapHalf(i)/(map.BridgeAnchor(i,1).X-map.BridgeAnchor(i,0).X);
                    float length=(to-from).magnitude;
                    float stub=.5f*(1-Mathf.Max(gap,Mathf.Min(.5f,thickness/Mathf.Max(1,length))));
                    Line(from,Vector2.Lerp(from,to,stub),ink,thickness);
                    Line(to,Vector2.Lerp(to,from,stub),ink,thickness);
                }
            }
            // Only fixed lanes have public end markings. A movable works
            // icon comes exclusively from this seat's current report.
            if(!map.FreePlacement)
            {
                fixedWorksLanes.Clear();
                foreach(int pad in map.Homelands)
                {
                    if(!map.TryCampusForHome(pad,0,out var outer) ||
                        !map.TryCampusForHome(pad,1,out var inner) ||
                        !fixedWorksLanes.Add((outer,inner))) continue;
                    Vector2 a = InsetPoint(map,box,outer.X,outer.Y);
                    Vector2 b = InsetPoint(map,box,inner.X,inner.Y);
                    insetNotes.Add(Center(a,14));
                    insetNotes.Add(Center(b,14));
                    Line(a,b,SurveyRoad,2);
                    ui.Edge(Center(a,large ? 12 : 8),Quiet);
                    ui.Edge(Center(b,large ? 12 : 8),Quiet);
                }
            }
            for(int side=0;side<v.SeatCount;side++)
            {
                var report=v.WorksFor(side);
                if(report.Phase!=SitePhase.None)
                {
                    var work=report.Point(map,side);
                    var pos=InsetPoint(map,box,work.X,work.Y);
                    insetNotes.Add(Center(pos,10));
                    InsetTeam(pos,!v.Hostile(side),large?9:6,ReportTint(v,side));
                    if(report.Health==0) ui.Fill(Center(pos,4),Ink);
                }
            }
            for (int i=0;i<map.SiteTotal;i++)
            {
                if(!InsetDeposit(v,i,out var site)) continue;
                var at = InsetPoint(map,box,site.X,site.Y);
                insetNotes.Add(Center(at,10));
                Color tint = IsRare(site.Type) ? Amber : White;
                if (map.WetNode(i)) tint=new Color(.53f,.9f,1);
                if(!v.Observed(i)) tint=Color.Lerp(Quiet,tint,.3f);
                InsetOre(at,IsRare(site.Type),large ? 7 : 5,tint,v.Observed(i));
            }
            // Bearings follow presentation motion, even while every map
            // position stays fixed. Paint in the original local-then-other order.
            insetMarks.Prepare(v,ui,box,Scale,large,GUI.enabled && GUI.matrix.Equals(Matrix4x4.identity));
            int pick=-1,atLens=-1,rival=-1,baseSite=-1,port=-1;
            float closest=16*16;
            for(int i=insetMarks.Marks.Count-1;i>=0;i--)
            {
                var (rowIndex,at,size,chosen,paint)=insetMarks.Marks[i];
                var actor=v.Units[rowIndex];
                bool friendly=!v.Hostile(actor.Seat);
                InsetBearing(v,box,actor,at,friendly,chosen && RidgeSelection.CanSelect(v,actor));
                if(chosen && actor.Seat==v.Seat) ui.Edge(Center(at,size+4),White);
                if(!paint) continue;
                ui.Fill(Center(at,size+1),Ink);
                InsetTeam(at,friendly,size,ReportTint(v,actor.Seat));
                if(chosen && actor.Seat==v.Seat) pick=i;
                if(!friendly) rival=i;
                if(actor.Seat==v.Seat && actor.Kind==Hull.Base) baseSite=i;
                if(actor.Seat==v.Seat && actor.Kind==Hull.Dock) port=i;
                float distance=(at-focus).sqrMagnitude;
                if(distance<closest) { closest=distance; atLens=i; }
            }
            bool hover=ui.Over(box);
            int state=-1;
            if(hover && covered && fog)
            {
                var aim=InsetTarget(map,box,Pointer/Scale);
                state=ridge.Survey.State(v,aim.x,aim.y);
            }
            string visibility=InsetState(fog,covered,state);
            if(Event.current.type==EventType.Repaint)
            {
                InsetKey(box,metres,pitch,visibility);
                InsetLabel(v,atLens);
                if(pick!=atLens) InsetLabel(v,pick);
                if(rival!=atLens) InsetLabel(v,rival);
                if(port!=atLens && port!=pick) InsetLabel(v,port);
                if(baseSite!=atLens && baseSite!=pick) InsetLabel(v,baseSite);
            }
            DrawIncidentMarks(v,box);
            InsetAim(box,focus);
            if(!hover) return null;
            if(prospect) return large ? $"{visibility}   ·   ? marks a search area. Click to look." :
                $"{visibility}   ·   Dots mark search areas. Click to look.";
            return covered && fog ? $"{visibility}   ·   Click to look. Broken outlines mark last sightings." :
                $"{visibility}   ·   Click to look.";
        }
    }
}
