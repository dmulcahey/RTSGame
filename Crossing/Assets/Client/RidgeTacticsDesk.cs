#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using RouteChoice = Crossing.RidgeFormation.RouteChoice;
using WoodlandTool = Crossing.RidgeOrders.WoodlandTool;
using Subject = Crossing.RidgeSelection.Subject;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool tacticsOpen;
        private int supplyTarget=-1, terrainTarget=-1;
        private readonly List<(long Distance,int Id)> woodlots=new List<(long,int)>();
        private int woodWorker,woodChoice=-1,woodIndex,woodJob=-1;
        private RidgeFellOffer woodOffer;

        private bool woodlandPage;
        private RidgeOrders.WoodlandGroup? woodlandGroup;
        private RidgeOrders.WoodlandPlan? woodlandPlan;
        private long woodlandVersion;
        private bool WoodlandOpen=>tacticsOpen && woodlandPage;
        private bool ChoosingWoodland=>WoodlandOpen && woodlandPlan!=null;

        private void ClearWoodland()
        {
            woodlandPage=false;
            woodlandBearing=0;
            woodlandGroup=null;
            woodlandPlan=null;
            woodlandVersion++;
        }

        private void SetWoodlandPlan(RidgeOrders.WoodlandPlan? plan)
        {
            woodlandPlan=plan;
            woodlandVersion++;
            dragging=false;
            painted=Sheet.None;
            ui.Blur();
        }

        private void PreviewWoodlot(DuelView v,RidgeOrders.Order order)
        {
            if(!CanCommand || view!=v || !order.Allowed || order.Target.What!=Subject.Grove) return;
            if(!tacticsOpen) ToggleTactics();
            woodlandPage=true;
            woodlandGroup=new RidgeOrders.WoodlandGroup(v,selected);
            SetWoodlandPlan(new RidgeOrders.WoodlandPlan(woodlandGroup,WoodlandTool.Woodlot,order.Flags,lot:order));
        }

        private string WoodlandInstruction()
        {
            if(woodlandPlan is not { } p) return "";
            if(p.Tool==WoodlandTool.Woodlot) return "Check the crew and site before clearing the entire woodlot.";
            if(p.Marked && p.Tool==WoodlandTool.Lane)
                return p.Allowed ? "Mark a new start to redraw, or confirm the cut." :
                    "Adjust the width or mark a new start to redraw.";
            if(p.Marked) return "Select a new destination, or confirm the route.";
            return p.Tool==WoodlandTool.March ? "Mark a destination on land." :
                p.Start.What==Subject.None ? "Mark the start of the lane." : "Mark the far end of the lane.";
        }

        private bool WoodlandTarget(DuelView v,Vector2 pixel,bool blocked,bool chord)
        {
            if(!ChoosingWoodland || woodlandPlan is not { } p) return false;
            if(blocked) return true;
            if(TargetRight) { SetWoodlandPlan(null); return true; }
            if(!TargetLeft && (chord || !keyboardAim || !ConfirmPoint)) return true;
            if(ridge==null || ridge.InputReport(v)==null || !p.Group.Matches(v,selected))
            {
                SetWoodlandPlan(null);
                Notice("Selection changed. Mark the order again.");
                return true;
            }
            if(p.Tool==WoodlandTool.Woodlot) { Notice(WoodlandInstruction()); return true; }
            var point=RidgeSelection.SiteAt(ridge,pixel);
            if(point.What!=Subject.Ground) { Notice("Choose a point on the terrain."); return true; }
            p.Mark(point);
            painted=Sheet.None;
            return true;
        }

        // Only draw the seat's reported course or the two requested cut
        // margins. Neither is a reservation or a promise of safe passage.
        private void DrawWoodlandPreview(DuelView v)
        {
            if(woodlandPlan is not { } p || !p.Group.Matches(v,selected) || ridge is not { } scene) return;
            p.Quote(v,selected);
            var lens=scene.Lens;
            void Dot(int x,int y,Color color)
            {
                if(!v.Layout.Contains(x,y) || !ui.Project(lens,scene.Ground(x,y),out var point) ||
                    !ridgePins.OnField(Center(point,10))) return;
                ui.Fill(Center(point,10),Ink);
                ui.Fill(Center(point,6),color);
            }
            void Stroke(int x,int y,int xx,int yy,Color color)
            {
                if(v.Layout.Contains(x,y) && v.Layout.Contains(xx,yy))
                    DrawSiteStroke(lens.WorldToScreenPoint(scene.Ground(x,y)),
                        lens.WorldToScreenPoint(scene.Ground(xx,yy)),lens.nearClipPlane,color);
            }
            if(p.Start.What!=Subject.None) Dot(p.Start.X,p.Start.Y,Mint);
            if(!p.Marked) return;
            var end=p.End;
            var tint=p.Allowed ? Mint : Amber;
            if(p.Tool==WoodlandTool.Woodlot)
            {
                if(RidgeFelling.Visible(v,end.Id)) DrawWoodlot(scene,v.Layout,end.Id,tint);
                return;
            }
            if(p.Tool==WoodlandTool.Lane)
            {
                int x=p.Start.X,y=p.Start.Y;
                float dx=end.X-x,dy=end.Y-y;
                float scale=p.Width*.5f/Mathf.Max(1,Mathf.Sqrt(dx*dx+dy*dy));
                int ox=Mathf.RoundToInt(-dy*scale),oy=Mathf.RoundToInt(dx*scale);
                if(p.Allowed && p.Lane.Exposed) tint=Amber;
                Stroke(x-ox,y-oy,end.X-ox,end.Y-oy,tint);
                Stroke(x+ox,y+oy,end.X+ox,end.Y+oy,tint);
                Stroke(x-ox,y-oy,x+ox,y+oy,tint);
                Stroke(end.X-ox,end.Y-oy,end.X+ox,end.Y+oy,tint);
                if(p.Allowed) Dot(p.Lane.X,p.Lane.Y,White);
            }
            else if(p.Allowed)
            {
                var path=p.March.Path;
                for(int i=1;i<path.Count;i++)
                    Stroke(path[i-1].X,path[i-1].Y,path[i].X,path[i].Y,Mint);
                foreach(var gap in p.March.Gaps) Stroke(gap.From.X,gap.From.Y,gap.To.X,gap.To.Y,Amber);
            }
            Dot(end.X,end.Y,tint);
        }

        internal static string WoodlandExposure(Contact u,RidgeMap.Canopy cover)
        {
            string cause=u.Jamming ? "Broadcasting reveals your bearing" :
                u.FiringAt>0 ? "Firing can disclose your position" :
                u.Concealed ? "Concealed scout · close detection still works" :
                u.State==Work.Fell ? "Cutting can give away your bearing" :
                u.State==Work.Move ? "Moving · engines may be heard" :
                cover==RidgeMap.Canopy.Open ? "Open to overhead observation" :
                "Canopy limits sight but does not guarantee concealment";
            return $"#{u.Id}   ·   {cause}";
        }

        // Bearings are uncertain reports, never contact locations or aim
        // points. Text and focus traversal expose every sector even on mute.
        private int woodlandBearing,woodlandListener;
        internal static string WoodlandCue(DuelView v,HashSet<int> ids,int index,out int count)
        {
            count=0;
            ForestCue current=default;
            foreach(var cue in v.ForestCues)
            {
                if(!ids.Contains(cue.Observer) || RidgeSelection.Find(v,cue.Observer) is not { } observer ||
                    observer.Seat!=v.Seat) continue;
                if(count==0 || index==count) current=cue;
                count++;
            }
            if(count==0) return "";
            string kind=current.Kind switch
            {
                ForestCueKind.Scan=>"Scan signal",ForestCueKind.Return=>"Scan return",
                ForestCueKind.Engine=>"Engine",_=>"Cutting"
            };
            return $"#{current.Observer}   ·   {kind}   ·   {current.Bearing}   ·   "+
                (current.Focused ? "Narrow sector" : "Broad sector");
        }

        private void BearingRow(DuelView v,int y,int listener)
        {
            if(woodlandListener!=listener) { woodlandBearing=0; woodlandListener=listener; }
            string cue=WoodlandCue(v,selected,woodlandBearing,out int count);
            if(woodlandBearing>=count) woodlandBearing=0;
            ui.Fit(new Rect(31,y,count>1 ? 376 : 533,24),count==0 ? "No bearings reported." : cue,
                16,count==0 ? Quiet : Amber);
            if(count<=1) return;
            int index=woodlandBearing;
            long version=woodlandVersion;
            ui.Button(new Rect(413,y-3,151,29),$"Next   {index+1}/{count}",()=>
            {
                if(CanCommand && tacticsOpen && version==woodlandVersion && woodlandListener==listener)
                    woodlandBearing=(index+1)%count;
            },size:15,binding:new HudTarget(listener,index,version,count));
        }

        // A width is an estimate until the seat has checked the marked
        // approach and turns. A worker quote never promises group passage.
        internal static string LaneScope(DuelView v,RidgeOrders.WoodlandPlan p)
        {
            string width=$"{p.Width*.001f:0.###} m wide";
            if(!p.Marked) return width+"   ·   Mark both ends to check clearance.";
            if(p.CrewOnly) return $"{width}   ·   Worker #{p.Worker} only. Group fit unchecked.";
            if(p.Lane.BlockedCount>0)
            {
                int id=p.Lane.FirstBlockedId;
                var unit=RidgeSelection.Find(v,id);
                if(unit==null || !RidgeSelection.CanSelect(v,unit) || unit.Kind!=p.Lane.FirstBlockedKind)
                    return "Selection changed. Check the group again.";
                string name=RidgeDesigns.Name(v.FactionOf(unit.Seat),unit.Kind);
                return $"{width}   ·   {p.Lane.BlockedCount} blocked   ·   {name} #{id}";
            }
            return width+(p.Allowed ? "   ·   Land units fit on known ground." : "");
        }

        private void WoodlandPanel(DuelView v)
        {
            if(woodlandGroup==null || !woodlandGroup.Matches(v,selected) ||
                woodlandPlan==null && woodlandGroup.Cutter!=RidgeOrders.WoodlandGroup.ChooseWorker(v,selected))
            {
                if(woodlandPlan!=null) Notice("Selection changed. Mark the order again.");
                woodlandGroup=new RidgeOrders.WoodlandGroup(v,selected);
                woodlandBearing=0;
                woodlandPlan=null;
                woodlandVersion++;
            }
            var group=woodlandGroup;
            var plan=woodlandPlan;
            plan?.Quote(v,selected);
            int revision=plan?.Revision??0;
            long version=woodlandVersion;
            bool Current()=>CanCommand && WoodlandOpen && CurrentSheet()==Sheet.Command && view!=null &&
                version==woodlandVersion && group.Matches(view,selected) && (plan?.Revision??0)==revision;
            void Row(int y,string text,Color color,bool bold=false)=>
                ui.Fit(new Rect(31,y,533,24),text,16,color,bold);
            void Button(int x,int y,int w,string text,Action action,bool enabled=true,bool active=false)
            {
                ui.Button(new Rect(x,y,w,33),text,()=>
                {
                    if(!Current()) { Notice("Check the current selection and order."); return; }
                    action();
                },enabled:enabled,active:active,size:15,
                    binding:new HudTarget(version,x,plan?.Worker??0,y,revision,guarded:action));
            }

            int open=0,patchy=0,dense=0,armed=0,held=0;
            Contact? single=null;
            RidgeMap.Canopy overhead=default;
            foreach(int id in selected)
            {
                var u=RidgeSelection.Find(v,id);
                if(u==null || !RidgeSelection.CanSelect(v,u) || u.BuildTicks!=0) continue;
                if(u.Seat==v.Seat && RidgeStanding.Armed(u.Kind))
                {
                    armed++;
                    if(u.Fire==FirePolicy.Hold) held++;
                }
                if(!RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind)) continue;
                single=u;
                overhead=v.Layout.Overhead(u.X,u.Y);
                if(overhead==RidgeMap.Canopy.Open) open++;
                else if(overhead==RidgeMap.Canopy.Patchy) patchy++;
                else dense++;
            }
            int total=open+patchy+dense;
            ui.Fit(new Rect(31,168,353,28),$"Woodland   ·   {total} on land",18,White,true);
            Button(392,166,172,"Unit orders",()=> { ClearWoodland(); painted=Sheet.None; });
            Row(202,$"Overhead   ·   {dense} continuous    {patchy} patchy    {open} open",open>0 ? Amber : Mint,true);
            Row(226,total==1 ? WoodlandExposure(single!,overhead) :
                "Select one to inspect. Cover does not mean unseen.",White);
            BearingRow(v,250,0);
            Button(31,279,255,$"Hold fire   {held}/{armed}",()=>SetPolicy(Maneuver.Stance,(int)FirePolicy.Hold,true),
                armed>held,held>0 && held==armed);
            Button(294,279,270,"Fire at will",()=>SetPolicy(Maneuver.Stance,(int)FirePolicy.Free,true),armed>0);
            Row(314,"Hold stops automatic fire. Ordered attacks still fire.",Quiet);
            void Begin(WoodlandTool tool)
            {
                var now=view!;
                int width=tool==WoodlandTool.Lane ? RidgeFelling.GroupWidth(now,selected) : 0;
                if(tool==WoodlandTool.Lane && width==0) { Notice("Select ground units to fit the cut."); return; }
                var flags=tool==WoodlandTool.March ? IntentFlags(Maneuver.March,FieldGesture.Context) : OrderFlags.None;
                SetWoodlandPlan(new RidgeOrders.WoodlandPlan(group,tool,flags,width));
            }
            bool ready=group.Cutter>0 && RidgeSelection.Find(v,group.Cutter) is { } worker && RidgeFelling.Ready(worker);
            Button(31,342,255,"Plan route",()=>Begin(WoodlandTool.March),total>0,plan?.Tool==WoodlandTool.March);
            Button(294,342,270,ready ? $"Cut lane   ·   #{group.Cutter}" : "Cut lane",()=>Begin(WoodlandTool.Lane),
                ready,plan?.Tool==WoodlandTool.Lane);

            if(plan==null)
            {
                Row(388,"Plan a route to compare speed, cover and scout options.",White,true);
                Row(419,ready ? "Mark both ends to check group clearance and turns." :
                    "Select an empty worker with the group to cut a lane.",Quiet);
                Row(450,"Right-click a visible woodlot to review clearing it all.",Quiet);
                Row(484,"Marking ground alone never sends an order.",Mint);
                Row(534,$"{Shortcut(RidgeKey.Browse)}   Browse actions      {Shortcut(RidgeKey.Cancel)}   Back",Quiet);
                return;
            }
            var p=plan;
            bool march=p.Tool==WoodlandTool.March, lane=p.Tool==WoodlandTool.Lane;
            bool split=march && p.Route==RouteChoice.ScoutsAhead;
            string submit=split ? "Send scouts only" : march ? "Confirm move" :
                !lane ? "Clear whole woodlot" : p.CrewOnly ? "Confirm worker-only cut" : "Confirm cut";
            if(march)
            {
                void Route(RouteChoice choice) { p.Route=choice; p.Invalidate(); painted=Sheet.None; }
                Button(31,381,152,"Fastest",()=>Route(RouteChoice.Fastest),true,p.Route==RouteChoice.Fastest);
                Button(190,381,156,"Covered",()=>Route(RouteChoice.Covered),true,p.Route==RouteChoice.Covered);
                Button(353,381,211,"Preview scouts",()=>Route(RouteChoice.ScoutsAhead),
                    p.Marked && p.March.CanScout,split);
            }
            if(lane)
            {
                int fit=p.FitWidth(v,selected);
                void Resize(int mm)
                {
                    p.Resize(mm);
                    painted=Sheet.None;
                }
                const int metre=1000;
                int maximum=v.Layout.Scale.MaximumLaneWidth;
                bool valid=fit>=RidgeFelling.MinWidth && fit<=maximum;
                string label=!valid ? "Needed" : p.Marked ? "Fit group" : "Auto fit ~";
                Button(31,381,251,$"{label} {fit*.001f:0.###} m",()=>Resize(0),valid,p.AutoFit && !p.CrewOnly && valid);
                int smaller=Math.Max(RidgeFelling.MinWidth,p.Width-metre);
                int larger=Math.Min(maximum,p.Width+metre);
                Button(289,381,133,smaller==p.Width-metre ? "−1 m" : "Minimum",()=>Resize(smaller),smaller<p.Width);
                Button(429,381,135,larger==p.Width+metre ? "+1 m" : "Maximum",()=>Resize(larger),larger>p.Width);
                Row(416,LaneScope(v,p),p.Marked && (!p.Allowed || p.CrewOnly) ? Amber : White);
            }
            if(!p.Marked)
            {
                Row(443,WoodlandInstruction(),White,true);
                Row(471,$"Click the field or use {Shortcut(RidgeKey.Aim)} then {Shortcut(RidgeKey.Confirm)}.",Quiet);
            }
            else
            {
                if(!lane) Row(418,march ? $"{p.March.Moving} would move   ·   {selected.Count-p.March.Moving} unchanged" :
                    "Remove the entire visible woodlot. Rock stays in place.",White);
                if(!p.Allowed) Row(445,p.Reason,Amber,true);
                else if(lane)
                {
                    var offer=p.Lane;
                    Row(443,$"{offer.Length*.001f:0.#} m   ·   Travel ~{JobTime(offer.TravelTicks)}   ·   Cut {JobTime(offer.Ticks)}",White,true);
                    Row(471,offer.Exposed ? "Exposed cut. Noise may give away your bearing." :
                        "No known open crossing. Cutting can still be heard.",offer.Exposed ? Amber : Mint);
                }
                else
                {
                    Row(445,p.Reason,march && p.March.Exposed ? Amber : Mint,true);
                    Row(471,split ? "Only scouts receive orders. Selection stays intact." :
                        march ? "Amber marks uncovered sections of the known route." :
                        "Cutting can give away the worker’s bearing.",Quiet);
                }
            }
            if(lane && p.Marked && (p.CrewOnly || p.Lane.BlockedCount>0))
            {
                bool crew=p.CrewOnly;
                Button(31,495,210,crew ? "Check group" : "Preview worker only",()=>
                {
                    p.CrewOnly=!crew;
                    p.Invalidate();
                    painted=Sheet.None;
                });
                ui.Fit(new Rect(251,499,313,24),planning ? "Orders checked on resume." :
                    crew ? "No group movement ordered." : "Resize or redraw for the group.",16,Quiet);
            }
            else Row(497,!p.Marked ? "Nothing is sent until you confirm." :
                planning ? "Orders will be checked on resume." :
                lane && p.Allowed ? $"Worker #{p.Worker} cuts from the white mark. No group move." :
                WoodlandInstruction(),Quiet);
            Button(31,533,174,"Cancel",()=>SetWoodlandPlan(null));
            Button(214,533,350,submit,()=>
            {
                var now=view!;
                p.Quote(now,selected);
                if(!p.Allowed || revision!=p.Revision)
                { Notice("Conditions changed. Review the new estimate."); return; }
                if(lane)
                {
                    if(!Send(p.Lane.Order)) return;
                    Acknowledge((planning ? "Lane planned" : "Lane requested")+$"   ·   Worker #{p.Worker}   ·   {p.Width*.001f:0.###} m");
                }
                else if(!SubmitRidge(now,p.Request,p.Route)) return;
                SetWoodlandPlan(null);
            },p.Marked && p.Allowed);
        }

        private void ToggleTactics()
        {
            if(!CanCommand) return;
            campusOpen=false;tacticsOpen=!tacticsOpen;
            ClearWoodland();
            woodlandPage=tacticsOpen && selected.Count>1;
            woodWorker=0;
            crossingsOpen=ordersOpen=utilitiesOpen=rosterOpen=clean=dragging=false;
            painted=Sheet.None;
        }

        private static bool CanEquip(DuelView v,Contact w,Contact? c)
        {
            if(w.Kind!=Hull.Worker || w.Cargo!=0 || c==null || c.Seat!=v.Seat ||
               c.BuildTicks!=0 || c.Health<=0 || c.Id==w.ResupplyId) return false;
            if(RidgeStanding.Producer(c.Kind))
                return w.AmmoPack>0 && c.AmmoPack<RidgeConfig.MagazineLimit && c.GridHeld==0;
            return c.Kind==Hull.Heavy && c.Rounds<v.Config.Magazine && c.State!=Work.Move &&
                !v.Units.Exists(q=>q.Seat==v.Seat && q.ResupplyId==c.Id) &&
                (w.AmmoPack>0 || v.Stock>=v.Config.PackCost ||
                    v.Units.Exists(q=>q.Seat==v.Seat && RidgeStanding.Producer(q.Kind) && q.AmmoPack>0));
        }
        private static bool CanClear(DuelView v,Contact u,int id)
        {
            if((uint)id>=v.Features.Length || !v.Features[id].Seen || v.Features[id].Health==0 ||
                !RidgeStats.Mobile(u.Kind) || u.State!=Work.Idle || u.Damage<=0 ||
                u.Kind==Hull.Heavy && u.Rounds==0 || RidgeFeature.Relay(id) && !v.Features[id].HostileRelay) return false;
            var p=RidgeFeature.Point(v.Layout,id,u.X,u.Y);
            return RidgeTargeting.Within(v,u,p.X,p.Y);
        }
        private static bool TacticalValid(DuelView v,Contact u,Directive d)
        {
            if(u.Seat!=v.Seat || u.Id!=d.Unit || u.Health<=0 || u.BuildTicks>0) return false;
            if(d.Action==Maneuver.ClearSite && (d.Flags&OrderFlags.Exact)!=0)
                return RidgeFelling.LaneFrame(d) &&
                    RidgeFelling.PreviewLane(v,u.Id,d.X,d.Y,d.X2,d.Y2,RidgeFelling.Width(d)).Allowed;
            if(!RidgeStanding.Valid(d.Action,u.Id,d.X,d.Y)) return false;
            return d.Action switch
            {
                Maneuver.Face=>u.Kind==Hull.Heavy && u.State==Work.Idle &&
                    RidgeTactics.CanFace(v.Layout,u.X,u.Y,d.X,d.Y),
                Maneuver.Signal=>u.Kind==Hull.Scout && u.State==Work.Idle && u.Jamming!=(d.X!=0),
                Maneuver.Resupply=>CanEquip(v,u,RidgeSelection.Find(v,d.X)),
                Maneuver.ClearSite=>u.Kind==Hull.Worker ?
                    RidgeFelling.Preview(v,u.Id,d.X).Allowed : CanClear(v,u,d.X),
                _=>false
            };
        }
        private void FieldCommand(Directive d)
        {
            if(!CanCommand || !tacticsOpen || view==null || !selected.Contains(d.Unit)) return;
            var actor=RidgeSelection.Find(view,d.Unit);
            if(actor==null || !TacticalValid(view,actor,d)) { Acknowledge("Order unavailable. Check position and supplies.");return; }
            if(SendField(d)) Acknowledge(d.Action==Maneuver.ClearSite && actor.Kind==Hull.Worker ?
                $"Clearing requested   ·   Worker #{d.Unit}   ·   Woodlot #{d.X+1}" :
                planning?"Tactical order added.":"Order sent. Check the crew response.");
        }

        private Contact? TacticalActor(DuelView v)
        {
            Contact? actor=null;
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && c.Health>0 && selected.Contains(c.Id) && RidgeStats.Mobile(c.Kind))
                {
                    if(actor!=null) return null;
                    actor=c;
                }
            return actor;
        }

        // The panel and the ground outline consume one current, seat-filtered
        // quote. Only the selected woodlot needs a route and a work face.
        private void DrawFellingPreview(DuelView v)
        {
            woodlots.Clear();
            if(!tacticsOpen) { if(woodlandPage) ClearWoodland(); return; }
            if(!CanCommand) return;
            if(WoodlandOpen) { DrawWoodlandPreview(v); return; }
            var u=TacticalActor(v);
            if(u==null || u.Kind!=Hull.Worker) { woodWorker=0; return; }
            int job=u.State==Work.Fell ? u.AimSite : -1;
            if(woodWorker!=u.Id || job!=woodJob) woodChoice=job;
            woodWorker=u.Id;
            woodJob=job;
            if(u.State==Work.Fell && (job<0 || !RidgeFelling.Visible(v,job))) return;
            for(int id=RidgeFeature.Fixed;id<RidgeFeature.WoodLimit && id<v.Features.Length;id++)
                if(RidgeFelling.Visible(v,id))
                    woodlots.Add((RidgeOrders.GroveDistance2(v,u,id),id));
            if(woodlots.Count==0) { woodChoice=-1; return; }
            woodlots.Sort();
            woodIndex=Math.Max(0,woodlots.FindIndex(t=>t.Id==woodChoice));
            woodChoice=woodlots[woodIndex].Id;
            woodOffer=RidgeFelling.Preview(v,u.Id,woodChoice);
            var scene=ridge;
            if(scene==null) return;
            DrawWoodlot(scene,v.Layout,woodChoice,woodOffer.Allowed ? Mint : Amber);
            if(!woodOffer.Allowed ||
                !ui.Project(scene.Lens,scene.Ground(woodOffer.X,woodOffer.Y),out var point) ||
                !ridgePins.OnField(Center(point,10))) return;
            ui.Fill(Center(point,10),Ink);
            ui.Fill(Center(point,6),Mint);
            RidgeTag(null,0,point,10,$"Cut #{woodChoice+1}",76,Mint,true);
        }

        // The public work faces already omit seams inside the stand. Use
        // exactly those edges for the single selectable woodlot outline.
        private void DrawWoodlot(RidgeField scene,RidgeMap map,int id,Color tint)
        {
            var lens=scene.Lens;
            Vector3 Pixel(int x,int y)=>lens.WorldToScreenPoint(scene.Ground(x,y));
            foreach(var face in map.GroveLips(id))
                DrawSiteStroke(Pixel(face.L,face.T),Pixel(face.R,face.B),lens.nearClipPlane,tint);
        }

        private void FellingControls(DuelView v,Contact u)
        {
            void Row(int y,string line,Color color,bool bold=false) =>
                ui.Fit(new Rect(31,y,534,25),line,16,color,bold);
            bool SameCrew() => tacticsOpen && CanCommand && view!=null && view.Seat==v.Seat &&
                view.ConfigRevision==v.ConfigRevision && view.Layout.Fingerprint==v.Layout.Fingerprint &&
                TacticalActor(view)?.Id==u.Id;
            void StopCut()
            {
                if(!SameCrew()) return;
                var now=RidgeSelection.Find(view!,u.Id);
                if(now!=null && now.State==Work.Fell && now.AimSite==u.AimSite &&
                    (u.AimSite>=0 || now.TargetX==u.TargetX && now.TargetY==u.TargetY) && Send(new Directive(Maneuver.Stop,u.Id))) Acknowledge($"Stop requested   ·   Worker #{u.Id}");
            }
            ui.Fill(new Rect(31,414,533,1),Hair);
            if(u.State==Work.Fell && u.AimSite<0)
            {
                Row(424,"Cutting a lane",White,true);
                Row(456,u.WorkTicks>0 ? $"Working   ·   {JobTime(u.WorkTicks)} left" : "Approaching cut.",Mint);
                ui.Button(new Rect(317,481,247,36),"Stop cutting",StopCut,size:15,
                    binding:new HudTarget(u.Id,target:u.TargetX,state:u.TargetY));
            }
            else if(u.State==Work.Fell && !RidgeFelling.Visible(v,u.AimSite))
            {
                Row(424,"Clearing order    ·    Woodlot out of sight",White,true);
                Row(456,"Your worker still has the order. Scout the site to inspect it.",Quiet);
                ui.Button(new Rect(317,481,247,36),"Stop clearing",StopCut,size:15,binding:new HudTarget(u.Id,target:u.AimSite));
            }
            else if(woodlots.Count==0)
            {
                Row(424,"Clear land    ·    No woodlots in sight",White,true);
                Row(456,"Scout a blocking woodlot, then right-click it with an empty worker.",Quiet);
                Row(488,"Trees over rock are cover. The rock stays in place.",Quiet);
            }
            else
            {
                int id=woodChoice;
                int next=woodlots[(woodIndex+1)%woodlots.Count].Id;
                bool active=u.State==Work.Fell && u.AimSite==id;
                double distance=Math.Sqrt(woodlots[woodIndex].Distance)*.001;
                Row(420,$"Woodlot #{id+1}    ·    {distance:0.#} m to edge    ·    {woodIndex+1} of {woodlots.Count} visible",White,true);
                Row(448,active ? u.WorkTicks>0 ? $"Clearing   ·   {JobTime(u.WorkTicks)} left" : "Heading to the edge." :
                    woodOffer.Allowed ? $"{JobTime(woodOffer.Ticks)} on site   ·   No alloy cost or yield." :
                    woodOffer.Reason,active || woodOffer.Allowed ? Mint : Amber);
                bool Current() => SameCrew() && woodChoice==id && RidgeFelling.Visible(view!,id);
                ui.Button(new Rect(31,481,152,36),"Next woodlot",()=>
                {
                    if(Current() && RidgeFelling.Visible(view!,next)) woodChoice=next;
                },enabled:woodlots.Count>1,size:15,binding:new HudTarget(u.Id,id,next));
                ui.Button(new Rect(191,481,118,36),"Locate",()=>
                {
                    if(!Current()) return;
                    var map=view!.Layout;
                    var envelope=RidgeFeature.Woodlot(map,id);
                    var body=RidgeSelection.NearestGroveBody(map,id,envelope.X,envelope.Y);
                    ridge?.CameraPath.SurveyFocus(body.X,body.Y);
                },size:15,binding:new HudTarget(u.Id,target:id));
                ui.Button(new Rect(317,481,247,36),active ? "Stop clearing" : "Review woodlot",()=>
                {
                    if(!Current()) { Notice("Recheck the selected worker and woodlot."); return; }
                    if(active) StopCut();
                    else
                    {
                        var now=view!;
                        var lot=RidgeFeature.Woodlot(now.Layout,id);
                        var body=RidgeSelection.NearestGroveBody(now.Layout,id,lot.X,lot.Y);
                        var order=RidgeOrders.Fell(now,selected,new RidgeSelection.Target(Subject.Grove,id,body.X,body.Y));
                        if(!order.Allowed) { Notice(order.Hint); return; }
                        PreviewWoodlot(now,order.WithIntent(IntentFlags(order.Action,FieldGesture.Context)));
                    }
                },enabled:active || woodOffer.Allowed,active:active,size:15,binding:new HudTarget(u.Id,active ? 1 : 0,id));
                Row(521,"Right-click to review. Use Routes & cover for a lane.",Quiet);
            }
            Row(550,"O    Local resupply         U    Recover a wreck",Quiet);
        }

        private static readonly string[] Compass={"N","NE","E","SE","S","SW","W","NW"};
        private static string ArmourDirection(Contact u)
        {
            int dir=Mathf.RoundToInt(Mathf.Atan2(u.FaceX,-u.FaceY)*4/Mathf.PI);
            return Compass[(dir+8)%8];
        }
        // A prospective angle says nothing about a future interception or
        // a component. A zero multiplier can leave the hull untouched.
        internal static string IncomingEffect(int percent,bool compact)
        {
            if(percent>0) return compact ? $"{percent}%" : $"{percent}% damage";
            int floor=RidgeConfig.PositiveHitFloor();
            if(floor==0) return compact ? "0 damage" : "No hull damage";
            return compact ? $"{floor} per hit" : $"{floor} damage per hit";
        }

        private static string IncomingText(DuelView v,Contact u)
        {
            var hit=RidgeTactics.Incoming(v,u);
            if(hit.Source==0) return "";
            string arc=u.Kind==Hull.Heavy ? hit.Sector>0 ? "front · " : hit.Sector<0 ? "rear · " : "side · " : "";
            string effect=IncomingEffect(hit.Percent,false);
            return $"Aimed at by #{hit.Source}   ·   {arc}{(hit.Covered?"cover":"open angle")}   ·   {effect}";
        }
        private static string HeavyStatus(DuelView v,Contact u)
        {
            string face=ArmourDirection(u);
            if(u.Rounds==0) return $"{face} · Empty · Worker + T to supply";
            string action=u.AimSite>=0 ? "Clearing #"+(u.AimSite+1) :
                u.FiringAt>0 ? "Firing" : u.State==Work.Attack ? "Attacking" :
                u.State==Work.Breach ? "Breaching" : u.State==Work.Move ? "Moving" :
                u.State==Work.Blocked || u.RouteHeld ? "Held" : "Ready";
            var hit=RidgeTactics.Incoming(v,u);
            if(hit.Source>0)
            {
                string side=hit.Sector>0?"Front":hit.Sector<0?"Rear":"Side";
                action=side+(hit.Covered?" + cover ":" ")+IncomingEffect(hit.Percent,true);
            }
            return $"{face} · {u.Rounds}/{v.Config.Magazine} rounds · {action}";
        }
        internal static readonly Rect TacticsCard=new(16,161,566,425);

        private const int ForecastSeconds=15;
        internal static string ForecastSky(int phase)=>RidgeTactics.Sky((phase+1)%RidgeTactics.Phases);
        private static string LightCaption(string sky,int light)=>$"{sky} {light}%";
        private static string ForecastCaption(string next,int seconds)=>$"→{next} {seconds}s";
        private static int TacticsType(FieldHud hud)=>FieldHud.RequestedSize(
            ToolDetailSize,Math.Max(100,hud.TextSize),hud.Display?.ScalePercent??100);

        // The header is stable as the weather or remaining time changes.
        // Reserve the longest required line. Current conditions are optional
        // only during the forecast and may use the remaining room.
        private static readonly System.Collections.ObjectModel.ReadOnlyCollection<string> weatherCaptions=WeatherCaptions();
        private static System.Collections.ObjectModel.ReadOnlyCollection<string> WeatherCaptions()
        {
            var captions=new List<string>();
            for(int phase=0;phase<RidgeTactics.Phases;phase++)
            {
                string sky=RidgeTactics.Sky(phase);
                captions.Add(LightCaption(sky,100));
                for(int seconds=1;seconds<=ForecastSeconds;seconds++)
                    captions.Add(ForecastCaption(sky,seconds));
            }
            return captions.AsReadOnly();
        }

        // Preserve the incoming weather and time. Spend the remaining
        // space on current conditions only when the requested type fits.
        internal static string TacticsStatus(FieldHud hud,string sky,int light,string next,int seconds)
        {
            string current=LightCaption(sky,light);
            if(seconds<=0 || seconds>ForecastSeconds) return current;
            var box=ToolText(CommandTool.Tactics,hud).Detail;
            float width=hud.Actual(box).width;
            int size=TacticsType(hud);
            string forecast=ForecastCaption(next,seconds);
            string full=current+forecast;
            if(hud.LabelPixels(full,size,false)<=width) return full;
            string brief=sky+forecast;
            return hud.LabelPixels(brief,size,false)<=width ? brief : forecast;
        }

        private void TacticalPanel(DuelView v)
        {
            if(!CanCommand) return;
            var cfg=v.Config;
            int stage=RidgeTactics.Phase(cfg,v.Tick),light=RidgeTactics.Light(cfg,v.Tick);
            int remains=cfg.WeatherTicks==0?0:cfg.WeatherTicks-v.Tick%cfg.WeatherTicks;
            string sky=RidgeTactics.Sky(stage);
            string next=ForecastSky(stage);
            int seconds=(remains+Duel.Rate-1)/Duel.Rate;
            string status=TacticsStatus(ui,sky,light,next,seconds);
            CommandTab(CommandTool.Tactics,Shortcut(RidgeKey.Tactics),"Tactics",ToggleTactics,tacticsOpen,status);
            if(!tacticsOpen) return;
            ui.Card(TacticsCard);
            if(woodlandPage) { WoodlandPanel(v); return; }
            var actor=TacticalActor(v);
            void Line(int y,string t,Color col,int size=16,bool strong=false,string compact="")=>
                CommandLine(new Rect(31,y,536,26),t,size,col,strong,compact);
            ui.Fit(new Rect(31,167,351,29),$"{sky} {light}% · downhill +{cfg.HighSight}% · edge −{cfg.CoverGuard}%",16,White,true);
            ui.Button(new Rect(392,166,172,32),"Routes & cover",()=>
            {
                if(!CanCommand || !tacticsOpen) return;
                woodlandPage=true;
                painted=Sheet.None;
            },size:15);
            string incoming=actor==null?"":IncomingText(v,actor);
            if(incoming.Length!=0) ui.Fit(new Rect(31,198,536,26),incoming,16,Amber,true);
            else Line(198, cfg.WeatherTicks==0?"Clear daylight fixed in Admin":
                $"Next  {next}   ·   {seconds}s    ·    weapon range unchanged",Quiet);
            if(actor==null)
            {
                Line(248,"Select one mobile unit to give field orders.",White,18,true);
                Line(295,"Heavy     Face its armour toward an approach.",Quiet);
                Line(330,"Worker   Clear a visible woodlot or move ammunition.",Quiet);
                Line(365,"Scout      Hide in cover, listen or scan and jam.",Quiet);
                Line(400,"Gun         Strip a nearby screen or cut a civil relay.",Quiet);
                Line(460,"Use U at a wreck to strip scrap or rebuild the chassis.",Mint,15);
                return;
            }
            Contact u=actor;
            int actorId=u.Id;
            int elevation=RidgeStats.Marine(u.Kind) ? RidgeCoast.Water : v.Layout.SupportGrade(u.X,u.Y);
            Line(232,$"#{u.Id}    {RidgeTitle(u.Kind,v.Own)}   ·   {elevation/1000f:0.0} m elevation   ·   {RidgeAdvance.Sight(v,u)/1000f:0.#} m level sight",Mint,17,true);
            if(u.Kind is Hull.Skimmer or Hull.Ferry)
            {
                Line(270,VesselStatus(v,u),White,17,true);
                if(u.Kind==Hull.Ferry)
                {
                    Line(311,"Choose a landing on the command bar. Wait for the ramp.",Quiet);
                    Line(342,"Select ground units and right-click the ferry to board.",Quiet);
                    Line(373,$"Heavy units take {RidgeFleet.Weight(Hull.Heavy)} spaces. Leave a clear beach to unload.",Quiet);
                }
                else
                {
                    Line(311,"Right-click a visible shoal to collect alloy.",Quiet);
                    Line(342,"Stop keeps the load. Use Return load to resume delivery.",Quiet);
                    Line(373,"Your stock increases when the skimmer reaches a dock.",Quiet);
                }
                Line(426,"To repair, right-click your dock with this vessel selected.",White);
                Line(457,"Once berthed, select a worker and right-click the vessel.",Quiet);
                return;
            }
            if(u.Kind==Hull.Heavy)
            {
                Line(265,$"Facing {ArmourDirection(u)}    ·   {u.Rounds}/{cfg.Magazine} rounds    ·    front −{cfg.FrontalGuard}%    rear +{cfg.FlankExposure}%",White);
                for(int i=0;i<8;i++)
                {
                    float angle=i*Mathf.PI/4;
                    var dir=new Directive(Maneuver.Face,u.Id,u.X+Mathf.RoundToInt(1200*Mathf.Sin(angle)),u.Y-Mathf.RoundToInt(1200*Mathf.Cos(angle)));
                    ui.Button(new Rect(31+i*67,302,62,38),Compass[i],()=>FieldCommand(dir),enabled:TacticalValid(v,u,dir),
                        active:ArmourDirection(u)==Compass[i],size:15,binding:new HudTarget(u.Id,i,dir.X,dir.Y));
                }
                Line(355,u.Rounds==0?"Empty. Stop here, then select a worker and open T.":
                    "Stop to face. Travel turns the hull. Firing leaves it fixed.",u.Rounds==0?Amber:Quiet);
                Line(383,"Compass uses map north. Each protected arc spans 90°.",Quiet,15);
            }
            else if(u.Kind==Hull.Worker)
            {
                var targets=new List<Contact>();
                foreach(var c in v.Units)
                    if(c.Seat==v.Seat && c.BuildTicks==0 &&
                       (c.Kind==Hull.Heavy && c.Rounds<cfg.Magazine || u.AmmoPack>0 && RidgeStanding.Producer(c.Kind))) targets.Add(c);
                Line(264,$"Carrying {u.AmmoPack} rounds   ·   full pack {cfg.PackCost} alloy   ·   stores first",White);
                if(targets.Count>0)
                {
                    int index=Math.Max(0,targets.FindIndex(c=>c.Id==supplyTarget));
                    var recipient=targets[index]; supplyTarget=recipient.Id;
                    int after=targets[(index+1)%targets.Count].Id;
                    bool heavy=recipient.Kind==Hull.Heavy;
                    var order=new Directive(Maneuver.Resupply,u.Id,recipient.Id);
                    Line(297,$"#{recipient.Id}   {recipient.Kind}   ·   "+(heavy?$"{recipient.Rounds}/{cfg.Magazine} rounds":$"{recipient.AmmoPack} stored"),Mint);
                    ui.Button(new Rect(31,332,175,37),"Next receiver",()=>supplyTarget=after,enabled:targets.Count>1,size:15,
                        binding:new HudTarget(u.Id,target:after));
                    ui.Button(new Rect(214,332,350,37),heavy?"Deliver ammunition":"Return pack to stores",()=>FieldCommand(order),
                        enabled:TacticalValid(v,u,order),size:15,binding:new HudTarget(u.Id,target:recipient.Id));
                }
                else Line(305,"No Heavy needs ammunition.",Quiet);
                Line(384,u.ResupplyId>0?$"Serving #{u.ResupplyId}. Stop keeps collected rounds.":"Unload ore first. The receiving Heavy must stop.",Quiet,15);
                FellingControls(v,u);
                return;
            }
            else if(u.Kind==Hull.Scout)
            {
                var d=new Directive(Maneuver.Signal,u.Id,u.Jamming?0:1);
                Line(267,u.Jamming?"Active scan + jam   ·   passive scan off":u.Concealed?"Concealed unless detected":"Stop in cover to conceal the scout.",White);
                ui.Button(new Rect(31,301,298,39),u.Jamming?"Return to listening":"Active scan + jam",()=>FieldCommand(d),
                    active:u.Jamming,enabled:TacticalValid(v,u,d),binding:new HudTarget(u.Id,d.X));
                Line(354,$"Close {cfg.CloseDetect/1000f:0.#} m   ·   scan {cfg.ScanRadius/1000f:0.#} m   ·   jam {cfg.JamRadius/1000f:0.#} m",Mint);
                if(u.Jamming)
                {
                    Line(391,"Active returns give bearings, never a target lock.",White);
                    Line(422,"Movement ends the broadcast.",Quiet);
                }
                else if(u.JammerId>0)
                {
                    Line(391,$"Scan jammed by scout #{u.JammerId}   ·   close detection works",Amber,16,true);
                    Line(422,"Approach the target or send a guard after the jammer.",White);
                }
                else
                {
                    Line(391,u.Detail.Deployed ? $"Reporting   ·   +{cfg.OpticsPercent}% base sight while stationed" :
                        "Stop to scan for concealed scouts within sight.",White);
                    Line(422,"Opposing signals suppress long scans.",Quiet);
                }
                Line(451,"Active scanning reveals your bearing and ends concealment.",Amber,15,true);
                BearingRow(v,484,u.Id);
                Line(518,$"Overhead   ·   {v.Layout.Overhead(u.X,u.Y)}   ·   Cover cannot guarantee secrecy.",Quiet);
                return;
            }
            else
            {
                Line(270,$"Shot {u.Damage}    ·    reach {u.Reach/1000f:0.#} m    ·    {u.Fire}",White);
                Line(309,"The near wooded edge protects against fire from its side.",Quiet);
                Line(344,"Flank the screen or approach with a gun and clear it.",Quiet);
            }
            var options=new List<int>();
            for(int id=0;id<v.Features.Length;id++)
                if(CanClear(v,u,id)) options.Add(id);
            int total=options.Count;
            int at=Math.Max(0,options.IndexOf(terrainTarget));
            int choice=total==0?-1:options[at], following=total==0?-1:options[(at+1)%total];
            if(choice<0)
            {
                Line(443,"No hostile relay or wooded edge in range.",Quiet);
                Line(479,"Stop an armed unit close to the outside of the rock.",Quiet);
            }
            else
            {
                terrainTarget=choice;
                var p=RidgeFeature.Point(v.Layout,choice,u.X,u.Y);
                float dist=Vector2.Distance(new Vector2(p.X,p.Y),new Vector2(u.X,u.Y))*.001f;
                string item=RidgeFeature.Relay(choice)?"Civil relay":RidgeFeature.IsGrove(choice)?"Blocking grove":"Tree screen";
                Line(438,$"{item} #{choice+1}   ·   {dist:0.0} m   ·   {v.Features[choice].Health} HP",White,17,true);
                ui.Button(new Rect(31,474,168,37),"Next site",()=>terrainTarget=following,enabled:total>1,size:15,
                    binding:new HudTarget(actorId,target:following));
                var d=new Directive(Maneuver.ClearSite,actorId,choice);
                ui.Button(new Rect(208,474,352,37),u.AimSite==choice?"Firing   ·   Stop to cancel":"Attack "+item.ToLowerInvariant(),()=>FieldCommand(d),
                    active:u.AimSite==choice,enabled:u.AimSite!=choice,size:15,binding:new HudTarget(actorId,target:choice));
            }
            Line(533,"Clear a blocking grove to pass. Rock under tree screens stays solid.",Quiet,15,
                compact:"Clear groves to pass. Rock under tree screens stays solid.");
        }
    }
}
