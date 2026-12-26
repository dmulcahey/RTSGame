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
        private Texture2D? insetLand;
        private int insetCode;
        private ulong insetCleared;
        private bool insetLarge, insetFree, insetScaled;
        private readonly Vector2[] insetCorners = new Vector2[4];
        private static readonly Color SurveyWater = new Color(.085f,.325f,.403f);
        private static readonly Color SurveyRidge = new Color(.085f,.16f,.195f);
        private static readonly Color SurveyRoad = new Color(.46f,.525f,.49f);

        private void ReleaseInset()
        {
            if (insetLand) Destroy(insetLand);
            ridge?.Survey.Forget();
            insetLand = null;
            insetLarge = false;
        }

        private static Vector2 InsetPoint(RidgeMap map, Rect box, int x, int y) =>
            new Vector2(box.center.x + box.width * ((x - OriginX) / (2f * map.Margin)),
                box.y + box.height * ((y - map.Top) / (float)(map.Bottom - map.Top)));

        private static Vector2Int InsetTarget(RidgeMap map, Rect box, Vector2 point) =>
            new Vector2Int(OriginX + Mathf.RoundToInt(2f * map.Margin * ((point.x - box.center.x) / box.width)),
                map.Top + Mathf.RoundToInt((map.Bottom - map.Top) * ((point.y - box.y) / box.height)));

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
            // At close inspection the four permanent aim marks suffice.
            if((insetCorners[2]-insetCorners[0]).sqrMagnitude<18*18) return;
            var tint=new Color(.88f,.96f,1,.60f);
            for(int i=0;i<4;i++)
            {
                var a=insetCorners[i];
                var b=insetCorners[(i+1)%4];
                if(ClipInset(box,ref a,ref b)) Line(a,b,tint,1.5f);
            }
        }

        private void CacheSurvey(RidgeMap source)
        {
            if (insetLand && insetCode == source.Fingerprint && insetCleared==source.ClearedMask &&
                insetFree == source.FreePlacement && insetScaled==source.WorldScale) return;
            insetScaled=source.WorldScale;
            if (insetLand) Destroy(insetLand);
            // Use the original neutral survey even when the first frame we
            // paint happens to be after demolition. Paths below are public.
            var map = source.Survey;
            // Never cache a visible or remembered building in the shared
            // land texture. Retain the seat's observed woodland clearances.
            var ground = source.FreePlacement ? source.WithSites(System.Array.Empty<RidgeSite>()) : source;
            int w = 2 * map.Margin / 1000, h = (map.Bottom-map.Top)/1000;
            var coast=map.Coast;
            var pixels = new Color32[w*h];
            int top = (h-1)*w;
            for (int col=0;col<w;col++)
            {
                int x = OriginX - map.Margin + col*1000 + 500;
                for (int row=0;row<h;row++)
                {
                    int y = map.Top + row*1000 + 500;
                    Color32 tint;
                    if (coast!=null && (y<=coast.ShelfTop || map.Flanks && Mathf.Abs(x-OriginX)>map.LandMargin))
                    {
                        if (coast.Wet(x,y))
                            tint=Color.Lerp(new Color(.14f,.45f,.495f),SurveyWater,
                                            coast.Depth(x,y)/(float)RidgeCoast.Draft*.28f);
                        else if (ground.Blocked(x,y)) tint=SurveyRidge;
                        else tint=Color.Lerp(new Color(.31f,.36f,.265f),new Color(.2f,.31f,.27f),
                            Mathf.InverseLerp(RidgeCoast.BankHeight,RidgeMap.ShelfRise,coast.Grade(x,y)));
                    }
                    else if (Mathf.Abs(x-OriginX) <= Bank && y >= map.Top) tint = SurveyWater;
                    else if (ground.Blocked(x,y)) tint = SurveyRidge;
                    else
                    {
                        float grade = map.Grade(x,y) / (float)(FirstRise + FinalRise);
                        tint = Color.Lerp(new Color(.14f,.255f,.258f),new Color(.25f,.355f,.30f),grade);
                    }
                    pixels[top-row*w+col] = tint;
                }
            }
            // SetPixels32 coordinates begin at bottom left. Map Y grows south.
            var area = new Rect(0,0,w,h);
            for (int side=0;side<RidgeMap.Banks;side++)
            foreach (var (x,y,tx,ty) in (source.FreePlacement ? source : map).Roads(side))
            {
                var a = InsetPoint(map,area,x,y);
                var b = InsetPoint(map,area,tx,ty);
                int n = Mathf.Max(1,Mathf.CeilToInt((b-a).magnitude));
                for(int i=0;i<=n;i++)
                {
                    var pt = Vector2.Lerp(a,b,i/(float)n);
                    int col=(int)pt.x,row=(int)pt.y;
                    if ((uint)col<w && (uint)row<h && Mathf.Abs(col-w*.5f)>Bank*.001f)
                        pixels[top-row*w+col] = SurveyRoad;
                }
            }
            insetLand = new Texture2D(w,h,TextureFormat.RGBA32,false)
                { name="Ridge public survey", filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp };
            insetLand.SetPixels32(pixels);
            insetLand.Apply(false,true);
            insetCode = map.Fingerprint;
            insetCleared=source.ClearedMask;
            insetFree=source.FreePlacement;
        }

        // The overview puts the east starting bank in the lower right. Move
        // the chart clear of that bank using public lens distance only. Keep
        // the compact chart clear of the private plan, the large chart above
        // research, and both below the Metal overlay.
        private Rect InsetFrame(RidgeMap map)
        {
            bool large=insetLarge && !planning;
            if (map.Coastal)
            {
                // Tall surveys keep the compass and both team names in a
                // fixed-width banner. The actual map remains at true aspect.
                float banner=large ? 366 : 246;
                float limit=ui.H-FieldMargin-225;
                float shown=Mathf.Min(limit,large ? 500 : 348);
                float origin=large ? 225 : ridge!.CameraPath.Distance>=map.Margin*.001f ?
                    Mathf.Max(225,ui.H*.23f) : ui.H-FieldMargin-shown;
                return new Rect(ui.W-banner-FieldMargin,origin,banner,shown);
            }
            float w = large ? Mathf.Min(460,16+312*(2f*map.Margin)/(map.Bottom-map.Top)) : 246;
            float height = (w-16)*(map.Bottom-map.Top)/(2f*map.Margin);
            float bottom=large ? ActionArea.y-93 : ui.H-FieldMargin;
            float top=!large && ridge!.CameraPath.Distance>=map.Margin*.001f
                ? Mathf.Max(225,ui.H*.23f) : bottom-height-42;
            return new Rect(ui.W-w-FieldMargin,top,w,height+42);
        }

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
                if(!view.Player(view.Seat)) { selection.Clear(); return true; }
                if(selection.SetEquals(selected)) return false;
                selection.Clear();
                foreach(int id in selected) selection.Add(id);
                Invalidate();
                return true;
            }

            // Integer pixel extents from FieldHud.Actual. Keep edge marks
            // outside the scratch rectangle and use no fixed display limit.
            private bool Visible(Rect ink)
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
                        visible|=(word&mask)!=mask;
                        word|=mask;
                    }
                    x+=width;
                }
                return visible;
            }

            // Rounding the origin and ceiling the width at fractional scale
            // can move one arm a pixel beyond the ink. Never elide that pixel.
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
                if(!view.Player(view.Seat) || view.IsPublished && !ReferenceEquals(Rows.Report,view))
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
                        var position=map.WorldScale && actor.Kind==Hull.Dock ?
                            RidgeFleetView.FootprintCentre(map,actor) : (actor.X,actor.Y);
                        var at=InsetPoint(map,box,position.X,position.Y);
                        bool mobile=RidgeStats.Mobile(actor.Kind);
                        float size=mobile ? (large ? 4 : 3) : (large ? 8 : 6);
                        if(!own) size+=3;
                        bool selected=selection.Contains(actor.Id);
                        var ink=hud.Actual(Center(at,size+1));
                        bool paint=!solid || Visible(ink);
                        if(!paint)
                            paint=view.Hostile(actor.Seat) ?
                                !Contains(ink,hud.Actual(InsetArm(at,size,false))) ||
                                !Contains(ink,hud.Actual(InsetArm(at,size,true))) :
                                !Contains(ink,hud.Actual(Center(at,size)));
                        if(paint || selected || map.WorldScale && !mobile)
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

        private void InsetOre(Vector2 at,bool rare,float size,Color tint,bool observed)
        {
            // The diamond repeats the rare-material silhouette on the stock
            // bar. Keep a hollow centre on last reports.
            ui.Fill(Center(at,size+2),Ink);
            if(!rare) ui.Edge(Center(at,size),tint,observed && size>5 ? 2 : 1);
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
                if(!record.Known || record.Live) continue;
                var dot=InsetPoint(v.Layout,box,record.X,record.Y);
                OldFootprint(dot,large?6:4);
                var world=scene.Ground(record.X,record.Y);
                bool inFrame=ui.Project(scene.Lens,world,out var anchor) &&
                    anchor.y>116 && anchor.y<ui.H-165 && !box.Contains(anchor);
                if(inFrame)
                {
                    var mark=Center(anchor,22);
                    foreach(var pin in ridgePins)
                        if(pin.Overlaps(mark)) { inFrame=false; break; }
                    if(inFrame) OldFootprint(anchor,10);
                }
                bool inspect=(pointer-dot).sqrMagnitude<=100;
                if(!inspect && (!inFrame || (pointer-anchor).sqrMagnitude>225)) continue;
                var tip=new Rect(pointer.x-90,pointer.y-42,180,24);
                if(inspect)
                {
                    tip.y=box.y-64;
                    if (tip.y<225)
                    {
                        if (large) { tip.x=box.x-195; tip.y=box.y; }
                        else tip.y=box.yMax+10;
                    }
                }
                if(ui.Place(ref tip))
                {
                    string age=record.Tick<0 ? "last report" : $"seen {Mathf.Max(0,v.Tick-record.Tick)/Duel.Rate}s ago";
                    ui.Fill(tip,Panel);
                    ui.Text(tip,$"{RidgeTitle(record.Kind,v.FactionOf(record.Owner))} · {age}",14,Quiet,false,TextAnchor.MiddleCenter);
                }
            }
        }

        private string? DrawInset(DuelView v)
        {
            if(!v.Player(v.Seat)) { insetMarks.Clear(); return null; }
            var map = v.Layout;
            CacheSurvey(map);
            var frame = InsetFrame(map);
            var box = new Rect(frame.x+8,frame.y+34,frame.width-16,frame.height-42);
            float left = box.x, row = frame.y+17;
            if (map.Coastal)
            {
                box.width=box.height*(2f*map.Margin)/(map.Bottom-map.Top);
                box.x=frame.center.x-box.width*.5f;
            }
            bool large = insetLarge && !planning;
            ui.Surface(frame);
            InsetTeam(new Vector2(left+6,row),true,7);
            ui.Text(new Rect(left+16,row-12,41,24),watch==null ? "You" : SeatName(v.Seat),14,White);
            InsetTeam(new Vector2(left+61,row),false,9);
            ui.Text(new Rect(left+71,row-12,42,24),v.SeatCount!=RidgeCapacity.PairedSeats ? "Others" : watch==null ? "Rival" : SeatName(v.Hostile(0) ? 0 : 1),14,White);
            // A separate compass column keeps the arrow off both names and
            // clear of the terrain, even with the narrowest survey open.
            float north=frame.xMax-110;
            Line(new Vector2(north-4,row-4),new Vector2(north,row-10),Quiet,1.5f);
            Line(new Vector2(north,row-10),new Vector2(north+4,row-4),Quiet,1.5f);
            ui.Text(new Rect(north-9,row-4,18,18),"N",12,Quiet,true,TextAnchor.MiddleCenter);
            if (large)
            {
                InsetOre(new Vector2(left+128,row),false,7,White,true);
                ui.Text(new Rect(left+138,row-12,42,24),"Alloy",15,White);
                InsetOre(new Vector2(left+180,row),true,7,Amber,true);
                ui.Text(new Rect(left+190,row-12,36,24),"Rare",15,White);
            }
            int code = map.Fingerprint, rev = v.ConfigRevision, seat = v.Seat, pov=watchPov;
            var survey=new HudTarget(seat,pov,code,large ? 1 : 0,rev);
            bool Fresh() => (CanCommand && CurrentSheet()==Sheet.Command || watch!=null && painted==Sheet.Watch) && !crossingsOpen &&
                view!=null && view.Seat==seat && watchPov==pov && view.Layout.Fingerprint==code &&
                view.ConfigRevision==rev && InsetFrame(view.Layout)==frame;
            var resize=new Rect(frame.xMax-90,row-15,82,30);
            Divider(resize);
            CommandKey(resize,large ? "Smaller" : "Larger","",()=>
            {
                if (!Fresh() || planning) return;
                insetLarge = !insetLarge;
                painted = Sheet.None;
            },enabled:!planning,binding:survey);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // The inset surface already blocks this entire area. Offscreen
            // field gestures never enter the inset or issue a map action.
            if (ui.LayoutOnly) return null;
#endif
            GUI.DrawTexture(ui.Actual(box),insetLand!);
            if(!ridge!.Survey.DrawOverlay(v,ui.Actual(box)) && !v.PublicAudience && v.Config.Fog)
                ui.Fill(box,RidgeShroud.Unknown);
            InsetView(map,box);
            ui.Edge(box,Hair);
            LastReports(v,box,large);
            // A muted deck is the seat's last report, never a query into a
            // hidden current layout. Retain an actual gap for a closed route.
            for (int i=0;i<v.Passages.Length;i++)
            {
                var span = v.Passages[i];
                int y = ReportedBridgeY(v,i);
                if(map.FreeSpans)
                {
                    bool pending=span.Builder>0 && (span.Side==v.Seat || span.Seen);
                    if(!span.Built && !pending && (!planning || PlannedEngineer(i)==0)) continue;
                    var (west,east)=ReportedSpan(v,i);
                    var from=InsetPoint(map,box,OriginX-Bank,west);
                    var to=InsetPoint(map,box,OriginX+Bank,east);
                    float thickness=Mathf.Max(2,box.height*2*span.ReportedClearance(v)/(map.Bottom-map.Top));
                    var ink=span.Warning>0 ? Amber : span.Seen ? White : Quiet;
                    if(span.Open) Line(from,to,ink,thickness);
                    else
                    {
                        Line(from,Vector2.Lerp(from,to,.23f),ink,thickness);
                        Line(to,Vector2.Lerp(to,from,.23f),ink,thickness);
                    }
                    continue;
                }
                Vector2 a = InsetPoint(map,box,OriginX-Bank,y);
                Vector2 b = InsetPoint(map,box,OriginX+Bank,y);
                Color tint = span.Warning>0 ? Amber : span.Seen ? White : Quiet;
                float h = Mathf.Max(2,box.height*2*span.ReportedClearance(v)/(map.Bottom-map.Top));
                float stub = (b.x-a.x)*.23f;
                if (span.Open)
                    ui.Fill(new Rect(a.x,a.y-h*.5f,b.x-a.x,h),tint);
                else if (map.Wilds ? span.Built || span.Builder>0 : (RidgeMap.OriginalPassages & (1<<i))!=0 || span.LastSeen>=0)
                {
                    ui.Fill(new Rect(a.x,a.y-h*.5f,stub,h),tint);
                    ui.Fill(new Rect(b.x-stub,a.y-h*.5f,stub,h),tint);
                }
            }
            // Only legacy fixed lanes have public end markings. A movable
            // works icon comes exclusively from this seat's current report.
            for (int side=0;side<RidgeMap.Banks;side++)
            {
                if(map.Extended && !map.FreePlacement)
                {
                    var outer = map.Campus(side,0);
                    var inner = map.Campus(side,1);
                    Vector2 a = InsetPoint(map,box,outer.X,outer.Y);
                    Vector2 b = InsetPoint(map,box,inner.X,inner.Y);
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
                    var work=report.Point(map,v.BankOf(side));
                    var pos=InsetPoint(map,box,work.X,work.Y);
                    InsetTeam(pos,!v.Hostile(side),large?9:6,ReportTint(v,side));
                    if(report.Health==0) ui.Fill(Center(pos,4),Ink);
                }
            }
            for (int i=0;i<map.SiteTotal;i++)
            {
                if (!RidgeSelection.KnownNode(v,i) || v.Remaining[i]==0) continue;
                var site = map.Site(i);
                var at = InsetPoint(map,box,site.X,site.Y);
                Color tint = IsRare(site.Type) ? Amber : White;
                if (map.WetNode(i)) tint=new Color(.53f,.9f,1);
                if(!v.Observed(i)) tint=Color.Lerp(Quiet,tint,.3f);
                InsetOre(at,IsRare(site.Type),large ? 7 : 5,tint,v.Observed(i));
            }
            // Bearings follow presentation motion, even while every map
            // position stays fixed. Paint in the original local-then-other order.
            insetMarks.Prepare(v,ui,box,Scale,large,GUI.enabled && GUI.matrix.Equals(Matrix4x4.identity));
            for(int i=insetMarks.Marks.Count-1;i>=0;i--)
            {
                var (rowIndex,at,size,chosen,paint)=insetMarks.Marks[i];
                var actor=v.Units[rowIndex];
                bool friendly=!v.Hostile(actor.Seat);
                if(map.WorldScale) InsetBearing(v,box,actor,at,friendly,chosen && RidgeSelection.CanSelect(v,actor));
                if(chosen && actor.Seat==v.Seat) ui.Edge(Center(at,size+4),White);
                if(!paint) continue;
                ui.Fill(Center(at,size+1),Ink);
                InsetTeam(at,friendly,size,ReportTint(v,actor.Seat));
            }
            // White corner marks locate the camera's aim even on steep grades.
            var centre = ridge!.CameraPath.SurveyCentre;
            var focus = InsetWorld(map,box,centre);
            focus.x = Mathf.Clamp(focus.x,box.x+1,box.xMax-1);
            focus.y = Mathf.Clamp(focus.y,box.y+1,box.yMax-1);
            for (int sx=-1;sx<=1;sx+=2)
            for (int sy=-1;sy<=1;sy+=2)
            {
                Vector2 corner = focus+new Vector2(sx*7,sy*7);
                ui.Fill(new Rect(corner.x-(sx>0 ? 3 : 0),corner.y,4,1),White);
                ui.Fill(new Rect(corner.x,corner.y-(sy>0 ? 3 : 0),1,4),White);
            }
            ui.Block(box,()=>
            {
                if (!Fresh() || ridge==null || view==null) return;
                var point = InsetTarget(view.Layout,box,ui.PressPoint);
                ridge.CameraPath.SurveyFocus(point.x,point.y);
            },survey);
            return box.Contains(Pointer/Scale) ?
                "Click to look. Dark ground is unknown. Blue is explored. Broken outlines mark last sightings." : null;
        }
    }
}
