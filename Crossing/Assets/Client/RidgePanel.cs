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
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (ui.LayoutOnly) return;
#endif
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
            public int Mobile => Roster.Mobile;
            public int Queued => Roster.Queued;
            public int Workers, Idle, Army, Scouts, Vessels;
            public RidgeSeatOverview.Selection Group;
            // All production, cargo and standing-order totals are owner-only.
            public int Count => Group.Owned;
            public int Movers, Builders, Recon, AlloyLoad, RareLoad, RoundsLoad, Health, Maximum;
            public Contact? First, Producer, Lab, Blocked, Unstaffed;
            public int Guards, Linked, ScrapLoad;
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
            var t=new RidgeTotals { Roster=facts.Roster, Workers=facts.Workers, Idle=facts.Idle,
                Army=facts.Army, Scouts=facts.Scouts, Lab=facts.Lab, Blocked=facts.Blocked, Unstaffed=facts.Unstaffed };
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
                if (u.Kind==Hull.Skimmer) { t.Skimmer=true; t.AlloyLoad+=u.Cargo; }
                if (RidgeDesigns.Industrial(u.Kind))
                {
                    t.Collector=true;
                    if (u.CargoKind==1) t.RareLoad+=u.Cargo;
                    else t.AlloyLoad+=u.Cargo;
                }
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
                    t.RoundsLoad+=u.AmmoPack;
                    t.ScrapLoad+=u.Scrap;
                    if (u.CargoKind==1) t.RareLoad+=u.Cargo;
                    else t.AlloyLoad+=u.Cargo;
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

        private bool showFieldKeys;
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
            var t=CountRidge(v);
            bool targeting=PlacingCampus || PlacingBridge || ChoosingOperationTarget || positioningOperation;
            t.ShowConvoy=t.Convoy && !targeting && !placement.HasValue && (t.Builders==0 ||
                !CanBuildSelection(v,Hull.Depot) && !CanBuildSelection(v,Hull.Tower) && !CanBuildSelection(v,Hull.Base) &&
                (!v.Layout.Coastal || !CanBuildSelection(v,Hull.Dock)));
            if (dragging) ui.Drag(Box(new Vector2(start.x,ui.H*Scale-start.y),Pointer));
            bool study=!targeting && v.Config.Progression && t.Count==1 && t.First?.Kind==Hull.Depot &&
                t.First.BuildTicks==0 && !placement.HasValue;
            var selection=SelectionArea;
            var actions=ActionArea;
            bool labBusy=v.Layout.WorldScale && t.First!=null ? RidgeAdvance.StudyAt(v,t.First).Id>0 : v.Research>0;
            float projectWidth=v.Doctrine!=0 && !labBusy ? 1144 : 960;
            var projects=new Rect(actions.xMax-projectWidth,actions.y-85,projectWidth,79);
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
            if (!operationsOpen) DrawFirstOrders(v,FirstOrderArea);

            // Parent hits go before their children. Unpainted gutters remain
            // available for panning, drag selection and ordinary field orders.
            ui.Surface(selection);
            ui.Surface(actions);
            RidgeSelectionInfo(v,t,onScreen,selection.x+12,selection.y);
            string? advice=RidgeActions(v,t,actions.x,actions.y,out string title);
            if (study) advice=RidgeProjects(v,t.First!,projects) ?? advice;
            advice=RidgeShortcuts(v,t,selection,actions,onScreen) ?? advice;
            StandingPanel(v,t);
            Utilities(v);
            DrawRoster(v);
            DrawCrossings(v);
            TacticalPanel(v);
            DrawCampus(v);
            DrawOperations(v,t.First);
            DrawPlans(v);
            if (!crossingsOpen) advice=DrawInset(v) ?? advice;
            DrawMarchIntent(v);
            if (t.Count==1 && t.First!=null && v.Config.Progression &&
                new Rect(selection.x,selection.y,selection.width,84).Contains(Pointer/Scale))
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
            var strip=new Rect(actions.x+12,actions.y+1,actions.width-24,29);
            var top=new Rect(strip.x,strip.y-(CompactCommands ? 4 : 1),strip.width,16);
            var bottom=new Rect(strip.x,strip.y+(CompactCommands ? 15 : 13),strip.width,16);
            if (field && preview==null && ChoosingOperationTarget) preview=OperationHint(v,true);
            if ((field || fixedPoint.HasValue) && preview!=null)
            {
                // The current footprint and an independent owner notice can
                // both matter. Never replace either with the previous pick.
                if (notice) ui.Fit(top,message,14,Amber);
                ui.Fit(notice ? bottom : strip,preview,notice ? 14 : 17,previewTint);
                return;
            }
            string hint=notice ? message : ChoosingOperationTarget ? OperationHint(v,field) :
                PlacingCampus ? CampusSiteHint : PlacingBridge ? v.Layout.FreeSpans ? FreeBridgeHint : BridgeSiteHint :
                advice ?? (field && t.Group.Count>0 ? RidgeHint(v) : title);
            string? decision=OrderLine(v,t.Blocked ?? (t.Count==1 ? t.First : null),out string remedy);
            string mode=stickyQueue ? "Queue ON   ·   " : "";
            if(keyboardAim) mode+=Shortcut(RidgeKey.Pick)+" select   ·   Enter order   ·   ";
            if(decision!=null || mode.Length>0)
            {
                bool warning=remedy.Length>0;
                string summary=mode+(decision??Shortcut(RidgeKey.History)+"  Recent orders");
                if(mode.Length>0 && decision!=null && ui.LabelWidth(summary,13,true)>top.width)
                    summary=decision;
                bool split=warning && ui.LabelWidth(summary+"  ·  "+remedy,13,true)>top.width;
                if(warning && !split) summary+="  ·  "+remedy;
                ui.Fit(top,summary,14,warning ? Amber : White,true);
                ui.Fit(bottom,split ? remedy : hint,14,split || notice || targeting ? Amber : Quiet);
            }
            else if (showFieldKeys && !notice && !targeting && !placement.HasValue && advice==null)
            {
                ui.Fit(top,
                    $"{PanKeys} pan    Shift faster    {OrbitKeys} orbit    Wheel zoom    {Shortcut(RidgeKey.Lead)} lead    {Shortcut(RidgeKey.Operations)} operations    F1 controls    F4 buttons    {Shortcut(RidgeKey.History)} orders    "+
                    (planning ? Shortcut(RidgeKey.Plan)+" resume" : Shortcut(RidgeKey.Clean)+" hide HUD")+"    Esc close or surrender",
                    14,White);
                ui.Fit(bottom,
                    v.Layout.WorldScale ? $"Shift + right-click queues    Alt moves    {Shortcut(RidgeKey.AttackMove)} attack-moves    {Shortcut(RidgeKey.Orders)} orders    1–9 groups    Alt + number carriers" :
                        "Shift-click toggle    1–9 recall    Ctrl/Cmd + number save    Add Shift to detach    Ctrl/Cmd + A select all",
                    14,Quiet);
            }
            else ui.Fit(strip,hint,17,targeting || notice ? Amber : advice!=null ? Mint : White);
        }

        private void RidgeEconomyStrip(DuelView v,RidgeTotals t)
        {
            var faction=new Rect(FieldMargin,HeaderY,192,HeaderHeight);
            ui.Surface(faction);
            FactionMark(new Vector2(42,faction.center.y),v.Own);
            ui.Text(new Rect(68,16,135,27),NameOf(v.Own),19,White,true);
            ui.Fit(new Rect(68,41,135,21),practicing ? "Solo practice" : v.SeatCount==RidgeCapacity.PairedSeats ? "vs "+NameOf(v.FactionOf(v.Hostile(0) ? 0 : 1)) : $"{v.SeatCount} players",15,practicing ? Mint : Quiet);

            var ledger=new Rect(218,HeaderY,660,HeaderHeight);
            ui.Surface(ledger);
            Rect Slot(int x,int w)
            {
                var slot=new Rect(x,ledger.y,w,ledger.height);
                if(x>ledger.x) Divider(slot);
                return slot;
            }
            int used=t.Roster.Live;
            StockValue(Slot(218,134),StockMark.Alloy,"Alloy",StockAmount(v.Stock,v.AlloyFraction),White);
            StockValue(Slot(352,128),StockMark.Rare,"Rare",StockAmount(v.Rare,v.RareFraction),Amber);
            StockValue(Slot(480,128),StockMark.Force,"Forces",$"{used} / {v.Config.Capacity}",White);
            var queue=Slot(608,136);
            var flagged=t.Blocked??t.Unstaffed;
            if (flagged!=null)
            {
                int id=flagged.Id;
                string issue=t.Blocked!=null ? "Exit blocked" : "Needs worker";
                ui.Cell(queue,()=>SelectContact(id),warning:true,binding:new HudTarget(id));
                var caption=new Rect(queue.x+4,17,128,21);
                string summary=$"{RidgeTitle(flagged.Kind,v.Own)} · {t.Queued} queued";
                if (ui.LabelWidth(summary,13,false)>caption.width)
                {
                    summary=$"#{id} · {t.Queued} queued";
                    if (ui.LabelWidth(summary,13,false)>caption.width) summary=$"#{id} · Q {t.Queued}";
                }
                ui.Fit(caption,summary,15,White,align:TextAnchor.MiddleCenter);
                ui.Text(new Rect(queue.x,37,queue.width,23),issue,16,Amber,true,TextAnchor.MiddleCenter);
            }
            else StockValue(queue,StockMark.Queue,"Queued",t.Queued.ToString(),White);
            var idle=Slot(744,134);
            var tint=ui.Cell(idle,SelectIdle,t.Idle>0,t.Idle>0);
            ui.Text(new Rect(idle.x+14,17,110,18),"Idle workers",14,Quiet);
            ui.Text(new Rect(idle.x+14,33,69,30),t.Idle.ToString(),22,tint,true);
            ui.Text(new Rect(idle.xMax-32,26,22,28),Shortcut(RidgeKey.Idle),15,tint,true,TextAnchor.MiddleCenter,true);
            var admin=QuietTools && !v.Paused ? new Rect(888,HeaderY+8,110,HeaderHeight-16) :
                new Rect(888,HeaderY,110,HeaderHeight);
            ui.Fill(admin,Slate);
            CommandKey(admin,v.Paused && !planning ? "Paused" : "Admin",Shortcut(RidgeKey.Admin),ShowAdmin,!planning,v.Paused && !planning,secondary:QuietTools);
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

        private string RidgeStatus(DuelView v,Contact u)
        {
            if (u.GridHeld!=0 && u.GridMode==RidgeGrid.Suspended) return "Suspended by order   ·   U";
            var lab=RidgeAdvance.StudyAt(v,u);
            if (lab.Id>0) return RidgeAdvance.Name(v.Own,lab.Id)+"   ·   "+StudyPercent(lab)+"%";
            if(u.Kind==Hull.Patrol && (u.EscortId>0 || u.RouteHeld || u.Standby==Standby.NoWork))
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
                string job=u.State switch
                {
                    Work.Gather => u.WorkTicks>0 ? "Loading" : "To deposit", Work.Return => "Returning", Work.Move => "Moving",
                    Work.Breach => "Attacking a crossing",
                    Work.Engineer => u.WorkTicks>0 ? "Engineering a crossing" : "To the landing",
                    Work.Fell => u.WorkTicks>0 ? "Clearing   ·   "+JobTime(u.WorkTicks)+" left" : "To woodlot",
                    Work.Salvage => (u.Capturing?"Rebuilding #":"Stripping #")+u.WreckId,
                    Work.Commission =>$"Terrace works    ·    {Shortcut(RidgeKey.Campus)}",
                    Work.Resupply => u.AmmoPack>0?"Deliver to #"+u.ResupplyId:"Loading for #"+u.ResupplyId,
                    Work.Repair => (u.WorkTicks>0 ? "Repairing #" : "To repair #")+u.RepairId,
                    Work.Build when u.Placement => u.FoundationId>0 ? $"Building #{u.FoundationId}" :
                        "To "+RidgeOrders.Name(u.PlannedKind)+" site",
                    Work.Build => "Building", Work.Blocked => "Blocked", _ => "Idle"
                };
                if (u.Scrap>0) return $"{job}   ·   {u.Scrap} scrap";
                if (u.AmmoPack>0) return $"{job}   ·   {u.AmmoPack} "+(u.AmmoPack==1?"round":"rounds");
                return $"{job}   ·   "+(u.Cargo==0 ? "Empty" : $"Carrying {u.Cargo} "+(u.CargoKind==1 ? "rare" : "alloy"));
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
            if (t.Group.Count==0)
            {
                ui.Text(new Rect(x,y+6,width,28),"Select a unit or building",20,White,true);
                ui.Text(new Rect(x,y+34,width,42),"Drag to select a group.\nShift-click to add or remove.",16,Quiet);
                return;
            }
            string title=SelectionTitle(v,t);
            float aside=onScreen ? 0 : ui.LabelWidth("Offscreen",15,true);
            if(t.Group.Allied==0 && t.Count==1 && t.First is { } single)
            {
                if(!onScreen) title=RidgeTitle(single.Kind,v.Own)+"  #"+single.Id;
                if(RidgeStats.Marine(single.Kind)) title=VesselName(v.Own,single.Kind)+"   ·   "+title;
                if(single.Veteran>0 && v.Config.Progression)
                {
                    title+="   ·   Rank "+single.Veteran;
                    if(ui.LabelWidth(title,13,true)>width-aside)
                        title=$"{RidgeTitle(single.Kind,v.Own)} #{single.Id} · Rank {single.Veteran}";
                }
            }
            ui.Fit(new Rect(x,y+5,width-aside,27),title,20,White,true);
            if (!onScreen) ui.Text(new Rect(x+width-aside,y+5,aside,27),"Offscreen",15,Amber,true,TextAnchor.MiddleRight);
            if(t.Group.Allied>0)
            {
                ui.Fit(new Rect(x,y+31,width,25),$"{t.Count} yours   ·   {t.Group.Allied} allied",16,Mint);
                ui.Fit(new Rect(x,y+54,width,24),"Allied orders are limited to move and attack.",16,Quiet);
                return;
            }
            if(t.First==null) return;
            float ratio=t.Maximum>0 ? Mathf.Clamp01(t.Health/(float)t.Maximum) : 0;
            ui.Fill(new Rect(x,y+42,144,5),Hair);
            ui.Fill(new Rect(x,y+42,144*ratio,5),ratio<.3f ? Coral : Mint);
            ui.Fit(new Rect(x+150,y+31,width-150,25),$"{t.Health} / {t.Maximum} HP",16,White,align:TextAnchor.MiddleRight);
            string detail=t.ShowConvoy ? RidgeStatus(v,t.Ally!) : t.Count==1 ? RidgeStatus(v,t.First) :
                t.Convoy ? ConvoyLine(v,t) : t.Builders>0 || t.Collector ? GroupLoad(t) :
                t.Vessels>0 ? $"{t.Vessels} at sea   ·   {t.AlloyLoad} alloy aboard" :
                t.Count==t.Recon ? "Scouting group" : t.Count==t.Movers && t.Recon==0 ? "Mobile group" :
                t.Movers==0 ? "Buildings" : "Mixed group";
            ui.Fit(new Rect(x,y+54,width,24),detail,16,
                t.HeldGuard!=null ? Amber : t.Linked>0 ? Mint : Quiet);
            if (t.Count==1 && (t.First.BuildTicks>0 || t.First.Queued>0))
            {
                ui.Fill(new Rect(x,y+79,width,3),Hair);
                ui.Fill(new Rect(x,y+79,width*RidgeProgress(t.First)/100f,3),t.First.State==Work.Blocked ? Amber : Mint);
            }
        }

        private static string GroupLoad(RidgeTotals t)
        {
            string cargo=t.AlloyLoad>0 ? t.AlloyLoad+" alloy" : "";
            if(t.RareLoad>0) cargo+=(cargo.Length==0 ? "" : " · ")+t.RareLoad+" rare";
            if(t.RoundsLoad>0) cargo+=(cargo.Length==0 ? "" : " · ")+t.RoundsLoad+(t.RoundsLoad==1 ? " round" : " rounds");
            if(t.ScrapLoad>0) cargo+=(cargo.Length==0 ? "" : " · ")+t.ScrapLoad+" scrap";
            if(cargo.Length==0) cargo="Empty cargo";
            if(t.Builders==0 || t.Builders==t.Count || t.Convoy) return cargo;
            return (t.Builders==1 ? "1 worker" : t.Builders+" workers")+" · "+cargo;
        }

        private static int StudyPercent(RidgeStudy lab) => lab.Total>0 ?
            Mathf.Clamp((int)(100L*(lab.Total-lab.Left)/lab.Total),0,100) : 0;

        private static int StudyPercent(DuelView v) => v.ResearchTotal>0
            ? Mathf.Clamp((int)(100L*(v.ResearchTotal-v.ResearchTicks)/v.ResearchTotal),0,100) : 0;

        private string? RidgeShortcuts(DuelView v,RidgeTotals t,Rect selection,Rect actions,bool onScreen)
        {
            string baseLabel=RidgeHomeBuilding(v)!=null ? "HQ" : t.Lab!=null ? "Depot" : "Tower";
            float y=selection.y+84;
            ui.Fill(new Rect(selection.x,y,selection.width,1),Rule);
            var overview=new Rect(selection.x,y,131,36);
            var follow=new Rect(overview.xMax,y,132,36);
            var keys=new Rect(follow.xMax,y,selection.xMax-follow.xMax,36);
            CommandKey(overview,"Overview",Shortcut(RidgeKey.Overview),()=>ridge!.SetMode(0));
            Divider(follow);
            var subject=t.Group.Follow;
            CommandKey(follow,"Follow",Shortcut(RidgeKey.Focus),()=>FocusSelection(v,subject),
                subject!=null,alert:subject!=null && !onScreen,
                binding:new HudTarget(subject?.Id??0,subject?.Seat??-1,sighting:subject?.Sighting??0));
            Divider(keys);
            CommandKey(keys,"Keys","",()=>showFieldKeys=!showFieldKeys,active:showFieldKeys);

            ui.Fill(new Rect(actions.x,y,actions.width,1),Rule);
            Rect Key(float left,float width)
            {
                var key=new Rect(actions.x+left,y,width,36);
                if(left>0) Divider(key);
                return key;
            }
            CommandKey(Key(0,96),baseLabel,Shortcut(RidgeKey.HQ),SelectHQ);
            CommandKey(Key(96,110),$"Workers {t.Workers}","",SelectWorkers,t.Workers>0);
            CommandKey(Key(206,110),$"Army {t.Army}",Shortcut(RidgeKey.Army),SelectArmy,t.Army>0);
            var scouts=Key(316,110);
            CommandKey(scouts,$"Scouts {t.Scouts}",Shortcut(RidgeKey.Scouts),SelectScouts,t.Scouts>0);
            CommandKey(Key(426,99),"All units","",SelectAll,t.Mobile>0);
            int id=t.Lab?.Id ?? -1;
            string status=v.Research>0 ? $"Tech {StudyPercent(v)}%" :
                v.NetworkBuilt && !v.NetworkActive ? "Link down" : "Tech";
            var tech=Key(525,135);
            CommandKey(tech,status,"",()=>SelectContact(id),id>0 && v.Config.Progression,
                v.Research>0,v.NetworkBuilt && !v.NetworkActive,binding:new HudTarget(id));
            bool escCloses=placement.HasValue || ordersOpen || utilitiesOpen || rosterOpen || crossingsOpen ||
                tacticsOpen || campusOpen || operationsOpen || positioningOperation || fieldGesture!=FieldGesture.Context || dragging;
            CommandKey(Key(660,140),"Surrender…",escCloses ? "" : "Esc",ConfirmConcede,secondary:QuietTools);
            var p=Pointer/Scale;
            if (overview.Contains(p)) return "Home shows the whole map. Tab follows a visible lead.";
            if (follow.Contains(p)) return "Space follows the selection. Move the camera to release it.";
            if (scouts.Contains(p)) return "Scouts are fast and unarmed. Send them to reveal enemy positions.";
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
            if (v.Layout.WorldScale ? study.Id>0 : v.Research>0)
            {
                int project=v.Layout.WorldScale ? study.Id : v.Research;
                int pct=v.Layout.WorldScale ? StudyPercent(study) : StudyPercent(v);
                int id=v.Layout.WorldScale ? site.Id : v.ResearchSite;
                bool here=id==site.Id;
                var lab=RidgeSelection.Find(v,id);
                bool partner=project==RidgeAdvance.Network && !v.NetworkReady;
                string state=partner ? "Held · "+RidgeAdvance.NetworkRequirement(v) :
                    lab!=null && lab.GridHeld!=0 ? lab.GridMode==RidgeGrid.Suspended ? "Suspended by order   ·   U" :
                        "Held for "+UtilityHold(lab.GridHeld) : $"Training paused at Depot #{id}";
                string paid=v.Layout.WorldScale ? $"{study.Paid} alloy + {study.PaidRare} rare" :
                    $"{v.StudyPaidAlloy} alloy + {v.StudyPaidRare} rare";
                ui.Fit(new Rect(x,y,630,26),RidgeAdvance.Name(v.Own,project)+
                    $"   ·   {pct}%   ·   "+state,17,partner || lab!=null && lab.GridHeld!=0 ? Amber : Mint,true);
                ui.Fit(new Rect(x,y+27,636,24),$"Paid {paid}   ·   Losing Depot #{id} forfeits payment.",16,White);
                ui.Fill(new Rect(x,y+58,600,5),Hair);
                ui.Fill(new Rect(x,y+58,6*pct,5),Mint);
                ui.Button(new Rect(x+646,y+5,284,54),here ? "Cancel research\nRefund "+paid : $"Select research depot #{id}",
                    ()=>{
                        var current=view;
                        if (current==null || RidgeSelection.Find(current,id) is not Contact currentLab ||
                            RidgeAdvance.StudyAt(current,currentLab).Id!=project) return;
                        if (here) CancelStudy(id); else SelectContact(id);
                    },size:15,binding:new HudTarget(id,project,site.Id,here ? 1 : 0,v.ConfigRevision));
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

        private string? RidgeActions(DuelView v,RidgeTotals t,float x,float y,out string title)
        {
            const float orderWidth=654;
            var band=new Rect(x,y+30,ActionWidth,52);
            ui.Fill(band,Blue);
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
                title=PlacingCampus || positioningOperation ? CampusSiteHint : v.Layout.FreeSpans ? FreeBridgeHint : BridgeSiteHint;
                ui.Fit(new Rect(x+12,band.y,orderWidth-24,band.height),
                    PlacingCampus || positioningOperation ? "Left-click to place   ·   Right-click cancels" :
                    v.Layout.FreeSpans ? FreeBridgeHint :
                    $"Worker #{bridgeWorker}   ·   Click the marked river to place   ·   Right-click cancels",17,White,true);
                CommandKey(new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height),
                    "Cancel","Esc",CancelBuild,active:true);
                return null;
            }
            bool studying=t.Count==1 && t.First!=null && RidgeAdvance.StudyAt(v,t.First).Id>0;
            bool train=(t.Producer!=null || studying) && !placement.HasValue;
            bool building=t.Builders>0 && !train;
            bool launching=train && t.Producer?.Kind==Hull.Dock;
            string? advice=null;
            if (placement.HasValue && v.Layout.FreePlacement)
                title="Place "+RidgeTitle(placement.Value,v.Own)+"   ·   Left-click a clear footprint. Right-click or Esc cancels.";
            else if (placement.HasValue)
                title="Place "+RidgeTitle(placement.Value,v.Own)+" on its marked pad. Esc cancels.";
            else if (studying) title="Research in progress. Train at another depot or HQ.";
            else if (train && t.Producer!=null)
                title=t.Producer.DeployTicks>0 ? $"Deploying {RidgeOrders.Name(t.Producer.Next)}  ·  {t.Producer.DeployTicks/(float)Duel.Rate:0.0}s left.  Orders   J" :
                    t.Producer.State==Work.Blocked ? "Clear the exits. Paid "+RidgeFee(t.Producer)+"." :
                    t.Producer.Queued>=v.Config.QueueLimit ? "Training queue full." :
                    launching ? "Launch   /   Right-click open water to set a rally. J shows paid jobs." :
                    t.Roster.RetrainId>0 ? "Convert one unit to restore your workforce." :
                    t.Roster.Full ? "Unit limit reached, including queued units." :
                    t.Movers>0 ? "Train   /   Right-click ground to move selected units." :
                    t.Count>1 ? "Train at "+RidgeTitle(t.Producer.Kind,v.Own)+"   /   Shortest queue first." :
                    t.Producer.Queued>0 ? "Train   /   First job paid "+RidgeFee(t.Producer)+"." :
                    "Train   /   Right-click ground or a deposit to set a rally point.";
            else if (building && t.Count==1 && t.First!=null && t.First.State==Work.Build &&
                (t.First.PaidAlloy>0 || t.First.PaidRare>0))
                title="Build   /   Reserved "+RidgeFee(t.First)+".";
            else if (building && v.Layout.Coastal) title="L   Faction sites   ·   Right-click a deposit, woodlot or foundation.";
            else if (building) title=v.Layout.FreePlacement ?
                "L   Faction sites   ·   Choose a building, then click terrain. Right-click a foundation to resume." :
                "Build   /   Right-click to gather or repair an ally.";
            else if (t.First!=null && t.First.BuildTicks>0) title="Construction   /   Paid "+RidgeFee(t.First)+".";
            else if (t.Count>0 && t.Count==t.Recon) title="Scouts are unarmed. Right-click ground to explore.";
            else if (t.Vessels>0) title="Right-click open water to sail. Select one vessel to berth at a friendly dock.";
            else if (t.Count==1 && t.First!=null && RidgeDesigns.Added(t.First.Kind))
                title=OperationPurpose(v,t.First);
            else if (t.Group.Allied>0) title="Right-click a destination or a visible enemy.";
            else if (t.Count>0) title="Right-click a visible enemy to attack.";
            else title="Destroy the opposing HQs, depots and towers.";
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
                int count=launching ? 3 : train || v.Layout.Coastal ? 4 : 3;
                for (int i=0;i<count;i++)
                {
                    Hull kind=launching ? (i==0 ? Hull.Skimmer : i==1 ? Hull.Cutter : Hull.Ferry) :
                        train ? (i==0 ? Hull.Worker : i==1 ? Hull.Patrol : i==2 ? Hull.Scout : Hull.Heavy) :
                        (i==0 ? Hull.Depot : i==1 ? Hull.Tower : i==2 ? Hull.Base : Hull.Dock);
                    string label=RidgeTitle(kind,v.Own);
                    var training=train ? RidgeOrders.Training(v,selected,kind,t.Roster) : null;
                    bool enabled=train ? training.HasValue : CanBuildSelection(v,kind);
                    int foundation=0;
                    int price=v.Config.Price(kind),rare=v.Config.RareCost(kind);
                    string cost=rare>0 ? $"{price} A + {rare} R" : $"{price} alloy";
                    int donor=train && kind==Hull.Worker ? t.Roster.RetrainId : -1;
                    var fighter=RidgeSelection.Find(v,donor);
                    if (fighter!=null) cost=$"Use {RidgeOrders.Name(fighter.Kind)} #{donor}";
                    bool techOnly=train && kind==Hull.Heavy && v.Config.Progression && !v.Siege;
                    bool yardOnly=train && kind==Hull.Heavy && v.Config.HeavyYard && !t.Yard;
                    if (studying) cost="Researching";
                    else if (techOnly) cost="Needs Siege";
                    else if (yardOnly) cost="Needs depot";
                    if (building && v.Layout.FreePlacement)
                        cost+=$"   ·   {RidgeSiting.Count(v,kind)}/{v.Config.BuildingLimit(kind)}";
                    else if (building)
                    {
                        int pad=RidgeOrders.PadFor(v,kind);
                        var site=RidgeBuilding(v,pad);
                        foundation=site?.Id??0;
                        if (HasBuilder(v,pad)) cost="In progress";
                        else if (site!=null) cost=site.BuildTicks==0 ? "Built" : "Resume free";
                    }
                    float stride=orderWidth/count;
                    var button=new Rect(x+i*stride,band.y,stride,band.height);
                    if(i>0) Divider(button);
                    if (button.Contains(Pointer/Scale))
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
                            advice=$"{label}   ·   {v.Config.Duration(kind)/(float)Duel.Rate:0.#} s to build   ·   Limit {v.Config.BuildingLimit(kind)}   ·   Click to choose a site.";
                        else if (kind==Hull.Scout) advice=$"Unarmed   ·   {RidgeAdvance.Sight(v,kind)/1000f:0.#} m sight   ·   Send scouts to find enemy positions.";
                        else if (rare>0 && !building) advice=$"Train {label} for {price} alloy and {rare} rare.";
                    }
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
                        enabled:enabled && !studying,current:placement==kind,
                        binding:new HudTarget(training?.Unit ?? t.First?.Id ?? 0,(int)kind,
                            train ? donor : foundation,(int)(train ? Maneuver.Train : Maneuver.Build),v.ConfigRevision));
                    var caption=new Rect(button.x+4,button.y+2,stride-8,25);
                    var subline=new Rect(button.x+4,button.y+25,stride-8,23);
                    ui.Fit(caption,(launching ? "Launch " : train ? "Train " : "Build ")+label,17,tint,true,TextAnchor.MiddleCenter);
                    ui.Fit(subline,cost,15,enabled ? White : Quiet,align:TextAnchor.MiddleCenter);
                }
            }
            else if (!placement.HasValue && t.Count==1 && t.First is Contact active && active.BuildTicks==0 &&
                (RidgeDesigns.Added(active.Kind) || active.Kind is Hull.Patrol or Hull.Heavy or Hull.Scout))
            {
                CommandKey(new Rect(x,band.y,158,band.height),"Operations",Shortcut(RidgeKey.Operations),ToggleOperations,
                    active:operationsOpen);
                ui.Fit(new Rect(x+170,band.y,orderWidth-182,band.height),OperationStatus(v,active,CompactCommands),16,White);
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
            var stop=new Rect(x+orderWidth,band.y,ActionWidth-orderWidth,band.height);
            Divider(stop);
            if (placement.HasValue)
                CommandKey(stop,"Cancel","Esc",CancelBuild,active:true);
            else
            {
                if (train && stop.Contains(Pointer/Scale))
                    advice="Stop clears rally and targeting orders. Paid training continues.";
                CommandKey(stop,"Stop","",StopSelection,t.CanStop);
            }
            return advice;
        }

        // Tags are world targets, not button panels. The same rendered
        // rectangles are used by the controls owner's hover and click resolver.
        private readonly List<(Rect Box,int Id)> ridgeNodes=new List<(Rect,int)>(RidgeLayout.SiteCount);
        private readonly List<(Rect Box,int Id)> ridgePads=new List<(Rect,int)>(RidgeLayout.PadCount);
        private readonly List<(Rect Box,int Id)> ridgeContacts=new List<(Rect,int)>(12);
        private ulong labelSubmission;
        private readonly List<Rect> ridgePins=new List<Rect>(352);
        private readonly List<(int Id,Vector2 Point,bool Pad,bool Compact)> ridgeSites=
            new List<(int,Vector2,bool,bool)>(RidgeLayout.SiteCount+RidgeLayout.PadCount);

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
                if (labels==ridgeNodes && !RidgeSelection.KnownNode(current,label.Id)) return -1;
                if (labels==ridgePads && !RidgeLayout.Allowed(current.BankOf(current.Seat),current.HomePad,label.Id)) return -1;
                if (labels==ridgeContacts && RidgeSelection.Find(current,label.Id)==null) return -1;
                return label.Id;
            }
            return -1;
        }

        private Rect MarkerArea => Rect.MinMaxRect(5,74,ui.W-5,ui.H-142);

        // FieldHud.Place can stack a tag several rows away from its owner.
        // Keep map targets local even in a formation. If all eight positions
        // are taken, leave the actual machine or ground marker clickable.
        private bool RidgeSpace(Rect box)
        {
            var area=MarkerArea;
            if (box.yMax>area.yMax || box.y<area.y || box.x<area.x || box.xMax>area.xMax) return false;
            foreach (var pin in ridgePins) if (pin.Overlaps(box)) return false;
            return true;
        }

        private void RidgeTag(List<(Rect Box,int Id)>? labels,int id,Vector2 anchor,float gap,
            string caption,float width,Color color,bool compact,bool chosen=false,float flank=0,Rect? silhouette=null)
        {
            // Reserve enough space for the minimum physical font before hit
            // testing. A truncated tag can hide a cargo count or task state.
            if (CompactCommands) width=Mathf.Max(width,4+ui.LabelWidth(caption,12,true));
            float h=compact ? 20 : 25;
            float sign=flank==0 ? (anchor.x<ui.W*.5f ? -1 : 1) : flank;
            for (int attempt=0;attempt<8;attempt++)
            {
                int slot=flank!=0 && attempt<4 ? (attempt+2)%4 : attempt;
                float dx=slot<2 ? 0 : (slot%2==0 ? sign : -sign);
                float dy=slot==0 || slot==4 || slot==5 ? -1 : slot==2 || slot==3 ? 0 : 1;
                Vector2 start=anchor;
                if(silhouette.HasValue)
                {
                    var body=silhouette.Value;
                    if(dx!=0) start.x=dx<0 ? body.xMin : body.xMax;
                    if(dy!=0) start.y=dy<0 ? body.yMin : body.yMax;
                }
                var box=new Rect(start.x+dx*(gap+width*.5f)-width*.5f,
                    start.y+dy*(gap+h*.5f)-h*.5f,width,h);
                if (!RidgeSpace(box)) continue;
                ridgePins.Add(new Rect(box.x-2,box.y-2,box.width+4,box.height+4));
                Vector2 near=new Vector2(Mathf.Clamp(anchor.x,box.x,box.xMax),Mathf.Clamp(anchor.y,box.y,box.yMax));
                // Use only a short pointer next to the caption, leaving the
                // model clear and avoiding lines through nearby unit badges.
                Vector2 toward=(anchor-near).normalized;
                for (int n=3;n<gap && n<=10;n+=4) ui.Fill(Center(near+n*toward,2),color);
                ui.Fill(box,chosen ? color : Panel);
                ui.Fill(new Rect(box.x,box.y,3,box.height),color);
                ui.Fit(new Rect(box.x+3,box.y,box.width-4,box.height),caption,compact ? 13 : 15,
                    chosen ? Ink : color,true,TextAnchor.MiddleCenter,12);
                labels?.Add((box,id));
                break;
            }
        }

        private static bool RidgeCompact(Camera lens,Vector3 world,float focal) =>
            Vector3.Dot(lens.transform.forward,world-lens.transform.position)>focal/15;

        private void RidgeGroundMarks(DuelView v,bool builders,float focal,Vector2 pointer,int nodeLabel)
        {
            var scene=ridge!;
            ridgeSites.Clear();
            bool close=scene.CameraPath.FocusId!=0 && scene.CameraPath.Distance<6;
            for (int i=0;i<v.Layout.SiteTotal;i++)
            {
                if (!RidgeSelection.KnownNode(v,i)) continue;
                var node=v.Layout.Site(i);
                var world=scene.Ground(node.X,node.Y)+Vector3.up*RidgeIndustry.SiteHeight;
                if (!ui.Project(scene.Lens,world,out var p)) continue;
                // Keep the sight line behind a close-up clear. Inspection
                // and the inset still use the same seat-visible deposits.
                if (close && i!=nodeLabel && (p-pointer).sqrMagnitude>30*30) continue;
                int left=v.Remaining[i];
                Color tint=v.Observed(i) && left==0 ? Quiet : RidgeLayout.IsRare(node.Type) ? Amber : White;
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
            for (int i=0;i<RidgeLayout.PadCount;i++)
            {
                if (!RidgeLayout.Allowed(v.BankOf(v.Seat),v.HomePad,i)) continue;
                Hull kind=RidgeLayout.Structure(i);
                if (placement.HasValue && placement.Value!=kind || RidgeBuilding(v,i)!=null) continue;
                var pad=v.Layout.Pad(i);
                var world=scene.Ground(pad.X,pad.Y)+Vector3.up*(RidgeIndustry.PadHeight*.5f);
                if (!ui.Project(scene.Lens,world,out var p)) continue;
                bool ready=RidgeOrders.Build(v,selected,i,kind).Allowed;
                Color tint=ready ? Mint : Quiet;
                ui.Edge(Center(p,19),Ink,4);
                ui.Edge(Center(p,17),tint,2);
                ridgePins.Add(Center(p,23));
                ridgeSites.Add((i,p,true,RidgeCompact(scene.Lens,world,focal)));
            }
        }

        private void RidgeSiteTags(DuelView v,bool builders,bool skimmers,Vector2 pointer,int nodeLabel,int padLabel)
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
            for(int j=0;j<ridgeSites.Count;j++)
            {
                var (i,p,pad,compact)=ridgeSites[j];
                bool inspect=focus==j;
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
                bool wet=v.Layout.WetNode(i);
                if (!inspect && (!(wet ? skimmers : builders) || compact || placement.HasValue)) continue;
                int left=v.Remaining[i];
                bool rare=RidgeLayout.IsRare(v.Layout.Site(i).Type);
                string name=wet ? "Shoal · alloy" : rare ? "Rare" : "Alloy";
                string amount=v.Observed(i) ? left.ToString() : "?";
                bool empty=v.Observed(i) && left==0;
                var site=v.Layout.Site(i);
                bool spare=site.Type==0 && RidgeSelection.KnownHome(v,site.Seat,i,out bool disclosed) && !disclosed;
                string text=empty ? (spare ? "No supply" : name+" depleted") : name+" "+amount;
                Color tint=empty ? Quiet : rare ? Amber : White;
                RidgeTag(ridgeNodes,i,p,compact ? 11 : 15,text,16+text.Length*8,tint,true);
            }
        }

        // Two leads may pass in one screen pixel at survey distance. Their
        // slots are per seat and repopulated only from currently seen actors.
        private (Rect Body,float Radius,Contact? Unit)[] ridgeLeads=
            System.Array.Empty<(Rect,float,Contact?)>();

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
            bool inspect=!dragging && !PlacingBridge && !PlacingCampus && pointer.y>=120 && pointer.y<ui.H-142 &&
                !(operationsOpen && OperationsArea.Contains(pointer)) &&
                (crossingsOpen || !InsetFrame(v.Layout).Contains(pointer)) &&
                !projects.Contains(pointer) && !(planning && PlanBox.Contains(pointer));
            if (!inspect) pointer=new Vector2(-10000,-10000);
            int nodeLabel=inspect ? RidgeNodeLabel(FieldPixel) : -1;
            int padLabel=inspect && !v.Layout.FreePlacement ? RidgePadLabel(FieldPixel) : -1;
            int unitLabel=inspect ? RidgeContactLabel(FieldPixel) : -1;
            labelSubmission=scene.SubmittedSequence;
            ridgeNodes.Clear();
            ridgePads.Clear();
            ridgeContacts.Clear();
            ridgePins.Clear();
            mobileGroups.Clear();
            if (watch==null)
            {
                ridgePins.Add(new Rect(FieldMargin,73,ToolEdges[ToolEdges.Length-1]-FieldMargin,42));
                ridgePins.Add(FirstOrderArea);
                if (operationsOpen) ridgePins.Add(OperationsArea);
                if (planning) ridgePins.Add(PlanBox);
            }
            if (!crossingsOpen) ridgePins.Add(InsetFrame(v.Layout));
            if (projects.width>0) ridgePins.Add(projects);
            RidgeGroundMarks(v,builders,focal,pointer,nodeLabel);
            if (v.Layout.FreePlacement && planning) DrawPlannedSites(v);
            if(ridgeLeads.Length!=v.SeatCount) ridgeLeads=new (Rect,float,Contact?)[v.SeatCount];
            else System.Array.Clear(ridgeLeads,0,ridgeLeads.Length);
            healthBars.Clear();
            var meterBounds=ui.Actual(MarkerArea);
            Contact? detail=null;
            Vector2 detailPoint=default;
            float detailGap=0,nearest=float.PositiveInfinity;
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
                if (chosen && p.y>=74 && p.y<ui.H-142) visible=true;
                if (lead)
                {
                    var body=Center(p,2*(r+6));
                    ridgeLeads[u.Seat]=(body,radius,u);
                    ridgePins.Add(body);
                }
                else
                {
                    ridgePins.Add(Center(p,Mathf.Clamp(2*r,8,80)));
                    if(!mobile && chosen && u.WorldScale && u.Kind!=Hull.Dock)
                        DrawSiteFootprint(new RidgeSite(u,bank:v.BankOf(u.Seat)),White);
                    else RidgeBody(u,p,r,radius,chosen,ReportTint(v,u.Seat));
                    if(mobile)
                    {
                        float d=(p-pointer).sqrMagnitude, range=Mathf.Max(r,10);
                        if((d<=range*range && d<nearest) || (detail==null && scene.CameraPath.FocusId==u.Id))
                        {
                            detail=u;
                            detailPoint=p;
                            detailGap=r+6;
                            if(d<=range*range) nearest=d;
                        }
                    }
                }
                if (u.Maximum>0 && u.Health<u.Maximum) RidgeHealth(u,p,r,lead || !mobile,scale,meterBounds);
                if(mobile && scene.CameraPath.Covered(v,u.Id))
                    CoveredContact(v,u,p,chosen);
            }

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
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if (ui.LayoutOnly) split=false;
#endif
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
                if(inspectLead && u.Maximum>0) label+=$"  {u.Health}/{u.Maximum}";
                RidgeTag(ridgeContacts,u.Id,body.center,body.width*.5f+5,
                    label,16+label.Length*(compact || !named ? 8 : 9),tint,compact || !named,chosen,sign);
            }
            var structures=insetMarks.Rows.Structures;
            for(int i=0;i<structures.Count;i++)
            {
                var u=v.Units[structures[i]];
                var world=scene.Member(v,u)+Vector3.up*RidgeField.Height(v,u);
                if (!ui.Project(lens,world,out var point)) continue;
                bool compact=RidgeCompact(lens,world,focal);
                bool own=u.Seat==v.Seat;
                bool chosen=selected.Contains(u.Id) && RidgeSelection.CanSelect(v,u);
                float radius=RidgeField.Radius(v,u)*focal/lens.WorldToScreenPoint(world).z;
                bool inspectSite=scene.CameraPath.FocusId==u.Id || unitLabel==u.Id ||
                    (pointer-point).sqrMagnitude<=Mathf.Max(144,radius*radius);
                bool expanded=chosen || inspectSite;
                string name=RidgeTitle(u.Kind,v.FactionOf(u.Seat));
                // The physical state is public on visible depots. Progress,
                // payment and production stay with the owner.
                if (u.FieldStage>0) name+=u.FieldStage switch
                {
                    1=>" · Linking", 2=>" · Link held", 3=>" · Linked", 4=>" · Offline", _=>""
                };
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
                if(inspectSite && u.Maximum>0 && name.Length<=10) name+=$"  {u.Health}/{u.Maximum}";
                // At inspection height an axial caption sits on the roof
                // or the loading doors. Try the outward edge of the pad first.
                float gap=Mathf.Clamp(radius+(compact ? 8 : 14),15,128);
                float flank=compact ? 0 : point.x<ui.W*.5f ? -1 : 1;
                bool shortTag=compact || !expanded;
                Rect? silhouette=null;
                if(u.WorldScale && !compact)
                {
                    silhouette=ProjectedSite(v,u,scene);
                    if(silhouette.HasValue) gap=13;
                }
                RidgeTag(ridgeContacts,u.Id,point,gap,name,17+name.Length*(shortTag ? 8 : 9),
                    ReportTint(v,u.Seat),shortTag,chosen,flank,silhouette);
            }
            foreach(var w in v.Wrecks)
            {
                if(!w.Reusable && w.Amount<=0) continue;
                bool chosen=utilitiesOpen && (wreckId==w.Id || wreckId==0 && v.Wrecks[0].Id==w.Id);
                var point=scene.Ground(w.X,w.Y)+Vector3.up*.28f;
                if(!ui.Project(lens,point,out var p)) continue;
                if(chosen || builders)
                {
                    ui.Edge(Center(p,chosen?18:10),Amber,chosen?2:1);
                    if(chosen)
                    {
                        var idBox=new Rect(p.x-40,p.y-39,80,23);
                        if(RidgeSpace(idBox))
                        {
                            ridgePins.Add(idBox);
                            ui.Fill(idBox,Ink);
                            ui.Text(idBox,(w.Reusable?"Hull #":"Scrap #")+w.Id,13,Amber,true,TextAnchor.MiddleCenter);
                        }
                    }
                }
            }
            RidgeSiteTags(v,builders || collectors,skimmers,pointer,nodeLabel,padLabel);
            if (detail!=null && detailGap<ui.H*.25f && !PlacingBridge && !PlacingCampus)
            {
                string title=RidgeTitle(detail.Kind,v.FactionOf(detail.Seat));
                if(detail.Maximum>0) title+=$"  {detail.Health}/{detail.Maximum}";
                // An inspection readout never becomes a new click target.
                RidgeTag(null,detail.Id,detailPoint,detailGap,title,16+title.Length*8,ReportTint(v,detail.Seat),true);
            }
            GroupCaptions(v);
            return visible;
        }

        // Do not spend part of the roof or its aperture on a hit label. Each
        // side projects differently, even for a square site on a shallow lens.
        private Rect? ProjectedSite(DuelView v,Contact u,RidgeField scene)
        {
            if(scene.CameraPath.Silhouette(v,u) is Rect bounds)
                return Rect.MinMaxRect(bounds.xMin/Scale,ui.H-bounds.yMax/Scale,
                    bounds.xMax/Scale,ui.H-bounds.yMin/Scale);
            var size=v.Layout.Scale.For(v.FactionOf(u.Seat),u.Kind);
            var rotation=Quaternion.Euler(0,scene.CameraPath.Bearing(v,u),0);
            var ground=scene.Member(v,u);
            Vector2 low=Vector2.positiveInfinity,high=Vector2.negativeInfinity;
            float scale=Scale;
            for(int i=0;i<8;i++)
            {
                var corner=new Vector3((i&1)==0 ? -size.WidthM*.5f : size.WidthM*.5f,
                    (i&2)==0 ? 0 : size.HeightM,(i&4)==0 ? -size.DepthM*.5f : size.DepthM*.5f);
                var p=scene.Lens.WorldToScreenPoint(ground+rotation*corner);
                if(p.z<scene.Lens.nearClipPlane) return null;
                var at=new Vector2(p.x/scale,ui.H-p.y/scale);
                low=Vector2.Min(low,at);
                high=Vector2.Max(high,at);
            }
            return Rect.MinMaxRect(low.x,low.y,high.x,high.y);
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
            var space=Rect.MinMaxRect(0,116,ui.W,ui.H-142);
            if(RidgeSelection.CoverMarker(point,space,ridgeContacts) is not Rect box) return;
            var at=box.center;
            var (own,tint)=ContactMarker(v,u.Seat);
            if(at!=point) Line(point,at,tint,1.5f);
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
            ridgeContacts.Add((box,u.Id));
        }

        private void AttackMarker(DuelView v,Contact source,Contact target)
        {
            var scene=ridge!;
            var shot=RidgeTargeting.Shot(source,target);
            Vector3 Point(Contact actor,int x,int y)
            {
                Vector3 p=RidgeField.World(x,y,v.Layout.Station);
                p.y=scene.Member(v,actor).y+RidgeField.Height(v,actor);
                return p;
            }
            if(!ui.Project(scene.Lens,Point(target,shot.TX,shot.TY),out var end) ||
                end.y<116 || end.y>ui.H-142) return;
            var tint=RidgeTargeting.Within(v.Layout,source,target,source.Reach) ? Coral : Amber;
            ui.Edge(Center(end,12),Ink,3);
            ui.Edge(Center(end,10),tint,1.5f);
            if(ui.Project(scene.Lens,Point(source,shot.X,shot.Y),out var start))
            {
                var delta=start-end;
                if(delta.sqrMagnitude>24*24)
                    Line(end+8*delta.normalized,end+20*delta.normalized,tint,2);
            }
            ridgePins.Add(Center(end,16));
        }

        private void RidgeDestination(DuelView v,Contact u,bool mobile)
        {
            var scene=ridge!;
            if(u.WorldScale && u.AttackId>0 && RidgeSelection.Find(v,u.AttackId) is Contact focus &&
                focus.Seat!=v.Seat && u.Reach>0) AttackMarker(v,u,focus);
            if (mobile)
            {
                if (u.Placement && u.FoundationId<=0 && u.State==Work.Build)
                {
                    if (u.PlannedKind==Hull.Dock) DrawShorePlan(v,false,u.PlannedX,u.PlannedY,heading:u.PlannedHeading);
                    else DrawSiteFootprint(new RidgeSite(u.WorldScale,0,v.Seat,u.PlannedKind,u.PlannedX,u.PlannedY,u.PlannedHeading,v.Layout.Scale,bank:v.BankOf(u.Seat)),Amber);
                }
                if ((u.X!=u.TargetX || u.Y!=u.TargetY) &&
                    ui.Project(scene.Lens,scene.Ground(u.TargetX,u.TargetY),out var goal))
                    ui.Edge(Center(goal,selected.Count==1 ? 13 : 7),Amber,1.5f);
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
                    ui.Edge(Center(point,22),u.State==Work.Blocked ? Coral : Amber,2);
            }
            else if (u.State==Work.Blocked)
                for (int i=0;i<(v.Layout.FreePlacement ? RidgeSite.ExitCount : RidgeLayout.SlotCount);i++)
                {
                    var exit=v.Layout.FreePlacement ? RidgeConvoy.Door(new RidgeSite(u,bank:v.BankOf(u.Seat)),u.Next,i) : v.Layout.ExitAt(u.Pad,i);
                    if (ui.Project(scene.Lens,scene.Ground(exit.X,exit.Y),out var mark))
                        ui.Edge(Center(mark,17),Coral,2);
                }
            bool gather=u.RallyNode>=0 && RidgeSelection.KnownNode(v,u.RallyNode);
            var dest=gather ? v.Layout.Site(u.RallyNode) : default;
            if ((gather || u.HasRally) && ui.Project(scene.Lens,gather ? scene.Ground(dest.X,dest.Y) :
                scene.Ground(u.RallyX,u.RallyY),out var rally))
            {
                ui.Fill(new Rect(rally.x,rally.y-20,2,20),Amber);
                ui.Fill(new Rect(rally.x+2,rally.y-20,13,8),Amber);
            }
        }

        // Only the occupied rectangles are sorted. Earlier contacts keep their
        // place and draw order. Visit from bottom to top so shifting above one
        // frame can never hit a frame already checked, including the ink edge.
        // FieldHud rounds positions and ceils extents independently. Reserve
        // those pixels and return the snapped origin in HUD units for Fill.
        internal static Rect? PlaceHealth(FieldHud hud,float scale,List<Rect> frames,Rect pixelBounds,
            Vector2 p,float radius,bool landmark)
        {
            float width=landmark ? 48 : Mathf.Clamp(2*radius,13,31);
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
            frame.position=pixels.position/scale;
            return frame;
        }

        private void RidgeHealth(Contact u,Vector2 p,float radius,bool landmark,float scale,Rect pixelBounds)
        {
            if(PlaceHealth(ui,scale,healthBars,pixelBounds,p,radius,landmark) is not Rect frame) return;
            ridgePins.Add(frame);
            Meter(frame,u,u.Health*3<=u.Maximum ? Coral : White);
        }

        // Clusters are rebuilt from this report only. A cluster describes
        // nearby symbols, never a team selection or an occlusion verdict.
        private struct MobileGroup
        {
            internal int Seat,Count;
            internal Hull Kind;
            internal Vector2 Low,High;
        }
        private readonly List<MobileGroup> mobileGroups=new List<MobileGroup>();

        private void GroupMobile(Contact u,Vector2 p)
        {
            for(int i=0;i<mobileGroups.Count;i++)
            {
                var group=mobileGroups[i];
                if(group.Seat!=u.Seat || group.Kind!=u.Kind) continue;
                var low=Vector2.Min(group.Low,p);
                var high=Vector2.Max(group.High,p);
                // Bound the whole box so an extended column cannot be joined
                // simply because every neighbouring pair is close together.
                if(high.x-low.x>32 || high.y-low.y>32) continue;
                group.Low=low;
                group.High=high;
                group.Count++;
                mobileGroups[i]=group;
                return;
            }
            mobileGroups.Add(new MobileGroup { Seat=u.Seat, Kind=u.Kind, Count=1, Low=p, High=p });
        }

        // Both the individual marker and the survey count use the same name
        // as Operations. Keep the single G for an actual guard.
        private static readonly string[] CrewBadges=BuildCrewBadges();
        private static string[] BuildCrewBadges()
        {
            var designs=RidgeDesigns.All;
            var badges=new string[designs.Length];
            for(int i=0;i<designs.Length;i++) badges[i]=designs[i].Name.Substring(0,2);
            return badges;
        }
        private static string RoleLetter(Hull kind) => RidgeDesigns.Added(kind)
            ? CrewBadges[(int)kind-(int)Hull.Hall]
            : kind switch { Hull.Worker=>"W", Hull.Scout=>"S", Hull.Heavy=>"H", Hull.Cutter=>"C",
                Hull.Ferry=>"F", Hull.Skimmer=>"Sk", Hull.Patrol=>"G", _=>"?" };

        private void GroupCaptions(DuelView v)
        {
            foreach(var group in mobileGroups)
            {
                var centre=(group.Low+group.High)*.5f;
                var span=(group.High-group.Low)*.5f;
                Color tint=ContactMarker(v,group.Seat).Tint;
                string label=RoleLetter(group.Kind);
                if(group.Count>1) label+=" ×"+group.Count;
                float w=Mathf.Max(16,Mathf.Ceil(ui.LabelWidth(label,13,true)));
                // Move the small count around the cluster, never over a
                // damage meter, work order, individual body or another count.
                for(int i=0;i<4;i++)
                {
                    float sign=i%2==0 ? 1 : -1;
                    var p=centre+(i<2 ? Vector2.up*(sign*(span.y+19)) :
                        Vector2.right*(sign*(span.x+10+w*.5f)));
                    var badge=new Rect(p.x-w*.5f,p.y-8,w,16);
                    if(!RidgeSpace(badge)) continue;
                    ridgePins.Add(new Rect(badge.x-2,badge.y-2,w+4,20));
                    ui.Fill(badge,Panel);
                    ui.Fit(badge,label,13,tint,true,TextAnchor.MiddleCenter,11);
                    break;
                }
            }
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

        private void RidgeBody(Contact u,Vector2 p,float r,float radius,bool chosen,Color tint)
        {
            // Keep the physical machine at scale. Retire oversized selection
            // rings smoothly before they obscure the inspection view.
            float ringAlpha=chosen ? Mathf.InverseLerp(.52f,.32f,2*r/ui.H) : 0;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (ui.LayoutOnly) ringAlpha=0;
#endif
            if (ringAlpha>0)
            {
                Rect ring=ui.Actual(Center(p,r*2));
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
                var pin=Center(p,6);
                ui.Fill(pin,Ink);
                if (u.Seat==view?.Seat) ui.Fill(Center(p,4),tint);
                else
                {
                    ui.Fill(new Rect(p.x-3,p.y-1,6,2),tint);
                    ui.Fill(new Rect(p.x-1,p.y-3,2,6),tint);
                }
                GroupMobile(u,p);
                if(worker || u.Kind==Hull.Skimmer) WorkerLoad(u,pin);
                return;
            }
            if (worker)
            {
                // A short pair of ticks below the feet identifies labour
                // without a stack of opaque W tags over the next rank.
                var tick=new Rect(p.x-6,p.y+r+3,12,5);
                ridgePins.Add(tick);
                ui.Fill(tick,Ink);
                ui.Fill(new Rect(tick.x+1,tick.y+1,4,3),tint);
                ui.Fill(new Rect(tick.x+7,tick.y+1,4,3),tint);
                WorkerLoad(u,tick);
                return;
            }
            // Match a stopped escort to the numbered owner warning without
            // exposing a rival's standing order or labelling the whole line.
            bool held=u.Seat==view?.Seat && u.Kind==Hull.Patrol && u.EscortId>0 &&
                (u.RouteHeld || u.Standby!=Standby.Ready);
            string label=held ? $"G #{u.Id}" : RoleLetter(u.Kind);
            float width=Mathf.Max(16,Mathf.Ceil(ui.LabelWidth(label,13,true)));
            var badge=new Rect(p.x-width*.5f,p.y+r+2,width,16);
            ridgePins.Add(badge);
            ui.Fill(badge,Ink);
            ui.Text(badge,label,13,held ? Amber : tint,true,TextAnchor.MiddleCenter);
            if (u.Kind==Hull.Skimmer) WorkerLoad(u,badge);
        }
    }
}
