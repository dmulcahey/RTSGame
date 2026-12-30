#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Crossing.Editor
{
    // Use the actual page and submitted hit rectangles. A temporary profile
    // catches unintended writes to bindings and cross-profile Custom leaks.
    // Revisit the expected reading order when the player page changes.
    public static class RidgeHudSettingsTests
    {
        private enum Cell
        {
            Card, Immersive, Balanced, Command, HighContrast, Cinematic, Custom,
            Scale, MapSize, Contrast, Density, Corner, Reduced, Opacity, MapOpacity,
            Fade, Raise, Swap, Pin, Text, Back
        }
        private static void Check(bool ok,string reason)
        {
            if(!ok) throw new InvalidOperationException("HUD settings failed at "+reason);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Crossing-hud-"+Guid.NewGuid().ToString("N")));
            var desk=new GameObject("Solo launch controls");
            desk.SetActive(false);
            try
            {
                HeaderTargets();
                DistrictTargets();
                Ledger();
                BlockedJob();
                Exercise(dir.FullName);
                desk.AddComponent<DuelDesk>().CheckSoloPilot(dir.FullName,Check);
            }
            finally { UnityEngine.Object.DestroyImmediate(desk); dir.Delete(true); }
        }

        // These are map choices. Exercise the real menu hit regions without
        // generating a landscape for each press or inspecting a private draw.
        private static void DistrictTargets()
        {
            var ui=new FieldHud { LayoutOnly=true, Display=new RidgeHudSettings() };
            ui.Begin(default);
            int calls=0;
            int? requested=null;
            const int fewer=100,reset=296,more=485;
            void Click(int? districts,bool automatic,int x,bool enabled,int? expected=null)
            {
                ui.BeginLayout(1440,900,-Vector2.one);
                int before=calls;
                DuelDesk.DistrictControls(ui,46,333,districts,automatic,n=>{ calls++; requested=n; });
                var at=ui.Actual(new Rect(x,350,1,1)).center;
                Check(ui.Hit(at,true) && calls==before+(enabled?1:0) && (!enabled || requested==expected),
                    "district count, automatic reset or disabled target");
            }
            int min=RidgeCapacity.PairedSeats,max=RidgeMap.MaxHomelands;
            Check(DuelDesk.DistrictLabel(max,true).Contains("starts") &&
                DuelDesk.DistrictLabel(max,true)!=DuelDesk.DistrictLabel(max,false),"district mode hidden");
            Click(null,true,fewer,false);
            Click(null,true,more,false);
            Click(min,true,fewer,false);
            Click(min,true,reset,true,min);
            Click(min,true,more,true,min+1);
            Click(min,false,fewer,false);
            Click(min,false,reset,true);
            Click(min+1,false,fewer,true,min);
            Click(min+1,false,reset,true);
            Click(max-1,false,more,true,max);
            Click(max,false,more,false);
            Click(max,false,reset,true);
            Click(max,true,fewer,true,max-1);
            Click(max,true,reset,true,max);
            Click(max,true,more,false);
        }

        // The old two-line backing intercepted a strip of otherwise playable
        // ground above and below a single title. The same pixels must become
        // interactive again when the status returns. Never replay across it.
        private static void HeaderTargets()
        {
            var ui=new FieldHud { LayoutOnly=true, Display=new RidgeHudSettings() };
            var saved=new List<FieldHud.HitKey>();
            ui.BeginLayout(1920,1080,default);
            var slot=DuelDesk.ToolArea(DuelDesk.CommandTool.Operations,ui);
            var rail=new DuelDesk.HeaderControls(ui.W,false,ui.PixelScale);
            foreach(var original in new[]{slot,rail.Admin,rail.View,rail.Settings})
            {
                ui.BeginLayout(1920,1080,default);
                var scale=ui.PixelScale;
                var line=DuelDesk.HeaderLine(original,scale,ui.TextSize,false);
                var pixels=ui.Actual(line);
                Check(line.center==original.center && line.width==original.width && line.height<original.height &&
                    pixels.height>=32,"moved or undersized single-line target");
                Check(DuelDesk.HeaderLine(original,scale,115,false)==original &&
                    DuelDesk.HeaderLine(original,scale,100,true)==original &&
                    DuelDesk.HeaderLine(original,scale*.5f,100,false)==original,"lost detail or small target");
                var outside=pixels.center;
                outside.y=pixels.yMin-.5f;
                ui.Cell(original,()=>{});
                Check(ui.Hit(outside,false),"missing old full-height control");
                ui.BeginLayout(1920,1080,default);
                ui.Cell(line,()=>{});
                saved.Clear();
                ui.SaveHits(saved);
                Check(!ui.Hit(outside,false) && ui.Hit(outside+Vector2.up,false) &&
                    ui.Hit(pixels.max-Vector2.one*.5f,false) && !ui.Hit(pixels.max-Vector2.right*.5f,false),
                    "single line stole a field pixel or leaked its last hit");
                ui.BeginLayout(1920,1080,default);
                ui.Cell(original,()=>{});
                Check(ui.Hit(outside,false) && !ui.SameHit(saved,outside),"field click spilled into expanded tab");
            }
        }

        // A retained third site can outlive a policy reduction. In this
        // three-seat fixture 38 slots leave twelve per player. The HUD used
        // to offer a tenth mobile when nine plus three already filled them.
        // Exercise the actual viewer reduction without a population run.
        internal static void SharedClaims()
        {
            var profile=RidgeCapacity.Resolve(16,3);
            var players=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:2,control:2),
                new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,1,Side.Custodians,RidgeController.Human));
            var basis=profile.Settings();
            Check(basis.TrySet(RidgeConfig.IndexOf("capacity"),10,out var sized),"mobile allowance");
            Check(sized.TrySet(RidgeConfig.IndexOf("siteLimit"),2,out var rules),"site allowance");
            var members=new List<Contact>();
            void Add(Hull kind,int seat=0) =>
                members.Add(new Contact { Seat=seat,Id=members.Count+1,Health=1,Kind=kind });
            Add(Hull.Base);
            Add(Hull.Depot);
            Add(Hull.Tower);
            members[2].BuildTicks=1;
            for(int i=0;i<7;i++) Add(Hull.Worker);
            Add(Hull.Worker,1);
            Add(Hull.Depot,1);
            members[0].Jobs=new[]{new Job { Id=20,Kind=Hull.Worker }};
            var view=new DuelView { Seat=0,Config=rules,Layout=RidgeMap.Reference.WithScale(RidgeScale.Default.WithProfile(profile)),
                Units=members.ToArray(),Residents=new[]{new Resident { Id=21,Host=1,Kind=Hull.Worker,Health=1 }} }
                .WithRoster(players);
            var retained=new RidgeSeatOverview(view).Roster;
            Check(retained.MobileLimit!=view.Config.Capacity && retained.Occupied==9 &&
                DuelDesk.UnitLedger(retained)==("Units · cap full","8/9") &&
                DuelDesk.SiteLedger(retained)=="Shared sites 3/2","paid, housed, shared and allied slots");
            members.RemoveAt(2);
            view.Units=members.ToArray();
            var reopened=new RidgeSeatOverview(view).Roster;
            Check(DuelDesk.UnitLedger(reopened)==("Units","8/10") &&
                DuelDesk.SiteLedger(reopened)=="Shared sites 2/2","released foundation");
        }

        // Staged owner-only report. Real roster construction counts residents
        // as live and paid jobs as reserved. A full roster is not all live.
        private static void Ledger()
        {
            SharedClaims();
            var slot=RidgeConfig.IndexOf("capacity");
            Check(RidgeConfig.Standard.TrySet(slot,RidgeConfig.Setting(slot).Min,out var config),"small roster");
            int limit=config.Capacity;
            var members=new Contact[limit-1];
            for(int i=0;i<members.Length;i++)
                members[i]=new Contact { Seat=0,Id=i+1,Health=1,Kind=Hull.Worker };
            members[0].Kind=Hull.Base;
            var view=new DuelView { Seat=0, Config=config, Units=members,
                Residents=new[]{new Resident { Id=limit,Host=1,Kind=Hull.Worker,Health=1 }} }.PairedView();
            var open=DuelDesk.UnitLedger(RidgeRecruitment.From(view));
            members[0].Jobs=new[]{new Job { Id=limit+1,Kind=Hull.Worker }};
            view.Units=members;
            var full=DuelDesk.UnitLedger(RidgeRecruitment.From(view));
            Check(open.Label=="Units" && open.Value==$"{limit-1}/{limit}" &&
                full.Label=="Units · cap full" && full.Value==open.Value,"live and reserved places");
            string ore=DuelDesk.StockAmount(999999,7);
            Check(ore=="999999.07" && DuelDesk.StockAmount(0,0)=="0","exact stock");

            var hud=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            hud.Begin(default);
            bool dropped=false,wrapped=false,shared=false;
            foreach(var (width,height) in new[]{(640,480),(720,405),(960,540),(1440,900),(1920,1080),(3840,2160)})
            foreach(int type in new[]{100,150})
            {
                hud.TextSize=type;
                hud.BeginLayout(width,height,default);
                // The old rule hid the caption as soon as either number grew.
                dropped|=hud.LabelWidth("Forces",15,false)+7+hud.LabelWidth("10 / 128",18,true)>158-40;
                void CheckLine(float span,string label,string amount,bool compact=false)
                {
                    var area=DuelDesk.HeaderLine(new Rect(66,14,span,38),hud.PixelScale,type,false);
                    var line=new DuelDesk.StockLine(hud,area,label,amount,compact);
                    wrapped|=line.Stacked;
                    var name=hud.Actual(line.Caption);
                    var value=hud.Actual(line.Amount);
                    var sign=hud.Actual(line.Symbol);
                    var frame=hud.Actual(area);
                    bool Inside(Rect box)=>box.width>0 && box.height>0 && box.x>=frame.x && box.y>=frame.y &&
                        box.xMax<=frame.xMax && box.yMax<=frame.yMax;
                    Check(Inside(name) && Inside(value) && (line.Symbol.width==0 || Inside(sign)) && !name.Overlaps(value) &&
                        !sign.Overlaps(name) && !sign.Overlaps(value) &&
                        hud.LabelWidth(label,10,false)<=line.Caption.width && hud.LabelWidth(amount,10,line.Bold)<=line.Amount.width,
                        $"ledger fit {label} {amount} at {width}, type {type}");
                }
                CheckLine(133,"Alloy","310");
                CheckLine(126,"Rare",ore);
                CheckLine(158,"Units","10/128");
                CheckLine(158,full.Label,"49999/50000");
                CheckLine(128,"Queued","50000");
                CheckLine(113,"Idle PgDn","12500");
                if(DuelDesk.CompactStrip(hud))
                {
                    var strip=new DuelDesk.LedgerFields(hud,false,false);
                    CheckLine(strip.Rare.width,"Rare",ore,true);
                    CheckLine(strip.Units.width,full.Label,"49999/50000",true);
                    CheckLine(strip.Idle.width,"Idle","12500",true);
                }
                var alert=DuelDesk.QueueAlert(hud,120,12345,25000);
                Check(alert.Heading.StartsWith("#12345") && (alert.Reserved??alert.Heading).Contains("25000") &&
                    hud.LabelWidth(alert.Heading,10,false)<=120,"queue count or owner");
                if(alert.Reserved!=null)
                {
                    shared=true;
                    CheckLine(158,alert.Reserved,"25000/50000");
                }
                foreach(bool blocked in new[]{false,true})
                    Check(hud.LabelWidth(DuelDesk.QueueIssue(hud,120,blocked),10,true)<=120,"queue issue");
            }
            Check(dropped && wrapped && shared,"ledger negative and wrap controls");
        }

        // Staged owner report. A paid dock hold used to read like the
        // moving guard's result after reselection. Exercise the same seat
        // reduction, job lookup and snapped plate used on the command desk.
        private static void BlockedJob()
        {
            var guard=new Contact { Seat=0,Id=7,Kind=Hull.Patrol,Health=1,State=Work.Move };
            var dock=new Contact { Seat=0,Id=9,Kind=Hull.Dock,Health=1,State=Work.Blocked,Queued=1,
                Jobs=new[]{new Job { Id=12,Kind=Hull.Skimmer,Alloy=100,Rare=6 }} };
            var view=new DuelView { Seat=0,Config=RidgeConfig.Standard,Units=new[]{guard,dock} }.PairedView();
            var hold=new RidgeSeatOverview(view).Blocked;
            var line=DuelDesk.LiveOrderLine(view,hold,guard,out string remedy);
            Check(line!=null && line.StartsWith("Dock #9") && line.Contains("Blocked") &&
                line.Contains("1 queued") && line.Contains("job #12") && line.Contains("paid 100 alloy, 6 rare") &&
                !line.Contains("#7") && remedy.Contains("Departure held") && remedy.Contains("cancel the job"),
                "blocked job lost owner, cost or recovery");
            Check(DuelDesk.LiveOrderLine(view,null,guard,out _)==null,"moving guard claimed a job");
            var foreign=new DuelView { Seat=1,Config=RidgeConfig.Standard,Units=new[]{guard,dock} }.PairedView();
            Check(DuelDesk.LiveOrderLine(foreign,hold,guard,out var why)==null && why=="","foreign job shown");
            var ui=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            ui.Begin(default);
            foreach(var (width,height,type) in new[]{(1920,1080,100),(1440,900,150),(720,405,100)})
            {
                ui.TextSize=type;
                ui.BeginLayout(width,height,default);
                var tasks=new DuelDesk.ActionPalette(ui,0,0,null,"",false);
                var area=new Rect(0,0,tasks.Band.width,tasks.Band.y);
                var warning=DuelDesk.WarningBand(ui,area,line!,remedy);
                var pixels=ui.Actual(warning);
                var row=ui.Actual(tasks.Band);
                ui.Block(warning);
                Check(pixels.x>=row.x && pixels.xMax<=row.xMax && pixels.yMax<row.y &&
                    ui.Hit(pixels.center,false) && !ui.Hit(new Vector2(pixels.center.x,pixels.yMax),false),
                    "hold backing crossed into a task or blocked its gutter");
            }
        }

        // A field click left over from the narrower strip must never
        // activate a control on the expanded layout. Check the same gap
        // against the production marker reservations and the snapped hits.
        private static void HeaderGaps(FieldHud hud,int width,int height)
        {
            var settings=hud.Display!;
            bool compact=width>=960 && hud.TextSize==100 && !settings.HighContrast &&
                !settings.Pinned && settings.Density!=HudDensity.Detailed;
            var strip=new DuelDesk.LedgerFields(hud,false,false);
            var stalled=new DuelDesk.LedgerFields(hud,false,true);
            var full=new DuelDesk.LedgerFields(hud,true,false);
            Check(DuelDesk.CompactStrip(hud)==compact && !DuelDesk.CompactStrip(hud,true) &&
                (strip.Area.width<full.Area.width)==compact && strip.Badge.x>strip.Area.xMax &&
                strip.Split==compact && !full.Split && stalled.Split==compact &&
                strip.Supplies.x==strip.Area.x && strip.Supplies.xMax==strip.Rare.xMax &&
                strip.Supplies.xMax==stalled.Supplies.xMax && strip.Units.x==stalled.Units.x &&
                strip.Badge.xMax<=DuelDesk.CompanySlot.xMax && full.Badge==DuelDesk.CompanySlot &&
                strip.Queue.x==stalled.Queue.x && strip.Queue.width==full.Queue.width &&
                strip.Queue.xMax==strip.Idle.x && strip.Idle.xMax==strip.Area.xMax,
                $"ledger or queue jumped {width}/{hud.TextSize}");
            if(!compact) return;
            var crossing=DuelDesk.ToolArea(DuelDesk.CommandTool.Crossings,hud);
            var tactics=DuelDesk.ToolArea(DuelDesk.CommandTool.Tactics,hud);
            var field=new Rect(0,0,hud.W,hud.H);
            var markers=new DuelDesk.MarkerLayout();
            markers.Begin(field,hud.PixelScale);
            DuelDesk.ReserveTools(markers,hud,false);
            markers.EndControls();
            var free=new Rect((crossing.xMax+tactics.x)*.5f,crossing.center.y,2,2);
            var left=hud.Actual(crossing);
            var right=hud.Actual(tactics);
            var gap=hud.Actual(free).center;
            var retired=hud.Actual(full.Idle).center;
            strip.Block(hud);
            // A solid parent used to cover the entire ledger. The new field
            // seam must stop precisely at each device edge, even on a stall.
            var supplies=hud.Actual(strip.Supplies);
            var units=hud.Actual(strip.Units);
            var seam=new Vector2((supplies.xMax+units.x)*.5f,units.center.y);
            Check(supplies.xMax<units.x && hud.Actual(strip.Area).Contains(seam) && !hud.Hit(seam,false) &&
                hud.Hit(new Vector2(supplies.xMax-.5f,seam.y),false) &&
                hud.Hit(new Vector2(units.x+.5f,seam.y),false),$"materials intercepted the seam at {width}");
            foreach(DuelDesk.CommandTool tool in Enum.GetValues(typeof(DuelDesk.CommandTool)))
            {
                var slot=DuelDesk.ToolArea(tool,hud);
                bool status=(int)tool>=(int)DuelDesk.CommandTool.Tactics;
                var face=DuelDesk.HeaderTarget(hud,slot,status);
                Check(status ? face==slot : face.y>strip.Area.yMax && face.yMax<=slot.yMax,
                    "navigation obscured balances or moved a live status");
                hud.Cell(face,()=>{});
            }
            var saved=new List<FieldHud.HitKey>();
            hud.SaveHits(saved);
            Check(markers.OnField(free) && !markers.OnField(crossing) && !markers.OnField(tactics) &&
                !hud.Hit(gap,false) && !hud.Hit(retired,false) && hud.Hit(hud.Actual(strip.Idle).center,false) &&
                hud.Hit(new Vector2(left.xMax-.5f,gap.y),false) && hud.Hit(new Vector2(right.x+.5f,gap.y),false),
                $"strip claimed field or missed an edge at {width}");
            hud.BeginLayout(width,height,default);
            full.Block(hud);
            Check(hud.Hit(seam,false) && !hud.SameHit(saved,seam),
                "press on the field carried across a full ledger");
            hud.Cell(DuelDesk.ToolArea(DuelDesk.CommandTool.Crossings,hud,true),()=>{});
            Check(hud.Hit(gap,false) && hud.Hit(retired,false) && !hud.SameHit(saved,gap) &&
                !hud.SameHit(saved,retired),$"field press became an action at {width}");
        }

        // A short balance used to land beside the next resource mark.
        // Check the native distances and the actual warning focus allowance
        // on every panel scale. Keep the separate long-value wrap controls.
        private static void HeaderPairs(FieldHud hud)
        {
            bool detached=false;
            foreach(int width in new[]{640,960,1440,1920})
            foreach(int type in new[]{100,115,130,150})
            {
                hud.TextSize=type;
                int height=width==640 ? 480 : width*9/16;
                hud.BeginLayout(width,height,default);
                HeaderGaps(hud,width,height);
                float scale=hud.PixelScale;
                // "Pick supply" reached the last painted row on the narrow
                // command strip. Reserve at least one real pixel below it.
                const DuelDesk.CommandTool works=DuelDesk.CommandTool.Works;
                var target=hud.Actual(DuelDesk.ToolArea(works,hud));
                var detail=hud.Actual(DuelDesk.ToolText(works,hud).Detail);
                bool ClearBottom(Rect line)=>line.yMax<=target.yMax-1;
                var flush=detail;
                flush.y=target.yMax-flush.height;
                Check(ClearBottom(detail) && !ClearBottom(flush),$"Works lower edge at {width}, type {type}");
                Rect Slot(int x,int w)=>new Rect(x,14,w,38);
                var queue=Slot(483,128);
                var cap=DuelDesk.QueueHeading(queue,scale);
                var frame=hud.Actual(queue);
                var text=hud.Actual(cap);
                float margin=FieldHud.StackRail(scale)+1;
                var warning=DuelDesk.QueueAlert(hud,cap.width,12345,25000);
                Check(text.x>=frame.x+margin && text.xMax<=frame.xMax-margin &&
                    warning.Heading.StartsWith("#12345") && (warning.Reserved??warning.Heading).Contains("25000") &&
                    hud.LabelWidth(warning.Heading,10,false)<=cap.width &&
                    hud.LabelWidth(DuelDesk.QueueIssue(hud,cap.width,false),10,true)<=cap.width,
                    $"queue focus or status at {width}, type {type}");
                // The camera sight can yield to its name. Neither can touch
                // the active keyboard rule or take a different input target.
                if(scale>=1 && DuelDesk.CompactStrip(hud))
                {
                    void Locate(string label,int span)
                    {
                        var slot=DuelDesk.ToolArea(works,hud);
                        slot.width=span;
                        var parts=DuelDesk.LocateLabel(hud,slot,label);
                        var face=hud.Actual(parts.Face);
                        var caption=hud.Actual(parts.Text);
                        var icon=hud.Actual(parts.Icon);
                        Check(face.yMax<=hud.Actual(FieldHud.CellRule(slot,false)).y &&
                            face.x>=hud.Actual(slot).x && face.xMax<=hud.Actual(slot).xMax &&
                            caption.x>=face.x && caption.xMax<=face.xMax && !caption.Overlaps(icon) &&
                            hud.LabelWidth(label,13,true)<=parts.Text.width,
                            $"incident camera label escaped {label} at {width}");
                        var ample=DuelDesk.LocateLabel(hud,DuelDesk.ToolArea(works,hud),label);
                        Check(ample.Icon.width>0 && ample.Icon.xMax<ample.Text.x,
                            "camera sight missing with room for the full name");
                        var narrow=slot;
                        narrow.width=ample.Text.width+(slot.width-parts.Face.width);
                        var small=DuelDesk.LocateLabel(hud,narrow,label);
                        Check(small.Icon==default && small.Text==small.Face,
                            "camera sight displaced a constrained label");
                    }
                    Locate("Look",66);
                    Locate("Top alert",93);
                }
                if(width<960) continue;
                void Pair(Rect slot,string label,string amount,bool compact=false)
                {
                    var line=new DuelDesk.StockLine(hud,DuelDesk.HeaderLine(slot,scale,type,false),label,amount,compact);
                    var icon=hud.Actual(line.Symbol);
                    var value=hud.Actual(line.Amount);
                    var name=hud.Actual(line.Caption);
                    bool Joined(Rect a,Rect b)=>a.xMax<b.x && b.x-a.xMax<=Mathf.Ceil(5*scale);
                    float prior=slot.width-5-hud.LabelWidth(amount,20,true)-(5+21+4+hud.LabelWidth(label,15,false));
                    detached|=prior>21;
                    Check(!line.Stacked && line.Bold && Joined(icon,value) && Joined(value,name) &&
                        hud.LabelWidth(amount,18,true)<=line.Amount.width && hud.LabelWidth(label,15,false)<=line.Caption.width,
                        $"detached {amount} {label} at {width}, type {type}");
                }
                Pair(Slot(66,133),"Alloy","4");
                Pair(Slot(199,126),"Rare","0");
                Pair(queue,"Queued","0");
                Pair(Slot(611,113),"Idle","5");
                if(DuelDesk.CompactStrip(hud))
                {
                    var strip=new DuelDesk.LedgerFields(hud,false,false);
                    Pair(strip.Alloy,"Alloy","4",true);
                    Pair(strip.Rare,"Rare","0",true);
                    Pair(strip.Queue,"Queued","0",true);
                    Pair(strip.Idle,"Idle","5",true);
                }
            }
            Check(detached,"short balance control did not reproduce the old gap");
        }

        private static void Exercise(string root)
        {
            var settings=new RidgeHudSettings();
            var keys=new RidgeBindings();
            var ui=new FieldHud { LayoutOnly=true };
            var hits=new List<FieldHud.HitKey>();
            int cinematic=0,returned=0;
            bool playing=false;
            // Mirror ApplyHudPreferences before each new layout, also when a
            // profile reload replaces the settings object. Check physical scale
            // independently of the submitted hits and the SurfaceScale getter.
            void Begin(int width,int height)
            {
                ui.Display=settings;
                ui.TextSize=keys.TextSize;
                ui.BeginLayout(width,height,Vector2.zero);
                float expected=FieldHud.LayoutScale(width,height)*settings.ScalePercent/100f;
                Check(Mathf.Approximately(ui.PixelScale,expected) &&
                    Mathf.Approximately(ui.Tint(Color.white,HudSurface.Map).a,settings.Opacity(HudSurface.Map)),
                    "unbound scale or map opacity at "+settings.ScalePercent+"%");
            }
            void Paint(int width=1440,int height=900)
            {
                Begin(width,height);
                settings.Draw(ui,keys,playing,()=>cinematic++,()=>returned++);
                hits.Clear();
                ui.SaveHits(hits);
                Check(hits.Count==(int)Cell.Back+1,"missing or extra button");
            }
            Vector2 Point(Cell cell)=>hits[(int)cell].Pixels.center;
            void Press(Cell cell)
            {
                Paint();
                Check(ui.Hit(Point(cell),true),"pointer "+cell);
            }
            void Percent(HudSurface surface,int expected)=>
                Check(Mathf.Abs(settings.Opacity(surface)-expected/100f)<.0001f,"opacity "+surface+" expected "+expected);
            void Balanced()
            {
                Check(settings.Profile==HudProfile.Balanced && settings.MapAnchor==HudAnchor.LowerRight &&
                    settings.ScalePercent==90 && settings.MapPercent==90 && settings.Density==HudDensity.Balanced &&
                    !settings.HighContrast && !settings.ReducedEffects && !settings.AutoFade && !settings.Pinned &&
                    !settings.RaisePanels && !settings.LeftHanded,"Balanced defaults");
                Percent(HudSurface.Resources,65); Percent(HudSurface.Navigation,50);
                Percent(HudSurface.Command,70); Percent(HudSurface.Map,90);
                Percent(HudSurface.Help,60); Percent(HudSurface.Focus,90); Percent(HudSurface.Warning,95);
            }
            var sizes=new[]{(720,405),(1440,900),(2560,1440),(3440,1440),(3840,2160),(5120,2880)};
            void PagePixels()
            {
                foreach(var (width,height) in sizes)
                {
                    Paint(width,height);
                    var frame=new Rect(0,0,width,height);
                    var card=hits[(int)Cell.Card].Pixels;
                    float expected=FieldHud.LayoutScale(width,height)*settings.ScalePercent/100f;
                    Check(frame.Contains(card.min) && frame.Contains(card.max),"page clipped");
                    for(int i=1;i<hits.Count;i++)
                    {
                        var box=hits[i].Pixels;
                        var design=hits[i].Box;
                        Check(card.Contains(box.min) && card.Contains(box.max) &&
                            Mathf.Abs(box.width-design.width*expected)<=1.001f && Mathf.Abs(box.height-design.height*expected)<=1.001f &&
                            Mathf.Abs(box.x-design.x*expected)<=.51f && Mathf.Abs(box.y-design.y*expected)<=.51f,
                            $"button {(Cell)i} at {width}×{height}, {settings.ScalePercent}%");
                        for(int j=1;j<i;j++) Check(!box.Overlaps(hits[j].Pixels),"overlap "+(Cell)i+" and "+(Cell)j);
                    }
                }
            }
            // Return to the field with the reloaded Custom scale and map.
            // Use a staged panel-free field and the actual survey hit surface.
            void FieldPixels()
            {
                var markers=new DuelDesk.MarkerLayout();
                var map=RidgeMap.Reference;
                float aspect=2f*map.Margin/(map.Bottom-map.Top);
                foreach(var (width,height) in sizes)
                {
                    Paint(width,height);
                    var back=Point(Cell.Back);
                    Check(ui.Hit(back,true),"exit page");
                    Begin(width,height);
                    markers.Begin(new Rect(0,0,ui.W,ui.H),ui.PixelScale);
                    var frame=DuelDesk.SurveyFrame(ui.W,ui.H,aspect,settings.MapPercent,settings.MapAnchor,
                        settings.LeftHanded,false,false,markers,default,default,default);
                    var mapBounds=new DuelDesk.SurveyBounds(frame,aspect,false);
                    mapBounds.Reserve(ui,markers);
                    markers.EndControls();
                    mapBounds.Surface(ui,ui.Tint(Color.white,HudSurface.Map));
                    var box=ui.Actual(mapBounds.Body);
                    var edge=box.max-Vector2.one*.5f;
                    Check(frame.width>0 && frame.center.x<ui.W*.5f && !ui.SameHit(hits,back) && !ui.Hit(back,false) &&
                        ui.Hit(edge,false) && !ui.Hit(edge+Vector2.right,false) &&
                        !markers.OnField(new Rect(edge/ui.PixelScale,Vector2.one)),
                        $"scaled field return at {width}×{height}");
                }
            }
            // At fractional scales, Stop and Dismiss used to intercept
            // an unpainted column of the battlefield. Exercise each
            // shared edge, actual registration and both adjacent pixels.
            // The old independent width rounding is the adverse control.
            void SharedEdges()
            {
                bool reproduced=false;
                foreach(var (width,height) in new[]{(1440,900),(1920,1080),(1280,720),(3440,1440)})
                {
                    Begin(width,height);
                    var band=new Rect((ui.W-800)*.5f,ui.H-102,800,54);
                    var help=new DuelDesk.HeaderControls(ui.W,false,ui.PixelScale).Advisory;
                    foreach(var (parent,tail) in new[]{(band,146),(help,86)})
                    {
                        Begin(width,height);
                        float cut=parent.xMax-tail;
                        Rect first=Rect.MinMaxRect(parent.x,parent.y,cut,parent.yMax);
                        Rect last=Rect.MinMaxRect(cut,parent.y,parent.xMax,parent.yMax);
                        Rect box=ui.Actual(parent), a=ui.Actual(first), b=ui.Actual(last);
                        float s=ui.PixelScale;
                        reproduced|=Mathf.Round(cut*s)+Mathf.Ceil(tail*s)>
                                    Mathf.Round(parent.x*s)+Mathf.Ceil(parent.width*s);
                        int invoked=0;
                        ui.Block(first,()=>invoked=1);
                        ui.Block(last,()=>invoked=2);
                        bool PressAt(float x)=>ui.Hit(new Vector2(x,b.center.y),true);
                        Check(a.x==box.x && a.xMax==b.x && b.xMax==box.xMax &&
                            a.yMin==b.yMin && a.yMax==b.yMax &&
                            PressAt(a.xMax-.5f) && invoked==1 &&
                            PressAt(b.x+.5f) && invoked==2 && PressAt(box.xMax-.5f) &&
                            !PressAt(box.xMax+.5f) && !PressAt(box.x-.5f),
                            $"paint and action edges at {width}×{height} split {tail}");
                        Check(ui.Actual(new Rect(cut,0,0,1)).width==0 &&
                            ui.Actual(new Rect(cut,0,.01f,1)).width>=1,"empty or thin meter");
                    }
                }
                Check(reproduced,"missing invisible column control");
            }
            // Include the real profile scale and font. The old 640px
            // Immersive frame had only 41px between its focus rails.
            var weather=new FieldHud { LayoutOnly=true,Display=settings };
            weather.Begin(default);
            void HeaderWidths()
            {
                HeaderPairs(weather);
                const int priorImmersiveWidth=41;
                bool rejectedLight=false,rejectedTime=false;
                var rules=RidgeConfig.Standard;
                Check(RidgeTactics.Phases==4 && RidgeTactics.Sky(3)=="Dawn" && RidgeTactics.Sky(0)=="Day",
                    "weather cycle no longer covers Dawn to Day");
                foreach(var (width,height) in new[]{(640,480),(641,481),(960,540),(1280,720),(1920,1080)})
                foreach(int type in new[]{100,115,130,150})
                {
                    weather.TextSize=type;
                    weather.BeginLayout(width,height,default);
                    float scale=weather.PixelScale;
                    var tab=DuelDesk.CommandTool.Tactics;
                    var detail=weather.Actual(DuelDesk.ToolText(tab,weather).Detail);
                    var tactics=weather.Actual(DuelDesk.ToolArea(tab,weather));
                    var works=weather.Actual(DuelDesk.ToolArea(DuelDesk.CommandTool.Works,weather));
                    var ops=weather.Actual(DuelDesk.ToolArea(DuelDesk.CommandTool.Operations,weather));
                    var notice=weather.Actual(new DuelDesk.HeaderControls(weather.W,false,scale).Advisory);
                    float rail=FieldHud.StackRail(scale)+1;
                    string context=$"{settings.Profile} {width}×{height} {type}%";
                    Check(tactics.xMax==works.x && works.xMax==ops.x && ops.xMax<notice.x &&
                        detail.x>=tactics.x+rail && detail.xMax<=tactics.xMax-rail &&
                        tactics==weather.Actual(DuelDesk.ToolArea(tab,weather,true)),
                        $"weather stole a neighboring control or focus rail at {context}");
                    int requested=Mathf.RoundToInt(DuelDesk.ToolDetailSize*type/(float)settings.ScalePercent);
                    float Pixels(string text,int size)=>weather.LabelPixels(text,size,false);
                    if(width==640 && type==100)
                        Debug.Log($"Tactics layout only {context}, native pixels Dawn 100% needs " +
                            $"{Pixels("Dawn 100%",DuelDesk.ToolDetailSize):R} in {detail.width}, rail={rail}");
                    for(int phase=0;phase<4;phase++)
                    foreach(int light in new[]{RidgeTactics.Light(rules,phase*rules.WeatherTicks),100})
                    for(int seconds=0;seconds<=16;seconds++)
                    {
                        string sky=RidgeTactics.Sky(phase),next=RidgeTactics.Sky((phase+1)%4);
                        string label=DuelDesk.TacticsStatus(weather,sky,light,DuelDesk.ForecastSky(phase),seconds);
                        string current=$"{sky} {light}%";
                        string expected=current;
                        if(seconds>0 && seconds<=15)
                        {
                            string forecast=$"→{next} {seconds}s";
                            expected=Pixels(current+forecast,requested)<=detail.width ? current+forecast :
                                Pixels(sky+forecast,requested)<=detail.width ? sky+forecast : forecast;
                        }
                        float needed=Pixels(label,DuelDesk.ToolDetailSize);
                        Check(needed<=detail.width && label==expected,
                            $"Tactics {context} '{label}' needs {needed:R} of {detail.width}px, expected '{expected}'");
                        if(width==640 && settings.ScalePercent<100)
                            Check(Pixels(label,requested)<=detail.width,$"spare room lost for '{label}' at {context}");
                        if(width==640 && needed-2>priorImmersiveWidth)
                        {
                            if(seconds==0) rejectedLight=true;
                            if(seconds>0 && seconds<=15) rejectedTime=true;
                        }
                    }
                }
                if(settings.Profile==HudProfile.Immersive)
                    Check(rejectedLight && rejectedTime,"missing narrow light and countdown overflow controls");
            }
            Balanced();
            HeaderWidths();
            SharedEdges();
            PagePixels();
            Press(Cell.Cinematic);
            Check(cinematic==0,"entered cinematic from menu");
            Paint();
            Check(ui.Traverse(1),"focus");
            Paint();
            Check(ui.Activate() && settings.Profile==HudProfile.Immersive && settings.ScalePercent==85 &&
                settings.MapPercent==80 && settings.Density==HudDensity.Compact && settings.AutoFade &&
                settings.Status.Contains("session"),"session keyboard choice across repaint");
            Percent(HudSurface.Navigation,40);
            HeaderWidths();
            // Deliberate unbound control reproduces the old 100% geometry.
            ui.Display=null;
            ui.BeginLayout(3840,2160,default);
            var unbound=ui.PixelScale;
            PagePixels();
            Paint(3840,2160);
            Check(ui.PixelScale<unbound,"Immersive left geometry at full scale");
            Paint();
            Check(ui.Traverse(1),"retired focus");
            var previous=new List<FieldHud.HitKey>(hits);
            Press(Cell.Command);
            Paint();
            Check(!ui.Activate() && !ui.SameHit(previous,Point(Cell.Scale)) && settings.Pinned &&
                settings.Density==HudDensity.Detailed && settings.ScalePercent==100 && settings.MapPercent==100,
                "stale activation or command preset");
            HeaderWidths();
            PagePixels();

            keys.Load(root);
            keys.KeyHints=true; keys.Motion=75; keys.Save();
            string controls=Directory.GetFiles(root)[0],before=File.ReadAllText(controls);
            string file=Path.Combine(root,RidgeHudSettings.FileName);
            settings.Load(root);
            Balanced();
            Check(!File.Exists(file),"loading wrote defaults");
            // A saved 100% Custom choice must survive loading the smaller
            // Balanced preset, including when the two scales used to match.
            Press(Cell.Scale);
            Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==100,"90 to 100 scale");
            string fullSize=File.ReadAllText(file);
            Press(Cell.Balanced);
            settings.Load(root);
            Balanced();
            Press(Cell.Custom);
            Check(settings.ScalePercent==100 && File.ReadAllText(file)==fullSize,"saved full-size Custom");
            Press(Cell.Scale);
            Check(settings.ScalePercent==85,"100 to 85 scale");
            Press(Cell.MapSize); Press(Cell.Reduced); Press(Cell.Density);
            Press(Cell.Opacity); Press(Cell.MapOpacity); Press(Cell.Raise); Press(Cell.Swap); Press(Cell.Pin);
            Press(Cell.Fade);
            Check(settings.LeftHanded,"lower swap");
            Press(Cell.Corner);
            Press(Cell.Swap);
            Check(!settings.LeftHanded && settings.MapAnchor==HudAnchor.UpperRight,"upper corner swap");
            Press(Cell.Corner);
            void Custom()
            {
                Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==85 && settings.MapPercent==100 &&
                    settings.MapAnchor==HudAnchor.UpperLeft && settings.Density==HudDensity.Detailed &&
                    settings.RaisePanels && settings.Pinned && settings.AutoFade && !settings.LeftHanded &&
                    settings.ReducedEffects && !settings.HighContrast,"Custom restoration");
                Percent(HudSurface.Command,75); Percent(HudSurface.Map,95);
            }
            Custom();
            HeaderWidths();
            Press(Cell.Contrast);
            Press(Cell.Opacity); Press(Cell.MapOpacity);
            foreach(HudSurface surface in Enum.GetValues(typeof(HudSurface))) Percent(surface,100);
            Press(Cell.Contrast);
            Custom();
            Press(Cell.HighContrast);
            Check(settings.HighContrast && settings.Profile==HudProfile.HighContrast && settings.ScalePercent==100,
                "contrast preset");
            HeaderWidths();
            Press(Cell.Balanced);
            Balanced();
            Check(File.ReadAllText(controls)==before,"HUD overwrote bindings");
            settings=new RidgeHudSettings();
            settings.Load(root);
            Balanced();
            Press(Cell.Custom);
            Custom();
            string valid=File.ReadAllText(file);
            playing=true;
            Press(Cell.Cinematic);
            PagePixels();
            FieldPixels();
            Check(cinematic==1 && returned==sizes.Length && File.ReadAllText(file)==valid,"cinematic or return mutated settings");
            Custom();
            Press(Cell.Text);
            keys.Load(root);
            Check(keys.TextSize==115 && keys.KeyHints && keys.Motion==75 && File.ReadAllText(file)==valid,
                "separate type size and preserved controls");
            string enlarged=File.ReadAllText(controls);
            Press(Cell.Balanced);
            settings.Load(root);
            Balanced();
            Paint();
            Check(ui.TextSize==115 && File.ReadAllText(controls)==enlarged,"Balanced reset type size");
            Press(Cell.Custom);
            Custom();
            Press(Cell.Corner);
            Check(settings.LeftHanded,"lower swap preference lost");
            Press(Cell.Scale);
            Press(Cell.MapSize);
            settings.Load(root);
            Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==90 && settings.MapPercent==80 &&
                keys.TextSize==115 && File.ReadAllText(controls)==enlarged,"85 to 90 scale, map cycle or type size");
            PagePixels();
            Press(Cell.Opacity);
            Press(Cell.MapOpacity);
            Percent(HudSurface.Resources,55); Percent(HudSurface.Map,80);

            void Reject(string invalid)
            {
                File.WriteAllText(file,invalid);
                settings.Load(root);
                Balanced();
                Check(settings.Status.Contains("unreadable") && File.ReadAllText(file)==invalid,"malformed profile applied or rewritten");
            }
            Reject(""); Reject(valid.Replace("Custom","Cinematic")); Reject(valid.Replace("Custom","0"));
            Reject(valid.Replace("Custom","Unknown")); Reject(valid+"Pinned=0\n"); Reject(new string('x',8193));
            string[] lines=valid.TrimEnd().Split('\n');
            for(int i=1;i<lines.Length;i++)
            {
                string key=lines[i].Split('=')[0];
                Reject(valid.Replace(lines[i],key+"=999").Replace("Custom","Command"));
            }
            Reject(valid.Replace("ScalePercent=85","ScalePercent=89"));
            Reject(valid.Replace(lines[1],lines[2]));
            Reject(valid.Replace(lines[1]+"\n",""));
            File.WriteAllText(file,valid);
            settings.Load(root);
            Custom();
            string other=Path.Combine(root,"other");
            settings.Load(other);
            Balanced();
            Press(Cell.Custom);
            Check(settings.ScalePercent==90 && !settings.LeftHanded && !settings.ReducedEffects &&
                File.ReadAllText(file)==valid,"cross-profile leak");
            string conflict=Path.Combine(root,"blocked");
            Directory.CreateDirectory(Path.Combine(conflict,RidgeHudSettings.FileName));
            settings.Load(conflict);
            Press(Cell.Command);
            Check(settings.Profile==HudProfile.Command && settings.Status.Contains("session") &&
                Directory.GetFiles(conflict).Length==0 && Directory.GetFiles(root).Length==2,"failed write or temp leak");
        }
    }
}
