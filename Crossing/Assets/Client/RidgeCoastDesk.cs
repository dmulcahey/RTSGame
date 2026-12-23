#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private int landingFerry;

        private bool SelectedFerry(DuelView v,int id) =>
            selected.Count==1 && selected.Contains(id) && RidgeSelection.Find(v,id) is Contact u &&
            u.Seat==v.Seat && u.Kind==Hull.Ferry;

        private void ChooseLanding(int id,int revision)
        {
            var v=view;
            if (!CanCommand || v==null || !SelectedFerry(v,id) || v.ConfigRevision!=revision) return;
            ClearBridgeSite();
            ClearCampusSite();
            BeginFreePreview(Hull.Ferry,revision);
            landingFerry=id;
        }

        private void RetryLanding(int id)
        {
            var v=view;
            if (!CanCommand || v==null || !SelectedFerry(v,id)) return;
            var u=RidgeSelection.Find(v,id);
            if (u==null || !RidgeOrders.AtRamp(v,u)) return;
            RidgeOrders.FerryLoad(v,id,out int aboard,out _);
            if (aboard>0 && Send(new Directive(Maneuver.Evacuate,id)))
                Acknowledge($"Ferry #{id}   ·   Exit requested for {aboard} aboard.");
        }

        // Find a public shore near the selected crew, without selecting a
        // build position or asking what the opposing seat has built there.
        private void ViewCoast(Hull mode)
        {
            var v=view;
            var coast=v?.Layout.Coast;
            if (!CanCommand || v==null || placement!=mode || coast==null || ridge==null) return;
            Contact? crew=null;
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && selected.Contains(u.Id) &&
                    (mode==Hull.Dock ? u.Kind==Hull.Worker : u.Id==landingFerry))
                { crew=u; break; }
            if (crew==null) return;
            int half=mode==Hull.Dock ? RidgePier.For(v.Layout.WorldScale,v.Layout.Scale).DockHalf : v.Layout.Marine.LandingHalf;
            long nearest=long.MaxValue;
            ShoreSite focus=default;
            foreach (var edge in coast.Shores)
            {
                if (edge.Length<2*half) continue;
                int along=(crew.Y-edge.Y)*edge.DX-(crew.X-edge.X)*edge.DY;
                var p=edge.At(System.Math.Clamp(along,half,edge.Length-half));
                long dx=p.X-crew.X,dy=p.Y-crew.Y,d=dx*dx+dy*dy;
                if (d>=nearest) continue;
                nearest=d;
                focus=p;
            }
            if (nearest!=long.MaxValue) ridge.CameraPath.SurveyFocus(focus.X,focus.Y,works:true);
        }

        private static string VesselName(Side side,Hull kind) => kind switch
        {
            Hull.Skimmer=>side==Side.FarShore ? "Beachcomb" : "Rill",
            Hull.Cutter=>side==Side.FarShore ? "Sundog" : "Cutwater",
            Hull.Ferry=>side==Side.FarShore ? "Pilgrim" : "Blueway",
            _=>kind.ToString()
        };

        private static string VesselPurpose(DuelView v,Hull kind) => kind switch
        {
            Hull.Skimmer=>$"{VesselName(v.Own,kind)}   ·   Right-click a visible shoal. Returns up to {v.Config.SkimmerLoad} raw alloy.",
            Hull.Cutter=>$"{VesselName(v.Own,kind)}   ·   Right-click a visible enemy to attack or open water to sail.",
            _=>$"{VesselName(v.Own,kind)}   ·   {v.Config.FerryCapacity} spaces. Land at a clear shore to board or unload."
        };

        private static string VesselStatus(DuelView v,Contact u)
        {
            if (u.Kind==Hull.Ferry)
            {
                int load=RidgeOrders.FerryLoad(v,u.Id,out int aboard,out int inbound);
                string task=u.BlockedExit ? "Exit blocked" : u.Evacuating ? "Unloading" :
                    inbound>0 ? $"{inbound} boarding" : u.State==Work.Land ? "Landing" :
                    RidgeOrders.AtRamp(v,u) ? "At shore" : u.State==Work.Move ? "Sailing" : "At sea";
                return $"{task}   ·   {aboard} aboard   ·   {load}/{v.Config.FerryCapacity} spaces";
            }
            string job=u.Standby==Standby.NoReceiver ? "Needs dock" :
                u.Standby==Standby.Stalled || u.State==Work.Blocked ? "Blocked" :
                u.State==Work.Return ? "Returning" :
                u.State==Work.Gather ? u.WorkTicks>0 ? "Loading" : "To shoal" :
                u.FiringAt>0 ? "Firing" : u.State==Work.Attack ? "Attacking" :
                u.State==Work.Move ? "Sailing" : "Idle";
            return u.Kind==Hull.Skimmer ? $"{job}   ·   {u.Cargo} alloy aboard" : job;
        }

        private void ReturnSkimmer(int id,int site)
        {
            var v=view;
            if (!CanCommand || v==null || selected.Count!=1 || !selected.Contains(id)) return;
            var u=RidgeSelection.Find(v,id);
            if (u==null || !RidgeOrders.HasLastLoad(v,u,site)) return;
            var target=new RidgeSelection.Target(RidgeSelection.Subject.Node,site);
            var order=RidgeOrders.Resolve(v,selected,target);
            if (RidgeOrders.Issue(v,selected,order,Send)>0)
                Acknowledge($"Dock return requested for skimmer #{id}.");
        }

        private void FerryActions(DuelView v,Contact ferry,Rect row,out string title)
        {
            int id=ferry.Id;
            RidgeOrders.FerryLoad(v,id,out int aboard,out int inbound);
            bool parked=RidgeOrders.AtRamp(v,ferry);
            Resident crossing=default;
            if(v.Layout.WorldScale)
                foreach(var r in v.Residents)
                    if(r.Host==id && r.Ramp>0) { crossing=r; break; }
            title=ferry.BlockedExit ? "Exit blocked. Clear the beach or choose another landing." :
                crossing.Id>0 && !parked ? "Sailing when the ramp is clear." :
                crossing.Id>0 ? $"#{crossing.Id} is {(crossing.Leaving ? "walking ashore" : "backing aboard")}." :
                inbound>0 ? "Hold position until all inbound passengers board." :
                aboard>0 ? "Choose a landing to unload. Passengers stay aboard until they can exit." :
                parked ? "Select land units and right-click this ferry to board." :
                "Choose a landing to board passengers. Right-click open water to sail.";
            var land=new Rect(row.x,row.y,188,row.height);
            CommandKey(land,"Choose landing","",()=>ChooseLanding(id,v.ConfigRevision),
                binding:new HudTarget(id,revision:v.ConfigRevision));
            var unload=new Rect(land.xMax,row.y,146,row.height);
            Divider(unload);
            if(crossing.Id>0 && parked)
            {
                int rider=crossing.Id;
                CommandKey(unload,$"Reverse #{rider}","",()=>Send(new Directive(Maneuver.Stop,rider)),enabled:CanCommand,
                    binding:new HudTarget(id,target:rider));
            }
            else CommandKey(unload,"Unload here","",()=>RetryLanding(id),enabled:parked && aboard>0,
                binding:new HudTarget(id));
            var cabin=new Rect(unload.xMax,row.y,row.xMax-unload.xMax,row.height);
            Divider(cabin);
            string manifest="";
            foreach (var r in v.Residents)
                if (r.Host==id) manifest+=(manifest.Length>0 ? "   " : "")+"#"+r.Id;
            ui.Fit(new Rect(cabin.x+10,row.y+3,cabin.width-20,24),aboard==0 ?
                $"Heavy units use {RidgeFleet.Weight(Hull.Heavy)} spaces" : "Aboard   "+manifest,15,White,true);
            ui.Fit(new Rect(cabin.x+10,row.y+26,cabin.width-20,22),
                inbound>0 ? $"{inbound} on the way" : "Passengers are lost if the ferry sinks.",14,Quiet);
        }

        // The same shore anchor drives the preview, plan and paid worker.
        // Keep dry access, the working berth and the exit separate on screen.
        private bool DrawShorePlan(DuelView v,bool landing,int x,int y,Color? preview=null,int heading=0)
        {
            var coast=v.Layout.Coast;
            var scene=ridge;
            if (coast==null || scene==null) return false;
            ShoreSite s;
            bool fit=landing ? coast.TryLanding(x,y,out s) : coast.TryDock(x,y,out s,heading:heading);
            if (!fit) return false;
            Color ink=preview??Amber;
            var lens=scene.Lens;
            Vector3 Face((int X,int Y) at,bool afloat=false)
            {
                var pos=RidgeField.World(at.X,at.Y,v.Layout.Station);
                pos.y=.001f*(afloat ? RidgeCoast.Water : RidgeCoast.BankHeight);
                return pos;
            }
            void Stroke(Vector3 a,Vector3 b)
            {
                var p=lens.WorldToScreenPoint(a);
                var q=lens.WorldToScreenPoint(b);
                if (p.z<=lens.nearClipPlane || q.z<=lens.nearClipPlane) return;
                var from=new Vector2(p.x,Screen.height-p.y)/Scale;
                var to=new Vector2(q.x,Screen.height-q.y)/Scale;
                Line(from,to,Ink,4);
                Line(from,to,ink,2);
            }
            var pier=s.Pier;
            int dry=landing ? -s.Step : -pier.DryLength;
            int half=landing ? s.Marine.LandingHalf : pier.DockHalf;
            int wet=landing && s.WorldScale ? s.Marine.LandingDepth : pier.WetLength;
            var left=Face(s.At(dry,-half));
            var right=Face(s.At(dry,half));
            var port=Face(s.At(wet,-half));
            var starboard=Face(s.At(wet,half));
            Stroke(left,right);
            Stroke(right,starboard);
            Stroke(starboard,port);
            Stroke(port,left);
            if (ink==Coral) { Stroke(left,starboard); Stroke(right,port); }
            bool closed=false;
            if(v.Layout.WorldScale && !landing)
            {
                // The apron can be sound even if the approach is unusable.
                // Draw the slip and turning room using only known contacts.
                for(int sign=-1;sign<=1;sign+=2)
                    Stroke(Face(s.At(0,sign*pier.SlipHalf)),Face(s.At(wet,sign*pier.SlipHalf),true));
                closed=!RidgeFleet.CanLaunch(v.Layout,s,v.Seat);
                foreach(var c in v.Units)
                    if(RidgeStats.Marine(c.Kind) && c.Health>0 && RidgeFleet.InApproach(s,c.X,c.Y))
                        { closed=true;break; }
                if(closed && ink!=Coral) ink=Amber;
                var start=Face(s.At(pier.ExitDistance+s.Marine.HullRadius),true);
                const int segments=24;
                for(int j=1;j<=segments;j++)
                {
                    float angle=2*Mathf.PI*j/segments;
                    var next=Face(s.At(pier.ExitDistance+Mathf.RoundToInt(s.Marine.HullRadius*Mathf.Cos(angle)),
                        Mathf.RoundToInt(s.Marine.HullRadius*Mathf.Sin(angle))),true);
                    Stroke(start,next);
                    start=next;
                }
            }
            var door=Face(landing ? s.Landing : s.Service);
            var berth=Face(landing ? s.LandingBerth : s.Berth,true);
            var exit=Face(s.Exit,true);
            Stroke(door,berth);
            if(!landing || !v.Layout.WorldScale) Stroke(berth,exit);
            if (ui.Project(lens,door,out var p)) ui.Edge(Center(p,11),ink,2);
            if ((!landing || !v.Layout.WorldScale) && ui.Project(lens,exit,out var q)) ui.Edge(Center(q,11),ink,2);
            if (preview.HasValue && ui.Project(lens,berth,out var pin))
            {
                string caption=ink==Coral ? "Blocked" : closed ? "Launch blocked" : ink==Amber ? "Clear site" : landing ? "Ramp" : "Berth";
                RidgeTag(null,0,pin,12,caption,Mathf.Max(84,22+caption.Length*8),ink,true,true);
            }
            return true;
        }
    }
}
