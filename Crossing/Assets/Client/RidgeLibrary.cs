#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // The local owner and its own helper see this directory. A joining
        // client has no method of naming a file or requesting a recording.
        private MatchLibrary? library;
        private MatchEntry[] matches=Array.Empty<MatchEntry>();
        private MatchEntry? continuedFrom,playingEntry;
        private int matchIndex;
        private const int PageSize=6;
        private bool libraryOpen,matchNaming,practicing,restoreDraft;
        private string matchName="",libraryNote="",lastSave="";
        private Task<MatchEntry[]>? listing;
        private Task<RidgeWatch>? opening;
        // Only the desk thread changes this gate. A revoked read may outlive
        // the desk, but owns no native actor lease until a playback is adopted.
        private static Task readRetired=Task.CompletedTask;
        private bool listRequested;
        private string? preferredMatch;
        private bool CanSaveMatch => view is {Solo:true,Winner:-1,Tick:>0} && session?.CanSave==true &&
            adminPending==null && !adminNaming && watch==null;
        private bool ShowingWriteWarning => ReferenceEquals(shownWarning,message) && Time.unscaledTime<until;
        private string LibraryAlert => libraryNote.Length>0 ? libraryNote : ShowingWriteWarning ? message : "";
        private bool Listing => listRequested || listing!=null;
        private bool LibraryBusy => Listing || opening!=null;
        private MatchEntry? Highlighted => matchIndex>=0 && matchIndex<matches.Length ? matches[matchIndex] : null;

        private void NameMatch()
        {
            if(!CanSaveMatch) return;
            matchName="";
            matchNaming=true;
            dragging=false;
            painted=Sheet.None;
        }

        private string DefaultSaveName(DuelView v) =>
            (practicing ? "Practice · " : "") + NameOf(v.Own)+" · "+v.Layout.Code+" · "+ElapsedPlay(v.Tick);

        private void SaveMatch()
        {
            if(!CanSaveMatch || view==null || !PlannedNotice()) return;
            string title=matchName.Trim();
            session!.Save(title.Length==0 ? DefaultSaveName(view) : title, planning ? plans : null);
            matchName=lastSave="";
            matchNaming=false;
            painted=Sheet.None;
        }

        private void CloseLibrary()
        {
            matchNaming=libraryOpen=practicing=restoreDraft=false;
            continuedFrom=playingEntry=null;
            matchName=lastSave=libraryNote="";
            matches=Array.Empty<MatchEntry>();
            // Revoke publication immediately. Observe obsolete faults without
            // holding up play or joining a read at quit like a pending save.
            if (opening is { } replay)
                readRetired=replay.ContinueWith(static old=>
                {
                    if (old.IsCompletedSuccessfully) old.Result.ClosePlayback();
                    else _=old.Exception;
                },TaskScheduler.Default);
            else if (listing is { } list)
                readRetired=list.ContinueWith(static old=>{ _=old.Exception; },TaskScheduler.Default);
            listRequested=false;
            listing=null;
            opening=null;
            preferredMatch=null;
            painted=Sheet.None;
        }

        private void OpenLibrary(string? selectedId=null)
        {
            if(library==null || session!=null || watch!=null || opening!=null) return;
            boardOpen=false;
            libraryOpen=true;
            painted=Sheet.None;
            preferredMatch=selectedId;
            libraryNote="";
            // Reopens keep only the latest selection, never another worker
            // waiting on the same read or the previous host's final replay.
            if(listing==null) listRequested=true;
        }

        private void PollLibrary()
        {
            if(session!=null && session.SaveStatus.Length!=0 && lastSave!=session.SaveStatus)
            {
                lastSave=session.SaveStatus;
                Notice(lastSave);
            }
            if(!libraryOpen) return;
            try
            {
                if(listRequested)
                {
                    if(!readRetired.IsCompleted || retiring!=null) return;
                    listRequested=false;
                    listing=Task.Run(library!.List);
                    return;
                }
                if(listing?.IsCompleted==true)
                {
                    var completed=listing;
                    listing=null;
                    matches=completed.GetAwaiter().GetResult();
                    matchIndex=Math.Max(0,Array.FindIndex(matches,e=>e.Id==preferredMatch));
                    painted=Sheet.None;
                }
                if(opening?.IsCompleted==true)
                {
                    var completed=opening;
                    opening=null;
                    var playback=completed.GetAwaiter().GetResult();
                    playingEntry=Highlighted!;
                    watch=playback;
                    libraryOpen=false;
                    solo=false;
                    lastFrame=0;
                    matches=Array.Empty<MatchEntry>();
                    SwitchReport(playback.CanWatchAll ? RidgeWatch.All : 0);
                }
            }
            catch(Exception e)
            {
                if(watch!=null) { EndWatch(); view=null; libraryOpen=true; playingEntry=null; }
                libraryNote=MatchError(e);
                painted=Sheet.None;
            }
        }

        private static string MatchError(Exception error) => error switch
        {
            FileNotFoundException or DirectoryNotFoundException => "This match has moved. Refresh the list and choose another copy.",
            InvalidDataException => "Cannot open the match. "+error.Message,
            _ => "Could not read this match. Check the local files and refresh."
        };

        private void ReviewMatch(MatchEntry entry)
        {
            if(!libraryOpen || library==null || !entry.CanWatch || entry!=Highlighted || LibraryBusy) return;
            libraryNote="";
            var local=library;
            opening=Task.Run(()=>local.OpenWatch(entry.Id));
        }

        private void EnterPosition(MatchEntry entry,int tick=-1,long applied=-1)
        {
            bool practice=tick>=0;
            if(session!=null || library==null || LibraryBusy || !entry.CanWatch) return;
            if(practice)
            {
                if(watch==null || !watch.Playback || !watch.CanPractice || entry!=playingEntry || tick!=watch.Tick ||
                    applied!=watch.Applied || tick==0 || watch.Winner>=0) return;
            }
            else if(!libraryOpen || entry!=Highlighted || !entry.CanResume) return;
            try
            {
                // The helper rereads the original file, validating identity
                // and eligibility again before admitting the local seat.
                var next=new DuelSession(executable,entry.West,Arena.Ridge,true,"127.0.0.1",
                    library:library,resumeId:entry.Id,practiceTick:tick,practiceApplied:applied,reports:localSettings.Reports);
                Leave();
                session=next;
                solo=true;
                side=entry.West;
                continuedFrom=entry;
                restoreDraft=!practice;
                practicing=practice || entry.StartTick>0;
            }
            catch(Exception e)
            {
                if(watch!=null) { Leave(); OpenLibrary(entry.Id); }
                libraryNote=MatchError(e);
            }
        }

        private void AnnouncePosition(DuelView v)
        {
            if(restoreDraft && continuedFrom!=null && continuedFrom.Draft.Count!=0 && planning &&
                v.Paused && v.Tick==continuedFrom.EndTick)
            {
                plans.AddRange(continuedFrom.Draft);
                planPage=0;
                planVersion++;
                Notice($"Resumed paused · {plans.Count} pending · Review before pressing {Shortcut(RidgeKey.Plan)} to send");
                return;
            }
            string action=practicing ? "Solo practice" : "Resumed";
            Notice($"{action} · {NameOf(v.Own)} · {ElapsedPlay(v.Tick)} · Original kept in Saves & replays");
        }

        private bool LibraryInput(Vector2 pointer)
        {
            bool escape=keys.Down(RidgeKey.Cancel);
            if(matchNaming)
            {
                if(escape || !CanSaveMatch) { matchNaming=false; matchName=""; painted=Sheet.None; return true; }
                foreach(char c in Input.inputString)
                {
                    if(c=='\b')
                    {
                        if(matchName.Length!=0) matchName=matchName.Substring(0,matchName.Length-1);
                    }
                    else if(RidgePresets.ValidCharacter(c) && matchName.Length<RidgePresets.NameLength) matchName+=c;
                }
                if(keys.Down(RidgeKey.Confirm)) SaveMatch();
                else if(painted==Sheet.Save && Input.GetMouseButtonDown(0)) ui.Hit(pointer,true);
                return true;
            }
            if(libraryOpen)
            {
                if(escape) CloseLibrary();
                else if(painted==Sheet.Library && Input.GetMouseButtonDown(0)) ui.Hit(pointer,true);
                else if(!LibraryBusy && matches.Length!=0)
                {
                    int delta=keys.Down(RidgeKey.LibraryDown) ? 1 : keys.Down(RidgeKey.LibraryUp) ? -1 : 0;
                    if(delta!=0) SelectMatch(Mathf.Clamp(matchIndex+delta,0,matches.Length-1));
                }
                return true;
            }
            if(keys.Down(RidgeKey.Save) && CanSaveMatch)
            {
                SaveMatch();
                return true;
            }
            return false;
        }

        private void SelectMatch(int index)
        {
            if(!libraryOpen || LibraryBusy || index<0 || index>=matches.Length) return;
            matchIndex=index;
            libraryNote="";
            painted=Sheet.None;
        }

        private void DrawSaveMatch()
        {
            if(view==null) return;
            ui.Block(new Rect(0,0,ui.W,ui.H));
            float x=ui.W*.5f-293,y=ui.H*.5f-175;
            ui.Card(new Rect(x-30,y-12,646,374));
            ui.Label(x,y+16,practicing ? "SOLO  /  PRACTICE" : "SOLO  /  LOCAL SAVE",Mint,520);
            ui.Text(new Rect(x,y+45,586,52),"Save a new copy",31,White,true);
            ui.Text(new Rect(x,y+98,586,31),$"Type a name up to {RidgePresets.NameLength} characters or use the suggested title.",17,Quiet);
            ui.Fill(new Rect(x,y+140,586,56),Ink);
            ui.Fit(new Rect(x+14,y+140,558,56),matchName.Length==0 ? DefaultSaveName(view) : matchName+"│",20,White,true);
            ui.Text(new Rect(x,y+206,586,29),view.Paused ? "The game is paused. It will reopen paused." :
                "Play continues until you pause. Save takes the current position.",17,Amber);
            ui.Text(new Rect(x,y+237,586,29),$"Return through Saves & replays in the lobby. {Shortcut(RidgeKey.Save)} saves a quick copy.",16,Quiet);
            ui.Button(new Rect(x,y+283,282,48),"Cancel    Esc",()=>{ matchNaming=false; matchName=""; painted=Sheet.None; });
            ui.Button(new Rect(x+298,y+283,288,48),"Save    Return",SaveMatch,true,CanSaveMatch);
        }

        private static string MatchKind(MatchEntry e) => !e.CanWatch ? "Unavailable" :
            e.CanResume ? "Solo save" : !e.Solo ? "Replay" : e.StartTick>0 ? "Practice replay" : "Solo replay";

        private static string MatchTime(MatchEntry e) => e.CanWatch ?
            e.CreatedUtc.ToLocalTime().ToString("d MMM yyyy  ·  HH:mm:ss") : e.Id.Substring(0,8);

        // Titles can originate in older builds with a different entry limit.
        private string FittedTitle(string title,float width,int size)
        {
            if(ui.LabelWidth(title,size,true)<=width) return title;
            var cuts=System.Globalization.StringInfo.ParseCombiningCharacters(title);
            int lo=0,hi=cuts.Length;
            while(hi-lo>1)
            {
                int mid=(lo+hi)/2;
                if(ui.LabelWidth(title.Substring(0,cuts[mid])+"…",size,true)<=width) lo=mid;
                else hi=mid;
            }
            return title.Substring(0,cuts[lo])+"…";
        }

        private void DrawLibrary()
        {
            float x=(ui.W-1110)*.5f,y=(ui.H-630)*.5f;
            var full=new Rect(0,0,ui.W,ui.H);
            ui.Fill(full,new Color(.02f,.06f,.08f,.42f));
            ui.Block(full);
            ui.Card(new Rect(x-30,y-20,1170,676));
            ui.Label(x,y+3,"THE CROSSING    /    THIS MAC",Mint,490);
            ui.Text(new Rect(x-1,y+29,640,52),"Saves & replays",34,White,true);
            ui.Button(new Rect(x+815,y+17,130,43),"Refresh",()=>OpenLibrary(Highlighted?.Id),enabled:!LibraryBusy);
            ui.Button(new Rect(x+959,y+17,151,43),"Lobby   /   Esc",CloseLibrary);
            ui.Fill(new Rect(x,y+91,1110,1),Hair);
            if(!Listing && matches.Length>0)
            {
                int page=matchIndex/PageSize,startIndex=page*PageSize;
                for(int i=0;i<PageSize && startIndex+i<matches.Length;i++)
                {
                    int index=startIndex+i;
                    var entry=matches[index];
                    var row=new Rect(x,y+109+i*73,629,69);
                    var color=ui.Cell(row,()=>
                    {
                        if(index<matches.Length && matches[index]==entry) SelectMatch(index);
                    },!LibraryBusy,index==matchIndex,binding:new HudTarget(index,recording:entry.Id));
                    ui.Text(new Rect(x+15,row.y+5,450,32),FittedTitle(entry.Title,450,19),19,color,true);
                    ui.Text(new Rect(x+15,row.y+34,450,26),MatchTime(entry),15,Quiet);
                    ui.Fit(new Rect(x+452,row.y+5,162,32),MatchKind(entry),16,
                        entry.CanWatch ? Mint : Amber,true,TextAnchor.MiddleRight);
                    if(entry.CanWatch) ui.Text(new Rect(x+461,row.y+34,153,26),ElapsedPlay(entry.EndTick),15,
                        White,false,TextAnchor.MiddleRight,true);
                }
                ui.Fill(new Rect(x+650,y+112,1,428),Hair);
                DrawMatchSummary(Highlighted!,x+676,y+109);
                int previous=startIndex-PageSize,next=startIndex+PageSize;
                ui.Button(new Rect(x,y+558,120,40),"Previous",()=>SelectMatch(previous),enabled:previous>=0 && !LibraryBusy,
                    binding:new HudTarget(previous,recording:previous>=0 ? matches[previous].Id : null));
                ui.Text(new Rect(x+125,y+558,380,40),$"{page+1}  /  {(matches.Length+PageSize-1)/PageSize}",16,Quiet,
                    false,TextAnchor.MiddleCenter);
                ui.Button(new Rect(x+509,y+558,120,40),"Next",()=>SelectMatch(next),
                    enabled:next<matches.Length && !LibraryBusy,
                    binding:new HudTarget(next,recording:next<matches.Length ? matches[next].Id : null));
            }
            else
            {
                const TextAnchor centre=TextAnchor.MiddleCenter;
                ui.Text(new Rect(x,y+231,1110,50),Listing ? "Opening your matches…" :
                    libraryNote.Length>0 ? "Library unavailable" : "Your matches will appear here",26,White,true,centre);
                if(!Listing && libraryNote.Length==0)
                    ui.Text(new Rect(x,y+300,1110,88),
                        $"In solo play, {Shortcut(RidgeKey.Save)} makes a quick save. To name a save, press {Shortcut(RidgeKey.Admin)} and choose Name save…\n"+
                        "Finished solo games, hosted matches and AI games you watch to the end are added automatically.",
                        18,Quiet,false,centre);
            }
            string alert=LibraryAlert;
            ui.Fit(new Rect(x,y+608,1110,32),alert.Length>0 ? alert :
                "Local copies stay on this Mac. Saving again always creates a separate entry.",16,alert.Length>0 ? Amber : Quiet);
        }

        private static string MatchResult(int winner) =>
            winner==RidgeOutcome.Playing ? "In progress" : winner==RidgeOutcome.Draw ? "Draw" :
            $"Player {winner+1} won";

        private void DrawMatchSummary(MatchEntry entry,float x,float y)
        {
            ui.Label(x,y+8,MatchKind(entry).ToUpperInvariant(),entry.CanWatch ? Mint : Amber,434);
            ui.Text(new Rect(x,y+35,434,44),FittedTitle(entry.Title,434,22),22,White,true);
            ui.Text(new Rect(x,y+80,434,30),MatchTime(entry),16,Quiet);
            if(!entry.CanWatch)
            {
                ui.Fit(new Rect(x,y+134,434,62),entry.Error.Replace(". ",".\n"),17,Amber,true);
                ui.Text(new Rect(x,y+202,434,68),"This copy is still on disk.\nChoose another match or refresh the list.",17,White);
                return;
            }
            void Row(int offset,string key,string value)
            {
                ui.Text(new Rect(x,y+offset,128,35),key,16,Quiet);
                ui.Fit(new Rect(x+129,y+offset,305,35),value,17,White,true,TextAnchor.MiddleRight);
            }
            Row(129,"Map","Ridge "+entry.Board);
            if(entry.Paired) Row(166,"Player 1",NameOf(entry.West));
            else Row(166,"Players",entry.SeatCount.ToString());
            Row(203,"Play time",ElapsedPlay(entry.EndTick)+"  ·  Tick "+entry.EndTick.ToString("N0"));
            Row(240,"Result",entry.Draft.Count>0 ? $"Paused · {entry.Draft.Count} pending" :
                MatchResult(entry.Winner));
            ui.Text(new Rect(x,y+292,434,54),entry.CanResume ?
                "Resume solo play or review earlier orders.\nTry a different decision from any playable tick." :
                entry.Paired ? "Watch the match, then choose Practice to\nplay as Player 1 against the AI." : "Watch the recorded match.",16,Quiet);
            var recording=new HudTarget(entry.EndTick,recording:entry.Id);
            if(entry.CanResume)
                ui.Button(new Rect(x,y+362,204,53),"Resume solo",()=>EnterPosition(entry),true,!LibraryBusy,binding:recording);
            ui.Button(new Rect(x+(entry.CanResume ? 216 : 0),y+362,entry.CanResume ? 218 : 434,53),
                opening!=null ? "Opening…" : "Watch replay",()=>ReviewMatch(entry),!entry.CanResume,!LibraryBusy,binding:recording);
        }
    }
}
