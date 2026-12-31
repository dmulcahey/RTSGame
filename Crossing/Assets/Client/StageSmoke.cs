#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    // Private test cameras use the current public survey, including live cuts.
    // The ordinary player camera never consults this search.
    internal static class SurveyShots
    {
        // A 24 m square at the centre of the normal 65 m command view.
        // Count retained crowns and actual water, not habitat predictions.
        internal const int Step=3*RidgeMap.ReliefPitch;
        internal static (int Crowns,int Water,int Dry) Footprint(RidgeMap map,int x,int y)
        {
            int crowns=0,water=0,dry=0;
            for(int i=-2;i<=2;i++)
            for(int j=-2;j<=2;j++)
            {
                int u=x+i*Step,v=y+j*Step;
                if(!map.Contains(u,v)) continue;
                if(map.Coast.Wet(u,v) || map.TributaryWet(u,v)) { water++; continue; }
                dry++;
                if(map.Overhead(u,v)!=RidgeMap.Canopy.Open) crowns++;
            }
            return (crowns,water,dry);
        }

        // Follow a real stand to a nearby two-sided waterline. A point on
        // the shore must have a dry approach and open water on this draw.
        internal static ((int X,int Y) Grove,(int X,int Y) Shore) Route(RidgeMap map)
        {
            long shortest=long.MaxValue;
            (int X,int Y) grove=default,shore=default;
            void Consider(int x,int y)
            {
                if(!map.Contains(x,y,2*Step) || map.Coast.Wet(x,y) || map.TributaryWet(x,y) ||
                    map.Overhead(x,y)==RidgeMap.Canopy.Open) return;
                var stand=Footprint(map,x,y);
                if(stand.Crowns<5 || stand.Dry<18) return;
                void Waterline(ShoreSite at)
                {
                    long dx=x-at.X,dy=y-at.Y;
                    long distance=dx*dx+dy*dy;
                    if(distance<64L*Step*Step || distance>=shortest) return;
                    var front=at.At(Step);
                    var back=at.At(-Step);
                    if(!map.Coast.Wet(front.X,front.Y) || !map.Coast.Dry(back.X,back.Y,0,0) ||
                        map.TributaryWet(back.X,back.Y)) return;
                    var beach=Footprint(map,at.X,at.Y);
                    if(beach.Dry<5 || beach.Water<5) return;
                    shortest=distance;
                    grove=(x,y);
                    shore=(at.X,at.Y);
                }
                foreach(var edge in map.Coast.Shores)
                {
                    if((uint)edge.Region>=RidgeMap.Banks) continue;
                    int along=(y-edge.Y)*edge.DX-(x-edge.X)*edge.DY;
                    Waterline(edge.At(Math.Clamp(along,0,edge.Length)));
                }
                // Natural oblique banks can be the entire coastline. Discard
                // distant boxes before projecting onto the actual dry lip.
                var cuts=map.Coast.Cuts;
                for(int i=0;i<cuts.Length;i++)
                {
                    ref readonly var cut=ref cuts[i];
                    if((uint)cut.Region>=RidgeMap.Banks) continue;
                    var b=cut.Bounds;
                    long dx=x-Math.Clamp(x,b.L,b.R),dy=y-Math.Clamp(y,b.T,b.B);
                    if(dx*dx+dy*dy<shortest) Waterline(map.Coast.ProjectCut(i,x,y));
                }
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int n=0;n<map.GroveCount;n++)
            foreach(var body in map.GroveBodies(bank,n)) Consider(body.X,body.Y);
            // Include highland trees beyond the harvestable stands. Sample
            // in stable survey order with no simulation or renderer RNG.
            int index=0;
            foreach(var root in map.HighlandForest())
                if((index++&127)==0 && map.StandingTree(root.X,root.Y)) Consider(root.X,root.Y);
            if(shortest==long.MaxValue)
                throw new InvalidOperationException($"No measured woodland and shore pair on {map.Code}.");
            return (grove,shore);
        }
    }

    internal sealed partial class DuelDesk
    {
        internal static bool StageRequested(string[] args) =>
#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
            Application.isBatchMode && Array.IndexOf(args,"-crossing-stage-smoke")>=0;
#else
            false;
#endif

#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
        private static void RequireStage(bool valid,string step)
        {
            if (!valid) throw new InvalidOperationException("Stage smoke failed at "+step);
        }

        // Repeat entropy only. The current signed generator and live desk
        // still own the survey, occupancy, workload and clock.
        private static void StageDiagnosticRepeat(string[] args,string? prior)
        {
            var draws=prior?.Split(',');
            RequireStage(args.Count(a=>a=="-crossing-stage-repeat")==1 && draws is { Length: 2 } &&
                draws.All(s=>int.TryParse(s,out int value) &&
                    s==value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "diagnostic Watch needs both recorded draws");
        }

        // No supplied profile, match file, commands or opponent information.
        // The launcher owns a one-use empty home in the private temporary tree.
        partial void PrepareStage(string[] args,ref string? isolated)
        {
            if (!StageRequested(args)) return;
            try
            {
                string home=Environment.GetEnvironmentVariable("HOME") ?? "";
                string root=Path.GetDirectoryName(home) ?? "";
                RequireStage(Path.GetDirectoryName(root)=="/private/tmp" &&
                    Path.GetFileName(root).StartsWith("crossing-stage-",StringComparison.Ordinal) &&
                    Path.GetFileName(home)=="home" && Path.GetFullPath(home)==home &&
                    home==Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") &&
                    home==Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") &&
                    (File.GetAttributes(root)&FileAttributes.ReparsePoint)==0 &&
                    (File.GetAttributes(home)&FileAttributes.ReparsePoint)==0,"isolated home");
                isolated=Path.Combine(home,"Stage");
                RequireStage(!Directory.EnumerateFileSystemEntries(home).Contains(isolated,StringComparer.OrdinalIgnoreCase),"fresh profile");
                Directory.CreateDirectory(isolated);
                RequireStage(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal,"Metal");
                bool menu=Array.IndexOf(args,"-crossing-stage-menu")>=0;
                bool play=Array.IndexOf(args,"-crossing-stage-solo")>=0;
                bool hosting=Array.IndexOf(args,"-crossing-stage-host")>=0;
                RequireStage(!(play && menu) && (!hosting || (!play && !menu)),"choose a single Stage route");
                Vector2Int live=default;
                bool supply=Array.IndexOf(args,"-crossing-stage-supply")>=0;
                bool realtime=Array.IndexOf(args,"-crossing-stage-realtime")>=0;
                stageCompact=Array.IndexOf(args,"-crossing-stage-compact")>=0;
                bool repeat=Array.IndexOf(args,"-crossing-stage-repeat")>=0;
                RequireStage(!repeat || menu && realtime && !stageCompact,"diagnostic repeat requires real-time Watch");
                RequireStage(!stageCompact || menu && realtime &&
                    args.Count(a=>a=="-crossing-stage-compact")==1,"Compact requires fresh real-time Watch");
                RequireStage(!supply || play && !realtime && args.Count(a=>a=="-crossing-stage-supply")==1,
                    "supply requires ordinary fresh Solo");
                if (realtime || supply)
                {
                    int Size(string flag)
                    {
                        int index=Array.IndexOf(args,flag);
                        return index>=0 && index==Array.LastIndexOf(args,flag) && index+1<args.Length &&
                            int.TryParse(args[index+1],out int value) ? value : 0;
                    }
                    live=new Vector2Int(Size("-screen-width"),Size("-screen-height"));
                    string? prior=Environment.GetEnvironmentVariable("CROSSING_STAGE_DRAWS");
                    if(repeat) StageDiagnosticRepeat(args,prior);
                    RequireStage((menu || play) && repeat==(prior!=null) &&
                        (supply ? live==new Vector2Int(1920,1080) :
                          live==new Vector2Int(3472,2266) || live==new Vector2Int(4128,2586)) &&
                        !args.Any(a=>a is "-noaudio" or "-disable-audio" or "-job-worker-count"),
                        "real-time route, workers, audio and bounded display");
                }
                StartCoroutine(CheckStage(menu || play || hosting ? isolated : null,play,hosting,live,supply));
            }
            catch (Exception error) { Debug.LogException(error); Application.Quit(2); throw; }
        }

        private int retiredHosts;

        private IEnumerator CheckStage(string? menu,bool play,bool hosting,Vector2Int live,bool supply)
        {
            yield return null; // Let Open initialize the ordinary desk first.
            var run=menu==null ? StageMatch() : StageMenu(menu,play,hosting,live,supply);
            using var cleanup=run as IDisposable;
            // The save and recovery exercise opens two real local servers,
            // then verifies the private history and late library readers.
            // Allow additional time only after each successful retirement.
            if(supply)supplyStarted=Time.realtimeSinceStartupAsDouble;
            double deadline=supply ? supplyStarted+SupplyActiveSeconds : Time.realtimeSinceStartupAsDouble+120;
            int retired=retiredHosts;
            while (true)
            {
                bool more;
                try
                {
                    if (menu==null && retiredHosts>retired)
                    {
                        retired=retiredHosts;
                        // Each link retains its own connection deadline.
                        // This allowance covers the extra save and list work.
                        const double librarySecondsPerRetirement=30;
                        deadline+=librarySecondsPerRetirement;
                        Debug.Log($"Stage host retired {retired} at {Time.realtimeSinceStartupAsDouble:F1}s");
                    }
                    if (Time.realtimeSinceStartupAsDouble>deadline)
                        throw new TimeoutException($"Stage tick={view?.Tick} orders={decided}/{submitted} "+
                            $"status={session?.Link?.Status} save={session?.SaveStatus} retired={retiredHosts} "+
                            $"sheet={CurrentSheet()} busy={LibraryBusy} pending={pendingWarning!=null} draining={retiring!=null}");
                    if ((play || hosting) && session!=null) RequireStage(PollSession(session),"player link "+message);
                    more=run.MoveNext();
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                    Application.Quit(2);
                    yield break;
                }
                if (!more) break;
                yield return null;
            }
            Application.Quit(0);
        }

        private IEnumerable StageOrder(Directive order,RidgeOrderStage expected=RidgeOrderStage.Accepted)
        {
            RequireStage(Send(order),"submit "+order.Action);
            long sequence=submitted;
            while (decided<sequence)
            {
                RequireStage(session!=null,"await "+order.Action+" "+message);
                yield return null;
            }
            var receipt=receipts.Single(r=>r.Sequence==sequence);
            RequireStage(receipt.Order.Action==order.Action && receipt.Result.Stage==expected,
                order.Action+" "+receipt.Result.Stage+" "+receipt.Result.Reason);
        }

        private IEnumerable StageReturn(string? id=null)
        {
            Leave();
            var stop=retiring ?? throw new InvalidOperationException("No retiring stage session");
            // Hold the writer fence even if this host has already finished.
            // Never yield with the gate held. Quit joins retiring on this thread.
            var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Retire(gate.Task);
                OpenLibrary(id);
                PollLibrary();
                RequireStage(readRetired.IsCompleted && retiring is {IsCompleted:false} &&
                    libraryOpen && listRequested && listing==null && opening==null && matches.Length==0,
                    "library started before host retirement");
            }
            finally { gate.TrySetResult(true); }
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            retiredHosts++;
            while (LibraryBusy) yield return null;
            RequireStage(retiring==null && matches.Length==1 && Highlighted?.CanResume==true &&
                (id==null || Highlighted.Id==id),"save list "+libraryNote);
        }

        // Stage only the handoff after a real private read. A late completion
        // must never publish a replay, an error or a selection into a new menu.
        private static async Task<T> HoldRead<T>(Task<T> source,Task release,Action<T>? discard=null)
        {
            var value=await source.ConfigureAwait(false);
            try { await release.ConfigureAwait(false); }
            catch
            {
                discard?.Invoke(value);
                throw;
            }
            return value;
        }

        private IEnumerable StageLibraryPressure(string id)
        {
            foreach(var outcome in new[]{TaskStatus.RanToCompletion,TaskStatus.Faulted,TaskStatus.Canceled})
            {
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task source,held;
                if(outcome==TaskStatus.Canceled)
                {
                    OpenLibrary(id);
                    PollLibrary();
                    var list=listing ?? throw new InvalidOperationException("Missing refresh");
                    source=list;
                    held=listing=HoldRead(list,release.Task);
                }
                else
                {
                    ReviewMatch(Highlighted!);
                    var read=opening ?? throw new InvalidOperationException("Missing replay read");
                    source=read;
                    held=opening=HoldRead(read,release.Task,static result=>result.ClosePlayback());
                }
                CloseLibrary();
                var drain=readRetired;
                RequireStage(!libraryOpen && !LibraryBusy && !drain.IsCompleted,"immediate read revocation");
                while(!source.IsCompleted) yield return null;
                source.GetAwaiter().GetResult();
                // Closing while waiting must not queue another read or a
                // chain of waiters. Keep only the final requested selection.
                for(int i=0;i<3;i++)
                {
                    OpenLibrary();
                    PollLibrary();
                    RequireStage(LibraryBusy && listing==null && opening==null && readRetired==drain &&
                        !drain.IsCompleted && watch==null,"single held reader");
                    CloseLibrary();
                }
                OpenLibrary();
                OpenLibrary(id);
                if(outcome==TaskStatus.Canceled) release.SetCanceled();
                else if(outcome==TaskStatus.Faulted) release.SetException(new InvalidDataException("Staged late read"));
                else release.SetResult(true);
                while(LibraryBusy) yield return null;
                RequireStage(held.Status==outcome && drain.Status==TaskStatus.RanToCompletion &&
                    libraryOpen && watch==null && actorOwner.Storage==null && libraryNote.Length==0 &&
                    preferredMatch==id && Highlighted?.Id==id,"read recovery "+outcome);
            }
        }

        private int[]? menuDraws;
        private int menuDraw;
        private bool repeatDraws;
        private bool stageCompact;

        // This companion uses the same visible controls as a player. The
        // ordinary Watch check leaves the Map panel closed and board unset.
        private void StageCompact(Action<float,float,string> press)
        {
            RequireStage(!boardOpen && board==null && menuDraw==0,"empty map selection");
            press(ui.W-248,-58,"Map hit");
            RequireStage(boardOpen && board==null && menuDraw==0,"Map opened");
            press(168,-88,"Compact hit");
            var chosen=board ?? throw new InvalidOperationException("Compact roll failed. "+boardNote);
            RequireStage(menuDraw==1 && chosen.Span==RidgeMap.CompactInset,"fresh Compact map");
            press(296,284,"Map Done hit");
            RequireStage(!boardOpen && ReferenceEquals(chosen,board) && menuDraw==1,"Compact selection retained");
            Debug.Log($"Stage compact selected board={chosen.Code} stamp={chosen.SurveyStamp:X16}");
        }

        partial void StageDraw(ref int value)
        {
            if (menuDraws==null) return;
            RequireStage(menuDraw<menuDraws.Length,"unexpected random roll");
            if (repeatDraws) value=menuDraws[menuDraw];
            else menuDraws[menuDraw]=value;
            menuDraw++;
        }

        // Check the opening before time advances. A later breach legitimately
        // leaves two shorter sections on the observing seat's map.
        private static bool StageCrossing(RidgeMap map,RidgeMap fresh)
        {
            if(map.SpanCount!=fresh.SpanCount || map.PublicCount!=fresh.PublicCount ||
                map.OpenMask!=fresh.PublicMask || map.BuiltMask!=fresh.PublicMask ||
                map.NorthOutletHalf!=fresh.NorthOutletHalf || map.SouthOutletHalf!=fresh.SouthOutletHalf ||
                map.TidalSpans.Length!=fresh.TidalSpans.Length) return false;
            for(int i=0;i<map.TidalSpans.Length;i++)
                if(!map.TidalSpans[i].Equals(fresh.TidalSpans[i])) return false;
            for(int i=0;i<map.SpanCount;i++)
            {
                ref readonly var deck=ref map.Spans[i];
                if(!deck.Equals(fresh.Spans[i]) || deck.X>=deck.TX || deck.HalfWidth<=0 ||
                    map.BridgeAnchor(i,0)!=(deck.X,deck.Y) || map.BridgeAnchor(i,1)!=(deck.TX,deck.TY) ||
                    map.Open(i)!=map.PublicSpan(i))return false;
                if(!map.PublicSpan(i))continue;
                int records=0;
                foreach(ref readonly var row in map.TidalSpans)
                    if(map.DeckSection(row)==i)
                    {
                        if(!row.Equals(deck))return false;
                        records++;
                    }
                int mid=map.SpanX(i),y=(int)Math.Round(map.SpanYAt(i,mid));
                if(records!=1 || map.SpanHalfLength(i)<=map.GapHalf(i) ||
                    !map.TidalSupport(mid,y,out int q) || q!=map.SpanDeckHeight(i,mid))return false;
                for(int end=0;end<2;end++)
                {
                    var seat=map.BridgeAnchor(i,end);
                    if(map.Grade(seat.X,seat.Y)!=map.SpanDeckHeight(i,seat.X) ||
                        map.Grade(seat.X,seat.Y)<=RidgeCoast.Water || map.RiverWet(seat.X,seat.Y))return false;
                }
            }
            return true;
        }

        private static (int Left,int Right) StageGeometry(RidgeMap map,int seed,int cover,bool compact=false)
        {
            // Roll independently of the menu. Neither the reference nor its
            // geometry enters the match, its settings or its camera choices.
            var fresh=RidgeMap.Generate(seed,compact,cover);
            var dimensions=RidgeMap.SurveyDimensions(compact);
            // Neither of these controls builds terrain. A changed seed must
            // not authenticate this map, even if both generation calls agree.
            bool direct=map.MatchesDraw(seed,compact,cover) && !map.MatchesDraw(seed^1,compact,cover)
                && !map.MatchesDraw(seed,!compact,cover);
            int invalidCover=RidgeConfig.Setting(RidgeConfig.CoverIndex).Max+1;
            bool refused=!RidgeMap.TryRollBoard(seed,compact,invalidCover,fresh,out var prior) &&
                ReferenceEquals(prior,fresh);
            bool playable=map.Playable(RidgeConfig.Standard);
            bool same=map.SameSurvey(fresh) && map.Tributaries.Length==fresh.Tributaries.Length &&
                map.CliffWalls.Length==fresh.CliffWalls.Length;
            // Public plans can agree while a changed forest moves a
            // founding pad or prospect. Exact deposits belong to the match.
            bool sameLots=map.AutomaticDistricts && map.Homelands.SequenceEqual(fresh.Homelands) &&
                map.ActivePads==fresh.ActivePads &&
                map.FoundingSites==fresh.FoundingSites && map.SiteTotal==fresh.SiteTotal &&
                Enumerable.Range(0,map.ActivePads).All(i=>map.Pad(i)==fresh.Pad(i)) &&
                Enumerable.Range(0,map.SiteTotal).All(i=>map.DepositClass(i)==fresh.DepositClass(i) &&
                    map.ProspectArea(i)==fresh.ProspectArea(i));
            bool sameRoots=map.HighlandForest().SequenceEqual(fresh.HighlandForest());
            bool sameCrossing=StageCrossing(map,fresh);
            int main=0,left=0,right=0;
            foreach(var reach in map.Tributaries)
                if(reach.Group==RidgeMap.MainReach && reach.High>reach.Low) main++;
            for(int y=map.MainY-RidgeMap.DrainageStart;y>=map.ShelfTop;y-=RidgeMap.ReliefPitch)
            {
                int x=map.MainCourse(y);
                same&=x==fresh.MainCourse(y) && map.Grade(x,y)==fresh.Grade(x,y);
                if (!map.TributaryWet(x,y)) continue;
                left=Math.Min(left,x-RidgeLayout.OriginX);
                right=Math.Max(right,x-RidgeLayout.OriginX);
            }
            int drift=Math.Max(-left,right);
            Debug.Log($"Stage geometry marginMm={map.Margin} topMm={map.Top} bottomMm={map.Bottom} "+
                $"expectedWidth={dimensions.Width} expectedHeight={dimensions.Height} expectedBoard={fresh.Code} expectedStamp={fresh.SurveyStamp:X16} "+
                $"directDraw={direct} rejectInvalid={refused} playable={playable} "+
                $"sameSurvey={same} sameLots={sameLots} sameRoots={sameRoots} sameCrossing={sameCrossing} expanded={map.Expanded} rich={map.Rich} freePlacement={map.FreePlacement} "+
                $"mainReaches={main} channelDriftMm={drift} cliffWalls={map.CliffWalls.Length}");
            RequireStage(map.FreePlacement && direct && refused && playable && same && sameLots && sameRoots && sameCrossing &&
                map.Blueprint().StartsWith(
                RidgeMap.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)+",",StringComparison.Ordinal) &&
                map.Width==dimensions.Width && map.Height==dimensions.Height &&
                map.Coast.Right-map.Coast.Left==2*map.Margin && map.Coast.Bottom-map.Coast.Top==map.Bottom-map.Top &&
                main>0 && drift>0 && map.CliffWalls.Length>0,"fresh catchment geometry");
            return (left,right);
        }

        // Check the submitted lens, not its requested destination. This
        // measures terrain sight and framing, never proof of visible pixels.
        private static void StageSubject(RidgeMap map,Camera lens,string subject,(int X,int Y) at,int frame)
        {
            int crowns=0,wet=0,dry=0;
            var eye=lens.transform.position;
            for(int i=-2;i<=2;i++)
            for(int j=-2;j<=2;j++)
            {
                int x=at.X+i*SurveyShots.Step,y=at.Y+j*SurveyShots.Step;
                if(!map.Contains(x,y)) continue;
                bool water=map.Coast.Wet(x,y) || map.TributaryWet(x,y);
                bool crown=!water && map.Overhead(x,y)!=RidgeMap.Canopy.Open;
                var point=RidgeField.World(x,y,map.Station);
                int surface=water ? RidgeCoast.Water : map.Grade(x,y);
                point.y=(surface+(crown ? map.CanopyHeight/2 : 0))*.001f;
                var screen=lens.WorldToViewportPoint(point);
                if(!StageFramed(lens,point) || screen.x<.1f || screen.x>.9f || screen.y<.1f || screen.y>.9f)
                    continue;
                int steps=Mathf.CeilToInt(Vector3.Distance(eye,point)*1000/RidgeMap.ReliefPitch);
                bool blocked=false;
                for(int k=1;k<steps;k++)
                {
                    var p=Vector3.Lerp(eye,point,(float)k/steps);
                    int u=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                    int v=map.MainY-Mathf.RoundToInt(p.z*1000);
                    if(map.Contains(u,v) && map.Grade(u,v)>p.y*1000) { blocked=true; break; }
                }
                if(blocked) continue;
                if(crown) crowns++;
                if(water) wet++;
                else dry++;
            }
            Debug.Log($"Stage {subject} frame={frame} at={at.X},{at.Y} crowns={crowns} water={wet} dry={dry} pixels=unknown");
        }

        // Sample the actual interior on both banks. The pre-relief shelf
        // changed across the river but stayed flat along every column.
        private static (int X,int Y) StageApproach(RidgeMap map,out bool relief)
        {
            var coast=map.Coast;
            int along=int.MaxValue,across=int.MaxValue;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int dx=0,dy=0;
                const int step=4*RidgeMap.ReliefPitch;
                for (int r=map.NearEdge;r<=map.FarEdge-step;r+=step)
                for (int n=RidgeMap.ShelfEntry;n<=map.NorthEnd-step;n+=step)
                {
                    var a=map.SurveyPoint(bank,r,n);
                    var b=map.SurveyPoint(bank,r+step,n+step);
                    int h=map.Grade(a.X,a.Y);
                    dx=Math.Max(dx,Math.Abs(h-map.Grade(b.X,a.Y)));
                    dy=Math.Max(dy,Math.Abs(h-map.Grade(a.X,b.Y)));
                }
                along=Math.Min(along,dy);
                across=Math.Min(across,dx);
            }
            // Use a real dry foreshore crest on this survey. The westernmost
            // berth can be on another arm of the coast entirely.
            (int X,int Y) site=default;
            int rise=0;
            void Measure((int X,int Y) peak)
            {
                if(!coast.Dry(peak.X,peak.Y,0,0) || map.TributaryWet(peak.X,peak.Y)) return;
                int h=coast.RockRise(peak.X,peak.Y);
                if(h>rise) { rise=h; site=peak; }
            }
            foreach(var peak in coast.OutcropPeaks) Measure(peak);
            for(int bank=0;bank<RidgeMap.Banks;bank++) Measure(coast.SpurPeak(bank));
            bool dry=rise>0 && coast.Dry(site.X,site.Y,0,0) && !map.TributaryWet(site.X,site.Y);
            Debug.Log($"Stage landform acrossMm={across} alongMm={along} shoreRiseMm={rise} dry={dry} approach={site.X},{site.Y}");
            relief=across>0 && along>0 && rise>0 && dry;
            RequireStage(relief,"surveyed hills and shore");
            return site;
        }

        private static Contact StageGuard(DuelView report)
        {
            // Follow a real deployed patrol with the strongest local slope.
            // Never move a unit, draw from hidden state or assume an actor ID.
            Contact? guard=null;
            int best=-1;
            var map=report.Layout;
            foreach (var actor in report.Contacts)
            {
                if (actor.Kind!=Hull.Patrol || actor.Health<=0) continue;
                int x=actor.X,y=actor.Y;
                const int step=RidgeMap.ReliefPitch;
                int slope=Math.Abs(map.Grade(x+step,y)-map.Grade(x-step,y))+
                    Math.Abs(map.Grade(x,y+step)-map.Grade(x,y-step));
                if (slope>best) { best=slope; guard=actor; }
            }
            return guard ?? throw new InvalidOperationException("No live patrol to inspect");
        }

        private static bool StageFramed(Camera lens,Vector3 point)
        {
            var at=lens.WorldToViewportPoint(point);
            return at.z>lens.nearClipPlane && at.z<lens.farClipPlane &&
                at.x>0 && at.x<1 && at.y>0 && at.y<1;
        }

        private static void StageOverview(Camera lens,RidgeMap map)
        {
            foreach (int x in new[]{RidgeLayout.OriginX-map.Margin,RidgeLayout.OriginX+map.Margin})
            foreach (int y in new[]{map.Top,map.Bottom})
            {
                var corner=RidgeField.World(x,y,map.Station);
                corner.y=map.Grade(x,y)*.001f;
                RequireStage(StageFramed(lens,corner),"full survey in overview");
            }
        }

        // Read the live renderer and its survey-bound materials after the
        // ordinary camera submission. A correct map label alone is insufficient.
        private void StageTerrain(RidgeMap map,Camera lens,(int Left,int Right) reach)
        {
            bool Active(MeshRenderer renderer)=>renderer.enabled && !renderer.forceRenderingOff &&
                renderer.shadowCastingMode!=ShadowCastingMode.ShadowsOnly &&
                renderer.sharedMaterial && renderer.sharedMaterial.shader.isSupported &&
                renderer.gameObject.activeInHierarchy && (lens.cullingMask & (1<<renderer.gameObject.layer))!=0;
            // Inspect the bound visual mesh, including any live apron cut.
            // Both surfaces upload a single triangle submesh without CPU readback.
            static uint SurfaceIndices(Mesh surface,string name)
            {
                if (!surface || surface.name!=name || surface.subMeshCount!=1 ||
                    surface.GetTopology(0)!=MeshTopology.Triangles)
                    throw new InvalidOperationException("Missing triangle surface "+name);
                uint indices=surface.GetIndexCount(0);
                RequireStage(surface.vertexCount>=3 && indices>=3 && indices%3==0,
                    $"{name} vertices={surface.vertexCount} indices={indices}");
                return indices;
            }
            var renderers=GetComponentsInChildren<MeshRenderer>();
            var shore=renderers.Single(r=>r.name=="Tidal approaches and waterline strata" && Active(r));
            var mesh=shore.GetComponent<MeshFilter>().sharedMesh;
            uint bankIndices=SurfaceIndices(mesh,shore.name);
            var ground=shore.sharedMaterial ?? throw new InvalidOperationException("Missing bank material");
            RequireStage(ground.name=="Basalt" && ground.HasProperty("_BankFloor") &&
                ground.GetFloat("_Surface")==1 && ground.GetFloat("_FlushDeck")>.5f,
                "active bank surface");
            var area=ground.GetVector("_BankArea");
            int bankWidth=Mathf.RoundToInt(area.z*1000);
            bool floor=ground.GetTexture("_BankFloor") is Texture2D atlas && atlas.width>1 && atlas.height>1 &&
                bankWidth==map.Coast.Right-map.Coast.Left && area.w>0 &&
                Mathf.RoundToInt(area.x*1000)==map.Coast.Left-RidgeLayout.OriginX &&
                Mathf.RoundToInt(area.y*1000)==map.MainY-map.Coast.Bottom;
            static bool Bound(Material material,string slot,string asset)=>
                material.GetTexture(slot) is Texture value && value==Resources.Load<Texture2D>("Valley/"+asset);
            bool litter=ground.GetFloat("_LitterMetres")>0 && Bound(ground,"_Litter","BankLitter") &&
                Bound(ground,"_LitterResponse","BankLitterResponse");
            bool ballast=ground.GetFloat("_BallastMetres")>0 && Bound(ground,"_Ballast","BankBallast") &&
                Bound(ground,"_BallastResponse","BankBallastResponse");
            bool loam=ground.GetFloat("_LoamMetres")>0 && Bound(ground,"_Loam","BankLoam") &&
                Bound(ground,"_LoamResponse","BankLoamResponse");
            bool track=ground.GetFloat("_TrackBedMetres")>0 && Bound(ground,"_TrackBed","BankTrackBed") &&
                Bound(ground,"_TrackBedResponse","BankTrackBedResponse");
            Debug.Log($"Stage ground floor={floor} litter={litter} ballast={ballast} loam={loam} track={track} shader={ground.shader.name}");
            bool habitat=ground.GetFloat("_Cultivated")>.5f && ground.GetFloat("_ParcelDepth")>0 &&
                ground.GetTexture("_Parcels") is Texture2D parcels && parcels.width>1 && parcels.height>1 &&
                ground.GetTexture("_Habitat") is Texture2D roots && roots.width>1 && roots.height>1 &&
                roots!=parcels && ground.GetFloat("_CanopyMix")>0 && Bound(ground,"_Canopy","Canopy");
            bool heights=Bound(ground,"_StoneHeight","rock_face_03_Displacement") &&
                Bound(ground,"_SoilHeight","rocky_terrain_02_Displacement") &&
                Bound(ground,"_AsphaltHeight","worn_asphalt_Displacement");
            var valley=ridge!.Valley;
            var trees=valley.CampusFoliage;
            bool foliage=trees.GetFloat("_FlushDeck")>.5f && trees.GetFloat("_LitterMetres")>0 &&
                Bound(trees,"_BranchMap","Grove") && Bound(trees,"_BranchBump","Grove_nor_gl") &&
                Bound(trees,"_FrondMap","Understory") && Bound(trees,"_FrondBump","Understory_nor_gl") &&
                Bound(trees,"_Bark","pine_tree_01_bark_diff_1k") && Bound(trees,"_BarkBump","pine_tree_01_bark_nor_gl_1k");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                bool planted=false;
                for(int i=0;i<map.GroveCount && !planted;i++)
                {
                    var grove=map.Grove(bank,i);
                    var near=RidgeField.World(grove.X,grove.Y,map.Station);
                    planted=valley.TryGroveTrunk(RidgeFeature.Grove(bank,i),near,out _,out float height) && height>0;
                }
                foliage&=planted;
            }
            // The fixed wake strips stop before the surveyed channel. Only
            // its actual mesh can span the meanders and reach the tidal mouth.
            var channel=renderers.Where(r=>r.name=="Current" && r.transform.parent==shore.transform.parent && Active(r))
                .Select(r=>r.GetComponent<MeshFilter>().sharedMesh)
                .Single(m=>m.bounds.max.z*1000>RidgeMap.DrainageStart);
            uint channelIndices=SurfaceIndices(channel,"Current");
            int channelEnd=Mathf.RoundToInt(channel.bounds.max.z*1000);
            int channelSpan=Mathf.RoundToInt(channel.bounds.size.x*1000);
            Debug.Log($"Stage terrain bankVertices={mesh.vertexCount} bankIndices={bankIndices} bankTriangles={bankIndices/3} "+
                $"bankWidthMm={bankWidth} channelVertices={channel.vertexCount} channelIndices={channelIndices} "+
                $"channelTriangles={channelIndices/3} channelEndMm={channelEnd} channelSpanMm={channelSpan} "+
                $"habitat={habitat} heights={heights} foliage={foliage}");
            RequireStage(floor && litter && ballast && loam && track && habitat && heights && foliage &&
                channelEnd==map.MainY-map.ShelfTop &&
                Mathf.RoundToInt(channel.bounds.min.x*1000)<=reach.Left &&
                Mathf.RoundToInt(channel.bounds.max.x*1000)>=reach.Right,"rendered catchment and terrain treatments");
        }

        // Ordinary signed player. No save, replay, scenario, custom rule,
        // preset or private camera is supplied. Match only the random draws
        // of an earlier run when explicitly repeating a comparison.
        private void StageDefaults(string folder,DuelView report)
        {
            bool atDefaults=RidgeLocalSettings.Fields.All(f=>localSettings[f]==f.Default && !localSettings.IsLocked(f.Key));
            string catalogue=string.Join(",",RidgeLocalSettings.Fields.Select(f=>f.Key+":"+
                f.Default.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Debug.Log($"Stage defaults ordinary={localSettings.OrdinarySession} defaults={atDefaults} "+
                $"standardRules={RidgeConfig.Standard.Digest} guardSpeedMmPerSecond={report.GuardSpeedMmPerSecond} local={catalogue}");
            RequireStage(localSettings.OrdinarySession && atDefaults,"unchanged menu settings");
            menuDraws=null;
            File.WriteAllText(Path.Combine(folder,"settings.txt"),localSettings.EffectiveRows());
        }

        // Isolated signed batch only. Bind an edge to the actual submitted
        // surface, including a refusal over HUD. No OS input or host command
        // is synthesized. These endpoints do not establish display latency.
        private void StageClick(DuelView shown,Vector2 pixel,RidgeInputAcquisition.Button button)
        {
            var field=ridge!;
            var edges=new RidgeInputAcquisition { Submitted=field.Submitted };
            double now=Time.realtimeSinceStartupAsDouble;
            void Edge(RidgeInputAcquisition.Button value) =>
                edges.Capture(1,now,pixel,field.Lens.targetDisplay,1,value,RidgeInputAcquisition.Chord.None);
            Edge(button);
            Edge(RidgeInputAcquisition.Button.None);
            RequireStage(FieldPointer && FieldPressed(edges) && field.InputReport(shown)==shown,
                "Solo submitted input binding");
            DrainFieldPointer(shown,field,edges);
            RequireStage(edges.Count==0 && !dragging,"Solo pointer consumption");
        }

        // Exercise the visible Skirmish and Deploy buttons. The signed batch
        // supplies no map, placement, saved position, actor or order.
        private IEnumerable StageSolo(string folder,Action render,Action<string> still,StageRealtime? live,bool supply)
        {
            while (view==null)
            {
                RequireStage(session!=null,"Skirmish vs AI hit "+message);
                yield return null;
            }
            var first=view;
            RequireStage(session?.Link!=null && watch==null && board==null && menuDraw==1 &&
                first is {Solo:true,Seat:0,Tick:0,Plan:0,IsAllSeatsObserver:false} &&
                first.Config.Digest==RidgeConfig.Standard.Digest &&
                first.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                first.Layout.FreePlacement && first.Layout.AutomaticDistricts && first.Layout.PairedDrawCount>0 &&
                first.Layout.CoverCount==RidgeConfig.Standard.CoverCount,"fresh Solo defaults");
            if(supply)
            {
                RequireStage(first.Own==Side.Custodians,"supply faction received "+first.Own);
                Debug.Log($"Stage supply faction report={first.Own} tick={first.Tick}");
            }
            int draw=menuDraws![0];
            var map=first.Layout;
            StageGeometry(map,draw&int.MaxValue,first.Config.CoverCount);
            StageDefaults(folder,first);
            Debug.Log($"Stage solo draw={draw} repeated={repeatDraws} board={map.Code} stamp={map.SurveyStamp:X16} v={RidgeMap.Version} "+
                $"width={map.Width} height={map.Height} seat={first.Seat} rules={first.Config.Digest}");
            var field=ridge!;
            // Present the actual deployment view before committing, as in
            // ordinary play. The camera must work before any unit is picked.
            render();
            yield return null;
            void Layout()
            {
                ui.LayoutOnly=true;
                ui.BeginLayout(field.Lens.pixelWidth,field.Lens.pixelHeight,-Vector2.one);
                DrawRidge();
            }
            if (live==null) Layout();
            var deploy=ui.Actual(new Rect(ui.W*.5f+160,ui.H-110,1,1)).center;
            RequireStage(painted==Sheet.Ready && SheetReady && ui.Hit(deploy,false) && ui.Hit(deploy,true) &&
                submitted==1,"Solo deploy button");
            ui.LayoutOnly=false;
            while (view is {Tick:0,DeploymentConflict:false}) yield return null;
            RequireStage(view is {Tick:>0,Plan:1,Paused:false} && CanCommand,"Solo in play");
            var shown=view!;
            if (live!=null) live.Phase="start";
            render();
            RequireStage(field.InputReport(shown)!=null,"submitted Solo view");
            if (live==null) Layout();
            RequireStage(painted==Sheet.Command && SheetReady,"Solo command desk");
            still("solo-start");
            var planned=new System.Collections.Generic.List<Directive>();
            var (worker,pick,firstPress,_)=PickMarch(field,shown,null,planned);
            Vector2Int Project(DuelView report,Contact actor)
            {
                RequireStage(field.TryPose(report,actor,out var pose) && StageFramed(field.Lens,pose),
                    "Solo worker submitted in view");
                return Vector2Int.RoundToInt(field.Lens.WorldToScreenPoint(pose));
            }
            var startPixel=live==null ? default : Project(shown,worker);
            if (live==null) RidgeSelection.Apply(field,shown,pick,pick,false,selected,RidgeTarget(shown,pick));
            else StageClick(shown,pick,RidgeInputAcquisition.Button.Left);
            long sequence=submitted+1;
            RequireStage(selected.Count==1 && selected.Contains(worker.Id),"Solo worker selection");
            // Paint hit areas for the selected worker, as on the next live frame.
            if (live==null) Layout();
            else
            {
                yield return null;
                shown=view!;
                render();
                worker=RidgeSelection.Find(shown,worker.Id) ?? throw new InvalidDataException("Lost selection.");
                RequireStage(selected.Count==1 && selected.Contains(worker.Id),"Solo selection remained current");
            }
            void Right(Vector2 pixel)
            {
                if(live==null) DispatchRidge(shown,pixel);
                else StageClick(shown,pixel,RidgeInputAcquisition.Button.Right);
            }
            // A right click under the real selection card cannot send an order.
            var card=SelectionArea.center*Scale;
            RequireStage(ui.Hit(card,false),"Solo selection card");
            Right(new Vector2(card.x,field.Lens.pixelHeight-card.y));
            RequireStage(submitted==sequence-1 && marchIntent.Count==0,"Solo HUD blocked command");
            // The selection opens its own controls and repaints world labels.
            // Pick the destination against this frame, retaining the selected
            // worker. Never retry a submitted command or bypass a refusal.
            var (_,_,press,target)=PickMarch(field,shown,null,planned,worker.Id);
            var plan=ResolveRidge(shown,press);
            bool cardBlocked=ui.Hit(ui.HudPixel(firstPress),false);
            RequireStage(plan.Allowed && plan.Action==Maneuver.March &&
                plan.Target.What==RidgeSelection.Subject.Ground && plan.Target.X==target.X && plan.Target.Y==target.Y,
                $"Solo ground pick {shown.Layout.Code} {plan.Action} {plan.Target.What} {plan.Hint}");
            Debug.Log($"Stage Solo pick worker={worker.Id} cardBlocked={cardBlocked} changed={press!=firstPress} target={target.X},{target.Y}");
            Right(press);
            RequireStage(submitted==sequence && marchIntent.Count==1,
                $"Solo ground command {shown.Layout.Code} sequence={submitted}/{sequence} intent={marchIntent.Count}");
            ui.LayoutOnly=false;
            if (live!=null)
            {
                live.Phase="order";
                yield return null;
                render();
                yield return null;
            }
            while (decided<sequence) yield return null;
            var reply=receipts.Single(r=>r.Sequence==sequence);
            int accepted=reply.Result.Tick;
            RequireStage(reply.Order.Action==Maneuver.March && reply.Order.Unit==worker.Id &&
                reply.Order.X==target.X && reply.Order.Y==target.Y && accepted>=shown.Tick &&
                reply.Result.Stage==RidgeOrderStage.Accepted,"Solo March accepted");
            long Distance(Contact u)
            {
                long dx=u.X-target.X,dy=u.Y-target.Y;
                return dx*dx+dy*dy;
            }
            while (view!.Tick<=accepted || Distance(RidgeSelection.Find(view,worker.Id) ??
                throw new InvalidDataException("Lost Solo worker."))>=Distance(worker))
            {
                RequireStage(CanCommand && !view.Paused,"Solo worker progress");
                yield return null;
            }
            if (live!=null)
            {
                // Authoritative motion can lead interpolation. Keep the
                // ordinary lens and wait for this worker's submitted pose.
                bool advanced;
                do
                {
                    render();
                    var actor=RidgeSelection.Find(view!,worker.Id) ?? throw new InvalidDataException("Lost moving worker.");
                    advanced=Project(view!,actor)!=startPixel;
                    yield return null;
                } while (!advanced);
                live.Phase="moved";
            }
            var moved=view!;
            var end=RidgeSelection.Find(moved,worker.Id)!;
            render();
            still("solo-moved");
            if (live!=null)
            {
                var pixel=Project(moved,end);
                RequireStage(pixel!=startPixel && Distance(end)<Distance(worker),"Solo submitted movement");
                Debug.Log($"Stage Solo projected worker={worker.Id} start={startPixel.x},{startPixel.y} moved={pixel.x},{pixel.y} frame={live.Count-1}");
            }
            SupplyTrace? journey=null;
            if (supply)
            {
                journey=new SupplyTrace(worker.Id);
                live!.Phase="supply";
                yield return null;
                foreach(var step in StageHaul(journey,live,render,still))yield return step;
                live.Phase="moved"; // Last submission is the recovery frame.
            }
            while (view!.Tick<=first.Config.ThinkTicks) yield return null;
            foreach (var step in StageOrder(new Directive(Maneuver.Pause,1))) yield return step;
            while (!view!.Paused) yield return null;
            int tick=view.Tick;
            RequireStage(CanSaveMatch,"Solo save access");
            SaveMatch();
            Leave();
            var stop=retiring ?? throw new InvalidOperationException("Missing Solo host retirement.");
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            FinishRetiring();
            RequireStage(pendingWarning==null && CurrentSheet()==Sheet.Lobby,"Solo return");
            // The separate history budget never grants a slower live game or a longer save.
            double retiredAt=Time.realtimeSinceStartupAsDouble;
            if(supply)
            {
                RequireStage(journey!=null && journey.Route.Complete && journey.Recovery>=0 &&
                    tick<=SupplyTicks && retiredAt-supplyStarted<=SupplyActiveSeconds,"supply active window");
                Debug.Log($"Stage supply retired tick={tick} activeMs={(long)((retiredAt-supplyStarted)*1000)}");
            }
            var entry=library!.List().Single();
            var recording=library.Read(entry.Id);
            recording.Verify();
            var inputs=Enumerable.Range(0,recording.InputCount).Select(recording.Input);
            var moves=inputs.Where(i=>i.Seat==0 && i.Order.Action==Maneuver.March);
            var order=supply ? moves.First() : moves.Single();
            if(journey!=null)CheckSupply(recording,journey);
            var replay=recording.Fork(moved.Tick).View(0);
            var match=RidgeSelection.Find(replay,worker.Id);
            RequireStage(entry.CanResume && !recording.Staged && recording.StartTick==0 && recording.EndTick==tick &&
                replay.Solo && replay.Layout.SameSurvey(map) && order.Accepted && order.Origin==InputOrigin.Player &&
                order.Tick==accepted && order.Order.Unit==worker.Id && order.Order.X==target.X && order.Order.Y==target.Y &&
                match!=null && end.X==match.X && end.Y==match.Y &&
                inputs.Any(i=>i.Seat==1 && i.Tick>0 && i.Origin==InputOrigin.Decision && i.Accepted),"Solo replay and AI");
            File.WriteAllBytes(Path.Combine(folder,"solo.rcm"),recording.Encode());
            if(supply)
            {
                double history=Time.realtimeSinceStartupAsDouble-retiredAt;
                RequireStage(history<=SupplyHistorySeconds,"supply history window");
                Debug.Log($"Stage supply history tick={tick} archiveMs={(long)(history*1000)}");
            }
            Debug.Log($"Stage solo worker={worker.Id} at={worker.X},{worker.Y} target={target.X},{target.Y} "+
                $"issued={shown.Tick} accepted={accepted} moved={moved.Tick} to={end.X},{end.Y} "+
                $"tick={tick} applied={recording.InputCount} replay={recording.FinalFingerprint} blocked=True ai=True lobby=True");
        }

        // Exercise only ordinary owner reports and the real command stream.
        // The survey, starting stock, other seat and game clock are untouched.
        private const int SupplyTicks=420*Duel.Rate;
        private const int SupplyActiveSeconds=SupplyTicks/Duel.Rate+90;
        // A verified 9,335-tick journey spent 156 s on post-match history alone.
        private const int SupplyHistorySeconds=240;
        private double supplyStarted;
        private sealed class SupplyTrace
        {
            internal readonly StageSupply Route;
            internal readonly System.Collections.Generic.List<(Directive Order,int Tick,bool Accepted)> Replies=new();
            internal int First=-1,Last=-1,Frames,Dock=-1,Load=-1,LoadAt=-1,Credit=-1,Study=-1,Recovery=-1;
            internal SupplyTrace(int worker) { Route=new StageSupply(worker); }
        }

        private IEnumerable StageHaul(SupplyTrace log,StageRealtime live,Action render,Action<string> still)
        {
            var route=log.Route;
            int nextReport=0;
            long waiting=0;
            Directive request=default;
            while (true)
            {
                var current=view ?? throw new InvalidDataException("Lost supplier report.");
                RequireStage(CanCommand && !current.Paused && current.Solo && current.Seat==0 &&
                    !current.IsAllSeatsObserver && current.Own==Side.Custodians && current.Tick>=log.Last &&
                    current.Tick<=SupplyTicks && current.Config.Digest==RidgeConfig.Standard.Digest,
                    $"supply report tick={current.Tick} command={CanCommand} paused={current.Paused} "+
                    $"solo={current.Solo} seat={current.Seat} allSeats={current.IsAllSeatsObserver} own={current.Own} "+
                    $"rules={current.Config.Digest} preceding={log.Last} build={route.BuiltTick} sea={route.BoatReturnTick} "+
                    $"credit={route.DeliveredTick} paid={route.PaidTick} use={route.UsedTick} recovery={route.RecoveredTick}");
                if(log.First<0)log.First=current.Tick;
                if(waiting>0 && decided>=waiting)
                {
                    var receipt=receipts.Single(r=>r.Sequence==waiting);
                    var result=receipt.Result;
                    bool accepted=result.Stage is RidgeOrderStage.Accepted or RidgeOrderStage.Reserved or RidgeOrderStage.Queued;
                    RequireStage(receipt.Order.Equals(request) && result.Seat==current.Seat &&
                        (accepted || result.Stage==RidgeOrderStage.Refused),"supply command feedback");
                    route.Submitted(request,result.Tick,accepted);
                    log.Replies.Add((request,result.Tick,accepted));
                    if(!accepted)Debug.Log($"Stage journey refusal tick={result.Tick} action={request.Action} reason={result.Reason}");
                    waiting=0;
                }
                if(waiting==0 && !route.Complete && route.Next(current) is Directive next)
                {
                    long before=submitted;
                    RequireStage(Send(next) && submitted==before+1,"supply command "+next.Action);
                    request=next;
                    waiting=submitted;
                }
                if(current.Tick>=nextReport)
                {
                    var carrier=current.ReportedContact(route.CarrierId);
                    Debug.Log($"Stage journey progress tick={current.Tick} home={current.HomePad} orders={log.Replies.Count} "+
                        $"last={request.Action} worker={request.Unit} dispatched={waiting!=0} scout={route.ScoutTick} "+
                        $"dock={route.BuiltTick} sea={route.BoatReturnTick} carrier={carrier?.Id} state={carrier?.State} "+
                        $"held={carrier?.RouteHeld} node={route.Node} stock={current.Stock} loaded={route.LoadedTick} "+
                        $"delivered={route.DeliveredTick} paid={route.PaidTick} used={route.UsedTick} "+
                        $"stop={route.InterruptedTick} continued={route.ProducedTick} recovery={route.RecoveredTick}");
                    nextReport=current.Tick+20*Duel.Rate;
                }
                string? capture=null;
                int id=-1;
                if(log.Dock<0 && route.BuiltTick>=0)
                    (capture,id)=("dock",route.DockId);
                else if(route.LoadedTick>log.LoadAt && route.DeliveredTick<0)
                    (capture,id)=("load",route.CarrierId);
                else if(log.Credit<0 && route.DeliveredTick>=0)
                    (capture,id)=("credit",route.ReceiverId);
                else if(log.Study<0 && route.PaidTick>=0 && current.Tick>=route.PaidTick && current.ResearchTicks>0)
                    (capture,id)=("study",current.ResearchSite);
                else if(log.Recovery<0 && route.RecoveredTick>=0)
                    (capture,id)=("recovery",route.CarrierId);
                var focus=id<0 ? null : current.ReportedContact(id);
                if(capture!=null)
                {
                    RequireStage(focus!=null && focus.Seat==current.Seat && focus.Health>0,
                        "owner must see "+capture);
                    SelectContact(id);
                    RequireStage(selected.Contains(id),"supply selection "+capture);
                    ridge!.CameraPath.SurveyFocus(focus!.X,focus.Y);
                }
                render();
                log.Frames++;
                log.Last=current.Tick;
                if(capture!=null)
                {
                    RequireStage(ridge!.TryPose(current,focus!,out var pose) && StageFramed(ridge.Lens,pose),
                        "supply subject outside view "+capture);
                    still("solo-"+capture);
                    int frame=live.Count-1;
                    switch(capture)
                    {
                        case "dock": log.Dock=frame;break;
                        case "load": log.Load=frame; log.LoadAt=route.LoadedTick;break;
                        case "credit": log.Credit=frame;break;
                        case "study": log.Study=frame;break;
                        case "recovery": log.Recovery=frame;break;
                    }
                }
                if(route.Complete && waiting==0 && log.Recovery>=0)yield break;
                yield return null;
            }
        }

        // Live reports can skip ticks. Pin each credit to the actual step
        // and the purchase to one input within its tick, never a later total.
        private static void CheckSupply(RecordedMatch tape,SupplyTrace trace)
        {
            var route=trace.Route;
            var orders=Enumerable.Range(0,tape.InputCount)
                .Where(i=>tape.Input(i).Seat==0 && tape.Input(i).Origin==InputOrigin.Player).ToArray();
            int begin=Array.FindIndex(orders,i=>tape.Input(i).Order.Action==Maneuver.March);
            RequireStage(begin>=0 && trace.Replies.Count>0 && orders.Length==begin+trace.Replies.Count+2 &&
                tape.Input(orders[^1]).Order.Action==Maneuver.Pause,"complete supply command ledger");
            int applied=-1,trained=-1,stopped=-1,resumed=-1;
            for(int n=0;n<trace.Replies.Count;n++)
            {
                int index=orders[n+begin+1];
                var input=tape.Input(index);
                var reply=trace.Replies[n];
                RequireStage(input.Order.Equals(reply.Order) && input.Tick==reply.Tick && input.Accepted==reply.Accepted,
                    $"supply decision {n} {reply.Order.Action} at {reply.Tick}");
                if(!input.Accepted)continue;
                var cmd=input.Order;
                if(cmd.Action==Maneuver.Research && cmd.X==route.Project && input.Tick==route.PaidTick)applied=index+1;
                if(cmd.Action==Maneuver.Train && cmd.X==(int)Hull.Patrol && applied>=0)trained=index+1;
                if(cmd.Action==Maneuver.Stop && cmd.Unit==route.CarrierId && input.Tick==route.InterruptedTick)stopped=index+1;
                if(cmd.Action==Maneuver.Gather && cmd.Unit==route.CarrierId && stopped>0 && cmd.X==route.Node && resumed<0)
                    resumed=index+1;
            }
            RequireStage(route.Complete && applied>0 && trained>applied && stopped>trained && resumed>stopped &&
                trace.First<=route.ScoutTick && route.ScoutTick<=route.BuiltTick && route.BuiltTick<route.LoadedTick &&
                route.BuiltTick<route.BoatLoadedTick && route.BoatReturnTick<=route.PaidTick &&
                route.ReceiverId!=route.DistrictId && route.Traffic>0,"supply sequence");
            var cursor=tape.Open(route.BuiltTick);
            DuelView Read(int tick,int count=-1)
            {
                cursor.Seek(tick,count);
                var report=cursor.Observe(0);
                RequireStage(report.Seat==0 && report.Tick==tick && !report.IsAllSeatsObserver && report.Own==Side.Custodians,
                    "supply replay viewpoint");
                return report;
            }
            Contact See(DuelView v,int id)
            {
                var actor=v.ReportedContact(id);
                RequireStage(actor!=null && actor.Seat==v.Seat && actor.Health>0,"missing own actor "+id);
                return actor!;
            }
            var dock=See(Read(route.BuiltTick),route.DockId);
            RequireStage(dock.Kind==Hull.Dock && dock.BuildTicks==0,"operating dock");
            (int Tick,int Alloy,int Stock,int Rare,int Balance) Credit(int actor,int node,int load,int hint,int site,bool water,bool premium)
            {
                var pickup=Read(load);
                var loaded=See(pickup,actor);
                RequireStage(loaded.NodeId==node && loaded.Cargo>0 && pickup.KnownSeam(node) &&
                    pickup.Layout.WetNode(node)==water && (water ? loaded.Kind==Hull.Skimmer :
                        loaded.Kind==Hull.Worker && (loaded.CargoKind!=0)==premium),"known loaded service "+actor);
                // Find the first unloading step between the published reports.
                int low=load,high=hint;
                while(high-low>1)
                {
                    int mid=low+(high-low)/2;
                    if(See(Read(mid),actor).Cargo>0)low=mid;else high=mid;
                }
                var before=Read(high-1);
                int prior=cursor.Applied;
                var hand=See(before,actor);
                int stock=before.Stock,rare=before.Rare,income=premium ? before.DeliveredRare : before.Delivered;
                RequireStage(hand.Cargo>0 && hand.NodeId==node && high>load &&
                    before.ReportedContact(site) is { BuildTicks:0,Seat:0 },
                    "live loaded receiver "+actor);
                var after=Read(high,tape.Position(high,true));
                var empty=See(after,actor);
                var receiver=See(after,site);
                bool Here((int X,int Y) p)
                {
                    long dx=empty.X-p.X,dy=empty.Y-p.Y;
                    return dx*dx+dy*dy<=1;
                }
                bool atFace;
                if(water)
                    atFace=receiver.Kind==Hull.Dock && after.Layout.Coast.TryDock(receiver.X,receiver.Y,
                        out var shore,heading:receiver.Heading) && Here(shore.Berth);
                else
                {
                    var lot=RidgeSiting.Site(after.Layout,site,0,receiver.Kind,receiver.X,receiver.Y,
                        receiver.Heading);
                    atFace=false;
                    for(int n=0;n<RidgeLayout.SlotCount && !atFace;n++)
                        atFace=Here(lot.Delivery(n,true)) || Here(lot.Delivery(n,false));
                    for(int n=0;n<RidgeSite.Faces && !atFace;n++)atFace=Here(lot.Approach(n));
                    atFace=atFace && RidgeStanding.Producer(receiver.Kind) && receiver.Kind!=Hull.Dock &&
                        after.Layout.Visible(empty.X,empty.Y,receiver.X,receiver.Y);
                }
                RequireStage(atFace && prior==cursor.Applied && empty.Cargo==0 &&
                    (premium ? after.Rare>rare && after.DeliveredRare>income :
                        after.Stock>stock && after.Delivered>income),"step credit "+actor);
                return(high,stock,after.Stock,rare,after.Rare);
            }
            var boat=Credit(route.BoatId,route.BoatNode,route.BoatLastLoad,route.BoatReturnTick,route.DockId,true,false);
            var cargo=Credit(route.CarrierId,route.Node,route.LastLoad,route.DeliveredTick,route.ReceiverId,false,true);
            var quote=Read(route.PaidTick,applied-1);
            int cost=quote.Config.ProjectAlloy(route.Project),rareCost=quote.Config.ProjectRare(route.Project);
            int stock=quote.Stock,rare=quote.Rare;
            RequireStage(quote.ResearchTicks==0 && trace.LoadAt==route.LoadedTick && cargo.Balance>=rareCost &&
                (cargo.Rare<rareCost || Read(cargo.Tick-1).DeliveredRare<quote.Config.RequiredRare(route.Project)) &&
                cargo.Tick<=route.PaidTick && boat.Tick<=route.PaidTick,"required deposit and affordable doctrine");
            var paid=Read(route.PaidTick,applied);
            RequireStage(paid.ResearchTicks>0 && stock-paid.Stock==cost && rare-paid.Rare==rareCost,
                "paid research");
            var train=tape.Input(trained-1);
            var unlocked=Read(train.Tick,trained);
            var yard=See(unlocked,train.Order.Unit);
            bool shorter=false;
            foreach(var job in yard.Jobs)
                if(job.Kind==Hull.Patrol && !job.Returning && job.Duration>0 &&
                    job.Duration<unlocked.Config.Duration(Hull.Patrol))shorter=true;
            RequireStage(unlocked.Doctrine==route.Project && shorter && train.Tick<route.UsedTick,
                "faster paid Patrol training");
            var cut=Read(route.InterruptedTick,stopped);
            int otherBefore=cut.Delivered;
            var idle=See(cut,route.CarrierId);
            RequireStage(idle.Cargo==0 && idle.State!=Work.Gather && idle.State!=Work.Return &&
                route.InterruptedTick<route.ProducedTick,"haul interrupted");
            var next=Credit(route.DistrictCarrierId,route.DistrictNode,route.DistrictLoadTick,route.ProducedTick,route.DistrictId,false,false);
            var district=Read(route.ProducedTick);
            RequireStage(See(district,route.DistrictId).BuildTicks==0 && next.Tick>route.InterruptedTick && district.Delivered>otherBefore,
                "second district production");
            var recovery=tape.Input(resumed-1);
            var known=Read(recovery.Tick,resumed-1);
            int returned=known.DeliveredRare;
            RequireStage(route.ProducedTick<=route.KnownTick && route.KnownTick<=recovery.Tick && known.KnownSeam(route.Node) &&
                recovery.Tick>=route.ProducedTick && known.Remaining[route.Node]>0,"known supply recovery");
            var recovered=Credit(route.CarrierId,route.Node,route.RecoveryLoadTick,route.RecoveredTick,route.ReceiverId,false,true);
            RequireStage(recovery.Tick<recovered.Tick && Read(route.RecoveredTick).DeliveredRare>returned,"recovered delivery");
            Debug.Log($"Stage voyage ship={route.BoatId} node={route.BoatNode} loaded={route.BoatLoadedTick} "+
                $"credit={boat.Tick} before={boat.Alloy} after={boat.Stock}");
            Debug.Log($"Stage supply route scout={route.ScoutTick} dock={route.DockId} built={route.BuiltTick} "+
                $"node={route.Node} carrier={route.CarrierId} loaded={route.LoadedTick} traffic={route.Traffic} "+
                $"receiver={route.ReceiverId} delivered={cargo.Tick} before={cargo.Alloy} after={cargo.Stock} "+
                $"rareBefore={cargo.Rare} rareAfter={cargo.Balance} paid={route.PaidTick} applied={applied} "+
                $"project={route.Project} cost={cost} rareCost={rareCost} used={route.UsedTick} "+
                $"interrupted={route.InterruptedTick} district={route.DistrictId} produced={route.ProducedTick} "+
                $"known={route.KnownTick} recovered={route.RecoveredTick}");
            Debug.Log($"Stage supply proof frames={trace.Frames} first={trace.First} last={trace.Last} complete={trace.Frames} feedback=True replay=True");
            Debug.Log($"Stage supply stills dock={trace.Dock} load={trace.Load} credit={trace.Credit} study={trace.Study} recovery={trace.Recovery}");
        }

        // Use the real host button and authenticated peer. Never copy the
        // invite to the clipboard, a process argument, an artifact or a log.
        private IEnumerable StageHost(string folder,Action render,Action<string> still,Action<float,float,string> press)
        {
            RequireStage(address==0 && addresses[address]=="127.0.0.1","This Mac only");
            press(ui.W-342,172,"Host 1v1");
            ui.LayoutOnly=false;
            var host=session ?? throw new InvalidOperationException("Host 1v1 failed: "+message);
            // Seats are assigned in authentication order. Wait until the
            // ordinary lobby would offer its private invitation to the host.
            while (host.Link?.Status!="Waiting for opponent") yield return null;
            RequireStage(!solo && view==null && watch==null && board==null && menuDraw==1 &&
                host.Invite.StartsWith("crossing://127.0.0.1/",StringComparison.Ordinal),"loopback invitation");
            using var guest=CreateSession(false,host.Invite);
            var peer=guest.Link ?? throw new InvalidOperationException("Missing guest link");
            while (view==null || peer.Latest==null)
            {
                RequireStage(!peer.Closed,"guest handshake "+peer.Status);
                yield return null;
            }
            var first=view;
            var second=peer.Latest;
            var owner=host.Link!;
            string Review() => $"sheet={CurrentSheet()} submitted={submitted} decided={decided} "+
                $"hostWinner={view?.Winner} guestWinner={peer.Latest?.Winner} closed={owner.Closed}/{peer.Closed} "+
                $"surveyMs={owner.OpeningSurveyMs}/{peer.OpeningSurveyMs}";
            RequireStage(!owner.Closed && !peer.Closed && first.Winner==RidgeOutcome.Playing &&
                second.Winner==RidgeOutcome.Playing && first.InPlay(0) && second.InPlay(1),"live paired opening "+Review());
            var map=first.Layout;
            static bool Private(DuelView v,int seat) =>
                v.Seat==seat && RidgeRoster.PairedLobby(v,v.Own,false) && v.Tick==0 && v.Plan==0 &&
                v.ConfigRevision==0 && v.Config.Fog && v.Config.Equals(RidgeConfig.Standard) &&
                v.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                v.ControlMask==(1<<seat) && v.SightMask==(1<<seat) &&
                v.Remaining[RidgeLayout.HomeNode(v.HomePad)]>0 && v.Units.All(c=>c.Seat==seat) &&
                RidgeHomestead.FoundingHQ(v,seat)!=null;
            RequireStage(Private(first,0) && Private(second,1) && first.Own==second.FactionOf(0) &&
                first.HomeFor(second.Seat)<0 && second.HomeFor(first.Seat)<0 &&
                first.Remaining[RidgeLayout.HomeNode(second.HomePad)]<0 &&
                second.Remaining[RidgeLayout.HomeNode(first.HomePad)]<0 &&
                map.SameSurvey(second.Layout) && map.SurveyStamp==second.Layout.SurveyStamp &&
                map.AutomaticDistricts && map.PairedDrawCount>0 && map.CoverCount==first.Config.CoverCount,"private host openings");
            int draw=menuDraws![0];
            StageGeometry(map,draw&int.MaxValue,first.Config.CoverCount);
            StageDefaults(folder,first);
            Debug.Log($"Stage host draw={draw} repeated={repeatDraws} board={map.Code} stamp={map.SurveyStamp:X16} v={RidgeMap.Version} "+
                $"width={map.Width} height={map.Height} seat={first.Seat} rules={first.Config.Digest}");
            // The first paired snapshot opens the locked rule review itself.
            RequireStage(CurrentSheet()==Sheet.Admin && !SoloAdmin(first) && !localPanel && !homePending,
                "locked host review "+Review());
            RequireStage(submitted==0 && decided==0 && !peer.Closed && !owner.Closed,
                "no orders before paired consent "+Review());
            Debug.Log("Stage paired review "+Review());
            ui.LayoutOnly=true;
            press(ui.W-191,271,"Accept rules & ready");
            ui.LayoutOnly=false;
            RequireStage(!adminOpen && submitted==1,"host ready control "+Review());
            while(decided<1 || view!.Plan==0)
            {
                RequireStage(!owner.Closed && !peer.Closed && view!.Tick==0 && peer.Latest!.Tick==0 &&
                    (decided<1 || receipts.Any(r=>r.Sequence==1 && r.Result.Stage==RidgeOrderStage.Accepted)),
                    "await host consent "+Review());
                yield return null;
            }
            var ready=receipts.Single(r=>r.Sequence==1);
            RequireStage(ready.Order.Action==Maneuver.Commit && ready.Result.Stage==RidgeOrderStage.Accepted &&
                ready.Result.Seat==0 && ready.Result.Tick==0 && view!.Tick==0 && view.Plan==1 &&
                peer.Latest!.Tick==0 && peer.Latest.Plan==0 && !CanCommand,"one-sided readiness "+Review());
            RequireStage(peer.Send(new Directive(Maneuver.Commit,1)),"guest ready "+Review());
            while (view!.Tick==0 || peer.Latest!.Tick==0)
            {
                RequireStage(!peer.Closed && !view.DeploymentConflict,"paired deployment");
                yield return null;
            }
            RequireStage(CanCommand && view.Plan==1 && peer.Latest.Plan==1 && !host.CanSave && !guest.CanSave &&
                !peer.Send(new Directive(Maneuver.Pause,1)) && !host.Link!.Send(new Directive(Maneuver.Pause,1)),
                "paired command privileges");
            int issued=view.Tick;
            int hq=RidgeHomestead.FoundingHQ(first,0)!.Id;
            var train=new Directive(Maneuver.Train,hq,(int)Hull.Patrol);
            foreach (var step in StageOrder(train,RidgeOrderStage.Reserved)) yield return step;
            var paid=receipts.Single(r=>r.Sequence==submitted).Result;
            var reserve=new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveStep);
            RequireStage(paid.Unit==hq && paid.Seat==0 && paid.Tick>=issued && paid.Ticket>0 &&
                paid.Alloy==first.Config.Price(Hull.Patrol) && paid.Alloy>0 && peer.Send(reserve),"host payment");
            while (peer.Latest!.KeepAlloy!=reserve.X || view!.Tick<=paid.Tick || peer.Latest.Tick<=paid.Tick)
            {
                RequireStage(!peer.Closed && CanCommand,"paired progress");
                yield return null;
            }
            var other=peer.Latest;
            RequireStage(view!.Stock==first.Stock-paid.Alloy && view.KeepAlloy==first.KeepAlloy &&
                other.Stock==second.Stock && other.KeepAlloy!=second.KeepAlloy &&
                view.HomeFor(1)<0 && other.HomeFor(0)<0 && library!.List().Length==0,"private orders");
            render();
            still("host-start");
            RequireStage(peer.Send(new Directive(Maneuver.Concede)),"guest concession");
            while (view!.Winner<0 || peer.Latest!.Winner<0)
            {
                RequireStage(!peer.Closed || peer.Latest.Winner>=0,"guest result");
                yield return null;
            }
            int tick=view.Tick;
            RequireStage(view.Winner==0 && peer.Latest!.Winner==0 && peer.Latest.Tick==tick,"paired result");
            guest.Dispose();
            Leave();
            var stop=retiring ?? throw new InvalidOperationException("Missing paired host retirement");
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            FinishRetiring();
            RequireStage(host.Link!.Closed && peer.Closed && pendingWarning==null && CurrentSheet()==Sheet.Lobby,
                "host return");
            var entry=library!.List().Single();
            var recording=library.Read(entry.Id);
            recording.Verify();
            var inputs=Enumerable.Range(0,recording.InputCount).Select(recording.Input).ToArray();
            RequireStage(!entry.Solo && !entry.CanResume && entry.Winner==0 && !recording.Staged &&
                recording.StartTick==0 && recording.EndTick==tick && recording.Seed==null &&
                inputs.Length==5 && inputs.All(i=>i.Accepted) &&
                inputs.Take(2).All(i=>i.Tick==0 && i.Origin==InputOrigin.Host && i.Order.Action==Maneuver.Commit) &&
                inputs[0].Seat!=inputs[1].Seat && inputs.Skip(2).All(i=>i.Origin==InputOrigin.Player) &&
                inputs[2].Seat==0 && inputs[2].Tick==paid.Tick && inputs[2].Order.Equals(train) &&
                inputs[3].Seat==1 && inputs[3].Order.Equals(reserve) &&
                inputs[4].Seat==1 && inputs[4].Order.Action==Maneuver.Concede,"paired replay");
            File.WriteAllBytes(Path.Combine(folder,"host.rcm"),recording.Encode());
            Debug.Log($"Stage host guest={second.Seat} stamp={second.Layout.SurveyStamp:X16} rules={second.Config.Digest} "+
                $"loopback=True private=True ready=True pause=refused issued={issued} paid={paid.Tick} alloy={paid.Alloy} "+
                $"reserved={other.KeepAlloy} guestTick={other.Tick} tick={tick} applied={inputs.Length} "+
                $"replay={recording.FinalFingerprint} retired=1 lobby=True");
        }

        // One camera submission and one ordinary IMGUI repaint per sampled
        // Unity frame. Only the last image at each stop incurs a PNG readback.
        // The callback is a CPU endpoint. It cannot certify physical display.
        private sealed class StageRealtime : IDisposable
        {
            private readonly DuelDesk desk;
            private readonly RenderTexture target;
            private readonly WatchDeskRepaint relay;
            private readonly StreamWriter rows;
            private double startAudio,endAudio;
            private long allIndices,mainIndices,mirrorIndices,savedIndices,fittedCount;
            private int litFrames,elevationMd,bearingMd;
            private long shadowOnlyFloor;
            private int errors;
            private int repaints;
            private bool painted;
            private double at;
            private ulong previous;
            internal int Count { get; private set; }
            internal int Last { get; private set; }=-1;
            internal string Phase="deploy";
            internal long PollMicros;

            private int busyDirect,cutDirect,beyondDepth,maxPackets,peakCharge;
            private void ObserveBusy(bool cut,int packets,int charged,int depth)
            {
                if(cut) cutDirect++; else busyDirect++;
                if(packets>depth) beyondDepth++;
                maxPackets=Math.Max(maxPackets,packets);
                peakCharge=Math.Max(peakCharge,charged);
            }

            internal StageRealtime(DuelDesk desk,string folder,RenderTexture target)
            {
                this.desk=desk;
                this.target=target;
                relay=desk.gameObject.AddComponent<WatchDeskRepaint>();
                rows=new StreamWriter(Path.Combine(folder,"realtime.csv")) { AutoFlush=true };
                rows.WriteLine("frame,unity,phase,pov,tick,applied,sent,decided,submission,time,x,y,z,qx,qy,qz,qw,fov,range,scale,width,height,actors,fog,complete,hud,pollMicros");
                Application.logMessageReceivedThreaded+=Observe;
                RidgePlantSubmission.Viewer.InspectBusy=ObserveBusy;
            }

            // A clean exit or a callback cannot excuse an earlier error.
            // IL2CPP can omit its prefix and call stack from the text log.
            private void Observe(string _,string __,LogType type)
            {
                if (type is LogType.Error or LogType.Exception or LogType.Assert)
                    System.Threading.Interlocked.Increment(ref errors);
            }

            private void Repaint()
            {
                if (++repaints!=1 || RenderTexture.active!=target || !GUI.matrix.Equals(Matrix4x4.identity)) return;
                var span=GUIUtility.GUIToScreenPoint(new Vector2(target.width,target.height))-
                    GUIUtility.GUIToScreenPoint(Vector2.zero);
                if (!span.Equals(new Vector2(target.width,target.height))) return;
                desk.OnGUI();
                var hud=desk.ui;
                painted=desk.SheetReady && !desk.clean && !hud.LayoutOnly && hud.FontsReady &&
                    Mathf.RoundToInt(hud.W*desk.Scale)==target.width &&
                    Mathf.RoundToInt(hud.H*desk.Scale)==target.height;
            }

            internal void Overlay(ScriptableRenderContext context,Camera lens)
            {
                at=Time.realtimeSinceStartupAsDouble;
                painted=false;
                repaints=0;
                var cmd=CommandBufferPool.Get("Stage desk");
                relay.Paint=Repaint;
                try
                {
                    cmd.SetRenderTarget(target);
                    cmd.DrawRendererList(context.CreateUIOverlayRendererList(lens,UISubset.LowLevel));
                    context.ExecuteCommandBuffer(cmd);
                    context.Submit();
                }
                finally { relay.Paint=null; CommandBufferPool.Release(cmd); }
            }

            // Observe the actual viewer after submission. Weather changes
            // irradiance, but the signed game does not rotate the daytime key.
            private void WatchLight(Camera lens)
            {
                var sun=RenderSettings.sun;
                RequireStage(sun && sun.isActiveAndEnabled && sun.type==LightType.Directional &&
                    sun.intensity>0 && sun.shadows==LightShadows.Soft && sun.shadowStrength>0 &&
                    GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline &&
                    pipeline.mainLightRenderingMode==LightRenderingMode.PerPixel && pipeline.supportsMainLightShadows &&
                    pipeline.supportsSoftShadows && pipeline.shadowDistance>0 &&
                    lens.TryGetComponent<UniversalAdditionalCameraData>(out var viewer) && viewer.renderShadows,
                    "Watch directional key and main shadows");
                Vector3 ray=-sun!.transform.forward;
                RequireStage((ray-RidgeWeather.Lighting.Daylight).sqrMagnitude<1e-8f,"Watch daylight ray");
                elevationMd=Mathf.RoundToInt(Mathf.Asin(ray.y)*Mathf.Rad2Deg*1000);
                bearingMd=Mathf.RoundToInt(Mathf.Atan2(ray.x,ray.z)*Mathf.Rad2Deg*1000);
                litFrames++;
            }

            internal void Submitted()
            {
                var current=desk.view ?? throw new InvalidDataException("Stage report lost.");
                var field=desk.ridge!;
                var lens=field.Lens;
                var watch=desk.watch;
                endAudio=AudioSettings.dspTime;
                if (Count==0) startAudio=endAudio;
                int pov=watch==null ? current.Seat : desk.watchPov;
                int frame=Time.frameCount;
                ulong sequence=field.SubmittedSequence;
                bool complete=field.CompletedView(current,frame) && field.InputReport(current)==current;
                bool hud=painted && repaints==1;
                var (indices,main,mirror,saved,fitted)=field.Routing;
                if(watch!=null) WatchLight(lens);
                // Both color lenses may use the same indices. A view can
                // also submit independent shadow work or no vegetation.
                RequireStage(main>=0 && main<=indices && mirror>=0 && mirror<=indices &&
                    saved>=0 && fitted>=0 && (saved==0)==(fitted==0),"routed vegetation accounting");
                checked
                {
                    allIndices+=indices;
                    mainIndices+=main;
                    mirrorIndices+=mirror;
                    savedIndices+=saved;
                    fittedCount+=fitted;
                    // Counting shared colour twice can only lower this
                    // bound. These are routed indices, not shaded pixels.
                    shadowOnlyFloor+=Math.Max(0,indices-main-mirror);
                }
                var p=lens.transform.position;
                var q=lens.transform.rotation;
                int actors=0;
                foreach (var unit in current.Contacts) if (unit.Health>0) actors++;
                rows.WriteLine(FormattableString.Invariant($"{Count},{frame},{Phase},{pov},{current.Tick},{watch?.Applied ?? -1},{desk.submitted},{desk.decided},{sequence},{at:R},{p.x:R},{p.y:R},{p.z:R},{q.x:R},{q.y:R},{q.z:R},{q.w:R},{lens.fieldOfView:R},{field.CameraPath.Distance:R},{RidgeOutput.Scale:R},{RidgeOutput.Width},{RidgeOutput.Height},{actors},{(current.Config.Fog ? 1 : 0)},{(complete ? 1 : 0)},{(hud ? 1 : 0)},{PollMicros}"));
                RequireStage(complete && hud && actors>0 && current.Config.Fog && sequence!=0 &&
                    (Last<0 || frame==Last+1 && sequence==previous+1) &&
                    Time.captureDeltaTime==0 && Time.timeScale==1 &&
                    (watch==null ? current.Solo && !current.IsAllSeatsObserver && current.Seat==0 :
                     current.Tick==watch.Tick && !watch.Playback && !watch.Reviewing &&
                     watch.SpeedTenths==RidgeWatch.Scale && desk.audienceCapture!=null &&
                     (pov==RidgeWatch.All ? current.IsAllSeatsObserver && desk.secondLedger!=null :
                      !current.IsAllSeatsObserver && current.Seat==pov && current.SightMask==(1<<pov) &&
                      desk.activeLedger.Seat==pov && desk.secondLedger==null)),
                    $"real-time {Phase} frame={frame} tick={current.Tick} input={sequence} complete={complete} HUD={hud}");
                Last=frame;
                previous=sequence;
                Count++;
            }

            internal void Finish(string route)
            {
                int workers=Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount;
                int rate=AudioSettings.outputSampleRate;
                double dsp=endAudio-startAudio;
                int failures=System.Threading.Volatile.Read(ref errors);
                if(route=="Watch")
                {
                    RequireStage(litFrames==Count && Count>0,"complete Watch lighting coverage");
                    string choice=desk.repeatDraws ? "Repeat" : desk.stageCompact ? "Compact" : "Random";
                    Debug.Log($"Stage Watch key map={choice} frames={litFrames} elevationMd={elevationMd} "+
                        $"bearingMd={bearingMd} soft=True shadowOnlyFloor={shadowOnlyFloor} pixels=unknown");
                }
                Debug.Log($"Stage busy direct={busyDirect} retiring={cutDirect} beyondDepth={beyondDepth} packets={maxPackets} quarterGrants={peakCharge}");
                Debug.Log($"Stage routing frames={Count} indices={allIndices} main={mainIndices} mirror={mirrorIndices} saved={savedIndices} fitted={fittedCount} errors={failures}");
                RequireStage(failures==0 && allIndices>0 && mainIndices>0,"error-free real-time vegetation route");
                Debug.Log(FormattableString.Invariant($"Stage realtime route={route} size={target.width}x{target.height} workers={workers} audioRate={rate} dsp={dsp:F6} frames={Count}"));
                RequireStage(workers>0 && rate>0 && dsp>0 && desk.audioBus && desk.audioBus.enabled && !desk.audioBus.mute &&
                    !AudioListener.pause,"ordinary Unity workers and advancing audio clock");
            }

            public void Dispose()
            {
                RidgePlantSubmission.Viewer.InspectBusy=null;
                Application.logMessageReceivedThreaded-=Observe;
                relay.Paint=null;
                UnityEngine.Object.Destroy(relay);
                desk.ui.PaintTarget=null;
                rows.Dispose();
            }
        }

        // Match the live desk clock. A delayed poll may collect an older
        // publication or the same tick. Never grant steps to force a result.
        private IEnumerable StageTraverse(StageRealtime live,Action render,Action<string> still,
            (int X,int Y) grove,(int X,int Y) shore,(int Left,int Right) reach)
        {
            var opening=view!;
            var map=opening.Layout;
            var field=ridge!;
            var camera=field.CameraPath;
            var lens=field.Lens;
            long elapsed=0,clipped=0;
            Vector3 Centre((int X,int Y) site) => RidgeField.World(site.X,site.Y,map.Station);
            Vector2 Offset((int X,int Y) site)
            {
                var pose=new RidgeCamera.ReturnView(camera);
                var d=Quaternion.Euler(0,-pose.Yaw,0)*(Centre(site)-pose.Centre);
                return new Vector2(d.x,d.z);
            }
            void Step(string phase,Vector2 direction=default)
            {
                live.Phase=phase;
                long prior=lastFrame;
                double start=Time.realtimeSinceStartupAsDouble;
                WatchUpdate();
                double polled=Time.realtimeSinceStartupAsDouble;
                RequireStage(view!=null && watch!=null && !watch.Finished,"live Watch poll "+message);
                if (prior!=0)
                {
                    live.PollMicros=lastFrame-prior;
                    RequireStage(live.PollMicros>0,"advancing Watch wall clock");
                    elapsed+=live.PollMicros;
                    clipped+=Math.Max(0,live.PollMicros-RidgeWatch.MaxGap);
                }
                if (direction!=Vector2.zero)
                    camera.Pan(direction,Mathf.Min(.1f,Time.unscaledDeltaTime),false);
                render();
                double rendered=Time.realtimeSinceStartupAsDouble;
                if (prior==0 || (rendered-start)*1e6>RidgeWatch.MaxGap)
                    Debug.Log(FormattableString.Invariant($"Stage desk frame={live.Count-1} pollMs={(polled-start)*1000:F2} submitMs={(rendered-polled)*1000:F2}"));
            }
            for (int n=0;n<2;n++)
            {
                Step("opening");
                if (n==0)
                {
                    double start=Time.realtimeSinceStartupAsDouble;
                    StageTerrain(map,lens,reach);
                    Debug.Log(FormattableString.Invariant($"Stage inspection frame=0 terrainMs={(Time.realtimeSinceStartupAsDouble-start)*1000:F2}"));
                }
                if (n==1) still("opening");
                yield return null;
            }

            // Only the public viewer chooses the route, on this occupied
            // survey. Use the ordinary fly-to, held pan and wheel controls.
            camera.SurveyFocus(grove.X,grove.Y);
            do
            {
                Step("woodland");
                if (Offset(grove).sqrMagnitude<.0001f)
                {
                    StageSubject(view!.Layout,lens,"woodland",grove,live.Count-1);
                    still("woodland");
                    break;
                }
                yield return null;
            } while (true);
            yield return null;
            foreach (bool back in new[]{false,true})
            {
                var destination=back ? grove : shore;
                int start=live.Count;
                while (live.Count-start<2 || Offset(destination).sqrMagnitude>.25f)
                {
                    Step(back ? "reverse" : "pan",Offset(destination)*(4f/camera.Distance));
                    yield return null;
                }
                Step(back ? "return" : "shore");
                RequireStage(Offset(destination).sqrMagnitude<4,"pan reached approved survey stop");
                if(!back) StageSubject(view!.Layout,lens,"shore",shore,live.Count-1);
                still(live.Phase);
                yield return null;
            }
            float range=camera.Distance;
            camera.Zoom(7,lens.pixelRect.center);
            for (int n=0;;n++)
            {
                Step("zoom");
                if(n>0 && camera.Distance<.6f*range)
                {
                    still("zoom");
                    break;
                }
                yield return null;
            }
            int moved=0;
            foreach (var actor in opening.Contacts)
                if (view!.ReportedContact(actor.Id) is { } next &&
                    actor.Seat==next.Seat && actor.Kind==next.Kind && (actor.X!=next.X || actor.Y!=next.Y))
                    moved++;
            RequireStage(moved>0 && view!.Tick>opening.Tick,"active Watch units and ticks");
            Debug.Log($"Stage Watch activity start={opening.Tick} tick={view!.Tick} moved={moved}");
            yield return null;
            // Hit each seat and its own Base on the freshly repainted HUD.
            // A cut revokes the previous viewer before the next frame.
            void Click(float x,float y)
            {
                var pixel=ui.Actual(new Rect(x,y,1,1)).center;
                RequireStage(painted==Sheet.Watch && SheetReady && ui.Hit(pixel,false) && ui.Hit(pixel,true),
                    "live Watch HUD control");
            }
            RequireStage(opening.Paired && opening.SeatCount==RidgeCapacity.PairedSeats,"ordinary paired Watch");
            for(int seat=0;seat<opening.SeatCount;seat++)
            {
                Click(WatchLeft+211+110*seat,ui.H-48);
                RequireStage(watchPov==seat && activeLedger.Seat==seat && activeLedger.HasHome,
                    "Watch private seat and Base");
                string phase=seat==0 ? "west" : "east";
                Step(phase);
                yield return null;
                Click(220+474+108-26,HeaderY+HeaderHeight*.5f);
                var home=(activeLedger.HomeX,activeLedger.HomeY);
                do
                {
                    Step(phase);
                    if (Offset(home).sqrMagnitude<.01f)
                    {
                        still(phase);
                        break;
                    }
                    yield return null;
                } while (true);
                if (seat+1<opening.SeatCount) yield return null;
            }
            Debug.Log($"Stage Watch clock polls={live.Count} elapsedMicros={elapsed} clippedMicros={clipped} maxGap={RidgeWatch.MaxGap}");
        }

        private IEnumerator StageMenu(string folder,bool play,bool hosting,Vector2Int size,bool supply)
        {
            RequireStage(localSettings.OrdinarySession && library!=null && library.List().Length==0 &&
                board==null && view==null && watch==null && session==null &&
                adminNext.Digest==RidgeConfig.Standard.Digest &&
                RidgeLocalSettings.Fields.All(f=>localSettings[f]==f.Default && !localSettings.IsLocked(f.Key)),
                "ordinary fresh lobby");
            var prior=Environment.GetEnvironmentVariable("CROSSING_STAGE_DRAWS");
            repeatDraws=prior!=null;
            int drawCount=play || hosting ? 1 : 2;
            menuDraws=prior==null ? new int[drawCount] : prior.Split(',').Select(int.Parse).ToArray();
            RequireStage(menuDraws.Length==drawCount && !(hosting && repeatDraws),"random draws");
            enabled=false; // Advance the production desk once per requested frame.
            int width=size==default ? 1920 : size.x,height=size==default ? 1080 : size.y;
            var lens=ridge!.Lens;
            var surface=new RenderTexture(width,height,24,ViewRig.SceneFormat);
            RequireStage(lens.allowHDR && QualitySettings.activeColorSpace==ColorSpace.Linear &&
                GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline &&
                pipeline.supportsHDR && pipeline.hdrColorBufferPrecision==HDRColorBufferPrecision._64Bits &&
                surface.Create() && surface.graphicsFormat==ViewRig.SceneFormat && !surface.sRGB,"scene format");
            lens.targetTexture=surface;
            lens.aspect=(float)width/height;
            var cameras=GetComponentsInChildren<Camera>(true).OrderBy(c=>c.depth).ToArray();
            var request=new RenderPipeline.StandardRequest();
            using var live=size==default ? null : new StageRealtime(this,folder,surface);
            int rendered=0,highlandViews=0,highlandHits=0,highlandOverviews=0;
            void Rendered(ScriptableRenderContext context,Camera camera)
            {
                if (camera!=lens || camera.targetTexture!=surface) return;
                rendered++;
                live?.Overlay(context,lens);
            }
            void Render()
            {
                if (live!=null)
                {
                    RequireStage(live.Count<(supply ? 600+4*SupplyTicks : 600) && live.Last!=Time.frameCount,"bounded real-time frame");
                    ui.PaintTarget=surface;
                }
                int next=rendered+1;
                LateUpdate();
                foreach (var c in cameras)
                {
                    if (!c.enabled || !c.targetTexture) continue;
                    request.destination=c.targetTexture;
                    RenderPipeline.SubmitRenderRequest(c,request);
                }
                RequireStage(rendered==next && lens.targetTexture==surface && ridge.AppliedQuality &&
                    RidgeOutput.Observed && RidgeOutput.Width>0 && RidgeOutput.Height>0,"main camera submission");
                live?.Submitted();
            }
            void Still(string name)
            {
                double start=Time.realtimeSinceStartupAsDouble;
                var display=ViewRig.DisplayCopy(surface);
                try
                {
                    var image=ViewRig.ReadDisplay(display);
                    try { File.WriteAllBytes(Path.Combine(folder,name+".png"),image.EncodeToPNG()); }
                    finally { Destroy(image); }
                }
                finally { RenderTexture.ReleaseTemporary(display); }
                if(live!=null)
                    Debug.Log(FormattableString.Invariant($"Stage inspection frame={live.Count-1} still={name} captureMs={(Time.realtimeSinceStartupAsDouble-start)*1000:F2}"));
            }
            RenderPipelineManager.endCameraRendering+=Rendered;
            try
            {
                ui.LayoutOnly=true;
                ui.Begin(-Vector2.one);
                ui.BeginLayout(width,height,-Vector2.one);
                // Test visible control centres independently of the menu
                // builder, including any controls covering them.
                void Press(float x,float y,string name)
                {
                    ui.BeginLayout(width,height,-Vector2.one);
                    DrawRidge();
                    var point=ui.Actual(new Rect(x,ui.H*.5f+y,1,1)).center;
                    RequireStage(SheetReady && !FieldPointer && ui.Hit(point,false) && ui.Hit(point,true),name);
                }
                if (hosting)
                {
                    foreach (var step in StageHost(folder,Render,Still,Press)) yield return step;
                    yield break;
                }
                if (play)
                {
                    if(supply)
                    {
                        // This journey explicitly chooses Custodians. All
                        // other Solo checks leave the player's default alone.
                        Press(ui.W-154,-108,"Custodians faction control");
                        RequireStage(side==Side.Custodians && session==null && board==null,
                            "Custodians selection before Skirmish");
                        Debug.Log($"Stage supply selection menu={side}");
                    }
                    Press(ui.W-248,55,"Skirmish vs AI hit");
                    ui.LayoutOnly=false;
                    foreach (var step in StageSolo(folder,Render,Still,live,supply))
                    {
                        if (live!=null && view!=null && live.Phase!="moved" && live.Last!=Time.frameCount) Render();
                        yield return step;
                    }
                    live?.Finish("Solo");
                    yield break;
                }
                if(stageCompact) StageCompact(Press);
                Press(ui.W-248,225,"Watch AI vs AI hit");
                ui.LayoutOnly=false;
                RequireStage(watch!=null && watchPov==RidgeWatch.All && !watch.Playback &&
                    view!=null && view.IsAllSeatsObserver && session==null &&
                    (stageCompact ? board!=null && view.Layout.Span==RidgeMap.CompactInset &&
                        view.Layout.SameSurvey(board) : board==null && view.Layout.Span==0) &&
                    view.Layout.AutomaticDistricts && view.Layout.PairedDrawCount>0 &&
                    view.Layout.FreePlacement && view.Layout.Expanded && view.Layout.Rich &&
                    view.Layout.GroveCount>0 && view.Layout.CoverCount==RidgeConfig.Standard.CoverCount &&
                    view.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                    view.Config.Digest==RidgeConfig.Standard.Digest &&
                    audienceCapture!=null && menuDraw==2,"Watch AI vs AI result "+message);
                var match=watch!;
                var map=view!.Layout;
                int rolledSeed=menuDraws[0]&int.MaxValue;
                string draws=string.Join(",",menuDraws);
                Debug.Log($"Stage roll entropy={draws} board={map.Code} stamp={map.SurveyStamp:X16}");
                var reach=StageGeometry(map,rolledSeed,view.Config.CoverCount,stageCompact);
                StageDefaults(folder,view);
                var approach=StageApproach(map,out bool relief);
                Debug.Log($"Stage menu draws={draws} repeated={repeatDraws} board={map.Code} stamp={map.SurveyStamp:X16} v={RidgeMap.Version} "+
                    $"width={map.Width} height={map.Height} relief={relief} pov={watchPov} rules={view.Config.Digest} "+
                    $"sky={RidgeTactics.Sky(RidgeTactics.Phase(view.Config,view.Tick))} quality={QualitySettings.names[QualitySettings.GetQualityLevel()]}");
                var camera=ridge.CameraPath;
                RequireStage(view.IsAllSeatsObserver,"all-seat Watch survey for landmark checks");
                var (grove,quay)=SurveyShots.Route(map);
                if (live!=null)
                {
                    foreach (var step in StageTraverse(live,Render,Still,grove,quay,reach)) yield return step;
                }
                else
                {
                    int guardId=0;
                    Time.captureDeltaTime=1f/Duel.Rate;
                    using var log=new StreamWriter(Path.Combine(folder,"frames.csv"));
                    log.WriteLine("frame,tick,applied,x,y,z,qx,qy,qz,qw,fov,range,scale,width,height");
                    for (int i=0;i<=18*Duel.Rate;i++)
                    {
                        if (i!=0)
                        {
                            // Publish one live tick. A small positive second poll
                            // collects the completed grant without issuing another.
                            int tick=match.Tick;
                            RequireStage(AdvanceWatch(1000000/Duel.Rate+1),"live grant");
                            match.DrainLive();
                            RequireStage(AdvanceWatch(1) && match.Tick==tick+1 && view.Tick==match.Tick,"live publication");
                        }
                        if (i==Duel.Rate) WatchBase(0);
                        if (i==3*Duel.Rate) camera.SurveyFocus(grove.X,grove.Y);
                        if (i==5*Duel.Rate) camera.SurveyFocus(quay.X,quay.Y);
                        if (i==7*Duel.Rate) WatchBase(1);
                        if (i==9*Duel.Rate) ridge.SetMode(0);
                        // Keep the first eleven seconds comparable. Use the game
                        // lens and real pan, orbit and wheel gestures for the
                        // ~35 m approach and ~5.9 m inspection at the same FOV.
                        if (i==331) camera.SurveyFocus(approach.X,approach.Y+RidgeMap.ReliefCollar);
                        if (i>=331 && i<376) camera.Orbit(-2);
                        if (i==370)
                        {
                            camera.Tilt(-4);
                            camera.Zoom(5.4f,lens.pixelRect.center);
                        }
                        if (i>=380 && i<401) camera.Pan(Vector2.right*.20f,1f/Duel.Rate,false);
                        if (i==401)
                        {
                            var target=StageGuard(view);
                            guardId=target.Id;
                            camera.SurveyFocus(target.X,target.Y);
                        }
                        if (i>=401 && i<446) camera.Orbit(1);
                        if (i==440)
                        {
                            camera.Tilt(-9);
                            camera.Zoom(15.46f,lens.pixelRect.center);
                        }
                        if (i>=440 && i<480)
                        {
                            var actor=view.ReportedContact(guardId) ?? throw new InvalidOperationException("Lost patrol");
                            var aim=RidgeField.World(actor.X,actor.Y,map.Station);
                            var pose=new RidgeCamera.ReturnView(camera);
                            var delta=Quaternion.Euler(0,-pose.Yaw,0)*(aim-pose.Centre);
                            camera.Pan(new Vector2(delta.x,delta.z)*(8f/camera.Distance),1f/Duel.Rate,true);
                        }
                        if (i==480)
                        {
                            camera.Tilt(13);
                            ridge.SetMode(0);
                        }
                        // Opening, grove, coast, approach, patrol and both
                        // full maps. Empty local views confer no evidence.
                        var highland=i is 0 or 144 or 204 or 330 or 390 or 462 or 540 ?
                            ridge.Valley.InspectHighland(lens,view!) : null;
                        Render();
                        if (i==144) StageSubject(view.Layout,lens,"woodland",grove,i);
                        if (i==204) StageSubject(view.Layout,lens,"shore",quay,i);
                        if (i==330 || i==540) StageOverview(lens,map);
                        if(highland!=null)
                        {
                            highlandViews++;
                            if(highland.Read())
                            {
                                highlandHits++;
                                if(i==330 || i==540) highlandOverviews++;
                            }
                        }
                        if (i==462)
                        {
                            var actor=view.ReportedContact(guardId)!;
                            RequireStage(ridge.TryPose(view,actor,out var aim),"submitted patrol pose");
                            aim.y+=map.Scale.For(view.FactionOf(actor.Seat),actor.Kind).HeightM*.5f;
                            RequireStage(actor.Kind==Hull.Patrol && actor.Health>0 && StageFramed(lens,aim),
                                "live patrol in view");
                            Debug.Log($"Stage inspection patrol={actor.Id} seat={actor.Seat} at={actor.X},{actor.Y}");
                        }
                        if (i==0) StageTerrain(map,lens,reach);
                        var p=lens.transform.position;
                        var q=lens.transform.rotation;
                        log.WriteLine(FormattableString.Invariant($"{i},{match.Tick},{match.Applied},{p.x:R},{p.y:R},{p.z:R},{q.x:R},{q.y:R},{q.z:R},{q.w:R},{lens.fieldOfView:R},{camera.Distance:R},{RidgeOutput.Scale:R},{RidgeOutput.Width},{RidgeOutput.Height}"));
                        if (i%2==0) Still($"menu-{i:D3}");
                        yield return null;
                    }
                    Debug.Log($"Stage highland sampled={highlandViews} mainCrownViews={highlandHits} overviewCrownViews={highlandOverviews} pixels=unknown");
                    RequireStage(highlandOverviews>0,"missing surveyed crown submission on the full map");
                }
                var recording=match.CaptureAfterBatch(audienceCapture!);
                recording.Verify();
                RequireStage(!recording.Staged && recording.Seed==rolledSeed &&
                    recording.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial,
                    "live menu recording");
                if (live==null)
                    RequireStage(recording.EndTick==match.Tick && recording.InputCount==match.Applied,
                        "fixed menu recording at final submission");
                else
                {
                    // The normal worker may have a granted, unshown tail.
                    // Check this exact published seat before leaving Watch.
                    var replay=recording.Fork(match.Tick,match.RecordingApplied).View(watchPov);
                    RequireStage(replay.Layout.SameSurvey(view.Layout) && replay.Layout.SameDeposits(view.Layout) &&
                        replay.Tick==view.Tick &&
                        replay.Contacts.Length==view.Contacts.Length && match.Applied>0,"Watch display cursor");
                    foreach (var c in view.Contacts)
                        RequireStage(replay.ReportedContact(c.Id) is { } other && c.Seat==other.Seat &&
                            c.Kind==other.Kind && c.X==other.X && c.Y==other.Y,"Watch displayed actor replay");
                    Debug.Log($"Stage Watch displayed tick={match.Tick} applied={match.Applied} pov={watchPov}");
                }
                File.WriteAllBytes(Path.Combine(folder,"menu.rcm"),recording.Encode());
                Leave();
                RequireStage(watch==null && audienceCapture==null && CurrentSheet()==Sheet.Lobby,"Watch return");
                live?.Finish("Watch");
                Debug.Log($"Stage menu complete frames={rendered} tick={recording.EndTick} applied={recording.InputCount} replay={recording.FinalFingerprint} lobby=True");
            }
            finally
            {
                RenderPipelineManager.endCameraRendering-=Rendered;
                Time.captureDeltaTime=0;
                lens.targetTexture=null;
                surface.Release();
                Destroy(surface);
                ui.LayoutOnly=false;
                if (watch!=null || session!=null) Leave();
            }
        }

        // The scripted save/refusal smoke checks a real Guard shot against
        // observed woodland. Opposing actors start far apart. SIGHT_SHOT
        // exercises their first contact and IMPACT_PILOT checks actor damage.
        private static (int Site,int X,int Y) StageGuardSite(DuelView start,int guard)
        {
            var map=start.Layout;
            int offset=start.Config.Reach(Hull.Patrol)/2;
            for (int id=0;id<RidgeFeature.Fixed;id++)
            {
                if (!RidgeFeature.Exists(map,id) || RidgeFeature.Relay(id)) continue;
                var box=map.Cover(RidgeFeature.Bank(id),id%RidgeFeature.PerBank);
                for (int sign=1;sign>=-1;sign-=2)
                    for (int axis=0;axis<2;axis++)
                    {
                        int x=box.X+(axis==0 ? sign*(box.Width+offset) : 0);
                        int y=box.Y+(axis==1 ? sign*(box.Depth+offset) : 0);
                        if (RidgeHomestead.CanPlaceCrew(start,guard,x,y)) return (id,x,y);
                    }
            }
            throw new InvalidDataException("No legal Guard station beside woodland.");
        }

        private IEnumerator StageMatch()
        {
            RequireStage(localSettings.OrdinarySession && library!=null && library.List().Length==0,"clean defaults");
            const int seed=905595137;
            RequireStage(RidgeMap.TryRollBoard(seed,false,adminNext.CoverCount,null,out var survey) && board==null,"board");
            menuDraws=new[]{seed};
            repeatDraws=true;
            Begin(true);
            RequireStage(menuDraw==1 && board==null,"ordinary Solo roll");
            menuDraws=null;
            while (view==null)
            {
                RequireStage(session!=null,"handshake "+message);
                yield return null;
            }
            var start=view;
            RequireStage(session?.Link!=null && start is {Solo:true,Seat:0,Tick:0,Plan:0} &&
                start.Config.Digest==RidgeConfig.Standard.Digest && start.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                start.Layout.FreePlacement && start.Layout.Blueprint()==survey.Blueprint(),"ordinary AI match");
            var hq=RidgeHomestead.FoundingHQ(start,0) ?? throw new InvalidDataException("Missing HQ");
            var guard=start.Units.First(c=>c.Kind==Hull.Patrol && c.Seat==start.Seat);
            RequireStage(RidgeHomestead.Survey(start,hq.X,hq.Y,hq.Heading).Allowed &&
                start.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>RidgeHomestead.CanPlaceCrew(start,c.Id,c.X,c.Y)),
                "initial deployment");
            // Deliberate negative host control, isolated from the legal
            // station search. No orders probe the opposing homeland.
            var home=start.Layout.Pad(start.Layout.Homelands.ToArray().First(id=>id!=start.HomePad));
            RequireStage(!RidgeHomestead.CanPlaceCrew(start,guard.Id,home.X,home.Y) &&
                !RidgeHomestead.CanPlaceCrew(start,guard.Id,hq.X,hq.Y),"blocked Guard placements");
            var invalid=new Directive(Maneuver.FoundHome,guard.Id,hq.X,hq.Y,flags:OrderFlags.Exact);
            foreach (var step in StageOrder(invalid,RidgeOrderStage.Refused)) yield return step;
            RequireStage(view is {Tick:0,Plan:0} && view.Units.Any(c=>c.Id==guard.Id && c.X==guard.X && c.Y==guard.Y),
                "invalid deployment advanced");
            var post=StageGuardSite(view!,guard.Id);
            var place=new Directive(Maneuver.FoundHome,guard.Id,post.X,post.Y,flags:OrderFlags.Exact);
            foreach (var step in StageOrder(place)) yield return step;
            foreach (var step in StageOrder(new Directive(Maneuver.Commit,1))) yield return step;
            while (view is {Tick:0,DeploymentConflict:false}) yield return null;
            RequireStage(view is {Tick:>0,Plan:1},"deployment conflict");
            const int reserve=RidgeStanding.ReserveStep;
            foreach (var step in StageOrder(new Directive(Maneuver.Reserve,0,reserve))) yield return step;
            var gun=view!.Units.Single(c=>c.Id==guard.Id);
            var shot=new Directive(Maneuver.ClearSite,gun.Id,post.Site);
            RequireStage(gun.X==post.X && gun.Y==post.Y && TacticalValid(view,gun,shot),
                "Guard does not see or cannot fire on woodland");
            int before=view.Features[post.Site].Health;
            foreach (var step in StageOrder(shot)) yield return step;
            while (view is {Winner:<0} && (view.Tick<=start.Config.ThinkTicks ||
                !view.Features[post.Site].Seen || view.Features[post.Site].Health>=before)) yield return null;
            RequireStage(view is {Winner:<0},"match ended before woodland hit");
            int after=view!.Features[post.Site].Health;
            foreach (var step in StageOrder(new Directive(Maneuver.Pause,1))) yield return step;
            while (view is {Paused:false}) yield return null;
            RequireStage(CanSaveMatch && view?.KeepAlloy==reserve,"accepted command");
            int tick=view!.Tick;
            // No yield or poll between Save and Leave. The retiring
            // session, not a frame wait, owns the pending request.
            SaveMatch();
            foreach (var step in StageReturn()) yield return step;
            RequireStage(!ShowingWriteWarning && pendingWarning==null && LibraryAlert.Length==0,
                "confirmed save reported a warning");
            var entry=Highlighted!;
            var archive=library!.Read(entry.Id);
            archive.Verify();
            var fired=Enumerable.Range(0,archive.InputCount).Select(archive.Input).Single(i=>
                i.Seat==0 && i.Order.Action==Maneuver.ClearSite && i.Order.Unit==gun.Id);
            RequireStage(fired.Accepted && fired.Tick>0 && fired.Origin==InputOrigin.Player &&
                fired.Order.X==post.Site && before>after && after>=0,"recorded Guard shot");
            RequireStage(!archive.Staged && archive.StartTick==0 && archive.EndTick==tick &&
                Enumerable.Range(0,archive.InputCount).Select(archive.Input).Any(input=>
                    input.Seat==1 && input.Tick>0 && input.Origin==InputOrigin.Decision && input.Accepted),"AI progression");
            EnterPosition(entry);
            while (view==null)
            {
                RequireStage(session!=null,"reload "+message);
                yield return null;
            }
            RequireStage(view.Paused && view.Tick==tick && view.KeepAlloy==reserve && view.Layout.SameSurvey(survey),
                "saved position");
            // Deliberately invalid. The helper must reject the title.
            // Its response can arrive after the last poll of this session.
            RequireStage(CanSaveMatch,"restored save access");
            matchName="<bad title>";
            SaveMatch();
            foreach (var step in StageReturn(entry.Id)) yield return step;
            // Batch mode has no guaranteed IMGUI repaint. Exercise the
            // ordinary pre-paint handoff after input, without claiming display.
            if (pendingWarning!=null)
            {
                libraryNote="Staged library error";
                ShowWriteWarning();
                RequireStage(pendingWarning!=null && LibraryAlert==libraryNote,"write hid library error");
                libraryNote="";
                ShowWriteWarning();
            }
            RequireStage(ShowingWriteWarning && pendingWarning==null && libraryNote.Length==0 &&
                LibraryAlert=="A save or recording could not be written.","missed write refusal");
            foreach (var step in StageLibraryPressure(entry.Id)) yield return step;
            ReviewMatch(Highlighted!);
            while (LibraryBusy) yield return null;
            RequireStage(watch is {Playback:true,Tick:0},"replay opening "+libraryNote);
            SwitchReport(0);
            ReplaySeek(tick);
            RequireStage(watch?.Finished==true && watch.Applied==archive.InputCount &&
                view?.Tick==tick && view.KeepAlloy==reserve,"replay endpoint");
            // Staged outcomes on real close paths. A failure finishing after
            // its panel closes must not expose details to another reader.
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=Task.FromResult((true,"private detail")) };
            CloseIssue();
            while (retiring!=null) yield return null;
            RequireStage(pendingWarning==null,"successful capture reported a warning");
            var late=new TaskCompletionSource<(bool Saved,string Note)>(TaskCreationOptions.RunContinuationsAsynchronously);
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=late.Task };
            Retire(late.Task);
            CloseIssue();
            late.SetResult((false,"private detail"));
            while (retiring!=null) yield return null;
            ShowWriteWarning();
            RequireStage(pendingWarning=="A replay or private capture could not be saved." && watch!=null,
                "late issue outcome in replacement view");
            writingReplay=Task.FromResult((false,"private replay detail"));
            Leave();
            // This replay write already completed. Retire it on the same
            // update instead of rebuilding the lobby survey to poll it.
            RequireStage(retiring is { IsCompletedSuccessfully:true },"immediate replay write retirement");
            FinishRetiring();
            ShowWriteWarning();
            RequireStage(retiring==null && CurrentSheet()==Sheet.Lobby &&
                session==null && watch==null && !LibraryBusy && ShowingWriteWarning &&
                pendingWarning==null && message==SeveralWrites,"closed replay and capture coalescing");
            Debug.Log($"Stage smoke IL2CPP {SystemInfo.graphicsDeviceType} {SystemInfo.renderingThreadingMode} "+
                $"seed={seed} board={survey.Code} stamp={survey.SurveyStamp:X16} invalid=refused tick={tick} "+
                $"guard={gun.Id} woodland={post.Site} health={before}->{after} "+
                $"inputs={archive.InputCount} replay={archive.FinalFingerprint} retired={retiredHosts} "+
                "save=confirmed refusal=reported reads=revoked closed=combined");
        }
#endif
    }
}
