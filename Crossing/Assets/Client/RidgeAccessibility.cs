#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private readonly RidgeBindings keys=new RidgeBindings();
        private bool controlsOpen,keyboardAim,stickyQueue;
        private int keyPage,nextContact;
        private Vector2 aimPixel;
        private RidgeKey? captureKey;
        private Vector2 FieldPixel=>dispatchEdge?.Pixel ?? (keyboardAim ? aimPixel : (Vector2)Input.mousePosition);
        private string Shortcut(RidgeKey id)=>keys.Name(id);
        private string PanKeys=>Shortcut(RidgeKey.North)+Shortcut(RidgeKey.West)+Shortcut(RidgeKey.South)+Shortcut(RidgeKey.East);
        private string OrbitKeys=>Shortcut(RidgeKey.Left)+"/"+Shortcut(RidgeKey.Right);
        private bool TextEntry=>coordinateText!=null || matchNaming || adminOpen && adminNaming ||
            boardOpen && boardNaming && session==null && !adminOpen && watch==null;

        private RidgeFocus KeyContext()=>controlsOpen ? RidgeFocus.Controls : TextEntry ? RidgeFocus.Text :
            libraryOpen ? RidgeFocus.Library : watch!=null ? RidgeFocus.Watch : adminOpen ? RidgeFocus.Admin :
            choosingHome ? RidgeFocus.Placement : view==null || view.Tick<=0 || view.Winner>=0 || confirming ?
            RidgeFocus.Menu : SiteAiming || PlacingBridge ? RidgeFocus.Placement :
            planning ? RidgeFocus.Plan : RidgeFocus.Game;

        private void ResetControls()
        {
            ForgetIssue();
            if (controlsOpen && localPanel) SetLocalPanel(false);
            controlsOpen=keyboardAim=stickyQueue=false;
            nextContact=0;
            captureKey=null;
            ui.Blur();
        }

        private void ShowControls()
        {
            dragging=keyboardAim=sliding=seeking=false;
            if (localPanel) SetLocalPanel(false);
            controlsOpen=!controlsOpen;
            captureKey=null;
            painted=Sheet.None;
            ui.Blur();
        }

        private bool SheetReady => painted==CurrentSheet() && (view==null ||
            paintedRevision==view.ConfigRevision && (painted!=Sheet.Command ||
            paintedProject==view.Research && paintedSite==view.ResearchSite));

        private void ToggleMatchSound() => audioBus.mute = !audioBus.mute;

        // This runs after network polling. Modal input cannot stall replication,
        // submit a draft, change Watch perspective or issue a second action.
        private bool KeyboardInput()
        {
            if (issueDraft != null) { IssueInput(issueDraft); return true; }
            keys.Context=KeyContext();
            if(FieldPointer ? input.Events.Pressed : Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))
            { keyboardAim=false; ui.Blur(); }
            if(keys.Context==RidgeFocus.Text) { ui.Blur(); return false; }
            if(captureKey.HasValue)
            {
                if(keys.Down(RidgeKey.Cancel) || Input.GetMouseButtonDown(1))
                { captureKey=null; keys.Status="Change cancelled."; }
                else foreach(var key in CandidateKeys)
                    if(Input.GetKeyDown(key))
                    {
                        if(keys.Assign(captureKey.Value,key)) { keys.Save(); captureKey=null; }
                        break;
                    }
                return true;
            }
            if(historyOpen && (keys.Down(RidgeKey.Cancel) || keys.Down(RidgeKey.History)))
            { ToggleHistory(); return true; }
            if(!historyOpen && !controlsOpen && RidgeBindings.Modifier && (keys.Context&RidgeFocus.Field)!=0)
                return false;
            if(!historyOpen && keys.Down(RidgeKey.History)) { ToggleHistory(); return true; }
            if(!historyOpen && keys.Down(RidgeKey.Controls)) { ShowControls(); return true; }
            if(controlsOpen && keys.Down(RidgeKey.Cancel))
            {
                if (localPanel) BackLocal(); else ShowControls();
                return true;
            }
            if(!SheetReady) { ui.Blur(); return controlsOpen || historyOpen; }
            if(keys.Down(RidgeKey.Browse) || keys.Down(RidgeKey.MenuNext) ||
                (ui.Browsing || historyOpen) && Input.GetKeyDown(KeyCode.Tab))
            {
                dragging=keyboardAim=false;
                ui.Traverse(RidgeBindings.Shift ? -1 : 1);
                return true;
            }
            if(ui.Browsing)
            {
                if(keys.Down(RidgeKey.Cancel)) ui.Blur();
                else if(keys.Down(RidgeKey.Confirm) || Input.GetKeyDown(KeyCode.Space))
                { ui.Activate(); painted=Sheet.None; }
                else if(Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.UpArrow)) ui.Traverse(-1);
                else if(Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.DownArrow)) ui.Traverse(1);
                return true;
            }
            if (controlsOpen && localPanel && LocalInput()) return true;
            if(controlsOpen || historyOpen)
            {
                if(Input.GetMouseButtonDown(0)) ui.Hit(Pointer,true);
                return true;
            }
            if(keys.Down(RidgeKey.Window)) { toggle(); return true; }
            if(keys.Down(RidgeKey.Sound)) { ToggleMatchSound(); return true; }
            if((keys.Context&RidgeFocus.Field)==0) { keyboardAim=false; return false; }
            if(RidgeBindings.Modifier || dragging) return false;
            if(keys.Down(RidgeKey.Aim) || keyboardAim && keys.Down(RidgeKey.Cancel))
            {
                keyboardAim=!keyboardAim;
                if(keyboardAim) aimPixel=ridge!.Lens.pixelRect.center;
                return true;
            }
            if(keys.Down(RidgeKey.NextContact) && view!=null && !SiteAiming && !PlacingBridge)
            { AimNext(view); return true; }
            if(keyboardAim)
            {
                var move=new Vector2(keys.Axis(RidgeKey.East,RidgeKey.West),keys.Axis(RidgeKey.North,RidgeKey.South));
                float speed=RidgeBindings.Shift ? 60 : 490;
                var area=ridge!.Lens.pixelRect;
                aimPixel+=move.normalized*Mathf.Max(1,speed*Scale*Mathf.Min(.1f,Time.unscaledDeltaTime));
                aimPixel.x=Mathf.Clamp(aimPixel.x,area.xMin,area.xMax-1);
                aimPixel.y=Mathf.Clamp(aimPixel.y,area.yMin,area.yMax-1);
            }
            return false;
        }

        // Move the local reticle to an actual authorized pick. Covered actors
        // use their painted marker. Never turn an ID into an order directly.
        private void AimNext(DuelView v)
        {
            var sampled=ridge!.InputReport(v);
            if(sampled==null) return;
            int first=sampled.Units.FindIndex(u=>u.Id==nextContact);
            for(int n=1;n<=sampled.Units.Length;n++)
            {
                int i=(first+n)%sampled.Units.Length;
                var u=sampled.Units[i];
                if(u.Health<=0) continue;
                var p=RidgeSelection.Pixel(ridge!,sampled,i);
                if(p.z<=0) continue;
                Vector2 candidate=p;
                if(!clean && labelSubmission==ridge.SubmittedSequence)
                    foreach(var (box,id) in ridgeContacts)
                        if(id==u.Id) { candidate=new Vector2(box.center.x,ui.H-box.center.y)*Scale; break; }
                if(!ridge!.Lens.pixelRect.Contains(candidate) ||
                    ui.Hit(new Vector2(candidate.x,Screen.height-candidate.y),false)) continue;
                var hit=RidgeTarget(v,candidate);
                if(hit.What!=RidgeSelection.Subject.Unit || hit.Id!=u.Id) continue;
                nextContact=u.Id;
                keyboardAim=true;
                aimPixel=candidate;
                return;
            }
            Notice("No visible contact in reach. Pan or change the camera.");
        }

        private void DrawKeyboardAim()
        {
            if(!keyboardAim || controlsOpen || ridge==null || TextEntry) return;
            Vector2 p=Pointer/Scale;
            bool blocked=ui.Hit(Pointer,false);
            ui.Edge(new Rect(p.x-11,p.y-11,22,22),Ink,4);
            ui.Edge(new Rect(p.x-10,p.y-10,20,20),blocked ? Amber : White,2);
            if(blocked) ui.Fill(new Rect(p.x-4,p.y-1,8,2),White);
            else ui.Fill(new Rect(p.x-1,p.y-1,2,2),White);
        }

        private static readonly KeyCode[] CandidateKeys=Array.FindAll((KeyCode[])Enum.GetValues(typeof(KeyCode)),
            k=>RidgeBindings.Bindable(k) || k is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Backspace);

        internal static Rect ControlsDeviceButton(float x,float y)=>new Rect(x+642,y+663,222,48);

        private enum ControlOption { Text, Motion, Attack, Defaults }
        private void DrawControls()
        {
            if (localPanel) { DrawLocal(new Rect(0,0,ui.W,ui.H)); return; }
            float x=(ui.W-1100)*.5f,y=(ui.H-736)*.5f;
            ui.Card(new Rect(x,y,1100,736));
            void Line(int dy,string text,int size,Color color)=>ui.Fit(new Rect(x+24,y+dy,1052,34),text,size,color,true);
            Line(12,"Controls     /     Keyboard and display",24,White);
            Line(52,"F4 browses visible buttons. Use Tab or arrows to move, Enter to press and Esc to leave.",17,Mint);
            void Option(ControlOption option,string label,Action change,bool active=false)=>
                ui.Button(new Rect(x+24+266*(int)option,y+99,252,47),label,()=>{ change(); keys.Save(); },active:active,
                    binding:new HudTarget((int)option));
            Option(ControlOption.Text,$"Text    {keys.TextSize}%   ›",()=>keys.TextSize=keys.TextSize switch {100=>115,115=>130,130=>150,_=>100});
            Option(ControlOption.Motion,$"Camera    {keys.Motion}%   ›",()=>keys.Motion=keys.Motion>=150 ? 25 : keys.Motion+25);
            Option(ControlOption.Attack,keys.TapAttack ? "Attack-move   /   Tap" : "Attack-move   /   Hold",()=>keys.TapAttack=!keys.TapAttack,keys.TapAttack);
            Option(ControlOption.Defaults,"Restore defaults",()=>{ keys.Reset(); stickyQueue=false; keys.Status="Default controls restored."; });
            const int rows=8,perPage=3*rows;
            int pages=(RidgeBindings.Editable+perPage-1)/perPage;
            for(int n=0;n<perPage && n+perPage*keyPage<RidgeBindings.Editable;n++)
            {
                var b=RidgeBindings.Map[n+perPage*keyPage];
                float bx=x+24+n/rows*355,by=y+164+n%rows*45;
                ui.Fit(new Rect(bx,by,225,40),b.Label,16,White);
                ui.Button(new Rect(bx+234,by,108,39),captureKey==b.Id ? "Press key" : Shortcut(b.Id),
                    ()=>{ captureKey=b.Id; keys.Status=""; ui.Blur(); },active:captureKey==b.Id,
                    binding:new HudTarget((int)b.Id));
            }
            Line(527,captureKey.HasValue ? $"Press a key for {RidgeBindings.Map[(int)captureKey.Value].Label}. Esc cancels.   {keys.Status}" :
                keys.Status.Length>0 ? keys.Status : "Choose a binding to change it. Watch can reuse game keys. F1, F4, Esc and Enter stay available.",16,Amber);
            Line(568,$"{Shortcut(RidgeKey.Aim)}  keyboard pointer    {PanKeys}  move    Shift  fine    {Shortcut(RidgeKey.Pick)}  select    Enter  issue    {Shortcut(RidgeKey.NextContact)}  next contact",16,White);
            Line(606,$"{Shortcut(RidgeKey.Exact)}  exact move    {Shortcut(RidgeKey.Append)}  toggle queue    Ctrl/Cmd + 1–9  store group    1–9  recall    Alt + 1–9  carriers",16,Quiet);
            ui.Button(new Rect(x+24,y+663,234,48),"‹  Previous",()=>keyPage=(keyPage+pages-1)%pages,
                binding:new HudTarget(keyPage,target:(keyPage+pages-1)%pages));
            ui.Text(new Rect(x+268,y+663,118,48),$"{keyPage+1} / {pages}",18,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+396,y+663,234,48),"Next  ›",()=>keyPage=(keyPage+1)%pages,
                binding:new HudTarget(keyPage,target:(keyPage+1)%pages));
            ui.Button(ControlsDeviceButton(x,y),"Device settings",()=>SetLocalPanel(true),enabled:!captureKey.HasValue);
            ui.Button(new Rect(x+876,y+663,200,48),"Done   /   Esc",ShowControls,true);
        }
    }
}
