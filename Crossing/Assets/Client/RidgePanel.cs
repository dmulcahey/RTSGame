#nullable enable
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private static readonly Color Coral = new Color(.99f,.49f,.36f);

        private static Rect Center(Vector2 p, float size) =>
            new Rect(p.x-size/2,p.y-size/2,size,size);

        private void Line(Vector2 p, Vector2 q, Color color, float width = 1)
        {
            if (ui.LayoutOnly) return;
            var old = GUI.matrix;
            Vector2 d = q-p;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg, p*Scale);
            ui.Fill(new Rect(p.x,p.y-width*.5f,d.magnitude,width),color);
            GUI.matrix = old;
        }

        private readonly List<Rect> healthBars = new List<Rect>();
        internal static Rect MeterFill(Rect frame,float fraction) =>
            new Rect(frame.x+1,frame.y+1,(frame.width-2)*fraction,frame.height-2);
        private void Meter(Rect frame,Contact u,Color color)
        {
            ui.Fill(frame,Ink);
            ui.Fill(MeterFill(frame,u.Health/(float)u.Maximum),color);
        }

        // The panel reads one seat's snapshot. Cargo, queued orders and paid
        // stock are different things. Nothing here advances a simulation clock.
        private struct RidgeTotals
        {
            public RidgeRecruitment Roster;
            public int Mobile;
            public int Queued => Roster.Queued;
            public int Workers, Idle, Army, Scouts, Vessels;
            public RidgeSeatOverview.Selection Group;
            // All production, cargo and standing-order totals are owner-only.
            public int Count => Group.Owned;
            public int Movers, Builders, Recon, Health, Maximum;
            public RidgeCargoTotals Cargo;
            public Contact? First, Producer, Lab, Blocked, Unstaffed;
            public int Guards, Linked, Repairer;
            public CrewTasks Crew;
            public Contact? Guard, Ally, HeldGuard;
            public bool MixedFire, ShowConvoy, Skimmer, Collector, Directing, Yard, CanStop;
            public Contact? Marching;
            public bool Convoy => Guards>0 && Ally!=null && Count==Guards+1 && Movers==Count;
        }

        private RidgeSeatOverview? overview;
        private readonly List<int> selectedRows=new();
        private RidgeTotals cachedTotals;
        private bool counted;

        private void ResetOverview()
        {
            insetMarks.Clear();
            ResetTotals();
        }

        private void ResetTotals()
        {
            overview=null;
            cachedTotals=default;
            counted=false;
            selectedRows.Clear();
        }

        private RidgeSeatOverview Overview(DuelView v)
        {
            if(overview==null || !ReferenceEquals(overview.View,v))
            {
                ResetTotals();
                overview=new RidgeSeatOverview(v);
            }
            return overview;
        }

        private bool HasBuilder(DuelView v,int pad) => Overview(v).HasBuilder(pad);
        private bool HasBuilder(DuelView v,Contact site) => Overview(v).HasBuilder(site);

        private RidgeTotals CountRidge(DuelView v)
        {
            if(!v.IsPublished) ResetTotals();
            var facts=Overview(v);
            if(!insetMarks.Observe(v,selected) && counted) return cachedTotals;
            var t=new RidgeTotals { Roster=facts.Roster, Mobile=facts.SelectableMobile, Workers=facts.SelectableWorkers, Idle=facts.Idle,
                Army=facts.SelectableArmy, Scouts=facts.SelectableScouts, Lab=facts.Lab, Blocked=facts.Blocked, Unstaffed=facts.Unstaffed };
            t.Group=facts.SelectedRows(selected,selectedRows);
            t.CanStop=t.Count>0 && CanStopSelection(v);
            foreach(int i in selectedRows)
            {
                var u=v.Units[i];
                if(u.Health>0)
                {
                    if(u.Kind==Hull.Patrol || u.Kind==Hull.Heavy || u.Kind==Hull.Lead ||
                        u.State==Work.Engineer || u.State==Work.Breach || u.State==Work.Resupply ||
                        u.State==Work.Salvage) t.Directing=true;
                    if(u.Kind==Hull.Worker && u.Cargo>0 && u.State==Work.Move) t.Marching??=u;
                }
                if(v.Config.HeavyYard && !t.Yard && u.Kind==Hull.Depot && u.BuildTicks==0 &&
                    RidgeAdvance.StudyAt(v,u).Id==0) t.Yard=true;
                t.First??=u;
                if (RidgeStats.Mobile(u.Kind)) t.Movers++;
                if (RidgeStats.Marine(u.Kind)) t.Vessels++;
                if (u.Kind==Hull.Skimmer) t.Skimmer=true;
                if (RidgeDesigns.Industrial(u.Kind)) t.Collector=true;
                t.Cargo.Include(u);
                if (u.Kind==Hull.Patrol)
                {
                    t.Guards++;
                    t.Guard??=u;
                    t.MixedFire|=t.Guard.Fire!=u.Fire;
                }
                else if (EscortTarget(v,u)) t.Ally=u;
                if (u.Kind==Hull.Scout) t.Recon++;
                t.Health+=u.Health;
                t.Maximum+=u.Maximum;
                if (u.Kind==Hull.Worker)
                {
                    t.Builders++;
                    if(t.Repairer==0 && u.State==Work.Repair && u.RepairId>0) t.Repairer=u.Id;
                    t.Crew.Include(u);
                }
                if (!RidgeDesigns.Added(u.Kind) && t.Roster.Available(u) &&
                    RidgeRecruitment.Prefer(u,t.Producer)) t.Producer=u;
            }
            // Count escorts of this specific ally only after identifying
            // the entire selection. Report order can put a guard first.
            if(t.Convoy)
                foreach(int i in selectedRows)
                {
                    var guard=v.Units[i];
                    if(guard.Kind!=Hull.Patrol || guard.EscortId!=t.Ally!.Id) continue;
                    t.Linked++;
                    if(guard.RouteHeld || guard.Standby!=Standby.Ready) t.HeldGuard??=guard;
                }
            counted=true;
            return cachedTotals=t;
        }

        private static string RidgeTitle(Hull kind,Side side) => kind switch
        {
            Hull.Base => "HQ", Hull.Lead => Machine(side), Hull.Patrol => "Guard",
            _ => RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Name : kind.ToString()
        };

        private bool showFieldKeys=>keys.KeyHints;

        // The breach and escort panels are mutually exclusive. Keep the
        // precise member IDs for the active group, never a hash of a roster.
        private readonly List<int> shownOrderGroup=new();
        private long orderGroupSerial;
        private long OrderGroup(List<int> group)
        {
            int i=0;
            while(i<group.Count && i<shownOrderGroup.Count && group[i]==shownOrderGroup[i]) i++;
            if(i==group.Count && i==shownOrderGroup.Count) return orderGroupSerial;
            shownOrderGroup.Clear();
            shownOrderGroup.AddRange(group);
            return ++orderGroupSerial;
        }

        private void RidgePanel(DuelView v)
        {
            if (operationsOpen && (ordersOpen || rosterOpen || campusOpen || tacticsOpen || utilitiesOpen ||
                crossingsOpen || placement.HasValue)) CloseOperations();
            if ((placement.HasValue || positioningOperation) && (campusOpen || ordersOpen || rosterOpen || tacticsOpen ||
                utilitiesOpen || crossingsOpen || operationsOpen)) CancelBuild();
            ObserveStudy(v);
            ObserveEscort(v);
            PrepareCampusCard(v);
            var choices=PrepareCrossingsCard(v);
            if(operationsOpen) PrepareOperationsCard(v);
            var t=CountRidge(v);
            bool targeting=TargetingField;
            t.ShowConvoy=t.Convoy && !targeting && !placement.HasValue && (t.Builders==0 ||
                !CanBuildSelection(v,Hull.Depot) && !CanBuildSelection(v,Hull.Tower) && !CanBuildSelection(v,Hull.Base) &&
                (!CanBuildSelection(v,Hull.Dock)));
            if (dragging) ui.Drag(Box(new Vector2(start.x,ui.H*Scale-start.y),Pointer));
            bool study=!targeting && v.Config.Progression && t.Count==1 && t.First?.Kind==Hull.Depot &&
                t.First.BuildTicks==0 && !placement.HasValue;
            var selection=SelectionArea;
            var actions=ActionArea;
            bool labBusy=t.First!=null ? RidgeAdvance.StudyAt(v,t.First).Id>0 : v.Research>0;
            float projectWidth=v.Doctrine!=0 && !labBusy ? 1144 : 960;
            var projects=new Rect(Mathf.Max(FieldMargin,actions.xMax-projectWidth),actions.y-85,projectWidth,79);
            bool onScreen=RidgeMarkers(v,t.Builders>0 && !targeting,study ? projects : default,
                t.Skimmer && !targeting,t.Collector && !targeting);
            // Draw construction below the HUD. Its paint never creates a
            // click target, even when a footprint crosses a card or inset.
            Color previewTint=White;
            string? preview=v.Layout.FreePlacement && placement.HasValue && (!siteOverHud || fixedPoint.HasValue) ?
                DrawSitePreview(v,placement.Value,FieldPixel,out previewTint) : null;
            DrawFellingPreview(v);
            DrawCampusGhost(v);
            if (positioningOperation) DrawOperationSite(v);
            RidgeEconomyStrip(v,t);

            // Parent hits go before their children. Unpainted gutters remain
            // available for panning, drag selection and ordinary field orders.
            bool hasSelection=t.Group.Count>0;
            bool contextual=hasSelection || targeting || placement.HasValue;
            bool details=showActivity || MoreHud || showFieldKeys;
            if(hasSelection || details)
            {
                var selectionBody=new Rect(selection.x,selection.y,selection.width,InformationHeight);
                CommandSurface(selectionBody,HudSurface.Command,Enamel,true,true);
                ui.Block(selectionBody);
                ui.Fill(new Rect(selection.x,selection.y,selection.width,2),FactionInk(v.Own));
                RidgeSelectionInfo(v,t,onScreen,selection.x+12,selection.y);
            }
            string title="";
            string? advice=contextual ? RidgeActions(v,t,actions.x,actions.y,targeting,out title) : null;
            if (study) advice=RidgeProjects(v,t.First!,projects) ?? advice;
            advice=RidgeShortcuts(v,t,selection,actions,onScreen) ?? advice;
            StandingPanel(v,t);
            Utilities(v);
            DrawRoster(v);
            DrawCrossings(v,choices);
            TacticalPanel(v);
            DrawCampus(v);
            DrawOperations(v,t.First);
            DrawPlans(v);
            if (!crossingsOpen) advice=DrawInset(v) ?? advice;
            DrawMarchIntent(v,ridgePins);
            if (t.Count==1 && t.First!=null && v.Config.Progression &&
                new Rect(selection.x,selection.y,selection.width,InformationHeight).Contains(Pointer/Scale))
            {
                var u=t.First;
                if (u.Kind==Hull.Worker)
                    advice=$"Rank {u.Veteran}/2   ·   +{u.Veteran*v.Config.VeteranPercent}% cargo   ·   {v.Config.VeteranWork} {(v.Config.VeteranWork==1 ? "delivery or repair" : "deliveries or repairs")} per rank.";
                else if (u.Kind==Hull.Patrol || u.Kind==Hull.Heavy || u.Kind==Hull.Lead)
                    advice=$"Rank {u.Veteran}/2   ·   +{u.Veteran*v.Config.VeteranPercent}% damage   ·   {v.Config.VeteranKills} {(v.Config.VeteranKills==1 ? "kill" : "kills")} per rank.";
            }
            // Inspecting an action must never silence a refusal or warning.
            bool notice=Time.unscaledTime<until && message.Length>0;
            bool field=!ui.Hit(Pointer,false) && !dragging && ridge!.Lens.pixelRect.Contains(FieldPixel);
            var strip=new Rect(actions.x+16,actions.y+2,actions.width-32,OrderHeight-4);
            var top=new Rect(strip.x,strip.y,strip.width,27);
            var bottom=new Rect(strip.x,top.yMax,strip.width,strip.height-top.height);
            if (field && preview==null && ChoosingOperationTarget) preview=OperationHint(v,true);
            string? site=field || fixedPoint.HasValue ? preview : null;
            string? decision=OrderLine(v,t.Blocked,t.Count==1 ? t.First : null,out string remedy);
            // A modifier changes what the next click means. Even the most
            // compact layout must explain the actual resolved action.
            bool armed=!targeting && !placement.HasValue &&
                (Gesture!=FieldGesture.Context || RidgeShift);
            string? request=armed ? ArmedHint(v,field) : null;
            string hint=request ?? (notice ? message : ChoosingOperationTarget ? OperationHint(v,field) :
                PlacingCampus ? CampusSiteHint : PlacingBridge ? BridgeSiteHint :
                advice ?? (field && t.Group.Count>0 ? RidgeHint(v) : title));
            // Input for the task row and the shortcuts is already registered.
            // A contextual readout has no invisible parent over the field.
            bool required=site!=null || decision!=null || notice || targeting || placement.HasValue ||
                armed || stickyQueue || keyboardAim || details || advice!=null;
            if(required || !contextual || !field) helpLastActive=Time.unscaledTime;
            if(!required)
            {
                if(!contextual || !field || string.IsNullOrEmpty(hint) || hint==title) return;
                if(QuietHud)
                {
                    // Fade optional backing only. All glyphs stay opaque.
                    float opacity=HintBacking(Time.unscaledTime-helpLastActive,hudSettings.ReducedEffects);
                    if(opacity>0)
                    {
                        var line=HelpLine(actions,hint,18,false,opacity);
                        ui.Fit(line,hint,18,White,align:TextAnchor.MiddleCenter);
                    }
                    return;
                }
                if(BriefHud) return;
            }
            if (site!=null && decision==null)
            {
                if(notice) PanelFace(new Rect(actions.x,actions.y,actions.width,OrderHeight),HudSurface.Help,Enamel,true);
                else { strip=HelpLine(actions,site,19); }
            }
            else if(decision!=null || armed || stickyQueue || keyboardAim || showFieldKeys && !notice && !targeting &&
                !placement.HasValue && advice==null)
            {
                // Warnings get a fitted backing once both rows are known.
                if(decision==null || remedy.Length==0)
                    PanelFace(new Rect(actions.x,actions.y,actions.width,OrderHeight),HudSurface.Help,Enamel,true);
            }
            else if(!string.IsNullOrEmpty(hint)) strip=HelpLine(actions,hint,19,notice);
            else return;
            if (site!=null && decision==null)
            {
                if (notice) ui.Fit(top,message,18,Amber,true);
                ui.Fit(notice ? bottom : strip,site,notice ? 17 : 19,previewTint);
                return;
            }
            string mode=armed && notice && decision==null ? message : stickyQueue && !armed ? "Queue ON   ·   " : "";
            if(keyboardAim) mode+=ChoosingWoodland ? Shortcut(RidgeKey.Confirm)+" mark   ·   " :
                Shortcut(RidgeKey.Pick)+" select   ·   Enter order   ·   ";
            if(armed && decision==null)
            {
                ui.Fit(top,hint,19,Amber,true);
                ui.Fit(bottom,notice ? message : keyboardAim ? "Enter to issue · Esc cancels" :
                    "Right-click to issue · Release a held key or press Esc to cancel",16,Snow);
            }
            else if(decision!=null || mode.Length>0)
            {
                bool warning=remedy.Length>0;
                string summary=mode+(decision??Shortcut(RidgeKey.History)+"  Recent orders");
                if(mode.Length>0 && decision!=null && ui.LabelWidth(summary,20,true)>top.width)
                    summary=decision;
                bool split=warning && ui.LabelWidth(summary+"  ·  "+remedy,20,true)>top.width;
                var rows=OrderRows(summary,remedy,site,notice ? message : null,hint,split);
                if(armed && split) rows=(summary+" · "+remedy,hint);
                var face=new Rect(actions.x,actions.y,actions.width,OrderHeight);
                if(warning)
                {
                    face=WarningBand(ui,actions,rows.Top,rows.Bottom);
                    PanelFace(face,HudSurface.Warning,Enamel,true);
                    top=new Rect(face.x+16,face.y+2,face.width-32,face.height*.5f);
                    bottom=Rect.MinMaxRect(top.x,top.yMax,top.xMax,face.yMax-2);
                }
                var signal=warning ? Amber : Mint;
                ui.Fill(new Rect(face.x,face.y+6,4,face.height-12),signal);
                ui.Fit(top,rows.Top,20,signal,true);
                ui.Fit(bottom,rows.Bottom,17,site!=null ? previewTint : split || notice || targeting ? Amber : Snow);
            }
            else if (showFieldKeys && !notice && !targeting && !placement.HasValue && advice==null)
            {
                ui.Fit(top,$"{PanKeys} pan    {OrbitKeys} orbit    Wheel zoom    {Shortcut(RidgeKey.Lead)} lead    {Shortcut(RidgeKey.History)} orders    F4 browse HUD",18,White);
                ui.Fit(bottom,$"Shift queues   ·   Alt moves   ·   {Shortcut(RidgeKey.AttackMove)} attack-moves   ·   Ctrl/Cmd + 1–9 stores groups",17,Steel);
            }
            else ui.Fit(strip,hint,19,targeting || notice ? Amber : advice!=null ? Mint : White,notice,TextAnchor.MiddleCenter);
        }

        private float helpLastActive;

        // One normal notice interval. Only supplementary hints fade. Suppress
        // the transition itself when the reduced-effects preference is set.
        internal static float HintBacking(float elapsed,bool reduced)
        {
            if(elapsed>=NoticeSeconds) return 0;
            return reduced ? 1 : Mathf.Lerp(.65f,1,Mathf.Clamp01(2-2*elapsed/NoticeSeconds));
        }

        private string ArmedHint(DuelView v,bool field)
        {
            string action=Gesture==FieldGesture.AttackMove ? "Attack-move" :
                Gesture==FieldGesture.Move ? "Exact move" : "Context order";
            if(!field || dragging) return action+(RidgeShift ? " · Queue when supported" : " · Choose a field target");
            var order=ResolveRidge(v,FieldPixel);
            if(!order.Allowed) return $"{action} · {order.Hint}";
            string resolved=CommandLabel(order);
            if(resolved.Length==0) resolved=order.Hint;
            string method=(order.Flags&OrderFlags.Append)!=0 ? "Append" :
                RidgeStanding.Queueable(order.Action) ? "Replace" : "Immediate";
            return $"{method} · {resolved} · {order.Eligible} of {selected.Count} eligible";
        }

        private Rect HelpLine(Rect actions,string text,int size,bool bold=false,float amount=1)
        {
            float width=Mathf.Min(actions.width,Mathf.Ceil(ui.LabelWidth(text,size,bold))+32);
            var line=new Rect(actions.center.x-width*.5f,actions.y+OrderHeight-36,width,32);
            var ink=ui.Tint(Enamel,HudSurface.Help);
            ink.a*=amount;
            ui.Fill(line,ink);
            ui.Block(line);
            return new Rect(line.x+12,line.y,line.width-24,line.height);
        }

        // Share the measured face with pointer blocking. Leave a gutter
        // above the command targets and let the field receive the margins.
        internal static Rect WarningBand(FieldHud hud,Rect actions,string summary,string detail)
        {
            int panel=hud.Display?.ScalePercent??100;
            float Width(string text,int size,bool bold)=>hud.LabelWidth(text,
                Mathf.Max(size,FieldHud.RequestedSize(size,hud.TextSize,panel)),bold);
            float need=Mathf.Max(Width(summary,20,true),Width(detail,17,false));
            float width=Mathf.Min(actions.width,Mathf.Ceil(need+1/hud.PixelScale)+32);
            return new Rect(actions.center.x-width*.5f,actions.y,width,OrderHeight-4);
        }

        // Reserve the upper row for the actual outcome even while choosing
        // another site or target. The full remedy stays in order history.
        internal static (string Top,string Bottom) OrderRows(string summary,string remedy,string? preview,
            string? notice,string hint,bool split)
        {
            if (preview!=null)
            {
                int end=remedy.IndexOf(". ",System.StringComparison.Ordinal);
                if (split && end>=0) remedy=remedy.Substring(0,end);
                hint=notice==null ? preview : notice+"  ·  "+preview;
            }
            else if (split) return (summary,remedy);
            return (remedy.Length==0 ? summary : summary+"  ·  "+remedy,hint);
        }

        // A hover can explain the crest, never expose a match action.
        // A second opening has a new identity even at the same coordinates.
        private bool showCompany;
        private int matchRevision;
        private void CloseMatch()
        {
            if(!showCompany) return;
            showCompany=false;
            matchRevision++;
            ui.Blur();
            painted=Sheet.None;
        }

        private void MatchControls(DuelView v,LedgerFields fields)
        {
            var faction=CompanyButton;
            int generation=matchRevision;
            var target=new HudTarget(v.Seat,(int)v.Own,state:generation,revision:v.ConfigRevision);
            bool Fresh()=>generation==matchRevision && SheetReady && painted==Sheet.Command && CanCommand &&
                view!=null && view.Seat==v.Seat && view.Own==v.Own && RidgeSelection.SameSession(v,view);
            FactionMark(faction.center,v.Own,()=>
            {
                if(!Fresh()) return;
                if(showCompany) { CloseMatch(); return; }
                showCompany=true;
                matchRevision++;
                painted=Sheet.None;
            },target);
            if(!showCompany && !ui.Highlight(faction) && !MoreHud) return;
            var badge=showCompany ? fields.Identity : fields.Badge;
            PanelFace(badge,HudSurface.Resources,Enamel,true);
            string Faction(Side side,string prefix,bool bold)
            {
                string title=prefix+NameOf(side);
                if(ui.LabelWidth(title,10,bold)<=badge.width-7) return title;
                return prefix+(side==Side.Custodians ? "CU" : "FS");
            }
            string versus=practicing ? (ui.LabelWidth("Solo practice",10,false)<=badge.width-7 ? "Solo practice" : "Solo") :
                v.SeatCount==RidgeCapacity.PairedSeats ? Faction(v.FactionOf(v.Hostile(0) ? 0 : 1),"vs ",false) :
                $"{v.SeatCount} players";
            ui.Fit(new Rect(badge.x+3,badge.y,badge.width-6,20),Faction(v.Own,"",true),16,White,true,
                TextAnchor.MiddleCenter,minimum:10);
            ui.Fit(new Rect(badge.x+3,badge.y+18,badge.width-6,19),versus,15,practicing ? Mint : Steel,
                align:TextAnchor.MiddleCenter,minimum:10);
            if(!showCompany) return;
            var exit=fields.Surrender;
            CommandSurface(exit,HudSurface.Command,Enamel,true,true);
            CommandKey(exit,"Surrender","",()=>
            {
                if(!showCompany || !Fresh()) return;
                CloseMatch();
                ConfirmConcede();
            },binding:target,surface:KeySurface.Surrender);
        }

        private bool showActivity;
        private void RidgeEconomyStrip(DuelView v,RidgeTotals t)
        {
            var flagged=t.Blocked??t.Unstaffed;
            var fields=new LedgerFields(ui,showFieldKeys,flagged!=null);
            MatchControls(v,fields);
            fields.Block(ui);
            var alloy=fields.Alloy;
            var rare=fields.Rare;
            var units=fields.Units;
            var queue=fields.Queue;
            var idle=fields.Idle;
            var supplies=fields.Supplies;
            CommandSurface(supplies,HudSurface.Resources,Enamel,true,fields.Split);
            if(fields.Split)
                ui.Fill(new Rect(supplies.x,supplies.y,supplies.width,2),FactionInk(v.Own));
            CommandSurface(units,HudSurface.Resources,ChartMetal,fields.Split,false);
            CommandSurface(queue,flagged!=null ? HudSurface.Warning : HudSurface.Resources,
                flagged!=null ? Caution : ChartMetal,false,false);
            CommandSurface(idle,HudSurface.Resources,Enamel,false,true);
            Divider(rare);
            if(!fields.Split) Divider(units);
            Divider(queue);
            Divider(idle);
            StockValue(alloy,Sign.Alloy,"Alloy",StockAmount(v.Stock,v.AlloyFraction),White);
            StockValue(rare,Sign.Rare,"Rare",StockAmount(v.Rare,v.RareFraction),Amber);
            string? reserved=null;
            if (flagged!=null)
            {
                int id=flagged.Id;
                ui.Cell(queue,()=>SelectContact(id),warning:true,binding:new HudTarget(id),stacked:true);
                var cap=QueueHeading(queue,Scale);
                var alert=QueueAlert(ui,cap.width,id,t.Queued);
                reserved=alert.Reserved;
                string issue=QueueIssue(ui,cap.width,t.Blocked!=null);
                ui.Fit(cap,alert.Heading,14,White,align:TextAnchor.MiddleCenter,minimum:10);
                ui.Fit(new Rect(cap.x,cap.yMax,cap.width,18),issue,15,Amber,true,TextAnchor.MiddleCenter,minimum:10);
            }
            else StockValue(queue,Sign.Queue,"Queued",t.Queued.ToString(),White);
            UnitStock(units,t.Roster,reserved);
            var tint=ui.Cell(idle,SelectIdle,t.Idle>0,t.Idle>0,stacked:true);
            StockValue(idle,Sign.Worker,showFieldKeys ? "Idle "+Shortcut(RidgeKey.Idle) : "Idle",t.Idle.ToString(),tint);
            var admin=AdminBadge;
            CommandSurface(admin,HudSurface.Navigation,Enamel,true,true);
            CommandKey(admin,v.Paused && !planning ? "Paused" : "Admin",Shortcut(RidgeKey.Admin),ShowAdmin,
                !planning,v.Paused && !planning,secondary:QuietTools,surface:KeySurface.Strip);
            var observer=ViewButton;
            var controls=ControlButton;
            CommandSurface(observer,HudSurface.Navigation,Enamel,true,false);
            CommandSurface(controls,HudSurface.Navigation,Enamel,false,true);
            bool quiet=fields.Split && !CompactCommands;
            CommandKey(observer,"Observe",Shortcut(RidgeKey.Clean),TogglePresentation,!planning,
                secondary:quiet && !ui.Highlight(observer),permanent:true,surface:KeySurface.Strip);
            Divider(controls);
            CommandKey(controls,"HUD",Shortcut(RidgeKey.Controls),ShowControls,
                secondary:quiet && !ui.Highlight(controls),permanent:true,surface:KeySurface.Strip);
        }

        // Paid orders retain their own duration and fee across live edits.
        // The buttons below use the cost of the next order instead.
        private static int RidgeProgress(Contact u)
        {
            int total=u.BuildTicks>0 ? u.BuildTotal : u.QueueTotal;
            int left=u.BuildTicks>0 ? u.BuildTicks : u.QueueTicks;
            return total>0 ? Mathf.Clamp((int)(100L*(total-left)/total),0,100) : 0;
        }

        private static string RidgeFee(Contact u) => u.PaidRare>0
            ? $"{u.PaidAlloy} alloy and {u.PaidRare} rare" : $"{u.PaidAlloy} alloy";

        internal static string? BraceStatus(DuelView v,Contact u)
        {
            if(u.Kind!=Hull.Patrol ||
                v.IsAllSeatsObserver || u.Seat!=v.Seat || !v.IsParticipantSeat(v.Seat)) return null;
            // Other sources of cover remain valid. Packing cannot restore
            // a failed part and a single refit cannot clear two failures.
            if(u.Detail.DamagedBraces!=GuardBrace.None)
            {
                string part=u.Detail.DamagedBraces switch
                {
                    GuardBrace.Port=>"Port broken",
                    GuardBrace.Starboard=>"Starboard broken",
                    _=>"Both broken"
                };
                return part+(u.Detail.Deployed ? " · No brace cover" : " · Repair to deploy");
            }
            if(!u.Detail.Deployed) return null;
            var last=LatestRepair(v);
            return last.Outcome==RidgeImpactOutcome.BraceRepair && last.Target==u.Id
                ? $"{last.Brace} restored · Deployed" : null;
        }

        internal static string? HeldPlacement(DuelView v,Contact u)
        {
            if(!u.RouteHeld || !u.Placement || u.FoundationId!=0 || u.Kind!=Hull.Worker ||
                u.Seat!=v.Seat || v.IsAllSeatsObserver || !ReferenceEquals(v.ReportedContact(u.Id),u)) return null;
            if(!v.DepositBlocksPlan(u.Id)) return "Build route held";
            return u.PaidAlloy>0 || u.PaidRare>0 ? "Ore blocks site · Stop for refund" : "Ore blocks site";
        }

        private string RidgeStatus(DuelView v,Contact u)
        {
            if(BraceStatus(v,u) is string status) return status;
            if (u.GridHeld!=0 && u.GridMode==RidgeGrid.Suspended) return "Suspended by order   ·   U";
            var lab=RidgeAdvance.StudyAt(v,u);
            if (lab.Id>0) return RidgeAdvance.Name(v.Own,lab.Id)+"   ·   "+StudyPercent(lab)+"%";
            if(u.Kind==Hull.Patrol && (u.EscortId>0 || u.RouteHeld || u.Standby is Standby.NoWork or Standby.EscortEnded))
                return RidgeStanding.Support(v,u).Status;
            if (RidgeStats.Marine(u.Kind)) return VesselStatus(v,u);
            if (u.State==Work.Board) return "Boarding #"+u.BoardingId;
            if (u.Kind==Hull.Scout && u.JammerId>0)
                return $"Jammed by #{u.JammerId} · close {v.Config.CloseDetect/1000f:0.#} m";
            if (u.Kind==Hull.Scout)
                return (u.Jamming?"Jamming":u.Detail.Deployed?"Reporting":u.Concealed?"In cover":u.State==Work.Move?"Exposed · moving":"Exposed · listening")+$"   ·   {RidgeAdvance.Sight(v,u)/1000f:0.#} m sight";
            if (u.BuildTicks>0)
                return $"Building {RidgeProgress(u)}%   ·   "+
                    (HasBuilder(v,u) ? "Worker assigned" : "Needs worker");
            if (u.Detail.Mode!=FieldOp.None || u.Detail.Offline ||
                RidgeDesigns.Added(u.Kind) && u.Queued==0) return OperationStatus(v,u,summary:true);
            if (u.Queued>0)
            {
                string next=RidgeTitle(u.Next,v.Own);
                if (RidgeDesigns.Added(u.Next) && RidgeDesigns.Need(v,u.Next).Length>0)
                    return $"{next} held   ·   {Shortcut(RidgeKey.Operations)} for requirements";
                if (u.Bay!=0 && u.State==Work.Blocked) return $"{next} ready   ·   Clear marked bay";
                return u.State==Work.Blocked ? $"{next} ready   ·   Clear exit" :
                    $"{next}   ·   {RidgeProgress(u)}%   ·   {u.Queued} queued";
            }
            if (u.Kind==Hull.Worker)
            {
                if(HeldPlacement(v,u) is string hold) return hold;
                string job=u.State switch
                {
                    Work.Gather => u.WorkTicks>0 ? "Loading" : "To deposit", Work.Return => "Returning", Work.Move => "Moving",
                    Work.Breach => "Attacking a crossing",
                    Work.Engineer => u.WorkTicks>0 ? "Engineering a crossing" : "To the landing",
                    Work.Fell when u.AimSite<0 => u.WorkTicks>0 ? "Cutting lane   ·   "+JobTime(u.WorkTicks)+" left" : "To lane",
                    Work.Fell => u.WorkTicks>0 ? "Clearing   ·   "+JobTime(u.WorkTicks)+" left" : "To woodlot",
                    Work.Salvage => (u.Capturing?"Rebuilding #":"Stripping #")+u.WreckId,
                    Work.Commission =>$"Terrace works    ·    {Shortcut(RidgeKey.Campus)}",
                    Work.Resupply => u.AmmoPack>0?"Deliver to #"+u.ResupplyId:"Loading for #"+u.ResupplyId,
                    Work.Repair => (u.WorkTicks>0 ? "Repairing #" : "To repair #")+u.RepairId,
                    Work.Build when u.Placement => u.FoundationId>0 ? $"Building #{u.FoundationId}" :
                        "To "+RidgeOrders.Name(u.PlannedKind)+" site",
                    Work.Build => "Building", Work.Blocked => "Blocked", _ => "Idle"
                };
                return $"{job}   ·   "+WorkerLoad(u,describe:true);
            }
            if(u.Kind==Hull.Heavy) return HeavyStatus(v,u);
            if(u.AimSite>=0) return "Clearing site #"+(u.AimSite+1);
            if (u.FiringAt>0) return "Firing";
            if (u.State==Work.Attack || u.AttackId>0) return "Attacking";
            if (RidgeEconomy.Trainer(u.Kind)) return "Queue empty";
            if (u.State==Work.Move) return "Moving";
            return u.State==Work.Blocked ? "Blocked" : "Standing by";
        }

        private void RidgeSelectionInfo(DuelView v,RidgeTotals t,bool onScreen,float x,float y)
        {
            const float width=SelectionWidth-24;
            if(t.Group.Count==0)
            {
                ui.Fit(new Rect(x,y+8,width,32),"Select a unit or building",20,White,true);
                ui.Fit(new Rect(x,y+40,width,23),"Drag to select a group",17,Snow);
                ui.Fit(new Rect(x,y+62,width,23),"Shift-click to add or remove",16,Steel);
                return;
            }
            bool individual=t.Group.Allied==0 && t.Count==1 && t.First!=null;
            string title=individual ? $"{RidgeTitle(t.First!.Kind,v.Own)} #{t.First.Id}" : SelectionTitle(v,t);
            string role="";
            if(individual)
            {
                var single=t.First!;
                role=RidgeStats.Marine(single.Kind) ? VesselName(v.Own,single.Kind) : OperationRole(v,single.Kind);
                if(single.Veteran>0 && v.Config.Progression)
                    role+=(role.Length==0 ? "" : "   ·   ")+"Rank "+single.Veteran;
            }
            Sign mark=individual ? Insignia(t.First!.Kind) : Sign.Group;
            float away=ui.LabelWidth("Offscreen",16,true)+12;
            float aside=onScreen ? 0 : away;
            // Give an explicit selection its own line. Reserve space for
            // Offscreen up front, so panning cannot resize the title.
            bool named=t.Group.Allied==0 && role.Length==0 &&
                !title.EndsWith(" selected",System.StringComparison.Ordinal) && CompactStrip(ui,showFieldKeys) &&
                ui.LabelWidth("SELECTED",13,true)<=width-away-50;
            bool room=!CompactCommands && ui.LabelWidth(title,16,true)<=width-(named ? 0 : aside)-50;
            float left=room ? 50 : 0;
            if(room)
            {
                if(t.Group.Allied==0)
                    CommandStamp(new Rect(x,y+6,39,36),mark,FactionInk(v.Own));
                else SignAt(mark,new Vector2(x+17,y+24),35,FactionInk(v.Own));
            }
            if(named && room)
            {
                ui.Fit(new Rect(x+left,y+2,width-away-left,18),"SELECTED",14,CaptionInk,true);
                ui.Fit(new Rect(x+left,y+20,width-left,24),title,21,White,true);
                if(!onScreen) ui.Fit(new Rect(x+width-aside+8,y+2,aside-8,18),"Offscreen",16,Amber,true,TextAnchor.MiddleRight);
            }
            else
            {
                var head=new Rect(x+left,y+3,width-aside-left,role.Length==0 ? 36 : 23);
                ui.Fit(head,title,role.Length==0 ? 22 : 19,White,true);
                if(role.Length>0) ui.Fit(new Rect(head.x,head.yMax-1,width-left,20),role,16,Steel);
                if(!onScreen) ui.Fit(new Rect(x+width-aside+8,y+6,aside-8,head.height),"Offscreen",16,Amber,true,TextAnchor.MiddleRight);
            }
            if(t.Group.Allied>0)
            {
                ui.Fit(new Rect(x,y+42,width,22),$"{t.Count} yours   ·   {t.Group.Allied} allied",18,Mint);
                ui.Fit(new Rect(x,y+64,width,24),"Allies can only move or attack.",17,Quiet);
                return;
            }
            if(t.First==null) return;
            float ratio=t.Maximum>0 ? Mathf.Clamp01(t.Health/(float)t.Maximum) : 0;
            string hp=$"{t.Health} / {t.Maximum} HP";
            float label=Mathf.Clamp(ui.LabelWidth(hp,16,true),106,width-54);
            var track=new Rect(x,y+52,width-label-10,6);
            ui.Fill(track,Cap);
            ui.Fill(new Rect(track.x,track.y,track.width*ratio,track.height),ratio<.3f ? Coral : Mint);
            ui.Fit(new Rect(x+width-label,y+43,label,23),hp,16,White,true,TextAnchor.MiddleRight);
            string detail=t.ShowConvoy ? RidgeStatus(v,t.Ally!) : t.Count==1 ? RidgeStatus(v,t.First) :
                t.Convoy ? ConvoyLine(v,t) : t.Builders>0 || t.Collector ? GroupLoad(t) :
                t.Vessels>0 ? $"{t.Vessels} at sea   ·   {CarriedOre(t.Cargo.RawAlloy,false)} aboard" :
                t.Count==t.Recon ? "Scouting group" : t.Count==t.Movers && t.Recon==0 ? "Mobile group" :
                t.Movers==0 ? "Buildings" : "Mixed group";
            string activity=t.Crew.Summary(t.Count);
            if(activity.Length>0) detail=activity+"  ·  "+detail;
            ui.Fit(new Rect(x,y+65,width,24),detail,17,
                t.HeldGuard!=null || t.Count==1 && t.First.Detail.DamagedBraces!=GuardBrace.None ?
                    Amber : t.Linked>0 ? Mint : CaptionInk);
            if (t.Count==1 && (t.First.BuildTicks>0 || t.First.Queued>0))
            {
                ui.Fill(new Rect(x,y+InformationHeight-4,width,4),Hair);
                ui.Fill(new Rect(x,y+InformationHeight-4,width*RidgeProgress(t.First)/100f,4),t.First.State==Work.Blocked ? Amber : Mint);
            }
        }

        // Cargo is still subject to delivery and refinery rules, including fractions.
        internal static string CarriedOre(long amount,bool rare) => amount+(rare ? " rare ore" : " raw alloy");

        private static string CargoLine(RidgeCargoTotals load)
        {
            string cargo=load.RawAlloy>0 ? CarriedOre(load.RawAlloy,false) : "";
            if(load.RareOre>0) cargo+=(cargo.Length==0 ? "" : " · ")+CarriedOre(load.RareOre,true);
            if(load.Rounds>0) cargo+=(cargo.Length==0 ? "" : " · ")+load.Rounds+(load.Rounds==1 ? " round" : " rounds");
            if(load.Scrap>0) cargo+=(cargo.Length==0 ? "" : " · ")+load.Scrap+" scrap";
            return cargo;
        }

        private static string WorkerLoad(Contact worker,bool describe=false)
        {
            var load=new RidgeCargoTotals();
            load.Include(worker);
            string cargo=CargoLine(load);
            if(cargo.Length==0) return "Empty";
            return describe && (load.RawAlloy>0 || load.RareOre>0) ? "Carrying "+cargo : cargo;
        }

        private static string GroupLoad(RidgeTotals t)
        {
            string cargo=CargoLine(t.Cargo);
            if(cargo.Length==0) cargo="Empty cargo";
            if(t.Builders==0 || t.Builders==t.Count || t.Convoy) return cargo;
            return (t.Builders==1 ? "1 worker" : t.Builders+" workers")+" · "+cargo;
        }

        private static int StudyPercent(RidgeStudy lab) => lab.Total>0 ?
            Mathf.Clamp((int)(100L*(lab.Total-lab.Left)/lab.Total),0,100) : 0;

        private static int StudyPercent(DuelView v) => v.ResearchTotal>0
            ? Mathf.Clamp((int)(100L*(v.ResearchTotal-v.ResearchTicks)/v.ResearchTotal),0,100) : 0;

        internal readonly struct SelectionKeys
        {
            internal readonly Rect Home,Workers,Army,Scouts,All,Tech;
            internal SelectionKeys(float x,float y)
            {
                Rect Key(float left,float width)=>new Rect(x+left,y,width,RowHeight);
                Home=Key(0,86);
                Workers=Key(96,110);
                Army=Key(206,110);
                Scouts=Key(316,110);
                All=Key(426,99);
                Tech=Key(535,OfferWidth-535);
            }
        }

        private string? RidgeShortcuts(DuelView v,RidgeTotals t,Rect selection,Rect actions,bool onScreen)
        {
            bool headquarters=RidgeHomeBuilding(v)!=null;
            string baseLabel=headquarters ? "HQ" : t.Lab!=null ? "Depot" : "Tower";
            float y=selection.yMax-RowHeight;
            var quick=new Rect(selection.x,y,selection.width,RowHeight);
            CommandSurface(quick,HudSurface.Navigation,ChartMetal,true,true);
            var overview=new Rect(quick.x,y,104,RowHeight);
            var follow=new Rect(overview.xMax,y,100,RowHeight);
            var info=new Rect(follow.xMax,y,quick.xMax-follow.xMax,RowHeight);
            Divider(follow);
            Divider(info);
            const KeySurface strip=KeySurface.Strip;
            CommandKey(overview,"Overview",Shortcut(RidgeKey.Overview),()=>ridge!.SetMode(0),surface:strip);
            var subject=t.Group.Follow;
            CommandKey(follow,"Follow",Shortcut(RidgeKey.Focus),()=>FocusSelection(v,subject),
                subject!=null,alert:subject!=null && !onScreen,
                binding:new HudTarget(subject?.Id??0,subject?.Seat??-1,sighting:subject?.Sighting??0),surface:strip);
            CommandKey(info,"Details","",()=>showActivity=!showActivity,active:showActivity,surface:strip);
            // Home, selection scopes and research have separate targets.
            // The space below Stop belongs to the battlefield.
            var group=new SelectionKeys(actions.x,y);
            var scouts=group.Scouts;
            var tech=group.Tech;
            CommandSurface(group.Home,HudSurface.Navigation,Enamel,true,true);
            CommandSurface(Rect.MinMaxRect(group.Workers.x,y,group.All.xMax,group.All.yMax),
                HudSurface.Navigation,ChartMetal,true,true);
            CommandSurface(tech,HudSurface.Navigation,Enamel,true,true);
            Divider(group.Army);
            Divider(group.Scouts);
            Divider(group.All);
            CommandKey(group.Home,baseLabel,Shortcut(RidgeKey.HQ),SelectHQ,surface:strip,
                glyph:headquarters ? Sign.Base : t.Lab!=null ? Sign.Depot : Sign.Tower);
            CommandKey(group.Workers,"Workers","",SelectWorkers,t.Workers>0,surface:strip,count:t.Workers,glyph:Sign.Worker);
            CommandKey(group.Army,"Army",Shortcut(RidgeKey.Army),SelectArmy,t.Army>0,surface:strip,count:t.Army,glyph:Sign.Guard);
            CommandKey(scouts,"Scouts",Shortcut(RidgeKey.Scouts),SelectScouts,t.Scouts>0,surface:strip,count:t.Scouts,glyph:Sign.Scout);
            CommandKey(group.All,"All units","",SelectAll,t.Mobile>0,surface:strip,glyph:Sign.Group);
            int id=t.Lab?.Id ?? -1;
            string status=v.Research>0 ? $"Tech {StudyPercent(v)}%" :
                v.NetworkBuilt && !v.NetworkActive ? "Link down" : "Tech";
            CommandKey(tech,status,"",()=>SelectContact(id),id>0 && v.Config.Progression,
                v.Research>0,v.NetworkBuilt && !v.NetworkActive,binding:new HudTarget(id),surface:strip);
            var p=Pointer/Scale;
            if (ViewButton.Contains(p)) return planning ? "Resume the match to enter clean view." :
                $"Observe without issuing orders. Press {Shortcut(RidgeKey.Clean)}, Esc or click to return.";
            if (ControlButton.Contains(p)) return "Adjust text, keyboard hints, camera speed and controls.";
            if (info.Contains(p)) return showActivity ? "Close selection details." : "Show activity, orders and contextual help.";
            if (overview.Contains(p)) return $"{Shortcut(RidgeKey.Overview)} shows the whole map. {Shortcut(RidgeKey.Lead)} follows a visible lead.";
            if (follow.Contains(p)) return $"{Shortcut(RidgeKey.Focus)} follows the selection. Move the camera to release it.";
            if (scouts.Contains(p)) return "Scouts are fast and unarmed. Send them to reveal enemy positions.";
            if (showCompany && ui.Highlight(new LedgerFields(ui,showFieldKeys,false).Surrender))
                return "Review surrender. Choose Keep playing to cancel.";
            if (ui.Highlight(CompanyButton)) return showCompany ? "Close Match. Esc returns to the field." :
                "Match · Show faction details and review surrender.";
            if (!tech.Contains(p)) return null;
            if (!v.Config.Progression) return "Progression is off in these match rules.";
            if (v.Research>0) return RidgeAdvance.Name(v.Own,v.Research)+$"   ·   Depot #{id}   ·   {StudyPercent(v)}%";
            if (v.NetworkBuilt && !v.NetworkActive) return "Link down · "+RidgeAdvance.NetworkRequirement(v);
            if (v.Doctrine!=0) return "Tech at a free depot. Siege, a changeable fit and the two-depot network are separate studies.";
            return id>0 ? $"Select Depot #{id} for research. Its training queue must be empty." :
                "Build a depot to research a doctrine and unlock Siege.";
        }

        private string? RidgeProjects(DuelView v,Contact site,Rect box)
        {
            ui.Surface(box);
            float x=box.x+14,y=box.y+6;
            var c=v.Config;
            string Fee(int project) => $"{c.ProjectAlloy(project)} alloy + {c.ProjectRare(project)} rare";
            var study=RidgeAdvance.StudyAt(v,site);
            if (study.Id>0)
            {
                int project=study.Id;
                int pct=StudyPercent(study);
                int id=site.Id;
                bool partner=project==RidgeAdvance.Network && !v.NetworkReady;
                string state=partner ? "Held · "+RidgeAdvance.NetworkRequirement(v) :
                    site.GridHeld!=0 ? site.GridMode==RidgeGrid.Suspended ? "Suspended by order   ·   U" :
                        "Held for "+UtilityHold(site.GridHeld) : $"Training paused at Depot #{id}";
                string paid=$"{study.Paid} alloy + {study.PaidRare} rare";
                ui.Fit(new Rect(x,y,630,26),RidgeAdvance.Name(v.Own,project)+
                    $"   ·   {pct}%   ·   "+state,17,partner || site.GridHeld!=0 ? Amber : Mint,true);
                ui.Fit(new Rect(x,y+27,636,24),$"Paid {paid}   ·   Losing Depot #{id} forfeits payment.",16,White);
                ui.Fill(new Rect(x,y+58,600,5),Hair);
                ui.Fill(new Rect(x,y+58,6*pct,5),Mint);
                ui.Button(new Rect(x+646,y+5,284,54),"Cancel research\nRefund "+paid,
                    ()=>{
                        var current=view;
                        if (current==null || RidgeSelection.Find(current,id) is not Contact currentLab ||
                            RidgeAdvance.StudyAt(current,currentLab).Id!=project) return;
                        CancelStudy(id);
                    },size:15,binding:new HudTarget(id,project,revision:v.ConfigRevision));
                return null;
            }
            bool choosing=v.Doctrine==0;
            int first=choosing ? 1 : 3;
            int last=choosing ? 2 : RidgeAdvance.LastProject;
            // At the font floor the two doctrine benefits need more space.
            // After the choice the longer delivery requirement needs it instead.
            bool compact=CompactCommands;
            float left=choosing ? (compact ? 376 : 416) : (compact ? 264 : 252);
            float stride=choosing && !compact ? 260 : (box.width-28-left)/(last-first+1);
            string heading=choosing ? "Choose one doctrine for this match" : RidgeAdvance.Name(v.Own,v.Doctrine);
            string delivered=choosing ? $"Delivered   {v.Delivered}/{c.RequiredAlloy(first)} alloy   ·   {v.DeliveredRare}/{c.RequiredRare(first)} rare" :
                $"Delivered   {v.Delivered} A   ·   {v.DeliveredRare} R";
            string need=choosing ? RidgeAdvance.Need(v,site,first) : site.Queued>0 ? "Finish recruitment" : "";
            string detail=choosing ? "The depot pauses training while researching." :
                v.Fit==0 ? "One shared fit at a time" : "Fit   ·   "+RidgeAdvance.Name(v.Own,v.Fit);
            string? hover=null;
            for (int k=0;k<=last-first;k++)
            {
                int project=first+k;
                var button=new Rect(x+left+k*stride,y+1,stride-6,65);
                bool allowed=RidgeAdvance.CanStudy(v,site,project);
                bool fit=project==RidgeAdvance.Optics || project==RidgeAdvance.Tools;
                bool network=project==RidgeAdvance.Network;
                bool earned=project==3 && v.Siege || fit && v.Fit==project || network && v.NetworkBuilt;
                string benefit=RidgeAdvance.Benefit(v.Own,project);
                string terms=network && !v.NetworkReady ? RidgeAdvance.NetworkRequirement(v) :
                    !earned ? Fee(project) : network ? "Linked" :
                    fit ? "Fitted" : "Complete";
                ui.Fill(button,Blue);
                var tint=ui.Cell(button,()=>Study(site.Id,project),allowed,earned,network && earned && !v.NetworkActive,
                    new HudTarget(site.Id,project,revision:v.ConfigRevision,sighting:site.Sighting));
                Rect Row(int offset)=>new Rect(button.x+4,button.y+offset,button.width-8,21);
                ui.Fit(Row(0),RidgeAdvance.Name(v.Own,project),16,earned ? Mint : tint,true,TextAnchor.MiddleCenter);
                ui.Fit(Row(20),benefit,15,Quiet,align:TextAnchor.MiddleCenter);
                ui.Fit(Row(40),terms,15,network && earned && !v.NetworkActive ? Amber : White,align:TextAnchor.MiddleCenter);
                if (!button.Contains(Pointer/Scale)) continue;
                if (earned)
                {
                    hover=network && !v.NetworkActive ? RidgeAdvance.NetworkRequirement(v)+" · Reactivation is free." :
                        fit ? "This fit is shared. Research the other fit to switch. Each change costs the listed fee." : benefit;
                    continue;
                }
                delivered=CompactCommands ?
                    $"{v.Delivered}/{c.RequiredAlloy(project)} A · {v.DeliveredRare}/{c.RequiredRare(project)} R" :
                    $"Delivered   {v.Delivered}/{c.RequiredAlloy(project)} A   ·   {v.DeliveredRare}/{c.RequiredRare(project)} R";
                string reason=RidgeAdvance.Need(v,site,project);
                string effect=network ? "Needs two complete depots" :
                    fit && v.Fit!=0 ? "Replaces "+RidgeAdvance.Name(v.Own,v.Fit)+" on completion" :
                    fit ? "One shared fit at a time" : "Full refund if cancelled";
                hover=$"{(allowed ? effect : reason)}   ·   {Fee(project)}   ·   {c.ProjectTicks(project)/(float)Duel.Rate:0.#} s";
                if (allowed) detail=effect;
                need=reason;
            }
            ui.Fit(new Rect(x,y,left-6,23),heading,17,Mint,true);
            ui.Fit(new Rect(x,y+23,left-6,22),delivered,15,White);
            ui.Fit(new Rect(x,y+45,left-6,22),need.Length>0 ? need : detail,15,need.Length>0 ? Amber : Quiet);
            return hover;
        }

        private Contact? RidgeBuilding(DuelView v,int pad) => Overview(v).Building(pad);
        private Contact? RidgeHomeBuilding(DuelView v) => Overview(v).Home;

        // An empty hold says nothing about the order the crew is carrying out.
        // Fold only the owner's rows, in the existing selection pass. Counters
        // in the resource strip still describe the whole seat.
        internal struct CrewTasks
        {
            private int workers,idle,blocked;
            private bool split;
            private Work task;
            internal void Include(Contact u)
            {
                if(u.Kind!=Hull.Worker || u.Health<=0) return;
                if(workers++==0) task=u.State;
                else split|=task!=u.State;
                if(RidgeSeatOverview.IdleWorker(u)) idle++;
                if(u.State==Work.Blocked) blocked++;
            }

            internal readonly string Summary(int total)
            {
                if(workers<2 || workers!=total) return "";
                if(blocked>0) return blocked+" blocked";
                if(idle>0) return idle+" idle";
                if(split) return "Mixed orders";
                return task switch
                {
                    Work.Gather=>"Gathering", Work.Return=>"Returning", Work.Move=>"Moving",
                    Work.Build=>"Construction", Work.Repair=>"Repair orders", Work.Board=>"Boarding",
                    Work.Salvage=>"Salvage", Work.Fell=>"Clearing", Work.Resupply=>"Resupply",
                    Work.Engineer=>"Engineering", Work.Breach=>"Breach orders", Work.Commission=>"Terrace works",
                    _=>""
                };
            }
        }

        // The button owns both lines and one hit. The first names the order.
        // The second separates the exact price from the occupied/reserved sites.
        // Reflow against native type metrics. No auxiliary click targets.
        internal readonly struct OrderFace
        {
            internal readonly Rect Emblem,Verb,Title,Currency,Terms,Limit,SiteHeading;
            internal readonly bool Grouped;
            internal readonly string Amount;
            // Separate the lock from the silhouette wherever we can. It
            // remains part of the same hit target, even while unavailable.
            private readonly Rect seal;
            internal Rect Lock(bool enabled)=>enabled ? default : seal;
            internal OrderFace(FieldHud hud,Rect area,string verb,string price,int used,int maximum,
                bool alloy=false,bool shortcuts=false,string label="",int buildColumn=-1)
            {
                SiteHeading=default;
                Grouped=false;
                const float gap=6,coin=15,coinGap=2;
                var clear=ClearSideRule(area,area,hud.PixelScale);
                float left=Mathf.Max(area.x+gap,clear.x),right=Mathf.Min(area.xMax-gap,clear.xMax);
                float split=area.y+Mathf.Floor(area.height*.53f);
                // An engraved verb under each mark leaves the full upper
                // line for the object. Switch the whole cell back to two
                // wide lines before losing a fee, site caption or binding.
                float Minimum(string text,int points)
                {
                    float pixels=Mathf.Ceil(hud.LabelWidth(text,points,false)*hud.PixelScale);
                    // On half-pixel boundaries both ends of an odd-width
                    // label can round inward. The full-width face already
                    // measures 13-point type against its 12-point minimum.
                    if(points==12) pixels++;
                    return Mathf.Ceil(pixels/hud.PixelScale);
                }
                string quantity=maximum>0 ? $"{used}/{maximum}" : "";
                // The ordinary crew reads across one works ledger. Keep
                // each silhouette above its own site count, with the name
                // above the actual fee. Both row headings live in the
                // first button. Never omit them if that button falls back.
                if(buildColumn>=0 && alloy && maximum>0 && !CompactAt(hud.PixelScale) &&
                    CompactStrip(hud,shortcuts))
                {
                    bool first=buildColumn==0;
                    const float heading=35,minimumSites=38,stamp=25,latch=15;
                    // Reserve the full counter before the first site is built.
                    // A wider count needs room below the emblem, but the name
                    // above the fee only has to clear the emblem itself.
                    string full=used<maximum ? $"{maximum}/{maximum}" : quantity;
                    float sites=Mathf.Max(minimumSites,Minimum(full,13)+1);
                    float column=left+(first ? heading+2 : 10);
                    float gutter=first ? 3 : 10;
                    float text=column+sites+gutter;
                    var top=Rect.MinMaxRect(left,area.y+2,right,split);
                    var lower=Rect.MinMaxRect(left,split,right,area.yMax-3);
                    var slots=new Rect(column,split,sites,lower.height);
                    var fee=Rect.MinMaxRect(text+21,split,right,lower.yMax);
                    var currency=Center(new Vector2(text+9,lower.center.y),18);
                    var action=new Rect(left,top.y,heading,top.height);
                    var sitesKey=new Rect(left,split,heading,lower.height);
                    bool Fits(Rect rect,string word,int size,bool bold=false)=>
                        hud.LabelWidth(word,size,bold)*hud.PixelScale<=hud.Actual(rect).width;
                    float name=Mathf.Max(column+minimumSites+gutter,slots.center.x+stamp*.5f+3);
                    var role=Rect.MinMaxRect(name,top.y,right-latch-2,split);
                    var emblem=Center(new Vector2(slots.center.x,top.center.y),stamp);
                    bool Readable()=>Fits(role,label,16,true) && Fits(fee,price,16,true) &&
                        Fits(slots,full,13) && (full==quantity || Fits(slots,quantity,13)) &&
                        (!first || Fits(action,verb,13) && Fits(sitesKey,"Sites",13));
                    // The leading button has two headings. A wider count must
                    // not push the emblem into the name above it. Fit the two
                    // rows independently inside the same snapped focus rails.
                    bool readable=Readable();
                    if(first && !readable)
                    {
                        float scale=hud.PixelScale;
                        float Width(string word,int size,bool bold=false)=>
                            Mathf.Ceil(hud.LabelWidth(word,size,bold)*scale)/scale;
                        float space=1/scale;
                        action=new Rect(clear.x,top.y,Width(verb,13),top.height);
                        sitesKey=new Rect(clear.x,split,Width("Sites",13),lower.height);
                        slots=new Rect(sitesKey.xMax+space,split,Mathf.Max(minimumSites,Width(full,13)),lower.height);
                        currency=new Rect(slots.xMax+space,lower.center.y-coin*.5f,coin,coin);
                        fee=Rect.MinMaxRect(currency.xMax+space,split,clear.xMax,lower.yMax);
                        float end=right-latch-2;
                        float latest=end-Width(label,16,true)-stamp-coinGap;
                        emblem.x=Mathf.Max(action.xMax+coinGap,Mathf.Min(slots.center.x-stamp*.5f,latest));
                        role=Rect.MinMaxRect(emblem.xMax+coinGap,top.y,end,split);
                        readable=Readable();
                    }
                    if(top.height>=stamp && readable)
                    {
                        Grouped=true;
                        Verb=first ? action : default;
                        SiteHeading=first ? sitesKey : default;
                        Emblem=emblem;
                        Title=role;
                        seal=Center(new Vector2(right-latch*.5f,top.center.y),latch);
                        Currency=currency;
                        Terms=fee;
                        Amount=quantity;
                        Limit=slots;
                        return;
                    }
                }
                string caption=maximum>0 ? "Sites "+quantity : "";
                const float mark=30;
                float lane=0;
                if(!CompactAt(hud.PixelScale) && CompactStrip(hud,shortcuts))
                {
                    float span=Mathf.Max(mark+6,Minimum(verb,13));
                    float lineWidth=Mathf.Floor(right-left-span-4);
                    float need=Minimum(price,12);
                    if(maximum>0) need+=gap+Minimum(caption,12)+(alloy ? coin+coinGap : 0);
                    if(need<=lineWidth) lane=span;
                    else if(alloy && maximum>0)
                    {
                        // The full caption takes precedence over spare padding
                        // beside the stamp. Keep both labels and the mark.
                        float tight=Mathf.Max(mark,Minimum(verb,13));
                        if(need<=Mathf.Floor(clear.width-tight-4))
                        {
                            left=clear.x;
                            right=clear.xMax;
                            lane=tight;
                        }
                    }
                }
                // Reserve the entire lower line for cost and capacity when
                // the action fits on one line. Keep the stacked variant for
                // long names and the large-type layout for accessibility.
                const float token=23,lockSize=18;
                float head=left+token+4;
                float verbEdge=head+Minimum(verb,14);
                float target=verbEdge+5;
                float nameEnd=right-lockSize-3;
                float headNeed=label.Length==0 ? float.PositiveInfinity :
                    Mathf.Ceil(hud.LabelWidth(label,17,true))+1;
                if(lane>0 && maximum>0 && nameEnd-target>=headNeed && split-area.y>=token+2)
                {
                    lane=0;
                    Emblem=new Rect(left,area.y+1,token,token);
                    Verb=Rect.MinMaxRect(head,area.y+1,verbEdge,split);
                    Title=Rect.MinMaxRect(target,area.y+1,nameEnd,split);
                    seal=new Rect(right-lockSize,area.y+5,lockSize,lockSize);
                }
                else if(lane>0)
                {
                    Emblem=new Rect(left+(lane-mark)*.5f,area.y+1,mark,mark);
                    Verb=Rect.MinMaxRect(left,Emblem.yMax,left+lane,area.yMax-2);
                    left=Verb.xMax+4;
                    seal=new Rect(right-18,area.y+5,18,18);
                    Title=Rect.MinMaxRect(left,area.y+1,seal.x-3,split);
                }
                else
                {
                    float side=split-area.y-2;
                    Emblem=new Rect(left,area.y+1,side,side);
                    Verb=default;
                    Title=Rect.MinMaxRect(Emblem.xMax+gap,area.y+1,right,split);
                    seal=new Rect(Emblem.xMax-12,Emblem.yMax-15,16,16);
                }
                var bed=Rect.MinMaxRect(left,split,right,area.yMax-3);
                Currency=default;
                Limit=default;
                Terms=bed;
                Amount="";
                if(maximum<=0) return;
                if(alloy)
                {
                    float icon=lane>0 ? coin : bed.height-2;
                    Currency=new Rect(left,bed.center.y-icon*.5f,icon,icon);
                    left=Currency.xMax+(lane>0 ? coinGap : 3);
                    bed.xMin=left;
                }
                // At small scales both 12 and 13 points can resolve to the
                // same eight-pixel font. Reserve complete pixels before
                // converting to design units, then keep the widths directly.
                // Subtracting absolute edges can round a tight fit down.
                float available=Mathf.Floor(bed.width-gap);
                int floor=lane>0 ? 12 : 13;
                float cost=Minimum(price,floor);
                float count=Minimum(caption,floor);
                if(count+cost>available)
                {
                    caption=quantity;
                    count=Minimum(caption,floor);
                }
                // The compact quote and the site count should scale
                // together. Do not spend all spare pixels on the digits.
                int size=lane>0 ? 15 : FieldHud.RequestedSize(16,100,hud.Display?.ScalePercent??100);
                float desired=Mathf.Ceil(hud.LabelWidth(price,size,false));
                float share=Mathf.Max(cost,Mathf.Min(desired,available-count));
                if(cost+count>available) share=available*cost/(cost+count);
                Amount=caption;
                float remaining=available-share;
                Terms=new Rect(left,bed.y,share,bed.height);
                Limit=new Rect(right-remaining,bed.y,remaining,bed.height);
            }
        }

        // Only an unmodified single-resource quote can use the treasury
        // mark. Keep substitutions and requirements literal.
        internal static (string Text,bool Alloy) OfferPrice(int price,int rare,string? condition,bool compact)
        {
            if(condition!=null) return (condition,false);
            if(rare>0) return ($"{price} A + {rare} R",false);
            return compact ? (price.ToString(),true) : ($"{price} alloy",false);
        }

        private void DrawProductionOffer(OrderFace face,Hull kind,Side company,string verb,string label,
            (string Text,bool Alloy) quote,int used,int limit,bool enabled,Color title)
        {
            var metal=enabled ? FactionInk(company) : Steel;
            // A stamped mark (an underline in tight spaces) and a closed
            // lock distinguish the states without colour or hover.
            if(enabled && (face.Grouped || face.Verb.width>0))
                CommandStamp(face.Emblem,Insignia(kind),metal);
            else
            {
                if(enabled)
                    ui.Fill(new Rect(face.Emblem.x+3,face.Emblem.yMax-2,face.Emblem.width-6,3),metal);
                SignAt(Insignia(kind),face.Emblem.center,face.Emblem.width,metal);
            }
            var seal=face.Lock(enabled);
            if(seal.width>0)
            {
                if(!face.Grouped && face.Verb.width==0) ui.Fill(seal,Enamel);
                SignAt(Sign.Lock,seal.center,seal.width,face.Grouped ? Steel : Snow);
            }
            if(face.Grouped)
            {
                if(face.Verb.width>0)
                {
                    ui.Fit(face.Verb,verb,14,FactionInk(company));
                    ui.Fit(face.SiteHeading,"Sites",14,Steel);
                }
                ui.Fit(face.Title,label,19,enabled ? title : CaptionInk,true);
                ui.Fit(face.Limit,face.Amount,15,used>=limit ? Amber : Steel,align:TextAnchor.MiddleCenter);
                SignAt(Sign.Alloy,face.Currency.center,face.Currency.width,CaptionInk);
                ui.Fit(face.Terms,quote.Text,17,Snow,true);
                return;
            }
            if(face.Verb.width>0)
            {
                ui.Fit(face.Verb,verb,15,enabled ? Snow : CaptionInk,align:TextAnchor.MiddleCenter);
                ui.Fit(face.Title,label,21,enabled ? title : CaptionInk,true);
            }
            else
            {
                var pair=CommandPair(ui,face.Title,verb,label,16,20,false);
                if(pair.Value.width>0)
                {
                    ui.Fit(pair.Lead,verb,16,enabled ? CaptionInk : Steel);
                    ui.Fit(pair.Value,label,20,enabled ? title : CaptionInk,true,minimum:14);
                }
                else ui.Fit(face.Title,verb+" "+label,19,enabled ? title : CaptionInk,true,minimum:12);
            }
            if(face.Currency.width>0) SignAt(Sign.Alloy,face.Currency.center,face.Currency.width,CaptionInk);
            ui.Fit(face.Terms,quote.Text,16,Snow,minimum:12);
            if(limit>0)
                ui.Fit(face.Limit,face.Amount,16,used>=limit ? Amber : CaptionInk,
                    align:TextAnchor.MiddleRight,minimum:12);
        }

        private const float OfferWidth=654;
        internal static Rect OfferArea(float x,float y,int count,int slot)
        {
            float width=OfferWidth/count;
            return new Rect(x+slot*width,y,width,TaskHeight);
        }

        // Keep the two learned targets fixed. A short status fits under
        // Operations. A binding, larger type or a running job gets as much
        // of the old reading surface as its text actually needs.
        internal readonly struct ActionPalette
        {
            internal readonly Rect Band,Commands,Operations,Stop,Status,Price;
            internal readonly bool Stacked;
            internal bool Split=>Commands.xMax<Stop.x;
            internal ActionPalette(FieldHud hud,float x,float y,string? state,string fee,bool shortcuts)
            {
                Band=new Rect(x,y+OrderHeight,ActionWidth,TaskHeight);
                Commands=new Rect(x,Band.y,OfferWidth,TaskHeight);
                Stop=new Rect(Commands.xMax,Band.y,ActionWidth-OfferWidth,TaskHeight);
                Operations=Status=Price=default;
                Stacked=false;
                if(state==null) return;
                Operations=new Rect(x,Band.y,158,TaskHeight);
                int panel=hud.Display?.ScalePercent??100;
                float Width(string caption,int size)=>hud.LabelWidth(caption,
                    Mathf.Max(size,FieldHud.RequestedSize(size,hud.TextSize,panel)),false);
                var second=KeyText(Operations,hud.PixelScale,0,true).Detail;
                if(fee.Length==0 && !CompactAt(hud.PixelScale) && CompactStrip(hud,shortcuts) &&
                    Width(state,15)*hud.PixelScale<=hud.Actual(second).width)
                {
                    Commands=Operations;
                    Status=second;
                    Stacked=true;
                    return;
                }
                const float inset=12;
                // Reserve a physical pixel for independently snapped edges.
                float need=Mathf.Max(Width(state,16),fee.Length==0 ? 0 : Width(fee,15));
                float span=Mathf.Min(OfferWidth-Operations.width-2*inset,
                    Mathf.Ceil(need+1/hud.PixelScale));
                float line=fee.Length==0 ? TaskHeight : TaskHeight*.5f;
                Status=new Rect(Operations.xMax+inset,Band.y,span,line);
                if(fee.Length!=0) Price=new Rect(Status.x,Status.yMax,span,line);
                Commands=new Rect(x,Band.y,Operations.width+2*inset+span,TaskHeight);
            }

            internal void Block(FieldHud hud)
            {
                if(!Split) hud.Block(Band);
                else { hud.Block(Commands); hud.Block(Stop); }
            }
        }

        internal static string OperationFee(DuelView v,Contact actor,RidgeSeatOverview? facts=null)
        {
            if(actor.Detail.DamagedBraces==GuardBrace.None || BraceStatus(v,actor)==null) return "";
            return RepairPosted(v,actor.Id,facts) ? AssignedRepair :
                $"Repair · {v.Config.RepairCost} alloy per brace";
        }

