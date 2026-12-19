#nullable enable
using UnityEngine;
using UnityEngine.UI;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // This optional second presentation consumes the very same seat view
        // as F2. No second camera, connection, command surface or disk state.
        private bool confirmDisplay;
        private Canvas? monitor;
        private Text? monitorHeader, monitorBody;
        private DuelView? monitorLast;
        private int monitorActor;

        private void DisplayChoice(DuelView v,float y)
        {
            if(monitor != null)
            {
                ui.Label(43,y+9,"INSPECTING ON DISPLAY 2    /    READ ONLY",Mint,485);
                return;
            }
            if(Application.isBatchMode || UnityEngine.Display.displays.Length<2) return;
            if(!confirmDisplay)
            {
                AdminButton(new Rect(24,y,283,39),"Use display 2 until quit",()=>confirmDisplay=true);
                return;
            }
            AdminButton(new Rect(24,y,355,39),"Confirm use of display 2 until quit",()=>
            {
                confirmDisplay=false;
                if(!SoloAdmin(view) || !adminOpen || Application.isBatchMode ||
                    UnityEngine.Display.displays.Length<2 || monitor!=null) return;
                var output=UnityEngine.Display.displays[1];
                if(!output.active) output.Activate();
                if(!output.active) { adminNote="Display 2 is unavailable."; return; }
                BuildMonitor(1);
                RefreshMonitor();
            },true);
            AdminButton(new Rect(390,y,151,39),"Cancel",()=>confirmDisplay=false);
        }

        private void BuildMonitor(int target)
        {
            var root=new GameObject("Ridge inspector",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler));
            root.SetActive(false);
            monitor=root.GetComponent<Canvas>();
            monitor.targetDisplay=target;
            monitor.renderMode=RenderMode.ScreenSpaceOverlay;
            var scaler=root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1440,900);
            scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            RectTransform Band(string label,float top,float bottom)
            {
                var band=new GameObject(label,typeof(RectTransform)).GetComponent<RectTransform>();
                band.SetParent(root.transform,false);
                band.anchorMin=new Vector2(0,0);band.anchorMax=new Vector2(1,1);
                band.offsetMin=new Vector2(0,bottom);band.offsetMax=new Vector2(0,-top);
                return band;
            }
            Text Readout(string label,int size,float top,float bottom,Color color)
            {
                var band=Band(label,top,bottom);
                band.offsetMin+=Vector2.right*72;band.offsetMax-=Vector2.right*72;
                var text=band.gameObject.AddComponent<Text>();
                text.raycastTarget=false;text.supportRichText=false;
                text.font=ui.InspectorFont;text.fontSize=size;text.color=color;
                text.lineSpacing=1.12f;text.alignment=TextAnchor.UpperLeft;
                return text;
            }
            var bg=Band("Backdrop",0,0).gameObject.AddComponent<Image>();
            bg.color=Ink;bg.raycastTarget=false;
            monitorHeader=Readout("Rules",32,56,0,Mint);
            monitorBody=Readout("Selection",29,167,38,White);
            ClearMonitor();
            root.SetActive(true);
        }

        private void ClearMonitor()
        {
            confirmDisplay=false;
            monitorLast=null;
            monitorActor=-1;
            if(monitorBody!=null) monitorBody.text="";
            if(monitorHeader!=null) monitorHeader.text="RIDGE    /    No active solo inspection";
        }

        private void RefreshMonitor()
        {
            if(!adminOpen || !SoloAdmin(view)) confirmDisplay=false;
            if(monitor==null) return;
            var v=view;
            if(!SoloAdmin(v) || v==null)
            {
                if(monitorLast!=null) ClearMonitor();
                return;
            }
            if(v==monitorLast && monitorActor==adminId) return;
            monitorLast=v;monitorActor=adminId;
            monitorHeader!.text=$"RIDGE    /    SOLO    /    {(v.Paused?"PAUSED":"RUNNING")}    /    TICK {v.Tick:N0}\n"+
                $"Rules {v.Config.Digest}     Revision {v.ConfigRevision}     Future orders {v.FutureStats.Digest}";
            var c=RidgeSelection.Find(v,adminId);
            if(c==null)
            {
                monitorBody!.text="Use F2 on the main display to inspect a visible unit or structure.";
                return;
            }
            bool mine=c.Seat==v.Seat;
            string title=$"{(mine?"Own":"Rival")} {RidgeTitle(c.Kind,mine?v.Own:v.Rival)}   #{c.Id}      {c.Health} / {c.Maximum} HP";
            if(!mine) { monitorBody!.text=title+"\n\nRival orders, crew, cargo and settings are private.";return; }
            var details=$"{title}      {100f*c.Health/c.Maximum:0.#}%\n\n{InspectedTask(v,c)}\n"+
                $"Movement  {c.Speed*.001f:0.###} m/s      Shot  {c.Damage}      Reach  {c.Reach*.001f:0.##} m      Cycle  {c.Period} ticks\n"+
                $"Stats  {(c.ActorStats??v.Config).Digest}      Fire  {c.Fire}      Assignment  {c.Duty}      Cargo  {c.Cargo}\n";
            string power=InspectorPower(c);
            string state=power.Length!=0 ? power : c.RouteHeld ? "Route blocked" :
                c.BlockedExit ? "Exit blocked" : c.Evacuating ? "Evacuating" : RidgeStanding.Reason(c.Standby);
            details+="\n"+state+"\n";
            if(c.EscortId>0) details+=$"Escorting #{c.EscortId}\n";
            if(c.Queued>0) details+=$"Paid jobs  {c.Queued}     First quote  {c.PaidAlloy} alloy / {c.PaidRare} rare\n";
            var study=RidgeAdvance.StudyAt(v,c);
            if(study.Id!=0) details+=$"Research paid  {study.Paid} alloy / {study.PaidRare} rare\n";
            foreach(var resident in v.Residents)
                if(resident.Host==c.Id) details+=$"#{resident.Id}   {resident.Kind}   {resident.Health} / {resident.Maximum} HP    {(resident.Leaving?"leaving":"sheltered")}\n";
            monitorBody!.text=details+$"\nPower  {v.PowerUsed}/{v.PowerSupply}      Compute  {v.ComputeUsed}/{v.ComputeSupply}      Alloy  {v.Stock}      Rare  {v.Rare}";
        }
    }
}
