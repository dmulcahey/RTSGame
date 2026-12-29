#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private RidgeMap? board;
        private bool boardOpen,boardNaming,boardDeposits;
        private string boardNote="",boardTitle="",boardEntry="";
        private int boardSlot,boardLast,boardCursor;

        // Resolve the same survey for Save, Watch and the local host. A draft
        // change in Admin must never leave a different cover count on disk.
        private bool ApplyBoardCover()
        {
            if(board!=null && board.CoverCount!=adminNext.CoverCount)
                UseBoard(board,"Cover updated. Save a copy to keep this layout.");
            return board==null || board.CoverCount==adminNext.CoverCount;
        }

        private RidgeMap BoardOptions()
        {
            if(!ApplyBoardCover()) throw new System.InvalidOperationException(boardNote);
            var selected=board;
            if(selected==null && !TryFreshBoard(false,out selected))
                throw new System.InvalidOperationException(boardNote);
            if(!selected.AcceptsRoster(RidgeCapacity.PairedSeats) || selected.PairedDrawCount<=0 ||
                !selected.Playable(adminNext))
                throw new System.InvalidOperationException("The selected board cannot support this opening.");
            return selected;
        }

        // The isolated Stage check can repeat just the two entropy draws of
        // a previous launch. Both routes still roll and validate a fresh map.
        partial void StageDraw(ref int value);
        private int FreshDraw()
        {
            int value=System.Guid.NewGuid().GetHashCode();
            StageDraw(ref value);
            return value;
        }

        private bool TryFreshBoard(bool compact,out RidgeMap fresh)
        {
            if(RidgeMap.TryRollBoard(FreshDraw(),compact,adminNext.CoverCount,board,out fresh))
                return true;
            boardNote="Survey blocked. Try another roll.";
            return false;
        }

        private void UseBoard(RidgeMap candidate, string note, RidgeConfig? setup=null)
        {
            // Preserve a pending Admin edit even when the next action changes
            // the survey size, starting districts or Main station.
            var rules=setup??adminNext;
            if(candidate.CoverCount!=rules.CoverCount &&
                !candidate.Resite(candidate.Station,rules.CoverCount,candidate.Span!=0,out candidate))
            { boardNote="Choose a valid cover count or roll another map."; return; }
            if(board?.Blueprint()!=candidate.Blueprint()) { boardSlot=0; boardTitle=""; }
            board=candidate;
            adminNext=rules;
            boardNote=note;
        }

        private void RollBoard(bool compact)
        {
            if(TryFreshBoard(compact,out var fresh))
                UseBoard(fresh,$"Map {fresh.Code} ready. Save to play this layout again.");
        }

        private void ChangeCover(int delta)
        {
            if(board==null) return;
            if(adminNext.TrySet(RidgeConfig.CoverIndex,adminNext.CoverCount+delta,out var changed))
                UseBoard(board,"Cover and the next match rules now agree.",changed);
        }

        private void ChangeBoard(bool compact,int offset)
        {
            if(board==null) { RollBoard(compact);return; }
            int station=board.Station+offset;
            if(!board.Resite(station,adminNext.CoverCount,compact,out var changed))
            {
                boardNote="No viable survey at that size, offset and cover. Try a new roll.";
                return;
            }
            UseBoard(changed,"Map updated. Save a copy to keep this layout.");
        }

        private static string CrossingSurvey(RidgeMap map,int slot)
        {
            var a=map.BridgeAnchor(slot,0);
            var b=map.BridgeAnchor(slot,1);
            double x=b.X-a.X,y=b.Y-a.Y;
            return $"{PassageName(map,slot)}   {System.Math.Sqrt(x*x+y*y)*.001:0.##} m   ·   "+
                BridgePosition(map,slot,map.SpanY(slot));
        }

        // Only the offered pool is public. Each player learns their own
        // assignment at deployment, never the other player's draw.
        private void ChangeDistricts(int? count)
        {
            if(board==null) return;
            try
            {
                if(count.HasValue)
                    UseBoard(board.WithCapacity(count.Value),"Starting sites updated. Save a copy to keep this layout.");
                else
                    UseBoard(board.AutomaticCapacity(),"Automatic site selection restored.");
            }
            catch(System.ArgumentException e) when(RidgeMap.IsUnavailable(e))
            {
                boardNote="No fit. Change the count or roll another map.";
            }
        }

        internal static string DistrictLabel(int? count,bool automatic) =>
            count.HasValue ? $"{count} starts · {(automatic ? "Auto" : "Fixed")}" : "Starts · Auto";

        internal static void DistrictControls(FieldHud ui,float x,float y,int? count,bool automatic,
            System.Action<int?> change)
        {
            // A larger pool may not fit this survey. Always offer a direct
            // return to automatic selection, including at the lower limit.
            var current=count??0;
            ui.Button(new Rect(x,y,126,39),"Fewer",()=>change(current-1),
                enabled:current>RidgeCapacity.PairedSeats,binding:new HudTarget(current,-1,state:automatic?1:0));
            var middle=new Rect(x+130,y,240,39);
            if(count.HasValue)
                ui.Button(middle,automatic ? $"Auto · Fix at {current} starts" : $"{current} starts · Use auto",
                    ()=>change(automatic ? count : null),binding:new HudTarget(current,state:automatic?1:0));
            else ui.Fit(middle,DistrictLabel(count,automatic),17,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+374,y,126,39),"More",()=>change(current+1),
                enabled:count.HasValue && current<RidgeMap.MaxHomelands,binding:new HudTarget(current,1,state:automatic?1:0));
        }

        private void NameBoard()
        {
            if(board==null || !ApplyBoardCover()) return;
            boardEntry="";
            boardNaming=true;
            boardNote="";
            painted=Sheet.None;
        }

        private string BoardName(RidgeMap selected) => boardEntry.Length==0 ?
            (boardTitle.Length==0 ? "Ridge "+selected.Code : boardTitle) : boardEntry.Trim();

        private void EndBoardName()
        {
            boardNaming=false;
            boardEntry="";
            boardNote="";
            painted=Sheet.None;
        }

        private bool BoardTyping()
        {
            if(!boardOpen || session!=null || watch!=null || adminOpen)
            {
                if(boardNaming) EndBoardName();
                return false;
            }
            if(keys.Down(RidgeKey.Cancel))
            {
                if(boardNaming) EndBoardName();
                else boardOpen=false;
                return true;
            }
            if(!boardNaming) return false;
            string input=Input.inputString;
            foreach(char c in input)
            {
                if(c=='\r' || c=='\n') { SaveBoard(); return true; }
                if(c=='\b')
                {
                    if(boardEntry.Length!=0) boardEntry=boardEntry.Substring(0,boardEntry.Length-1);
                }
                else if(RidgePresets.ValidCharacter(c) && boardEntry.Length<RidgePresets.NameLength)
                    boardEntry+=c;
            }
            return input.Length!=0;
        }

        private void SaveBoard()
        {
            if(!boardNaming || board==null || !ApplyBoardCover()) return;
            string name=BoardName(board);
            if(!personalRules.TrySaveBoard(name,board,boardDeposits ? adminNext : null,out int slot,out boardNote))
                return;
            EndBoardName();
            boardTitle=name;
            boardCursor=boardSlot=boardLast=slot;
            boardNote=boardDeposits ? "Saved terrain and deposits. Other rules stay separate." :
                "Saved terrain. Deposit settings stay with your rules.";
        }

        private void LoadBoard(int slot)
        {
            // A damaged latest file cannot strand earlier copies. Move only
            // the browsing cursor on failure, never the current map or rules.
            bool ok=personalRules.TryOpenBoard(slot,adminNext,out boardLast,out var saved,out boardNote);
            boardCursor=slot==0 ? boardLast : System.Math.Min(slot,boardLast);
            if(!ok) return;
            board=saved.Map;
            adminNext=saved.Setup;
            boardSlot=saved.Slot;
            boardTitle=saved.Title;
            boardDeposits=saved.HasDeposits;
            boardNote=saved.HasDeposits ? "Loaded terrain and deposits. Edit deposits in Admin." :
                "Loaded terrain. Current deposit settings kept.";
        }

        private void BoardSaveMenu(float x,float y,RidgeMap selected)
        {
            ui.Label(x,y+18,$"NEW COPY     /     MAP {selected.Code}",Mint,500);
            ui.Text(new Rect(x,y+60,495,52),"Name this map",30,White,true);
            ui.Text(new Rect(x,y+117,495,32),$"Type up to {RidgePresets.NameLength} characters or accept the name below.",16,Quiet);
            var field=new Rect(x,y+162,500,54);
            ui.Fill(field,Ink);
            ui.Edge(field,Mint);
            ui.Fit(new Rect(x+14,y+162,472,54),boardEntry.Length==0 ? BoardName(selected) : boardEntry+"│",
                22,boardEntry.Length==0 ? Quiet : White,true);
            ui.Label(x,y+249,"KEEP WITH THIS COPY",Mint,500);
            ui.Button(new Rect(x,y+286,244,44),"Terrain only",()=>boardDeposits=false,active:!boardDeposits);
            ui.Button(new Rect(x+255,y+286,244,44),"Terrain + ore",()=>boardDeposits=true,active:boardDeposits);
            ui.Text(new Rect(x,y+351,500,62),boardDeposits ?
                "Loading this copy restores deposit locations, availability\nand amounts on land and at sea." :
                "Loading this copy restores terrain and cover.\nDeposit settings stay with the next game’s rules.",17,Quiet);
            ui.Text(new Rect(x,y+432,500,65),"Names are private. Each copy gets a new slot.\nStarting positions are drawn again when you play.",17,Quiet);
            ui.Fit(new Rect(x,y+528,500,37),boardNote,15,Amber);
            ui.Button(new Rect(x,y+588,244,48),"Cancel   /   Esc",EndBoardName);
            ui.Button(new Rect(x+255,y+588,244,48),"Save   /   Enter",SaveBoard,true);
        }

        private void BoardMenu(float y)
        {
            const float x=46;
            ui.Card(new Rect(x-22,y-10,555,666));
            if(boardNaming && board!=null) { BoardSaveMenu(x,y,board); return; }
            string code=board==null ? "RANDOM" : board.CoverCount==adminNext.CoverCount ? board.Code : "COVER EDIT";
            ui.Label(x,y+8,$"RIDGE   /   MAP {code}   /   RULES {adminNext.Digest}",Mint,500);
            ui.Fit(new Rect(x,y+31,504,44),board==null ? "New map each game" :
                boardSlot>0 ? boardTitle : "New layout",28,White,true);
            ui.Fit(new Rect(x,y+76,500,31),$"Hidden starts  ·  AI plan {adminNext.ThinkTicks/(float)Duel.Rate:0.##} s  ·  home patrol {adminNext.PatrolInterval/(float)Duel.Rate:0.##} s  ·  force {adminNext.AttackStrength}",16,Quiet);
            ui.Fit(new Rect(x,y+112,244,39),board==null ? "Roll a map to edit cover" : "Starting cover",17,Quiet);
            var cover=RidgeConfig.Setting(RidgeConfig.CoverIndex);
            ui.Button(new Rect(x+256,y+112,49,39),"−",()=>ChangeCover(-cover.Step),enabled:board!=null && adminNext.CoverCount>cover.Min,
                binding:new HudTarget(boardSlot,-cover.Step,adminNext.CoverCount));
            ui.Fit(new Rect(x+308,y+112,139,39),$"Cover   {adminNext.CoverCount} / area",16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+450,y+112,49,39),"+",()=>ChangeCover(cover.Step),enabled:board!=null && adminNext.CoverCount<cover.Max,
                binding:new HudTarget(boardSlot,cover.Step,adminNext.CoverCount));
            ui.Button(new Rect(x,y+164,244,44),"Roll new map",()=>RollBoard(board?.Span>0),true);
            ui.Button(new Rect(x+255,y+164,244,44),"Random each game",()=>{board=null;boardSlot=boardCursor=0;boardTitle=boardNote="";},active:board==null);
            var compact=RidgeMap.SurveyDimensions(true);
            var standard=RidgeMap.SurveyDimensions(false);
            ui.Button(new Rect(x,y+220,244,43),$"Compact · {compact.Width} × {compact.Height} m",()=>ChangeBoard(true,0),active:board?.Span>0);
            ui.Button(new Rect(x+255,y+220,244,43),$"Standard · {standard.Width} × {standard.Height} m",()=>ChangeBoard(false,0),active:board?.Span==0);
            ui.Button(new Rect(x,y+279,126,44),$"− {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,-RidgeMap.StationStep),enabled:board?.Station> -RidgeMap.MaxStation);
            ui.Button(new Rect(x+374,y+279,126,44),$"+ {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,RidgeMap.StationStep),enabled:board?.Station<RidgeMap.MaxStation);
            string station=board==null ? "Survey offset" : $"Offset   {board.Station*.001:+0;-0;0} m";
            ui.Text(new Rect(x+130,y+279,240,44),station,17,White,true,TextAnchor.MiddleCenter);
            DistrictControls(ui,x,y+333,board?.Capacity,board?.AutomaticDistricts??true,ChangeDistricts);
            ui.Fit(new Rect(x,y+376,500,32),board==null ?
                "Roll a map to survey crossings." :
                $"{board.PublicCount} public bridges   ·   {board.FieldCount} field sites",
                16,board==null ? Quiet : White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+412,244,44),"Save new copy",NameBoard,enabled:board!=null);
            ui.Button(new Rect(x+255,y+412,244,44),"Load latest",()=>LoadBoard(0));
            ui.Button(new Rect(x,y+466,137,43),"Previous",()=>LoadBoard(boardCursor-1),enabled:boardCursor>1);
            ui.Button(new Rect(x+363,y+466,137,43),"Next",()=>LoadBoard(boardCursor+1),enabled:boardCursor>0 && boardCursor<boardLast);
            ui.Fit(new Rect(x+140,y+466,220,43),boardCursor==0 ? "Local maps" :
                boardCursor!=boardSlot ? $"Browsing {boardCursor} of {boardLast}" : $"Saved {boardSlot} of {boardLast}",17,White,true,TextAnchor.MiddleCenter);
            ui.Fit(new Rect(x,y+516,503,35),"Players draw different starting sites from the same pool.",16,Quiet);
            ui.Fit(new Rect(x,y+553,503,37),boardNote,15,Amber);
            ui.Button(new Rect(x,y+593,500,43),"Done",()=>boardOpen=false,true);
        }
    }
}