#if UNITY_EDITOR
        // Inactive test desk. Read the production palette's submitted hits,
        // including parent blockers and the real keyboard traversal order.
        internal FieldHud InspectPalette(DuelView report,int actor,int width,int height)
        {
            ui.LayoutOnly=true;
            ui.Display=hudSettings;
            ui.Begin(default);
            ui.BeginLayout(width,height,default);
            selected.Clear();
            selected.Add(actor);
            var actions=ActionArea;
            RidgeActions(report,CountRidge(report),actions.x,actions.y,false,out _);
            return ui;
        }
#endif

        private string? RidgeActions(DuelView v,RidgeTotals t,float x,float y,bool targeting,out string title)
        {
            const float orderWidth=OfferWidth;
            bool studying=!targeting && t.Count==1 && t.First!=null && RidgeAdvance.StudyAt(v,t.First).Id>0;
            bool train=(t.Producer!=null || studying) && !placement.HasValue;
            bool building=t.Builders>0 && !train;
            var active=!targeting && !placement.HasValue && !train && !building && !t.ShowConvoy &&
                t.Count==1 && t.First is { BuildTicks:0 } unit &&
                (RidgeDesigns.Added(unit.Kind) || unit.Kind is Hull.Patrol or Hull.Heavy or Hull.Scout) ? unit : null;
            string? state=active==null ? null : OperationStatus(v,active,CompactCommands);
            string fee=active==null ? "" : OperationFee(v,active,Overview(v));
            var palette=new ActionPalette(ui,x,y,state,fee,showFieldKeys);
            var band=palette.Band;
            var stop=palette.Stop;
            CommandSurface(palette.Commands,HudSurface.Command,Enamel,true,palette.Split);
            CommandSurface(stop,HudSurface.Command,ChartMetal,palette.Split,true);
            palette.Block(ui);
            if (ChoosingWoodland)
            {
                title=WoodlandInstruction();
                ui.Fit(new Rect(x+12,band.y,orderWidth-24,band.height),title,17,White,true);
                long version=woodlandVersion;
                CommandKey(new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height),
                    "Cancel",Shortcut(RidgeKey.Cancel),()=>
                    {
                        if(ChoosingWoodland && version==woodlandVersion) SetWoodlandPlan(null);
                    },active:true,binding:new HudTarget(version));
                return null;
            }
            if (ChoosingOperationTarget)
            {
                title=OperationHint(v,false);
                ui.Fit(new Rect(x+12,band.y,orderWidth-24,band.height),
                    "Click a target or an Operations row. Right-click to cancel.",17,White,true);
                CommandKey(new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height),
                    "Cancel","Esc",ClearOperationTarget,active:true);
                return null;
            }
            if (placement is Hull.Ferry or Hull.Dock)
            {
                Hull mode=placement.Value;
                title="Click a clear shore. Right-click or press Esc to cancel.";
                string task=mode==Hull.Ferry ? $"Ferry #{landingFerry}   ·   Leave room for the ramp" :
                    $"Dock   ·   {v.Config.Price(mode)} alloy   ·   {JobTime(v.Config.Duration(mode))} to build";
                ui.Fit(new Rect(x+12,band.y,orderWidth-178,band.height),task,17,White,true);
                var locate=new Rect(x+orderWidth-156,band.y,156,band.height);
                Divider(locate);
                CommandKey(locate,"View coast","",()=>ViewCoast(mode),binding:new HudTarget(landingFerry,(int)mode));
                CommandKey(new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height),
                    "Cancel","Esc",CancelBuild,active:true);
                return null;
            }
            if (PlacingBridge || PlacingCampus || positioningOperation)
            {
                title=PlacingCampus || positioningOperation ? CampusSiteHint : BridgeSiteHint;
                ui.Fit(new Rect(x+12,band.y,orderWidth-24,band.height),
                    PlacingCampus || positioningOperation ? "Left-click to place   ·   Right-click cancels" :
                    BridgeSiteHint,17,White,true);
                CommandKey(new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height),
                    "Cancel","Esc",CancelBuild,active:true);
                return null;
            }
            bool launching=train && t.Producer?.Kind==Hull.Dock;
            string? advice=null;
            if (placement.HasValue && v.Layout.FreePlacement)
                title="Place "+RidgeTitle(placement.Value,v.Own)+"   ·   Left-click a clear footprint. Right-click or Esc cancels.";
            else if (placement.HasValue)
                title="Place "+RidgeTitle(placement.Value,v.Own)+" on its marked pad. Esc cancels.";
            else if (studying) title="Research in progress. Train at another depot or HQ.";
            else if (train && t.Producer!=null)
                title=t.Producer.DeployTicks>0 ? $"Deploying {RidgeOrders.Name(t.Producer.Next)}  ·  {t.Producer.DeployTicks/(float)Duel.Rate:0.0}s left.  {Shortcut(RidgeKey.Roster)}   Crews" :
                    t.Producer.State==Work.Blocked ? "Clear the exits. Paid "+RidgeFee(t.Producer)+"." :
                    t.Producer.Queued>=v.Config.QueueLimit ? "Training queue full." :
                    launching ? $"Right-click open water to set a rally. {Shortcut(RidgeKey.Roster)} shows paid jobs." :
                    t.Roster.RetrainId>0 ? "Convert one unit to restore your workforce." :
                    t.Roster.Full ? "Unit limit reached, including queued units." :
                    t.Movers>0 ? "Train   /   Right-click ground to move selected units." :
                    t.Count>1 ? "Train at "+RidgeTitle(t.Producer.Kind,v.Own)+"   /   Shortest queue first." :
                    t.Producer.Queued>0 ? "Train   /   First job paid "+RidgeFee(t.Producer)+"." :
                    "Train   /   Right-click ground or a deposit to set a rally point.";
            else if (building && t.Count==1 && t.First!=null && t.First.State==Work.Build &&
                (t.First.PaidAlloy>0 || t.First.PaidRare>0))
                title="Build   /   Reserved "+RidgeFee(t.First)+".";
            else if (building) title=v.Layout.FreePlacement ?
                $"{SiteLedger(t.Roster)}   ·   Right-click a deposit, woodlot or foundation. Operations shows faction sites." :
                "Right-click a deposit, woodlot or foundation. Open Operations for faction sites.";
            else if (t.First!=null && t.First.BuildTicks>0) title="Construction   /   Paid "+RidgeFee(t.First)+".";
            else if (t.Count>0 && t.Count==t.Recon) title="Scouts are unarmed. Right-click ground to explore.";
            else if (t.Vessels>0) title="Right-click open water to sail. Select one vessel to berth at a friendly dock.";
            else if (t.Count==1 && t.First!=null && RidgeDesigns.Added(t.First.Kind))
                title=OperationPurpose(v,t.First);
            else if (t.Group.Allied>0) title="Right-click a destination or a visible enemy.";
            else if (t.Count>0) title="Right-click a visible enemy to attack.";
            else title="Destroy the opposing HQs, depots and towers.";
            bool worksLedger=false;
            // A live build, resume or paid order always keeps its normal
            // button. An unavailable construction row can describe the team.
            if (t.Count==1 && t.First?.Kind==Hull.Ferry)
                FerryActions(v,t.First,new Rect(x,band.y,orderWidth,band.height),out title);
            else if (t.Count==1 && t.First is Contact boat && boat.Kind==Hull.Skimmer &&
                boat.State!=Work.Return && RidgeOrders.HasLastLoad(v,boat,boat.NodeId))
            {
                title="Only delivered alloy is credited. A working dock must be reachable.";
                var button=new Rect(x,band.y,177,band.height);
                CommandKey(button,"Return load","",()=>ReturnSkimmer(boat.Id,boat.NodeId),
                    binding:new HudTarget(boat.Id,target:boat.NodeId,sighting:boat.Sighting));
                ui.Fit(new Rect(button.xMax+12,band.y,orderWidth-button.width-24,band.height),
                    "Returns cargo and resumes work if the shoal is available.",15,White);
            }
            else if(t.ShowConvoy)
            {
                title=t.Linked>0 ? "Move the protected unit alone to keep its escort." :
                    "Select Orders to assign an escort.";
                DrawConvoy(v,t,new Rect(x,band.y,orderWidth,band.height),ConvoyStatus(v,t));
            }
            else if (train || building)
            {
                int count=launching ? 3 : 4;
                bool group=building && v.Layout.FreePlacement;
                for (int i=0;i<count;i++)
                {
                    Hull kind=launching ? (i==0 ? Hull.Skimmer : i==1 ? Hull.Cutter : Hull.Ferry) :
                        train ? (i==0 ? Hull.Worker : i==1 ? Hull.Patrol : i==2 ? Hull.Scout : Hull.Heavy) :
                        (i==0 ? Hull.Depot : i==1 ? Hull.Tower : i==2 ? Hull.Base : Hull.Dock);
                    string label=RidgeTitle(kind,v.Own);
                    var training=train ? RidgeOrders.Training(v,selected,kind,t.Roster) : null;
                    bool enabled=train ? training.HasValue : CanBuildSelection(v,kind);
                    int foundation=0,used=0,limit=0;
                    int price=v.Config.Price(kind),rare=v.Config.RareCost(kind);
                    string? cost=null;
                    int donor=train && kind==Hull.Worker ? t.Roster.RetrainId : -1;
                    var fighter=RidgeSelection.Find(v,donor);
                    if (fighter!=null) cost=$"Use {RidgeOrders.Name(fighter.Kind)} #{donor}";
                    bool techOnly=train && kind==Hull.Heavy && v.Config.Progression && !v.Siege;
                    bool yardOnly=train && kind==Hull.Heavy && v.Config.HeavyYard && !t.Yard;
                    if (studying) cost="Researching";
                    else if (techOnly) cost="Needs Siege";
                    else if (yardOnly) cost="Needs depot";
                    if (building && v.Layout.FreePlacement)
                    {
                        used=RidgeSiting.Count(v,kind);
                        limit=v.Config.BuildingLimit(kind);
                    }
                    else if (building)
                    {
                        int pad=RidgeOrders.PadFor(v,kind);
                        var site=RidgeBuilding(v,pad);
                        foundation=site?.Id??0;
                        if (HasBuilder(v,pad)) cost="In progress";
                        else if (site!=null) cost=site.BuildTicks==0 ? "Built" : "Resume free";
                    }
                    var button=OfferArea(x,band.y,count,i);
                    if(i>0) Divider(button);
                    if (ui.Highlight(button))
                    {
                        if (studying) advice=title;
                        else if (techOnly) advice="Select Tech. Complete one doctrine at a depot, then research Siege.";
                        else if (yardOnly) advice="Select a completed depot that is free to train a heavy.";
                        else if (fighter!=null)
                            advice=$"This consumes {RidgeOrders.Name(fighter.Kind)} #{donor} to train a worker.";
                        else if (!enabled && building)
                            advice=RidgeOrders.BuildNeed(v,selected,kind);
                        else if (!enabled && (v.Stock<price || v.Rare<rare))
                        {
                            int alloyDue=Mathf.Max(0,price-v.Stock),rareDue=Mathf.Max(0,rare-v.Rare);
                            advice=alloyDue==0 ? $"Need {rareDue} more rare ore." :
                                rareDue==0 ? $"Need {alloyDue} more alloy." :
                                $"Need {alloyDue} more alloy and {rareDue} more rare ore.";
                        }
                        else if (!enabled) advice=title;
                        else if (launching)
                            advice=VesselPurpose(v,kind)+$"   ·   {JobTime(v.Config.Duration(kind))} to build";
                        else if (kind==Hull.Dock)
                            advice=$"Dock   ·   {JobTime(v.Config.Duration(kind))}   ·   Choose a shore with dry access and a clear launch.";
                        else if (building && v.Layout.FreePlacement)
                            advice=$"{label}   ·   {v.Config.Duration(kind)/(float)Duel.Rate:0.#} s to build   ·   Type limit {limit}   ·   {SiteLedger(t.Roster)}   ·   Click to choose a site.";
                        else if (kind==Hull.Scout) advice=$"Unarmed   ·   {RidgeAdvance.Sight(v,kind)/1000f:0.#} m sight   ·   Send scouts to find enemy positions.";
                        else if (rare>0 && !building) advice=$"Train {label} for {price} alloy and {rare} rare.";
                    }
                    // A worker can have money reserved against another
                    // foundation. Do not infer availability from stock.
                    bool live=enabled && !studying;
                    Color tint=ui.Cell(button,
                        ()=>{
                            var now=view;
                            if (now==null || now.ConfigRevision!=v.ConfigRevision) return;
                            if (train && kind==Hull.Worker)
                            {
                                // A displayed alloy purchase may never silently
                                // sacrifice a combat unit after a snapshot change.
                                if (RidgeEconomy.RetrainId(now)!=donor)
                                { Notice("Worker cost changed. Check the new order."); return; }
                            }
                            if (train) Train(kind,training); else StartBuild(kind);
                        },
                        enabled:live,current:placement==kind,stacked:true,
                        binding:new HudTarget(training?.Unit ?? t.First?.Id ?? 0,(int)kind,
                            train ? donor : foundation,(int)(train ? Maneuver.Train : Maneuver.Build),v.ConfigRevision));
                    string verb=launching ? "Launch" : train ? "Train" : "Build";
                    var quote=OfferPrice(price,rare,cost,limit>0 && CompactStrip(ui,showFieldKeys));
                    var face=new OrderFace(ui,button,verb,quote.Text,used,limit,quote.Alloy,showFieldKeys,label,group ? i : -1);
                    if(i==0) worksLedger=face.Grouped;
                    group=face.Grouped;
                    DrawProductionOffer(face,kind,v.Own,verb,label,quote,used,limit,live,tint);
                }
            }
            else if (state!=null)
            {
                CommandKey(palette.Operations,"Operations",Shortcut(RidgeKey.Operations),ToggleOperations,
                    active:operationsOpen,detail:palette.Stacked ? state : "");
                if(!palette.Stacked)
                {
                    ui.Fit(palette.Status,state,16,White);
                    if(fee.Length!=0) ui.Fit(palette.Price,fee,15,Amber);
                }
            }
            else
            {
                string instruction=t.Group.Count==0 ? "Select workers to gather alloy. Select HQ to train." :
                    t.Count==0 ? "Allied units can move or attack when eligible. Other orders stay with their owner." :
                    t.First!=null && t.First.BuildTicks>0 ? (HasBuilder(v,t.First) ?
                        "Foundations do not count toward victory." : "Select a worker and right-click here to resume.") :
                    t.First?.Kind==Hull.Tower ? "Towers fire automatically within range." :
                    t.Count==1 && t.First!=null && RidgeStats.Marine(t.First.Kind) ? VesselPurpose(v,t.First.Kind) :
                    t.Vessels>0 ? "Water orders move vessels. Land orders move ground units." :
                    "Right-click to move. Ctrl/Cmd + 1–9 saves a group.";
                ui.Fit(new Rect(x+12,band.y,orderWidth-24,band.height),instruction,17,White);
            }
            Divider(stop);
            if (placement.HasValue)
                CommandKey(stop,"Cancel","Esc",CancelBuild,active:true);
            else
            {
                if (train && stop.Contains(Pointer/Scale))
                    advice="Stop clears rally and targeting orders. Paid training continues.";
                // Stop interrupts the selection, even when every build is
                // locked. Separate that command from the four site quotes.
                if(worksLedger && t.CanStop)
                    ui.Fill(new Rect(stop.x+1,stop.y+2,stop.width-3,stop.height-4),ui.Tint(Caution,HudSurface.Command));
                var stopInk=ui.Cell(stop,StopSelection,t.CanStop);
                float inset=worksLedger ? 45 : 37;
                SignAt(Sign.Halt,new Vector2(stop.x+inset,stop.center.y),26,t.CanStop ? Amber : Steel);
                ui.Fit(new Rect(stop.x+inset+20,stop.y,stop.width-inset-23,stop.height),"Stop",19,stopInk,true);
            }
            return advice;
        }

        // Tags are world targets, not button panels. The same rendered
        // rectangles are used by the controls owner's hover and click resolver.
        private readonly List<(Rect Box,int Id)> ridgeNodes=new List<(Rect,int)>(RidgeLayout.MaxSites);
        private readonly List<(Rect Box,int Id)> ridgePads=new List<(Rect,int)>(RidgeLayout.PadCount);
        private readonly List<(Rect Box,int Id)> ridgeContacts=new List<(Rect,int)>(12);
        private ulong labelSubmission;
        private readonly MarkerLayout ridgePins=new();
        private readonly List<(int Id,Vector2 Point,bool Pad,bool Compact)> ridgeSites=
            new List<(int,Vector2,bool,bool)>(RidgeLayout.MaxSites+RidgeLayout.PadCount);

        private int RidgeNodeLabel(Vector2 pixel) => RidgeTagAt(ridgeNodes,pixel);
        private int RidgePadLabel(Vector2 pixel) => RidgeTagAt(ridgePads,pixel);
        private int RidgeContactLabel(Vector2 pixel) => RidgeTagAt(ridgeContacts,pixel);

        private int RidgeTagAt(List<(Rect Box,int Id)> labels,Vector2 pixel)
        {
            if (clean || !CanCommand || Scale<=0) return -1;
            var point=new Vector2(pixel.x/Scale,ui.H-pixel.y/Scale);
            foreach (var label in labels)
            {
                if (!label.Box.Contains(point)) continue;
                var current=view==null ? null : ridge!.InputReport(view);
                if (current==null) return -1;
                if (labels==ridgeNodes && !RidgeSelection.KnownPosition(current,label.Id,out _)) return -1;
                if (labels==ridgePads && !RidgeOrders.OfferedPad(current,label.Id)) return -1;
                if (labels==ridgeContacts && RidgeSelection.Find(current,label.Id)==null) return -1;
                return label.Id;
            }
            return -1;
        }

        // Keep the same clearance above the two live command surfaces when
        // they reflow. The map and tools reserve their own rectangles.
        private Rect MarkerArea => Rect.MinMaxRect(5,HeaderY+HeaderHeight+8,ui.W-5,Mathf.Min(SelectionArea.y,ActionArea.y)-6);

        // Like the picking grid, this is a broad phase only. Pool links across
        // repaints and test exact rectangles locally. No actor or label cap.
        internal sealed class MarkerLayout
        {
            private const float Cell=2*SurveyGroups.Span;
            private readonly List<Rect> pins=new(352);
            private readonly List<int> bodies=new();
            private readonly Dictionary<int,Rect> dockDiagonals=new();
            private readonly Vector2[] dockCorners=new Vector2[BoxCorners];
            private readonly List<int> heads=new();
            private readonly List<(int Pin,int Next)> links=new();
            private int columns,rows,controls;
            private Rect area;
            private float clearance,displayScale;
            public List<Rect>.Enumerator GetEnumerator() => pins.GetEnumerator();

            internal void Begin(Rect field,float scale)
            {
                pins.Clear();
                bodies.Clear();
                dockDiagonals.Clear();
                controls=0;
                links.Clear();
                heads.Clear();
                area=field;
                // Keep a visible separation at small and fractional display scales.
                displayScale=scale;
                clearance=Mathf.Max(3,2/scale);
                columns=Mathf.Max(1,Mathf.CeilToInt(area.width/Cell));
                rows=Mathf.Max(1,Mathf.CeilToInt(area.height/Cell));
                for(int i=0;i<columns*rows;i++) heads.Add(-1);
            }

            private int X(float x) => Mathf.Clamp(Mathf.FloorToInt((x-area.x)/Cell),0,columns-1);
            private int Y(float y) => Mathf.Clamp(Mathf.FloorToInt((y-area.y)/Cell),0,rows-1);

            // Freeze only the current control reservations. Live geometry
            // can overlap other geometry but must never claim a control.
            internal void EndControls()=>controls=pins.Count;
            internal bool OnField(Rect box)
            {
                if(box.yMax>area.yMax || box.y<area.y || box.x<area.x || box.xMax>area.xMax) return false;
                for(int i=0;i<controls;i++) if(pins[i].Overlaps(box)) return false;
                return true;
            }

            // The hit test uses HUD units while the painter snaps both
            // origin and extent. Reserve their union even at fractional DPI.
            internal Rect Bounds(FieldHud hud,Rect box)
            {
                var ink=hud.Actual(box);
                return Rect.MinMaxRect(Mathf.Min(box.x,ink.x/displayScale),Mathf.Min(box.y,ink.y/displayScale),
                    Mathf.Max(box.xMax,ink.xMax/displayScale),Mathf.Max(box.yMax,ink.yMax/displayScale));
            }
            internal void Control(FieldHud hud,Rect box)=>Add(Bounds(hud,box));

            // Like ClipInset, intersect the two axis intervals. A subpixel
            // intersection still cuts the stroke. Keep parameters in double
            // when an inspection camera projects an endpoint far off screen.
            private static bool StrokeInterval(Vector2 a,Vector2 b,Rect box,double inset,
                out double start,out double end)
            {
                static bool Axis(double from,double to,double low,double high,ref double lo,ref double hi)
                {
                    if(low>=high) return false;
                    if(from==to) return from>=low && from<=high;
                    double first=(low-from)/(to-from),last=(high-from)/(to-from);
                    if(first>last) (first,last)=(last,first);
                    lo=System.Math.Max(lo,first);
                    hi=System.Math.Min(hi,last);
                    return lo<hi;
                }
                start=0;
                end=1;
                return Axis(a.x,b.x,box.xMin+inset,box.xMax-inset,ref start,ref end) &&
                    Axis(a.y,b.y,box.yMin+inset,box.yMax-inset,ref start,ref end);
            }

            // Reused until the next stroke. Only the frozen controls cut
            // geometry. Actors and later labels must not erase a footprint.
            private readonly List<(Vector2 From,Vector2 To)> strokes=new();
            private readonly List<(double From,double To)> cuts=new();
            internal List<(Vector2 From,Vector2 To)> ClipStroke(Vector2 a,Vector2 b,float width)
            {
                strokes.Clear();
                cuts.Clear();
                if(!float.IsFinite(a.x) || !float.IsFinite(a.y) || !float.IsFinite(b.x) || !float.IsFinite(b.y) ||
                    !float.IsFinite(width) || width<=0 || !float.IsFinite(displayScale) || displayScale<=0 || a==b)
                    return strokes;
                // Include the snapped endpoints, minimum one-pixel stroke
                // and rotated corner when clipping a projected path.
                double pad=width*.5+System.Math.Sqrt(2)*1.5/displayScale;
                if(!StrokeInterval(a,b,area,pad,out var start,out var end)) return strokes;
                for(int i=0;i<controls;i++)
                {
                    if(!StrokeInterval(a,b,pins[i],-pad,out var lo,out var hi) || hi<=start || lo>=end) continue;
                    int j=cuts.Count;
                    while(j>0 && cuts[j-1].From>lo) j--;
                    cuts.Insert(j,(lo,hi));
                }
                Vector2 At(double t)=>new((float)(a.x+((double)b.x-a.x)*t),(float)(a.y+((double)b.y-a.y)*t));
                void AddSpan(double lo,double hi)
                {
                    if(lo>=hi) return;
                    var from=At(lo);
                    var to=At(hi);
                    if(from!=to) strokes.Add((from,to));
                }
                foreach(var cut in cuts)
                {
                    AddSpan(start,cut.From);
                    start=System.Math.Max(start,cut.To);
                }
                AddSpan(start,end);
                return strokes;
            }

            internal void Add(Rect pin)=>Body(pin,0);
            internal void Body(Rect pin,int actor)
            {
                if(!pin.Overlaps(area)) return;
                int index=pins.Count;
                pins.Add(pin);
                bodies.Add(actor);
                int left=X(pin.x),right=X(pin.xMax),bottom=Y(pin.yMax);
                for(int y=Y(pin.y);y<=bottom;y++)
                for(int x=left;x<=right;x++)
                {
                    int cell=y*columns+x;
                    links.Add((index,heads[cell]));
                    heads[cell]=links.Count-1;
                }
            }

            // At an oblique shore the apron rectangle includes empty land.
            // Keep its broad reservation, but also bound the same projected
            // corners along both diagonals. A separating axis proves a clear
            // gap without moving the worker's badge or testing hidden actors.
            internal void DockBody(Camera lens,FieldHud hud,Vector3 ground,Quaternion rotation,Vector3 size,int id)
            {
                if(ProjectBody(lens,hud,ground,rotation,size,dockCorners) is not Rect box || !box.Overlaps(area)) return;
                Vector2 low=Vector2.positiveInfinity,high=Vector2.negativeInfinity;
                foreach(var point in dockCorners)
                {
                    var diagonal=new Vector2(point.x+point.y,point.x-point.y);
                    low=Vector2.Min(low,diagonal);
                    high=Vector2.Max(high,diagonal);
                }
                dockDiagonals.Add(pins.Count,Rect.MinMaxRect(low.x,low.y,high.x,high.y));
                Body(box,id);
            }

            internal bool Fits(Rect box)=>Fits(box,0);
            private bool Fits(Rect box,int attached,bool foot=false,int adjacent=-1)
            {
                if(!OnField(box)) return false;
                var padded=Rect.MinMaxRect(box.x-clearance,box.y-clearance,box.xMax+clearance,box.yMax+clearance);
                int left=X(padded.x),right=X(padded.xMax),bottom=Y(padded.yMax);
                for(int y=Y(padded.y);y<=bottom;y++)
                for(int x=left;x<=right;x++)
                    for(int i=heads[y*columns+x];i>=0;i=links[i].Next)
                    {
                        int pin=links[i].Pin;
                        if(pin==adjacent) continue;
                        if(attached>0 && bodies[pin]==attached) continue;
                        if(!padded.Overlaps(pins[pin])) continue;
                        if(foot && dockDiagonals.TryGetValue(pin,out var dock) &&
                            (padded.xMax+padded.yMax<dock.xMin || padded.xMin+padded.yMin>dock.xMax ||
                             padded.xMax-padded.yMin<dock.yMin || padded.xMin-padded.yMax>dock.yMax)) continue;
                        return false;
                    }
                return true;
            }

            // A site's width along the ground is not its height on screen.
            // Join the existing label at the edge away from its anchor. Only
            // that exact label may share a seam. Do not move another pin,
            // the directional tick, the ownership glyph or the hit target.
            internal Rect SiteMeter(Rect badge,Vector2 anchor,int attached)
            {
                int slot=pins.Count-1;
                if(slot<controls || bodies[slot]!=0 || pins[slot]!=badge) return default;
                bool above=anchor.y>=badge.center.y;
                float width=Mathf.Min(LandmarkMeter,badge.width-8);
                var frame=new Rect(badge.center.x-width*.5f,above ? badge.y-6 : badge.yMax,width,6);
                if(Fits(frame,attached,adjacent:slot))
                {
                    Add(frame);
                    return frame;
                }
                // A close neighbour or control owns the outside edge. The
                // far inset is already reserved by the label. Keep its
                // selected outline and a thin condition track.
                frame.height=3;
                frame.y=above ? badge.y+1 : badge.yMax-4;
                return frame;
            }

            // A role mark can touch its own hull. It can never be moved
            // down an arbitrary row, across a neighbour or onto a control.
            internal Rect? Foot(int id,Vector2 below,Vector2 above,float width,float height)
            {
                for(int i=0;i<2;i++)
                {
                    var edge=i==0 ? below : above;
                    var mark=new Rect(edge.x-width*.5f,i==0 ? edge.y+2 : edge.y-2-height,width,height);
                    if(!Fits(mark,id,foot:true)) continue;
                    Add(mark);
                    return mark;
                }
                return null;
            }

            // HQ roofs and turning guns overhang round walls. A side tag
            // on their enclosing rectangle can look attached to a nearby
            // guard. Prefer the live plate, never another actor's space.
            internal Rect? Apron(int id,Vector2 a,Vector2 b,float width,float height)
            {
                if(b.y>a.y) (a,b)=(b,a);
                for(int i=0;i<3;i++)
                {
                    var edge=i==0 ? (a+b)*.5f : i==1 ? a : b;
                    if(a.y-edge.y>height*.25f || !OnField(Center(edge,1))) continue;
                    var box=new Rect(edge.x-width*.5f,a.y+4,width,height);
                    if(!Fits(box,id)) continue;
                    Add(box);
                    return box;
                }
                return null;
            }

            // The first clear local position wins. If all eight are taken,
            // leave the machine or ground target available without a remote tag.
            internal Rect? Place(Vector2 anchor,float gap,float width,float height,float flank=0,Rect? silhouette=null,
                int attached=0)
            {
                float sign=flank==0 ? 1 : flank;
                for(int attempt=0;attempt<8;attempt++)
                {
                    int slot=flank!=0 && attempt<4 ? (attempt+2)%4 : attempt;
                    float dx=slot<2 ? 0 : (slot%2==0 ? sign : -sign);
                    float dy=slot==0 || slot==4 || slot==5 ? -1 : slot==2 || slot==3 ? 0 : 1;
                    Vector2 start=anchor;
                    if(silhouette is Rect body)
                    {
                        if(dx!=0) start.x=dx<0 ? body.xMin : body.xMax;
                        if(dy!=0) start.y=dy<0 ? body.yMin : body.yMax;
                    }
                    // Allow the last four corners a short sideways step
                    // around a neighbouring pin in a crowded rank.
                    float reach=slot>=4 ? gap+height*.25f : gap;
                    var box=new Rect(start.x+dx*(reach+width*.5f)-width*.5f,
                        start.y+dy*(gap+height*.5f)-height*.5f,width,height);
                    if(!Fits(box,attached)) continue;
                    Add(box);
                    return box;
                }
                return null;
            }
        }

        // Land, dock and landing previews share one projected silhouette.
        // Keep both colours on identical spans and leave picking untouched.
        private void DrawSiteStroke(Vector3 a,Vector3 b,float near,Color tint)
        {
            if(a.z<=near || b.z<=near) return;
            const float outline=4,core=2;
            foreach(var stroke in ridgePins.ClipStroke(ui.HudPixel(a)/Scale,ui.HudPixel(b)/Scale,outline))
            {
                Line(stroke.From,stroke.To,Ink,outline);
                Line(stroke.From,stroke.To,tint,core);
            }
        }

        // Match the inset's square and cross. Ownership comes from the live
        // report, never from the tint (an ally can have white markings).
        private void OwnerMark(Vector2 centre,bool own,Color tint,float size)
        {
            if(own) ui.Fill(Center(centre,size*2/3),tint);
            else
            {
                ui.Fill(new Rect(centre.x-size*.5f,centre.y-1,size,2),tint);
                ui.Fill(new Rect(centre.x-1,centre.y-size*.5f,2,size),tint);
            }
        }

        internal static (int Face,int Scaled,float Height) MarkerType(FieldHud hud,bool compact)
        {
            int regular=compact ? 14 : 16;
            int face=Mathf.RoundToInt(regular*Mathf.Max(100,hud.TextSize)*.01f);
            return (regular,face,Mathf.Ceil(Mathf.Max(face,8/hud.PixelScale)*1.5f)+4);
        }

        private void RidgeTag(List<(Rect Box,int Id)>? labels,int id,Vector2 anchor,float gap,
            string caption,float width,Color color,bool compact,bool chosen=false,float flank=0,Rect? silhouette=null,
            bool? own=null,string? secondary=null,int attached=0,(Vector2 A,Vector2 B)? apron=null,
            Contact? structure=null)
        {
            if(!ridgePins.OnField(Center(anchor,1))) return;
            var (face,scaled,height)=MarkerType(ui,compact);
            float left=own.HasValue ? 21 : 9;
            float name=ui.LabelWidth(caption,scaled,true);
            float suffix=secondary==null ? 0 : 8+ui.LabelWidth(secondary,scaled,false);
            width=Mathf.Max(width,Mathf.Ceil(left+name+suffix+9));
            Rect box;
            if(apron is { } edge && ridgePins.Apron(id,edge.A,edge.B,width,height) is Rect front)
            {
                box=front;
                anchor=new Vector2(front.center.x,Mathf.Max(edge.A.y,edge.B.y));
                attached=id;
            }
            else if(ridgePins.Place(anchor,gap,width,height,flank,silhouette,attached) is Rect local) box=local;
            else
            {
                // Preserve visible damage when a long production caption
                // cannot fit. The reduced mark is passive, just like a
                // mobile meter, and follows the same local placement rules.
                if(structure!=null && Damaged(structure) && own.HasValue &&
                    ridgePins.Place(anchor,gap,LandmarkMeter+20,14,flank,silhouette,attached) is Rect strip)
                {
                    ui.Fill(strip,Ink);
                    if(chosen) ui.Edge(strip,White,1);
                    OwnerMark(new Vector2(strip.x+9,strip.center.y),own.Value,color,9);
                    DamageMeter(new Rect(strip.x+17,strip.y+4,LandmarkMeter,6),structure);
                }
                return;
            }

            // Keep the directional tick inside the caption nearest its owner.
            // Detached dots used to run right through a neighbouring symbol.
            ui.Fill(box,Ink);
            if(chosen) ui.Edge(box,White,1);
            if(structure!=null && Damaged(structure))
            {
                var meter=ridgePins.SiteMeter(box,anchor,attached);
                if(meter.width>0) DamageMeter(meter,structure);
            }
            float x=Mathf.Clamp(anchor.x,box.x+7,box.xMax-7);
            float y=Mathf.Clamp(anchor.y,box.y+7,box.yMax-7);
            if(anchor.y<box.y || anchor.y>box.yMax)
                ui.Fill(new Rect(x-5,anchor.y<box.y ? box.y : box.yMax-3,10,3),color);
            else
                ui.Fill(new Rect(anchor.x<box.x ? box.x : box.xMax-3,y-5,3,10),color);
            if(own.HasValue) OwnerMark(new Vector2(box.x+11,box.center.y),own.Value,color,9);
            var text=new Rect(box.x+left,box.y,box.width-left-9-suffix,box.height);
            ui.Text(text,caption,face,White,true,TextAnchor.MiddleCenter);
            if(secondary!=null)
                ui.Text(new Rect(text.xMax+8,box.y,suffix-8,box.height),secondary,face,Quiet);
            if(labels!=null) BindMarker(ui,labels,box,id);
        }

        // Use the same device boundaries as Fill, including
        // fractional-scale displays and the delayed input history.
        internal static void BindMarker(FieldHud hud,List<(Rect Box,int Id)> targets,Rect box,int id)
        {
            Rect pixels=hud.Actual(box);
            float scale=hud.PixelScale;
            targets.Add((new Rect(pixels.position/scale,pixels.size/scale),id));
        }

        private static bool RidgeCompact(float depth,float focal)=>depth>focal/15;
        private static bool RidgeCompact(Camera lens,Vector3 world,float focal) =>
            RidgeCompact(Vector3.Dot(lens.transform.forward,world-lens.transform.position),focal);

        private void RidgeGroundMarks(DuelView v,bool builders,float focal,Vector2 pointer,int nodeLabel)
        {
            var scene=ridge!;
            ridgeSites.Clear();
            bool close=scene.CameraPath.FocusId!=0 && scene.CameraPath.Distance<6;
            for (int i=0;i<v.Layout.SiteTotal;i++)
            {
                if (!RidgeSelection.KnownPosition(v,i,out var node)) continue;
                var world=scene.OreBounds(v.Layout,i).center;
                if (!ui.Project(scene.Lens,world,out var p) || !ridgePins.OnField(Center(p,16))) continue;
                // Keep the sight line behind a close-up clear. Inspection
                // and the inset still use the same seat-visible deposits.
                if (close && i!=nodeLabel && (p-pointer).sqrMagnitude>30*30) continue;
                int left=v.Remaining[i];
                Color tint=left==0 || !v.Observed(i) ? Quiet : RidgeLayout.IsRare(node.Type) ? Amber : White;
                // Keep the two stock symbols distinct even without colour.
                // An unobserved seam has no live balance to advertise.
                ui.Fill(Center(p,14),Ink);
                if (v.Observed(i) && left==0)
                    ui.Fill(new Rect(p.x-4,p.y-1,8,2),Quiet);
                else if (RidgeLayout.IsRare(node.Type))
                {
                    var delta=new Vector2(2.5f,2.5f);
                    Line(p-delta,p+delta,tint,7);
                }
                else
                {
                    ui.Fill(new Rect(p.x-2,p.y-4,4,3),tint);
                    ui.Fill(new Rect(p.x-5,p.y,4,3),tint);
                    ui.Fill(new Rect(p.x+1,p.y,4,3),tint);
                }
                ridgePins.Add(Center(p,16));
                ridgeSites.Add((i,p,false,RidgeCompact(scene.Lens,world,focal)));
            }
            if (!builders || v.Layout.FreePlacement) return;
            for (int i=0;i<v.Layout.ActivePads;i++)
            {
                if (!RidgeOrders.OfferedPad(v,i)) continue;
                Hull kind=RidgeLayout.Structure(i);
                if (placement.HasValue && placement.Value!=kind || RidgeBuilding(v,i)!=null) continue;
                var pad=v.Layout.Pad(i);
                var world=scene.Ground(pad.X,pad.Y)+Vector3.up*(RidgeIndustry.PadHeight*.5f);
                if (!ui.Project(scene.Lens,world,out var p) || !ridgePins.OnField(Center(p,23))) continue;
                bool ready=RidgeOrders.Build(v,selected,i,kind).Allowed;
                Color tint=ready ? Mint : Quiet;
                ui.Edge(Center(p,19),Ink,4);
                ui.Edge(Center(p,17),tint,2);
                ridgePins.Add(Center(p,23));
                ridgeSites.Add((i,p,true,RidgeCompact(scene.Lens,world,focal)));
            }
        }

        private int FocusedSite(Vector2 pointer,int nodeLabel,int padLabel)
        {
            // Keep a hovered caption alive when the pointer moves from the
            // site to its printed amount. Never use a prior balance or pose.
            int focus=-1;
            float nearest=float.PositiveInfinity;
            for(int j=0;j<ridgeSites.Count;j++)
            {
                var site=ridgeSites[j];
                if(site.Id==(site.Pad ? padLabel : nodeLabel)) { focus=j; break; }
                float distance=(site.Point-pointer).sqrMagnitude;
                float reach=site.Compact ? 14 : 30;
                if(distance>=nearest || distance>reach*reach) continue;
                focus=j;
                nearest=distance;
            }
            return focus;
        }

        private void RidgeSiteTags(DuelView v,bool builders,bool skimmers,int focus,bool inspect)
        {
            for(int j=0;j<ridgeSites.Count;j++)
            {
                if((focus==j)!=inspect) continue;
                var (i,p,pad,compact)=ridgeSites[j];
                if (pad)
                {
                    Hull kind=RidgeLayout.Structure(i);
                    bool ready=RidgeOrders.Build(v,selected,i,kind).Allowed;
                    bool assigned=HasBuilder(v,i);
                    if (!inspect && !placement.HasValue && !assigned && (compact || !ready)) continue;
                    string suffix=assigned ? " · assigned" : " pad";
                    string label=RidgeTitle(kind,v.Own)+suffix;
                    RidgeTag(ridgePads,i,p,15,label,14+label.Length*(compact?7:8),
                        ready ? Mint : Quiet,compact,ready && placement==kind);
                    continue;
                }
                if (!RidgeSelection.KnownPosition(v,i,out var node)) continue;
                bool wet=v.Layout.WetNode(i);
                if (!inspect && (!(wet ? skimmers : builders) || compact || placement.HasValue)) continue;
                int left=v.Remaining[i];
                bool rare=RidgeLayout.IsRare(node.Type);
                string name=wet ? "Shoal · alloy" : rare ? "Rare" : "Alloy";
                int survey=v.SurveyTick(i);
                string text=left<0 ? name+" · move closer to survey" :
                    v.Observed(i) ? (left==0 ? name+" depleted" : name+" "+left) :
                    survey<0 ? name+" · estimate "+left :
                    $"{name} · last {left} ({(v.Tick-survey)/Duel.Rate}s ago)";
                Color tint=left==0 || !v.Observed(i) ? Quiet : rare ? Amber : White;
                RidgeTag(ridgeNodes,i,p,compact ? 13 : 15,text,16+text.Length*8,tint,true);
            }
        }

        // Two leads may pass in one screen pixel at survey distance. Their
        // slots are per seat and repopulated only from currently seen actors.
        private (Rect Body,float Radius,Contact? Unit)[] ridgeLeads=
            System.Array.Empty<(Rect,float,Contact?)>();

        private readonly Dictionary<int,Rect> siteBounds=new();

        // The same card rectangles own paint, input and marker exclusion.
        // Do this before reading previous hover labels. A newly opened card
        // may now own the pointer, or a shorter card can release it again.
        private void ReserveCommandCards(DuelView v)
        {
            void Reserve(Rect box)=>ridgePins.Control(ui,box);
            if(ordersOpen)
            {
                Reserve(OrdersCard);
                Reserve(IntentCard);
            }
            if(utilitiesOpen)
            {
                Reserve(ServicesCard);
                Reserve(SiteGridCard(PrioritySite(v)!=null));
            }
            if(rosterOpen || ShowCrossingsCard(v)) Reserve(RosterCard);
            if(tacticsOpen && CanCommand) Reserve(TacticsCard);
            if(campusOpen && ShowCampus(v)) Reserve(PlacingCampus ? CampusSiteCard : CampusCard);
            if(operationsOpen) Reserve(OperationsArea);
            if(ShowPlanCard(v)) Reserve(PlanBox);
            if(!ShowAimControls(v)) return;
            if(positioningOperation && SiteOperator(v)!=null) Reserve(OperationSiteCard);
            if(SiteAiming) Reserve(CurrentAimCard);
            if(coordinateText!=null) Reserve(CoordinateCard(ui.W,ui.H));
        }

        private bool RidgeMarkers(DuelView v,bool builders,Rect projects,bool skimmers=false,bool collectors=false)
        {
            // Watch has no command totals. Bind its own authorized rows here.
            if(watch!=null) insetMarks.Observe(v,selected);
            var scene=ridge!;
            var lens=scene.Lens;
            float scale=Scale;
            float focal=RidgeSelection.FocalPixels(lens)/scale;
            bool visible=false;
            Vector2 pointer=Pointer/scale;
            var field=MarkerArea;
            ridgePins.Begin(field,scale);
            mobileGroups.Clear();
            footMarks.Clear();
            siteBounds.Clear();
            if (watch==null)
            {
                ReserveTools(ridgePins,ui,showFieldKeys);
                Rail.Reserve(ridgePins,ui);
                ReserveCommandCards(v);
            }
            if (!crossingsOpen && v.IsParticipantSeat(v.Seat)) ReserveInset(v,projects);
            if (projects.width>0) ridgePins.Add(projects);
            ridgePins.EndControls();
            bool inspect=!dragging && !PlacingBridge && !PlacingCampus && ridgePins.OnField(Center(pointer,1));
            if (!inspect) pointer=new Vector2(-10000,-10000);
            int nodeLabel=inspect ? RidgeNodeLabel(FieldPixel) : -1;
            int padLabel=inspect && !v.Layout.FreePlacement ? RidgePadLabel(FieldPixel) : -1;
            int unitLabel=inspect ? RidgeContactLabel(FieldPixel) : -1;
            labelSubmission=scene.SubmittedSequence;
            ridgeNodes.Clear();
            ridgePads.Clear();
            ridgeContacts.Clear();
            RidgeGroundMarks(v,builders,focal,pointer,nodeLabel);
            if (v.Layout.FreePlacement && planning) DrawPlannedSites(v);
            if(ridgeLeads.Length!=v.SeatCount) ridgeLeads=new (Rect,float,Contact?)[v.SeatCount];
            else System.Array.Clear(ridgeLeads,0,ridgeLeads.Length);
            healthBars.Clear();
            var meterBounds=ui.Actual(field);
            (Contact? Unit,Rect Body,Vector2 Anchor) detail=default,single=default;
            float nearest=float.PositiveInfinity;
            for (int i=0;i<v.Units.Length;i++)
            {
                var u=v.Units[i];
                bool mobile=RidgeStats.Mobile(u.Kind);
                bool own=u.Seat==v.Seat;
                bool chosen=selected.Contains(u.Id) && RidgeSelection.CanSelect(v,u);
                if (chosen && own) RidgeDestination(v,u,mobile);
                var pixel=RidgeSelection.Pixel(scene,v,i);
                if (pixel.z<lens.nearClipPlane || pixel.z>lens.farClipPlane || !lens.pixelRect.Contains(pixel)) continue;
                var p=new Vector2(pixel.x/scale,ui.H-pixel.y/scale);
                float radius=RidgeSelection.Radius(v,i,focal/pixel.z);
                bool lead=u.Kind==Hull.Lead;
                float r=Mathf.Max(lead ? 6 : 3,radius+Mathf.Min(4,radius*.34f));
                bool inField=ridgePins.OnField(Center(p,1));
                if (chosen && inField) visible=true;
                if (lead)
                {
                    if(!inField) continue;
                    var body=Center(p,2*(r+6));
                    ridgeLeads[u.Seat]=(body,radius,u);
                    ridgePins.Add(body);
                }
                else
                {
                    bool close=mobile && radius>=7.5f;
                    Rect bounds=Center(p,Mathf.Clamp(2*r,chosen ? SurveyRing : 8,80));
                    Vector2 foot=p,head=p;
                    if(close)
                    {
                        bounds=MobileBounds(v,u,scene,bounds,out foot,out head);
                        if(inField && !scene.CameraPath.Covered(v,u.Id))
                            footMarks.Add((u,foot,head));
                    }
                    if(u.Kind==Hull.Dock) ReserveDock(v,u,scene);
                    else
                    {
                        if(!mobile && !RidgeCompact(pixel.z,focal) &&
                            ProjectedSite(v,u,scene) is Rect site)
                        {
                            bounds=site;
                            siteBounds[u.Id]=site;
                        }
                        ridgePins.Body(bounds,u.Id);
                    }
                    if(!mobile && chosen && u.Kind!=Hull.Dock)
                        DrawSiteFootprint(new RidgeSite(u),White);
                    else if(inField) RidgeBody(u,p,r,radius,chosen,ReportTint(v,u.Seat));
                    if(mobile && inField)
                    {
                        Vector2 anchor=close ? foot : p;
                        if(chosen && selected.Count==1) single=(u,bounds,anchor);
                        float d=(p-pointer).sqrMagnitude;
                        bool over=close ? bounds.Contains(pointer) : d<=100;
                        if(unitLabel==u.Id || unitLabel<0 && (over && d<nearest ||
                            detail.Unit==null && scene.CameraPath.FocusId==u.Id))
                        {
                            detail=(u,bounds,anchor);
                            if(over) nearest=d;
                        }
                    }
                }
                if (mobile && inField && Damaged(u)) RidgeHealth(u,p,r,lead,scale,meterBounds);
                if(mobile && scene.CameraPath.Covered(v,u.Id))
                    CoveredContact(v,u,p,chosen);
            }

            // Reserve the hovered label first, then the pointed-to unit,
            // before ordinary building names and optional survey summaries.
            // Only an actual site label acquires a site hit rectangle.
            int focus=unitLabel>=0 ? -1 : FocusedSite(pointer,nodeLabel,padLabel);
            if(focus>=0) RidgeSiteTags(v,builders || collectors,skimmers,focus,true);
            bool showCards=!PlacingBridge && !PlacingCampus;
            int before=ridgeContacts.Count;
            if(showCards && single.Unit!=null) MobileCard(v,single.Unit,single.Body,single.Anchor,true);
            // An inspection must not move the sign currently under the pointer.
            DrawFootMarks(v,ridgeContacts.Count>before ? single.Unit : null);
            if(showCards && detail.Unit!=null && detail.Unit!=single.Unit && nodeLabel<0 && padLabel<0)
                MobileCard(v,detail.Unit,detail.Body,detail.Anchor,false);

            // An HP meter is never the ownership indicator. Damage and maximum
            // come from the current contact, including changes to custom rules.
            for (int i=0;i<ridgeLeads.Length;i++)
            {
                var (body,radius,u)=ridgeLeads[i];
                if (u==null) continue;
                var side=v.FactionOf(u.Seat);
                Color tint=ReportTint(v,u.Seat);
                bool chosen=selected.Contains(u.Id) && RidgeSelection.CanSelect(v,u);
                float sign=side==Side.FarShore ? -1 : 1;
                bool split=false;
                for(int j=0;j<ridgeLeads.Length;j++)
                {
                    var other=ridgeLeads[j];
                    if(j==i || other.Unit==null) continue;
                    float dx=body.center.x-other.Body.center.x;
                    bool overlaps=radius<28 && other.Radius<28 && body.Overlaps(other.Body);
                    if(!overlaps && v.SeatCount!=RidgeCapacity.PairedSeats) continue;
                    if(Mathf.Abs(dx)>2) sign=Mathf.Sign(dx);
                    else if(side==v.FactionOf(j)) sign=i<j ? -1 : 1;
                    if(overlaps) { split=true; break; }
                }
                if (ui.LayoutOnly) split=false;
                if (split)
                {
                    var half=body;
                    half.width=body.width*.5f-2;
                    if (sign>0) half.x=body.center.x+2;
                    GUI.BeginGroup(ui.Actual(half));
                    RidgeBody(u,body.center-half.position,body.width*.5f-6,radius,chosen,tint);
                    GUI.EndGroup();
                }
                else RidgeBody(u,body.center,body.width*.5f-6,radius,chosen,tint);
                bool compact=radius<12;
                bool inspectLead=unitLabel==u.Id || body.Contains(pointer) || scene.CameraPath.FocusId==u.Id;
                bool named=chosen || inspectLead;
                string label=(named ? "Lead · " : "")+Machine(side);
                if(chosen && selected.Count==1) label+=$" #{u.Id}";
                string? health=inspectLead && u.Maximum>0 ? $"{u.Health}/{u.Maximum}" : null;
                RidgeTag(ridgeContacts,u.Id,body.center,body.width*.5f+5,
                    label,16+label.Length*(compact || !named ? 8 : 9),tint,compact || !named,chosen,sign,
                    own:u.Seat==v.Seat,secondary:health);
            }
            var structures=insetMarks.Rows.Structures;
            for(int i=0;i<structures.Count;i++)
            {
                var u=v.Units[structures[i]];
                if(!scene.TryPose(v,u,out var ground)) continue;
                var world=ground+Vector3.up*RidgeField.Height(v,u);
                bool dock=u.Kind==Hull.Dock;
                Vector2 point;
                if(dock)
                {
                    if(!DockAnchor(v,u,scene,ground,out point)) continue;
                }
                else if(!ui.Project(lens,world,out point) || !ridgePins.OnField(Center(point,1))) continue;
                bool compact=RidgeCompact(lens,world,focal);
                bool own=u.Seat==v.Seat;
                bool chosen=selected.Contains(u.Id) && RidgeSelection.CanSelect(v,u);
                float radius=RidgeField.Radius(v,u)*focal/lens.WorldToScreenPoint(world).z;
                bool inspectSite=scene.CameraPath.FocusId==u.Id || unitLabel==u.Id ||
                    (pointer-point).sqrMagnitude<=(dock ? 144 : Mathf.Max(144,radius*radius));
                bool expanded=chosen || inspectSite;
                string name=RidgeTitle(u.Kind,v.FactionOf(u.Seat));
                if(chosen && selected.Count==1) name+=$" #{u.Id}";
                // The physical state is public on visible depots. Progress,
                // payment and production stay with the owner.
                if (u.Kind==Hull.Depot) name+=DepotCaption(u.FieldStage);
                if (own && u.BuildTicks>0) name+=HasBuilder(v,u) ? $" {RidgeProgress(u)}%" : " · paused";
                else if (own && u.GridHeld!=0 && u.GridMode==RidgeGrid.Suspended) name+=" · Suspended";
                else if (own && RidgeAdvance.StudyAt(v,u) is { Id: >0 } study) name+=$" · Tech {StudyPercent(study)}%";
                else if (own && u.Detail.Offline) name+=" · offline";
                else if (own && u.Detail.Returning && RidgeEconomy.Trainer(u.Kind)) name+=" · cooling";
                else if (own && u.State==Work.Blocked) name+=" · blocked";
                else if (u.Bay!=0 && expanded)
                {
                    // Only fitted sections are observable on a scouted site.
                    var project=RidgeFabrication.Product(u.Kind);
                    name+=$" · {RidgeTitle(project,v.FactionOf(u.Seat))} {u.Fabricated}/{RidgeFabrication.Complete}";
                }
                else if (own && u.Queued>0) name+=expanded ? $" · {u.Queued} queued" : $" +{u.Queued}";
                string? health=inspectSite && u.Maximum>0 && name.Length<=10 ? $"{u.Health}/{u.Maximum}" : null;
                // At inspection height an axial caption sits on the roof
                // or the loading doors. Try the outward edge of the pad first.
                float gap=Mathf.Clamp(radius+(compact ? 8 : 14),15,128);
                float flank=compact ? 0 : point.x<ui.W*.5f ? -1 : 1;
                bool shortTag=compact || !expanded;
                Rect? silhouette=null;
                if(dock) { gap=4; flank=0; }
                else if(siteBounds.TryGetValue(u.Id,out var site))
                {
                    silhouette=site;
                    gap=5;
                }
                RidgeTag(ridgeContacts,u.Id,point,gap,name,17+name.Length*(shortTag ? 8 : 9),
                    ReportTint(v,u.Seat),shortTag,chosen,flank,silhouette,own,health,dock ? u.Id : 0,
                    u.Kind==Hull.Base && silhouette.HasValue ? BaseApron(v,u,ground,scene) : null,structure:u);
            }
            foreach(var w in v.Wrecks)
            {
                if(!w.Reusable && w.Amount<=0) continue;
                bool chosen=utilitiesOpen && (wreckId==w.Id || wreckId==0 && v.Wrecks[0].Id==w.Id);
                var point=scene.Ground(w.X,w.Y)+Vector3.up*.28f;
                if(!ui.Project(lens,point,out var p) || !ridgePins.OnField(Center(p,chosen?18:10))) continue;
                if(chosen || builders)
                {
                    DestinationBox(p,chosen?18:10,Amber,chosen?2:1);
                    if(chosen)
                    {
                        string name=(w.Reusable?"Hull #":"Scrap #")+w.Id;
                        RidgeTag(null,0,p,16,name,80,Amber,true);
                    }
                }
            }
            RidgeSiteTags(v,builders || collectors,skimmers,focus,false);
            GroupCaptions(v);
            return visible;
        }

        // Use the actual mounted projection when available. Otherwise
        // project the oriented design on this presentation and lens. The
        // turning radius is only for selection rings, never the label offset.
        private const int BoxCorners=8;
        internal static Rect? ProjectBody(Camera lens,FieldHud hud,Vector3 ground,Quaternion rotation,Vector3 size,
            Vector2[]? corners=null)
        {
            Vector2 low=Vector2.positiveInfinity,high=Vector2.negativeInfinity;
            float scale=hud.PixelScale,near=lens.nearClipPlane;
            for(int i=0;i<BoxCorners;i++)
            {
                var corner=new Vector3((i&1)==0 ? -size.x*.5f : size.x*.5f,
                    (i&2)==0 ? 0 : size.y,(i&4)==0 ? -size.z*.5f : size.z*.5f);
                var p=lens.WorldToScreenPoint(ground+rotation*corner);
                if(p.z<near) return null;
                var at=new Vector2(p.x/scale,hud.H-p.y/scale);
                if(corners!=null) corners[i]=at;
                low=Vector2.Min(low,at);
                high=Vector2.Max(high,at);
            }
            return Rect.MinMaxRect(low.x,low.y,high.x,high.y);
        }

        private (Vector2 A,Vector2 B)? BaseApron(DuelView v,Contact u,Vector3 ground,RidgeField scene)
        {
            // Match RidgeIndustry's fitted foundation, heading and submitted
            // pose. Pick the face turned towards this camera in local axes.
            var site=new RidgeSite(u);
            var rotation=Quaternion.Euler(0,u.Heading*.1f,0);
            var centre=ground+Vector3.up*RidgeIndustry.PadHeight;
            var eye=Quaternion.Inverse(rotation)*(scene.Lens.transform.position-centre);
            var x=Vector3.right*(site.LocalHalfX*.001f);
            var z=Vector3.forward*(site.LocalHalfY*.001f);
            bool front=Mathf.Abs(eye.z)>=Mathf.Abs(eye.x);
            var face=front ? z*Mathf.Sign(eye.z) : x*Mathf.Sign(eye.x);
            var half=front ? x : z;
            if(ui.Project(scene.Lens,centre+rotation*(face-half),out var a) &&
                ui.Project(scene.Lens,centre+rotation*(face+half),out var b)) return (a,b);
            return null;
        }

        private Rect? ProjectedSite(DuelView v,Contact u,RidgeField scene)
        {
            if(scene.CameraPath.Silhouette(v,u) is Rect bounds)
                return Rect.MinMaxRect(bounds.xMin/Scale,ui.H-bounds.yMax/Scale,
                    bounds.xMax/Scale,ui.H-bounds.yMin/Scale);
            var size=v.Layout.Scale.For(v.FactionOf(u.Seat),u.Kind);
            return ProjectBody(scene.Lens,ui,scene.Member(v,u),Quaternion.Euler(0,scene.CameraPath.Bearing(v,u),0),
                new Vector3(size.WidthM,size.HeightM,size.DepthM));
        }

        private Rect MobileBounds(DuelView v,Contact u,RidgeField scene,Rect fallback,out Vector2 foot,out Vector2 head)
        {
            var side=v.FactionOf(u.Seat);
            var rotation=Quaternion.Euler(0,scene.CameraPath.Bearing(v,u),0);
            var ground=scene.Member(v,u);
            var size=v.Layout.Scale.For(side,u.Kind);
            bool marine=RidgeStats.Marine(u.Kind);
            var span=new Vector3(size.WidthM,u.Kind==Hull.Worker ? 2*RidgeField.Height(v,u) : size.HeightM,size.DepthM);
            if(marine)
            {
                span.x=RidgeFleetView.Beam(u.Kind,side==Side.FarShore,v.Layout.Scale);
                span.z=2*RidgeFleetView.HalfLength(u.Kind,side==Side.FarShore,v.Layout.Scale);
            }
            var body=ProjectBody(scene.Lens,ui,ground,rotation,span) ?? fallback;
            foot=new Vector2(body.center.x,body.yMax);
            head=new Vector2(body.center.x,body.yMin);
            // A long turning vessel can have empty water under its projected
            // centre. Attach to the nearer beam at the live waterline.
            if(marine)
            {
                var beam=rotation*Vector3.right*(span.x*.5f);
                if(Vector3.Dot(scene.Lens.transform.position-ground,beam)<0) beam=-beam;
                if(ui.Project(scene.Lens,ground+beam,out var edge)) foot=head=edge;
                else foot=head=fallback.center;
            }
            return body;
        }

        // The dock consists of a dry apron and two wet arms. Never reserve
        // the open slip as a building or hang a card off its empty envelope.
        private void ReserveDock(DuelView v,Contact u,RidgeField scene)
        {
            var pier=RidgePier.For(v.Layout.Scale);
            var size=v.Layout.Scale.For(v.FactionOf(u.Seat),u.Kind);
            var rotation=Quaternion.Euler(0,RidgeFleetView.Heading(v.Layout,u,0),0);
            var lip=RidgeField.World(u.X,u.Y,v.Layout.Station)+Vector3.up*RidgeFleetView.Water;
            float dry=pier.DryLength*.001f,wet=pier.WetLength*.001f;
            float half=pier.DockHalf*.001f,slip=pier.SlipHalf*.001f;
            ridgePins.DockBody(scene.Lens,ui,lip-rotation*Vector3.forward*(dry*.5f),rotation,
                new Vector3(half*2,size.HeightM,dry),u.Id);
            for(int sign=-1;sign<=1;sign+=2)
            {
                var centre=lip+rotation*new Vector3(sign*(half+slip)*.5f,0,wet*.5f);
                ridgePins.DockBody(scene.Lens,ui,centre,rotation,new Vector3(half-slip,RidgeField.Height(v,u),wet),u.Id);
            }
        }

        private bool DockAnchor(DuelView v,Contact u,RidgeField scene,Vector3 ground,out Vector2 anchor)
        {
            // Surface resolves an authored fender, lamp, gangway or build
            // rack from the live kit. Try the facing side before its opposite.
            var rotation=Quaternion.Euler(0,RidgeFleetView.Heading(v.Layout,u,0),0);
            var side=rotation*Vector3.right;
            if(Vector3.Dot(scene.Lens.transform.position-ground,side)<0) side=-side;
            for(int i=0;i<4;i++)
            {
                var from=(i%2==0 ? side : -side)+(i<2 ? Vector3.zero : rotation*Vector3.forward);
                var surface=scene.FleetHitPoint(v,u,ground,from);
                if(ui.Project(scene.Lens,surface,out anchor) && ridgePins.OnField(Center(anchor,1))) return true;
            }
            anchor=default;
            return false;
        }

        private void MobileCard(DuelView v,Contact u,Rect body,Vector2 anchor,bool chosen)
        {
            string title=RidgeTitle(u.Kind,v.FactionOf(u.Seat));
            if(chosen) title+=$" #{u.Id}";
            string? health=u.Maximum>0 ? $"{u.Health}/{u.Maximum}" : null;
            bool boat=RidgeStats.Marine(u.Kind);
            // An inspection tooltip never steals a world click. A named
            // selection card belongs to exactly one seat-authorized target.
            RidgeTag(chosen ? ridgeContacts : null,u.Id,boat ? anchor : body.center,5,title,0,
                ReportTint(v,u.Seat),true,chosen,silhouette:boat ? null : body,own:u.Seat==v.Seat,
                secondary:health,attached:boat ? u.Id : 0);
        }

        // Shape denotes ownership. A non-owner can be an ally or neutral,
        // so take the colour from the same report as the individual body.
        internal static (bool Own,Color Tint) ContactMarker(DuelView v,int seat) =>
            (seat==v.Seat,ReportTint(v,seat));

        // A small extension of a live contact, like the two lead tags. Keep
        // the unit visible in the centre of a selected cutaway. A lost contact
        // is rejected again by RidgeTagAt before either button can use it.
        private void CoveredContact(DuelView v,Contact u,Vector2 point,bool chosen)
        {
            if(RidgeSelection.CoverMarker(point,ui,ridgePins,ridgeContacts,out var stem) is not Rect box) return;
            var at=box.center;
            var (own,tint)=ContactMarker(v,u.Seat);
            if(at!=point)
            {
                Line(point,at,tint,1.5f);
                ridgePins.Add(stem);
            }
            if(chosen)
            {
                ui.Edge(box,Ink,3);
                ui.Edge(Center(at,13),White,1.5f);
            }
            else
            {
                ui.Fill(box,Ink);
                if(own) ui.Edge(Center(at,9),tint,2);
                else
                {
                    ui.Fill(new Rect(at.x-4.5f,at.y-1,9,2),tint);
                    ui.Fill(new Rect(at.x-1,at.y-4.5f,2,9),tint);
                }
            }
            ridgePins.Add(box);
            BindMarker(ui,ridgeContacts,box,u.Id);
        }

        private void AttackMarker(DuelView v,Contact source,Contact target)
        {
            var scene=ridge!;
            var shot=RidgeTargeting.Shot(v,source,target);
            Vector3 Point(Contact actor,int x,int y)
            {
                Vector3 p=RidgeField.World(x,y,v.Layout.Station);
                p.y=scene.Member(v,actor).y+RidgeField.Height(v,actor);
                return p;
            }
            if(!ui.Project(scene.Lens,Point(target,shot.TX,shot.TY),out var end) ||
                !ridgePins.OnField(Center(end,16))) return;
            var tint=shot.InReach ? Coral : Amber;
            ui.Edge(Center(end,12),Ink,3);
            ui.Edge(Center(end,10),tint,1.5f);
            if(ui.Project(scene.Lens,Point(source,shot.X,shot.Y),out var start))
            {
                var delta=start-end;
                if(delta.sqrMagnitude>24*24)
                {
                    var tip=end+20*delta.normalized;
                    var cue=Rect.MinMaxRect(Mathf.Min(end.x,tip.x)-2,Mathf.Min(end.y,tip.y)-2,
                        Mathf.Max(end.x,tip.x)+2,Mathf.Max(end.y,tip.y)+2);
                    if(ridgePins.OnField(cue)) { Line(end+8*delta.normalized,tip,tint,2); ridgePins.Add(cue); }
                }
            }
            ridgePins.Add(Center(end,16));
        }

        private void DestinationBox(Vector2 point,float side,Color tint,float weight)
        {
            var box=Center(point,side);
            if(!ridgePins.OnField(box)) return;
            ui.Edge(box,tint,weight);
            ridgePins.Add(box);
        }

        private void RidgeDestination(DuelView v,Contact u,bool mobile)
        {
            var scene=ridge!;
            if(u.AttackId>0 && RidgeSelection.Find(v,u.AttackId) is Contact focus &&
                focus.Seat!=v.Seat && u.Reach>0) AttackMarker(v,u,focus);
            if (mobile)
            {
                if (u.Placement && u.FoundationId<=0 && u.State==Work.Build)
                {
                    if (u.PlannedKind==Hull.Dock) DrawShorePlan(v,false,u.PlannedX,u.PlannedY,heading:u.PlannedHeading);
                    else DrawSiteFootprint(new RidgeSite(0,v.Seat,u.PlannedKind,u.PlannedX,u.PlannedY,u.PlannedHeading,v.Layout.Scale),Amber);
                }
                if ((u.X!=u.TargetX || u.Y!=u.TargetY) &&
                    ui.Project(scene.Lens,scene.Ground(u.TargetX,u.TargetY),out var goal))
                    DestinationBox(goal,selected.Count==1 ? 13 : 7,Amber,1.5f);
                return;
            }
            if (!RidgeEconomy.Trainer(u.Kind)) return;
            if (u.Kind==Hull.Dock)
            {
                if (u.BuildTicks==0 && u.State==Work.Blocked) DrawShorePlan(v,false,u.X,u.Y,Coral,u.Heading);
            }
            else if (u.Bay!=0)
            {
                var bay=RidgeFabrication.Location(u);
                if (ui.Project(scene.Lens,scene.Ground(bay.X,bay.Y),out var point))
                    DestinationBox(point,22,u.State==Work.Blocked ? Coral : Amber,2);
            }
            else if (u.State==Work.Blocked)
                for (int i=0;i<(v.Layout.FreePlacement ? RidgeSite.ExitCount : RidgeLayout.SlotCount);i++)
                {
                    var exit=v.Layout.FreePlacement ? RidgeConvoy.Door(new RidgeSite(u),u.Next,i) : v.Layout.ExitAt(u.Pad,i);
                    if (ui.Project(scene.Lens,scene.Ground(exit.X,exit.Y),out var mark))
                        DestinationBox(mark,17,Coral,2);
                }
            Vector3 target;
            if(u.RallyNode>=0)
            {
                if(!RidgeSelection.KnownPosition(v,u.RallyNode,out var dest)) return;
                target=scene.Ground(dest.X,dest.Y);
            }
            else if(u.HasRally) target=scene.Ground(u.RallyX,u.RallyY);
            else return;
            if (ui.Project(scene.Lens,target,out var rally))
            {
                var flag=new Rect(rally.x,rally.y-20,15,20);
                if(!ridgePins.OnField(flag)) return;
                ridgePins.Add(flag);
                ui.Fill(new Rect(rally.x,rally.y-20,2,20),Amber);
                ui.Fill(new Rect(rally.x+2,rally.y-20,13,8),Amber);
            }
        }

        private const float LandmarkMeter=50;
        internal static bool Damaged(Contact u)=>u.Maximum>0 && u.Health<u.Maximum;

        // Only the occupied rectangles are sorted. Earlier contacts keep their
        // place and draw order. Visit from bottom to top so shifting above one
        // frame can never hit a frame already checked, including the ink edge.
        // After a shift, return both snapped edges to Fill. Reusing a
        // fractional width at a new origin can change the reserved area.
        internal static Rect? PlaceHealth(FieldHud hud,float scale,List<Rect> frames,Rect pixelBounds,
            Vector2 p,float radius,bool landmark)
        {
            float width=landmark ? LandmarkMeter-2 : Mathf.Clamp(2*radius,13,31);
            var frame=new Rect(p.x-width*.5f-1,p.y-radius-13,width+2,6);
            var pixels=hud.Actual(frame);
            if(pixels.width>pixelBounds.width || pixels.y<pixelBounds.y) return null;
            pixels.x=Mathf.Clamp(pixels.x,pixelBounds.x,pixelBounds.xMax-pixels.width);
            float gap=Mathf.Max(1,Mathf.Round(scale));
            int index=frames.Count;
            for(int i=index-1;i>=0;i--)
            {
                Rect old=frames[i];
                if(old.yMax<=pixels.y) break;
                if(pixels.Overlaps(old)) pixels.y=old.y-pixels.height-gap;
                if(old.y>=pixels.y) index=i;
            }
            if(pixels.y<pixelBounds.y || pixels.yMax>pixelBounds.yMax) return null;
            frames.Insert(index,pixels);
            return new Rect(pixels.position/scale,pixels.size/scale);
        }

        private void RidgeHealth(Contact u,Vector2 p,float radius,bool landmark,float scale,Rect pixelBounds)
        {
            if(PlaceHealth(ui,scale,healthBars,pixelBounds,p,radius,landmark) is not Rect frame) return;
            if(!ridgePins.OnField(frame)) return;
            ridgePins.Add(frame);
            DamageMeter(frame,u);
        }

        private void DamageMeter(Rect frame,Contact u)=>Meter(frame,u,u.Health*3<=u.Maximum ? Coral : White);

        // Clusters are rebuilt from this report only. A cluster describes
        // nearby symbols, never a team selection or an occlusion verdict.
        internal struct MobileGroup
        {
            internal int Seat,Count,Next;
            internal bool Named;
            internal bool ShowCount=>Count>1 && !Named;
            internal Hull Kind;
            internal Vector2 Low,High;
        }

        internal sealed class SurveyGroups
        {
            internal const float Span=32;
            private const float Cell=2*Span;
            private readonly Dictionary<(int Seat,Hull Kind,int X,int Y),int> heads=new();
            internal readonly List<MobileGroup> Rows=new();

            internal void Clear()
            {
                heads.Clear();
                Rows.Clear();
            }

            // Index the immutable first point. Every admitted group must
            // contain it, even when its bounds grow into an adjacent cell.
            // Resolve ties in original report order, never hash order.
            internal void Add(int seat,Hull kind,Vector2 point,bool named=false)
            {
                int first=Rows.Count;
                int right=Mathf.FloorToInt((point.x+Span)/Cell),bottom=Mathf.FloorToInt((point.y+Span)/Cell);
                for(int y=Mathf.FloorToInt((point.y-Span)/Cell);y<=bottom;y++)
                for(int x=Mathf.FloorToInt((point.x-Span)/Cell);x<=right;x++)
                {
                    if(!heads.TryGetValue((seat,kind,x,y),out int index)) continue;
                    while(index>=0)
                    {
                        var group=Rows[index];
                        if(index<first && Mathf.Max(group.High.x,point.x)-Mathf.Min(group.Low.x,point.x)<=Span &&
                            Mathf.Max(group.High.y,point.y)-Mathf.Min(group.Low.y,point.y)<=Span) first=index;
                        index=group.Next;
                    }
                }
                if(first<Rows.Count)
                {
                    var group=Rows[first];
                    group.Low=Vector2.Min(group.Low,point);
                    group.High=Vector2.Max(group.High,point);
                    group.Count++;
                    group.Named|=named;
                    Rows[first]=group;
                    return;
                }
                var key=(seat,kind,Mathf.FloorToInt(point.x/Cell),Mathf.FloorToInt(point.y/Cell));
                int next=heads.TryGetValue(key,out int head) ? head : -1;
                heads[key]=Rows.Count;
                Rows.Add(new MobileGroup { Seat=seat,Kind=kind,Count=1,Low=point,High=point,Next=next,Named=named });
            }
        }
        private readonly SurveyGroups mobileGroups=new();

        private void GroupCaptions(DuelView v)
        {
            foreach(var group in mobileGroups.Rows)
            {
                // A singleton already has its own pin and hover readout.
                // Summaries never register a hit or replace the selection.
                if(!group.ShowCount) continue;
                var bounds=Rect.MinMaxRect(group.Low.x,group.Low.y,group.High.x,group.High.y);
                var (own,tint)=ContactMarker(v,group.Seat);
                RidgeTag(null,0,bounds.center,14,RidgeTitle(group.Kind,v.FactionOf(group.Seat)),
                    0,tint,true,silhouette:bounds,own:own,secondary:"×"+group.Count);
            }
        }

        // Delay foot marks until every visible body and meter is reserved.
        // The owner square and rival cross match the survey at both zooms.
        private readonly List<(Contact Unit,Vector2 Foot,Vector2 Head)> footMarks=new();
        private void DrawFootMarks(DuelView v,Contact? named)
        {
            foreach(var (u,foot,head) in footMarks)
            {
                var (own,tint)=ContactMarker(v,u.Seat);
                bool worker=u.Kind==Hull.Worker;
                bool load=own && (worker || u.Kind==Hull.Skimmer) && (u.AmmoPack>0 || u.Cargo>0);
                bool held=u.Seat==view?.Seat && u.Kind==Hull.Patrol && u.EscortId>0 &&
                    (u.RouteHeld || u.Standby!=Standby.Ready);
                if(held)
                {
                    if(u!=named) RidgeTag(ridgeContacts,u.Id,head,4,$"Guard #{u.Id}",0,Amber,true,own:true,attached:u.Id);
                    continue;
                }
                if(u==named && !load) continue;
                bool pair=worker && own;
                float width=pair ? 12 : 30,height=pair ? 5 : 20;
                if(ridgePins.Foot(u.Id,foot,head,width,height) is not Rect mark)
                {
                    if(!load || !ridgePins.OnField(Center(foot,8))) continue;
                    WorkerLoad(u,Center(foot,8));
                    continue;
                }
                ui.Fill(mark,Ink);
                if(pair)
                {
                    ui.Fill(new Rect(mark.x+1,mark.y+1,4,3),tint);
                    ui.Fill(new Rect(mark.x+7,mark.y+1,4,3),tint);
                }
                else
                {
                    OwnerMark(new Vector2(mark.x+6,mark.center.y),own,tint,7);
                    SignAt(Insignia(u.Kind),new Vector2(mark.xMax-10,mark.center.y),19,White);
                    BindMarker(ui,ridgeContacts,mark,u.Id);
                }
                if(load) WorkerLoad(u,mark);
            }
            footMarks.Clear();
        }

        private void WorkerLoad(Contact u,Rect badge)
        {
            if(u.Seat!=view?.Seat) return;
            if (u.AmmoPack>0)
            {
                ui.Fill(new Rect(badge.x,badge.yMax-2,badge.width,3),Amber);
                ui.Fill(new Rect(badge.x+badge.width*.45f,badge.yMax-3,2,5),Ink);
            }
            else if (u.Cargo>0)
                ui.Fill(new Rect(badge.x,badge.yMax-1,badge.width,2),u.CargoKind==1 ? Amber : White);
        }

        // A selected survey pin still needs a visible rim at minimum zoom.
        // These affect paint and label spacing only, never hit geometry.
        private const float SurveyPin=6, SurveyRing=SurveyPin+4;

        private void RidgeBody(Contact u,Vector2 p,float r,float radius,bool chosen,Color tint)
        {
            // Keep the physical machine at scale. Retire oversized selection
            // rings smoothly before they obscure the inspection view.
            float ringAlpha=chosen ? Mathf.InverseLerp(.52f,.32f,2*r/ui.H) : 0;
            if (ui.LayoutOnly) ringAlpha=0;
            if (ringAlpha>0)
            {
                Rect ring=ui.Actual(Center(p,Mathf.Max(SurveyRing,r*2)));
                Color stroke=White.linear;
                stroke.a=ringAlpha*.9f;
                // Leave the top of the gun silhouette clear on close views.
                // Clip only the painted ring. Picking still uses the full body.
                bool open=radius>=14 && (u.Kind==Hull.Patrol || u.Kind==Hull.Heavy);
                if(open)
                {
                    float cut=Mathf.Ceil(ring.height*.085f);
                    GUI.BeginGroup(new Rect(ring.x,ring.y+cut,ring.width,ring.height-cut));
                    ring.position=new Vector2(0,-cut);
                }
                try
                {
                    GUI.DrawTexture(ring,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0,
                        stroke,Mathf.Max(1,Scale*(r<6 ? 1 : 1.25f)),ring.width*.5f);
                }
                finally { if(open) GUI.EndGroup(); }
            }
            if (u.Kind==Hull.Lead)
            {
                float alpha=Mathf.InverseLerp(20,8,radius);
                if (alpha<=0) return;
                Color shadow=Ink;
                shadow.a=tint.a=alpha;
                ui.Edge(Center(p,2*(r+5)),shadow,4);
                ui.Edge(Center(p,2*(r+4)),tint,2);
                return;
            }
            if (r>ui.H*.25f || !RidgeStats.Mobile(u.Kind)) return;
            // Keep each position, damage, selection and paid load attached to
            // its live ID. Only the role caption condenses at survey scale.
            bool worker=u.Kind==Hull.Worker;
            if (radius<7.5f)
            {
                var pin=Center(p,SurveyPin);
                ui.Fill(pin,Ink);
                OwnerMark(p,u.Seat==view?.Seat,tint,SurveyPin);
                mobileGroups.Add(u.Seat,u.Kind,p,chosen && selected.Count==1);
                if(worker || u.Kind==Hull.Skimmer) WorkerLoad(u,pin);
                return;
            }
        }
    }
}
