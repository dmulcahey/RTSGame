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
            if(board!=null) return board;
            if(TryFreshBoard(false,out var fresh)) return fresh;
            throw new System.InvalidOperationException(boardNote);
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

        private void Variant(bool extended, bool dense)
        {
            var survey=board;
            if(survey==null && !TryFreshBoard(false,out survey)) return;
            if(!survey.Extended) { boardNote="Roll a new map first. Older maps keep their original banks."; return; }
            var candidate=survey.WithFrontier(extended,dense);
            if(!candidate.Playable()){boardNote="Blocked route. Choose another roll.";return;}
            UseBoard(candidate,$"Same total ore   ·   {candidate.Pairs*2} extra sites per bank   ·   save as a new map");
        }

        private void UseBoard(RidgeMap candidate, string note, RidgeConfig? setup=null)
        {
            // Preserve a pending Admin edit even when the next action changes
            // something else, such as capacity or distance between bridges.
            var rules=setup??adminNext;
            if(candidate.CoverCount!=rules.CoverCount &&
                !candidate.Resite(candidate.Station,rules.CoverCount,candidate.Span!=0,out candidate))
            { boardNote="Change cover or roll a new map to keep both routes open."; return; }
            if(board?.Blueprint()!=candidate.Blueprint()) { boardSlot=0; boardTitle=""; }
            board=candidate;
            adminNext=rules;
            boardNote=note;
        }

        private void RollBoard(bool compact)
        {
            if(TryFreshBoard(compact,out var fresh))
                UseBoard(fresh,$"Free ground · v{fresh.BoardVersion}. Save to play this layout again.");
        }

        private void ChangeShore(bool coastal)
        {
            if(board==null) return;
            if(!board.TryShore(coastal,out var changed))
            { boardNote="That shore blocks an approach. Roll another survey."; return; }
            UseBoard(changed,coastal ? "Coast added. Check both shores before building." :
                "Inland map. Docks and ships need a coast.");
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
                boardNote="That design blocks a route or favors a bank. Try a new roll.";
                return;
            }
            UseBoard(changed,"Checked for access from every starting area.");
        }

        private void SpanSpacing(int delta)
        {
            if(board==null) return;
            int gap=board.GapMetres+delta;
            if(gap<RidgeMap.MinGapMetres || gap>RidgeMap.MaxGapMetres) return;
            var changed=board.WithGap(gap);
            if(!changed.Playable())
            {
                boardNote="That separation blocks an approach. Choose another spacing or roll again.";
                return;
            }
            UseBoard(changed,"Spacing checked on both banks. The middle permit moves with the spans.");
        }

        private void Slots(int delta)
        {
            if(board==null) return;
            UseBoard(board.WithCapacity(board.Capacity+delta),"Two players. Unused starts remain empty.");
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
            ui.Fit(new Rect(x,y+31,504,44),board==null ? "New estuary each game" :
                boardSlot>0 ? boardTitle : "New layout",28,White,true);
            ui.Fit(new Rect(x,y+76,500,31),$"Hidden starts  ·  AI plan {adminNext.ThinkTicks/(float)Duel.Rate:0.##} s  ·  home patrol {adminNext.PatrolInterval/(float)Duel.Rate:0.##} s  ·  force {adminNext.AttackStrength}",16,Quiet);
            bool change=board?.FeederWoods==true;
            ui.Button(new Rect(x,y+112,111,39),"Coast",()=>ChangeShore(true),enabled:change,active:board?.Coastal==true);
            ui.Button(new Rect(x+119,y+112,111,39),"Inland",()=>ChangeShore(false),enabled:change,active:board?.Coastal==false);
            var cover=RidgeConfig.Setting(RidgeConfig.CoverIndex);
            ui.Button(new Rect(x+256,y+112,49,39),"−",()=>ChangeCover(-cover.Step),enabled:board!=null && adminNext.CoverCount>cover.Min,
                binding:new HudTarget(boardSlot,-cover.Step,adminNext.CoverCount));
            ui.Fit(new Rect(x+308,y+112,139,39),$"Cover   {adminNext.CoverCount} / bank",16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+450,y+112,49,39),"+",()=>ChangeCover(cover.Step),enabled:board!=null && adminNext.CoverCount<cover.Max,
                binding:new HudTarget(boardSlot,cover.Step,adminNext.CoverCount));
            ui.Button(new Rect(x,y+164,244,44),"Roll new map",()=>RollBoard(board?.Span>0),true);
            ui.Button(new Rect(x+255,y+164,244,44),"Random each game",()=>{board=null;boardSlot=boardCursor=0;boardTitle=boardNote="";},active:board==null);
            ui.Button(new Rect(x,y+220,244,43),$"Compact   ·   {RidgeMap.WidthMetres(true,board?.Flanks??true)} × {board?.Height??RidgeMap.FrontierHeight} m",()=>ChangeBoard(true,0),active:board?.Span>0);
            ui.Button(new Rect(x+255,y+220,244,43),$"Standard   ·   {RidgeMap.WidthMetres(false,board?.Flanks??true)} × {board?.Height??RidgeMap.FrontierHeight} m",()=>ChangeBoard(false,0),active:board?.Span==0);
            ui.Button(new Rect(x,y+279,126,44),$"− {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,-RidgeMap.StationStep),enabled:board?.Station> -RidgeMap.MaxStation);
            ui.Button(new Rect(x+374,y+279,126,44),$"+ {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,RidgeMap.StationStep),enabled:board?.Station<RidgeMap.MaxStation);
            string spans=board==null ? "Bridge positions" : $"Bridges   {board.Station/1000}  /  {board.GapMetres+board.Station/1000} m";
            ui.Text(new Rect(x+130,y+279,240,44),spans,17,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+333,126,39),"Fewer",()=>Slots(-1),enabled:board?.Capacity>RidgeCapacity.PairedSeats);
            ui.Button(new Rect(x+374,y+333,126,39),"More",()=>Slots(1),enabled:board?.Capacity<RidgeMap.MaxStarts);
            ui.Text(new Rect(x+130,y+333,240,39),$"{board?.Capacity??RidgeMap.MaxStarts} starts   ·   1v1",17,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+376,126,32),"Narrower",()=>SpanSpacing(-1),enabled:board?.GapMetres>RidgeMap.MinGapMetres,size:15);
            ui.Button(new Rect(x+374,y+376,126,32),"Wider",()=>SpanSpacing(1),enabled:board?.GapMetres<RidgeMap.MaxGapMetres,size:15);
            string gap=board==null ? "Variable spacing" : $"Spacing   {board.GapMetres} m";
            ui.Text(new Rect(x+130,y+376,240,32),gap,16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+412,244,44),"Save new copy",NameBoard,enabled:board!=null);
            ui.Button(new Rect(x+255,y+412,244,44),"Load latest",()=>LoadBoard(0));
            ui.Button(new Rect(x,y+466,137,43),"Previous",()=>LoadBoard(boardCursor-1),enabled:boardCursor>1);
            ui.Button(new Rect(x+363,y+466,137,43),"Next",()=>LoadBoard(boardCursor+1),enabled:boardCursor>0 && boardCursor<boardLast);
            ui.Fit(new Rect(x+140,y+466,220,43),boardCursor==0 ? "Local maps" :
                boardCursor!=boardSlot ? $"Browsing {boardCursor} of {boardLast}" : $"Saved {boardSlot} of {boardLast}",17,White,true,TextAnchor.MiddleCenter);
            bool current=board?.Frontier??true, large=board?.Expanded??true, rich=board?.Rich??true;
            ui.Button(new Rect(x,y+516,119,35),"Base",()=>Variant(false,false),active:current&&!large&&!rich,size:16);
            ui.Button(new Rect(x+127,y+516,119,35),"Richer",()=>Variant(false,true),active:current&&!large&&rich,size:16);
            ui.Button(new Rect(x+254,y+516,119,35),"Larger",()=>Variant(true,false),active:current&&large&&!rich,size:16);
            ui.Button(new Rect(x+381,y+516,119,35),"Combined",()=>Variant(true,true),active:current&&large&&rich,size:16);
            ui.Fit(new Rect(x,y+553,503,37),boardNote.Length==0?"Richer splits ore. Larger adds land. Coastal ferries can flank.":boardNote,15,Amber);
            ui.Button(new Rect(x,y+593,500,43),"Done",()=>boardOpen=false,true);
        }
    }
}
