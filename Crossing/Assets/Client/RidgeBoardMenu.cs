#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private RidgeMap? board;
        private bool boardOpen;
        private string boardNote="";
        private int boardSlot,boardLast;
        private RidgeMap BoardOptions()
        {
            if(board!=null && board.CoverCount!=adminNext.CoverCount)
            {
                if(!board.Resite(board.Station,adminNext.CoverCount,board.Span!=0,out var adjusted))
                    throw new System.InvalidOperationException("Change cover or roll a new map to keep both routes open.");
                board=adjusted;
            }
            return board ?? FreshBoard(false);
        }

        private RidgeMap FreshBoard(bool compact)
        {
            int seed=System.Guid.NewGuid().GetHashCode()&int.MaxValue;
            for(int attempt=0;attempt<12;attempt++)
            {
                var survey=RidgeMap.Generate((seed+attempt)&int.MaxValue,compact,adminNext.CoverCount)
                    .WithCapacity(board?.Capacity??RidgeMap.MaxStarts);
                var candidate=survey.WithFrontier(board==null || !board.Frontier || board.Expanded,
                    board==null || !board.Frontier || board.Rich).WithWilds();
                if(candidate.Playable())return candidate;
            }
            throw new System.InvalidOperationException("Survey blocked. Try another roll.");
        }

        private void Variant(bool extended, bool dense)
        {
            var survey=board??FreshBoard(false);
            if(!survey.Extended) { boardNote="Roll a new map first. Older maps keep their original banks."; return; }
            var candidate=survey.WithFrontier(extended,dense);
            if(!candidate.Playable()){boardNote="Blocked route. Choose another roll.";return;}
            boardSlot=0;
            UseBoard(candidate,$"Same total ore   ·   {candidate.Pairs*2} extra sites per bank   ·   save as a new map");
        }

        private void UseBoard(RidgeMap candidate, string note)
        {
            if(!adminNext.TrySet(RidgeConfig.CoverIndex,candidate.CoverCount,out var compatible)) return;
            board=candidate;
            adminNext=compatible;
            boardNote=note;
        }

        private void RollBoard(bool compact)
        {
            boardSlot=0;
            var fresh=FreshBoard(compact);
            UseBoard(fresh,$"Free ground · v{fresh.BoardVersion}. Save to play this layout again.");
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

        private void SaveBoard()
        {
            if(board==null) return;
            if(!personalRules.TrySaveBoard(board,out int slot,out boardNote)) return;
            boardSlot=boardLast=slot;
            boardNote=$"Saved as map {boardSlot}. Rules stay separate.";
        }

        private void LoadBoard(int slot)
        {
            if(!personalRules.TryBoard(slot,out boardLast,out var saved,out boardNote)) return;
            boardSlot=slot==0?boardLast:slot;
            UseBoard(saved,$"Loaded map {boardSlot} with {saved.CoverCount} terrain cuts per bank.");
        }

        private void BoardMenu(float y)
        {
            const float x=46;
            ui.Card(new Rect(x-22,y-10,555,666));
            ui.Label(x,y+18,"RIDGE     /     TWO PLAYERS",Mint,488);
            ui.Text(new Rect(x,y+50,504,52), board==null ? "New map each game" : $"Map {board.Code}",30,White,true);
            ui.Text(new Rect(x,y+93,506,32),"Both players start at fresh, hidden home sites.",17,Quiet);
            ui.Text(new Rect(x,y+125,500,31),$"Admin    /    {adminNext.CoverCount} cuts per bank   ·   AI every {adminNext.ThinkTicks/(float)Duel.Rate:0.##} s   ·   force {adminNext.AttackStrength}",16,Quiet);
            ui.Button(new Rect(x,y+164,244,44),"Roll new map",()=>RollBoard(board?.Span>0),true);
            ui.Button(new Rect(x+255,y+164,244,44),"Random each game",()=>{board=null;boardSlot=0;boardNote="";},active:board==null);
            ui.Button(new Rect(x,y+220,244,43),$"Compact   ·   {RidgeMap.WidthMetres(true)} × {board?.Height??RidgeMap.FrontierHeight} m",()=>ChangeBoard(true,0),active:board?.Span>0);
            ui.Button(new Rect(x+255,y+220,244,43),$"Standard   ·   {RidgeMap.WidthMetres(false)} × {board?.Height??RidgeMap.FrontierHeight} m",()=>ChangeBoard(false,0),active:board?.Span==0);
            ui.Button(new Rect(x,y+279,126,44),$"− {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,-RidgeMap.StationStep),enabled:board?.Station> -RidgeMap.MaxStation);
            ui.Button(new Rect(x+374,y+279,126,44),$"+ {RidgeMap.StationStep/1000} m",()=>ChangeBoard(board?.Span>0,RidgeMap.StationStep),enabled:board?.Station<RidgeMap.MaxStation);
            string spans=board==null ? "Bridge positions" : $"Bridges   {board.Station/1000}  /  {board.GapMetres+board.Station/1000} m";
            ui.Text(new Rect(x+130,y+279,240,44),spans,17,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+333,126,39),"Fewer",()=>Slots(-1),enabled:board?.Capacity>RidgeMap.Players);
            ui.Button(new Rect(x+374,y+333,126,39),"More",()=>Slots(1),enabled:board?.Capacity<RidgeMap.MaxStarts);
            ui.Text(new Rect(x+130,y+333,240,39),$"{board?.Capacity??RidgeMap.MaxStarts} starts   ·   1v1",17,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+376,126,32),"Narrower",()=>SpanSpacing(-1),enabled:board?.GapMetres>RidgeMap.MinGapMetres,size:15);
            ui.Button(new Rect(x+374,y+376,126,32),"Wider",()=>SpanSpacing(1),enabled:board?.GapMetres<RidgeMap.MaxGapMetres,size:15);
            string gap=board==null ? "Variable spacing" : $"Spacing   {board.GapMetres} m";
            ui.Text(new Rect(x+130,y+376,240,32),gap,16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x,y+412,244,44),"Save new copy",SaveBoard,enabled:board!=null);
            ui.Button(new Rect(x+255,y+412,244,44),"Load latest",()=>LoadBoard(0));
            ui.Button(new Rect(x,y+466,137,43),"Previous",()=>LoadBoard(boardSlot-1),enabled:boardSlot>1);
            ui.Button(new Rect(x+363,y+466,137,43),"Next",()=>LoadBoard(boardSlot+1),enabled:boardSlot>0 && boardSlot<boardLast);
            ui.Text(new Rect(x+140,y+466,220,43),boardSlot==0 ? "Local maps" : $"Saved {boardSlot} of {boardLast}",17,White,true,TextAnchor.MiddleCenter);
            bool current=board?.Frontier??true, large=board?.Expanded??true, rich=board?.Rich??true;
            ui.Button(new Rect(x,y+516,119,35),"Base",()=>Variant(false,false),active:current&&!large&&!rich,size:16);
            ui.Button(new Rect(x+127,y+516,119,35),"Richer",()=>Variant(false,true),active:current&&!large&&rich,size:16);
            ui.Button(new Rect(x+254,y+516,119,35),"Larger",()=>Variant(true,false),active:current&&large&&!rich,size:16);
            ui.Button(new Rect(x+381,y+516,119,35),"Combined",()=>Variant(true,true),active:current&&large&&rich,size:16);
            ui.Text(new Rect(x,y+553,503,37),boardNote.Length==0?$"Richer splits ore. Larger adds ground. Roll for v{RidgeMap.FeederVersion} feeder groves.":boardNote,15,Amber);
            ui.Button(new Rect(x,y+593,500,43),"Done",()=>boardOpen=false,true);
        }
    }
}
