#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        private readonly RidgeOpponent?[] opponents;

        partial void PreparedController(ControllerInput input);
#if CROSSING_CHECKS
        partial void ScoutMarchSubmitted(int seat,int tick,int building,(int X,int Y) point,int last,
            bool district,Directive order,bool accepted,int input);
#endif

        private readonly ControllerBatch controllerScratch=new();

        // A controller consumes a committed rule input, never a live query
        // after the previous seat has submitted. The rules share DuelView's
        // authorized contact and terrain interfaces with human previews.
        // The eventless rules never leave the planner. Acquisition belongs to
        // the viewer, so keep its exact immutable cue pages with the input,
        // outside the shared current contacts. No live disclosure lookup can
        // change the meaning of an earlier input after a loss or reacquisition.
        private readonly struct ControllerPage
        {
            internal readonly ulong Members;
            internal readonly (long Serial,int Since,long After)[]? Cues;
            internal ControllerPage(ulong members,(long,int,long)[]? cues)
            { Members=members; Cues=cues; }
        }

        // One private selection per concurrent reader. Only membership
        // storage is reusable. Each cut gets its own view and ID lookup.
        // A diagnostic retaining a cut takes ownership of both arrays.
        private sealed partial class ControllerSelection
        {
            internal Contact[] Rows=Array.Empty<Contact>();
            internal ControllerPage[] History=Array.Empty<ControllerPage>();
            private DuelView? current;
            private int used,marked;
            private bool retained;

            internal void Begin(DuelView view,int count,int pages)
            {
                if(current!=null) throw new InvalidOperationException("Overlapping controller selections.");
                if(count>Rows.Length) Rows=new Contact[Math.Max(count,checked(Rows.Length*2))];
                if(pages>History.Length) History=new ControllerPage[Math.Max(pages,checked(History.Length*2))];
                current=view;
                used=count;
                marked=pages;
            }

            internal void Check(DuelView view)
            {
                if(current!=view) throw new InvalidOperationException("Expired controller selection.");
            }

            internal void Retain(DuelView view)
            {
                Check(view);
                retained=true;
            }

            internal void End()
            {
                if(retained)
                {
                    Rows=Array.Empty<Contact>();
                    History=Array.Empty<ControllerPage>();
                }
                else
                {
                    Array.Clear(Rows,0,used);
                    Array.Clear(History,0,marked);
                }
                current=null;
                retained=false;
                used=marked=0;
            }
        }

        private readonly struct ControllerInput
        {
            private readonly DuelView view;
            private readonly ControllerSelection? selection;
            internal DuelView Rules { get { selection?.Check(view); return view; } }
            internal readonly bool Patrol;
            internal readonly int Foreign;
            private readonly ControllerPage[]? pages;
            private readonly int pageCount;
            internal ControllerInput(DuelView rules,bool patrol,int foreign,ControllerPage[]? pages=null,
                int pageCount=0,ControllerSelection? selection=null)
            {
                rules.RequireControllerView();
                view=rules; Patrol=patrol; Foreign=foreign;
                this.pages=pages; this.pageCount=pageCount; this.selection=selection;
            }
            internal ControllerInput Retain()
            {
                selection?.Retain(view);
                return new ControllerInput(view,Patrol,Foreign,pages,pageCount);
            }

            // Diagnostics can request the exact authorized row, including
            // continuity, without stamping every moving contact per viewer.
            internal IEnumerable<Contact> DiagnosticRows()
            {
                if(pages==null)
                {
                    for(int n=0;n<Rules.Units.Length;n++) yield return Rules.Units[n];
                    yield break;
                }
                int i=0;
                for(int n=0;n<pageCount;n++)
                {
                    selection?.Check(view);
                    var page=pages[n];
                    ulong members=page.Members;
                    while(members!=0)
                    {
                        int slot=WorldGeneration.Take(ref members);
                        var row=Rules.Contacts[i++];
                        if(row.Seat!=Rules.Seat)
                        {
                            var mark=page.Cues![slot];
                            row=row.Fork();
                            row.Sighting=mark.Serial;
                            row.SeenFrom=mark.Since;
                            row.SeenAfter=mark.After;
                            row.Close();
                        }
                        yield return row;
                    }
                }
            }
        }

        private ControllerInput ControllerView(int seat,int owners=0,ControllerSelection? selection=null)
        {
            PrepareKnowledge();
            var knowledge=sightings![seat]!;
            using var single=owners==0 ? controllerScratch.BeginCut(this) : default;
            if(owners==0) owners=1<<seat;
            bool patrol=Config.ReactionTicks!=0 && !Config.PlanDue(Tick);
            var sensors=PublicationSensors(seat,controller:true);
            using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
            var sight=new MapSight(sensors,queryStorage.Items);
            var clock=new WorldClock(this);
            var view=patrol ? new DuelView
            {
                Tick=Tick,Map=map,Config=Config,Seat=seat,Fit=study[seat].Fit,NetworkActive=NetworkOn(seat),
                HomePad=homePads[seat],
                GuardSpeedMmPerSecond=GuardSpeedMmPerSecond,
                // Patrol skips GroundSurvey, but fire lines still need the
                // same disclosed obstacles as ordinary player commands.
                Layout=RuleMap(seat,sight)
            }.WithRoster(Participants,ActiveMask) : new PlanningBalance(this,seat).Rules(clock);

            view.SetForestCues(Listen(seat));

            // Committed disclosure words avoid a second visibility pass.
            // Ordered set bits preserve the original target tie order.
            int pages=(units.Count+PublicationWidth-1)/PublicationWidth;
            int count=0;
            for(int p=0;p<pages;p++) count+=WorldGeneration.Rank(knowledge.Members(p));
            int foreign=knowledge.Current.Active.Length;
            int marked=foreign==0 ? 0 : pages;
            selection?.Begin(view,count,marked);
            var rows=selection?.Rows ?? (count==0 ? Array.Empty<Contact>() : new Contact[count]);
            var history=foreign==0 ? null : selection?.History ?? new ControllerPage[pages];
            long visits=0;
            int dst=0;
            for(int p=0;p<pages;p++)
            {
                ulong bits=knowledge.Members(p),members=bits;
                (long,int,long)[]? cues=null;
                while(bits!=0)
                {
                    int rank=p*PublicationWidth+WorldGeneration.Take(ref bits);
                    var source=controllerScratch.Source(this,rank,owners,patrol);
                    if(source.Seat==seat)
                    {
                        rows[dst++]=source;
                        continue;
                    }
                    var seen=knowledge.MarkFor(source);
                    cues??=knowledge.FreezeCues(this,p,ref visits);
                    if(cues==null || cues[rank%PublicationWidth]!=(seen.Serial,seen.Since,seen.After))
                        throw new InvalidOperationException("Planning contact lost its disclosure.");
                    var row=controllerScratch.Foreign(rank,source);
                    if(RidgeFabrication.Product(source.Kind)!=default)
                    {
                        // A visible producer does not imply a visible lot.
                        var visible=row.Visible;
                        ObserveAssembly(units[rank],ref visible,seat);
                        row=row.Assembly(visible);
                    }
                    rows[dst++]=row;
                }
                if(history!=null) history[p]=new ControllerPage(members,cues);
            }
            view.Select(new DuelView.ContactRows(rows,count));
            view.RedactTargets(true);
            if(!patrol)
            {
                var ground=new GroundSurvey(this,seat,false,layout.FreePlacement && !AllActiveSeatsReady,sight);
                ground.Resolve(this,seat,false,sight,units,view);
                ground.Apply(view,clock);
                new GridForecast(this,seat,null,false).Apply(view,true);
            }
            view.Exploration=knowledge.Explored;
            view.PublishDetached();
            var input=new ControllerInput(view,patrol,foreign,history,marked,selection);
            PreparedController(input);
            return input;
        }

        // Only paired Watch drives both seats regardless of role.
        internal void ThinkControllers(bool watch = false, bool reversed = false) =>
            ThinkControllers(watch, reversed, null);

#if CROSSING_CHECKS
        // A fresh scenario may take over named human seats in author order.
        // Reject a bad list before an opening commitment can change the game.
        internal void ThinkSelectedControllers(int[] seats)
        {
            int mask = 0;
            foreach (int seat in seats)
            {
                if (!IsParticipantSeat(seat) || (mask & (1 << seat)) != 0)
                    throw new ArgumentException("Expected distinct participant IDs.", nameof(seats));
                mask |= 1 << seat;
            }
            ThinkControllers(false, false, seats);
        }
#endif

        // Plan memory changes before its nested orders are submitted. Refuse
        // a due decision while every seat is still intact. A patrol check
        // only issues orders. A full plan can also defer its own work.
        private void RequirePlanDeadline(int seat) => _=checked(Tick+PlanReach(seat));

        private int PlanReach(int seat) => Config.PlanDue(Tick) ?
            Math.Max(OrderReach,RidgeOpponent.DeferralReach(Config,sides[seat])) : OrderReach;

        // The host plans at the paused tick before it consumes a step.
        private int PausedStepReach()
        {
            int reach=1+StepReach;
            if(Config.AIDue(Tick))
                for(int seat=0;seat<SeatCount;seat++)
                    if(InPlay(seat) && Participants[seat].Controller==RidgeController.Computer)
                        reach=Math.Max(reach,PlanReach(seat));
            return reach;
        }

        // Every eligible seat sees the same cut before any planner can
        // change the position. Settle commands in the chosen input order.
        private void ThinkControllers(bool watch, bool reversed, int[]? selected)
        {
            RequireAuthority();
            if (Winner >= 0 || Paused && !StepPending || Tick != 0 && !Config.AIDue(Tick)) return;
            bool both = watch && Participants.Paired;
            int total=selected?.Length ?? SeatCount;
            bool active=false;
            try
            {
                for(int i=0;i<total;i++)
                {
                    int seat=selected!=null ? selected[i] : reversed ? SeatCount-1-i : i;
                    if(!InPlay(seat) || selected==null && !both && Participants[seat].Controller!=RidgeController.Computer)
                        continue;
                    if(Tick==0) { Think(seat); continue; }
                    RequirePlanDeadline(seat);
                    if(!active) { controllerScratch.Begin(this); active=true; }
                    controllerScratch.Add(seat);
                }
                if(active) controllerScratch.Settle(this);
            }
            finally { if(active) controllerScratch.End(); }
        }

        // The writer owns the seat sequence, disclosure, allocation, memory
        // and all submissions. A scheduled seat can read only its own cut.
        // Its numeric columns transfer to the writer after the join.
        private sealed partial class ControllerBatch
        {
            internal readonly RidgeOpponent.Columns Single=new();
            internal readonly ScoutBatch Scouts=new();
            private readonly PhaseList<int> seats=new(ColumnUse.Planning);
            private Work?[] work=Array.Empty<Work?>();

            // Managed references pin only the current comparison basis.
            // The writer owns the native mask and freezes each actor once
            // before any worker can read a seat. A skipped slot must match
            // its attachment and all exposed fields before it is reusable.
            private Contact?[] sources=Array.Empty<Contact?>();
            private readonly PhaseColumn<ulong> attachments=new(ColumnUse.Planning);
            private Contact?[] foreign=Array.Empty<Contact?>();
            private readonly PhaseColumn<ulong> exposed=new(ColumnUse.Planning,bits:true);
            private readonly PhaseColumn<ulong> normalized=new(ColumnUse.Planning,bits:true);
            private int length;
            private long created;
#if CROSSING_CHECKS
            internal long Created => created;
            internal int PreparedSources { get; private set; }
            internal int ForeignCopies { get; private set; }
#endif
            internal readonly struct Cut : IDisposable
            {
                private readonly ControllerBatch? batch;
                internal Cut(ControllerBatch batch) => this.batch=batch;
                public void Dispose()
                {
                    if(batch==null) return;
                    // Keep only the next comparison basis, even if the writer
                    // failed before it finished constructing all selections.
                    var used=batch.normalized.Span;
                    var shared=batch.exposed.Span;
                    for(int start=0,p=0;start<batch.length;start+=PublicationWidth,p++)
                    {
                        int width=Math.Min(batch.length-start,PublicationWidth);
                        ulong stale=~shared[p]&(ulong.MaxValue>>(PublicationWidth-width));
                        while(stale!=0)
                        {
                            int bit=WorldGeneration.Take(ref stale);
                            batch.foreign[start+bit]=null;
                            if((used[p]&(1UL<<bit))==0) batch.sources[start+bit]=null;
                        }
                    }
                }
            }

            internal Cut BeginCut(Duel game)
            {
                int count=game.units.Count;
                if(count>sources.Length)
                    Array.Resize(ref sources,Math.Max(count,checked(sources.Length*2)));
                if(count>foreign.Length) Array.Resize(ref foreign,sources.Length);
                attachments.Reserve(game,sources.Length,Math.Min(length,count));
                if(count<length)
                {
                    Array.Clear(sources,count,length-count);
                    Array.Clear(foreign,count,length-count);
                }
                length=count;
                int pages=(count+PublicationWidth-1)/PublicationWidth;
                normalized.Reserve(game,pages).Clear();
                exposed.Reserve(game,pages).Clear();
                created=0;
#if CROSSING_CHECKS
                PreparedSources=ForeignCopies=0;
#endif
                return new Cut(this);
            }

            // Reuse only the immutable public exposure. No assembly grant,
            // sighting, owner data or recipient-specific redaction may enter
            // this cache. RedactTargets forks on the receiver's selection.
            internal Contact Foreign(int rank,Contact source)
            {
                ref ulong mask=ref exposed[rank/PublicationWidth];
                ulong bit=1UL<<(rank%PublicationWidth);
                if((mask&bit)==0)
                {
                    var old=foreign[rank];
                    var visible=source.Visible;
                    var row=source.HasOwnerFacts ? source.Foreign(visible,old,0,0,0) :
                        source.Assembly(visible);
                    row.Close();
                    foreign[rank]=row;
#if CROSSING_CHECKS
                    if(row!=source && row!=old) ForeignCopies++;
#endif
                    mask|=bit;
                }
                return foreign[rank]!;
            }

            internal Contact Source(Duel game,int rank,int owners,bool patrol)
            {
                ref ulong mask=ref normalized[rank/PublicationWidth];
                ulong bit=1UL<<(rank%PublicationWidth);
                if((mask&bit)==0)
                {
                    var u=game.units[rank];
                    // Only patrols and scouts need private data between plans.
                    bool owner=(owners&(1<<u.Seat))!=0 && (!patrol || u.Kind is Hull.Patrol or Hull.Scout);
                    var old=sources[rank];
                    if(old!=null && attachments[rank]!=u.Generation)
                    {
                        old=null;
                        foreign[rank]=null;
                    }
                    sources[rank]=game.ProjectSource(u,old,owner,true,null,ref created);
                    attachments[rank]=u.Generation;
#if CROSSING_CHECKS
                    PreparedSources++;
#endif
                    mask|=bit;
                }
                return sources[rank]!;
            }

            private bool active;

            internal sealed class Work
            {
                internal readonly ControllerSelection Selection=new();
                internal ControllerInput Input;
                internal readonly RidgeOpponent.Columns Scratch=new();
                internal RidgeOpponent.Decision? Plan;
                internal int Reactions;
                internal bool Ready;

                internal void Prepare()
                {
                    if(Input.Patrol) Reactions=RidgeOpponent.React(Input.Rules,Scratch);
                    else
                    {
                        Plan=new RidgeOpponent.Decision(Input.Rules,null,Scratch);
                        Plan.Prepare();
                    }
                    Ready=true;
                }

                internal void Discard()
                {
                    Plan?.Dispose();
                    // Construction itself can fail before Plan is assigned.
                    Scratch.Roles.End();
                    Plan=null;
                    Reactions=0;
                    Ready=false;
                }
            }

            internal void Begin(Duel game)
            {
                if(active) throw new InvalidOperationException("Overlapping controller preparation.");
                if(work.Length==0) work=new Work?[game.SeatCount];
                seats.Begin(game,game.SeatCount);
                active=true;
            }

            internal void Add(int seat) => seats.Add(seat);

            partial void Prepared(int seat,Work item);
            partial void Discarded();
            partial void Joined();

            private void Prepare(int index)
            {
                int seat=seats.Rows[index];
                var item=work[seat]!;
                item.Prepare();
                Prepared(seat,item);
            }

            private void Discard()
            {
                foreach(int seat in seats.Rows) work[seat]!.Discard();
                Discarded();
            }

            internal void Settle(Duel game)
            {
                if(seats.Count==1)
                {
                    int seat=seats.Rows[0];
                    var item=work[seat]??=new Work();
                    game.RidgeThink(game.ControllerView(seat,selection:item.Selection));
                    return;
                }
                using(BeginCut(game))
                {
                    int owners=0;
                    foreach(int seat in seats.Rows) owners|=1<<seat;
                    foreach(int seat in seats.Rows)
                    {
                        var item=work[seat]??=new Work();
                        item.Input=game.ControllerView(seat,owners,item.Selection);
                        item.Scratch.Begin(game,item.Input);
                    }
                }
                if(!game.CandidateKernel.Serial)
                    RidgePreparation.Run(seats.Count,Prepare,Discard);
                else for(int i=0;i<seats.Count;i++) Prepare(i);
                Joined();
                foreach(int seat in seats.Rows)
                {
                    var item=work[seat]!;
                    // Validate every prepared view and task before any seat can issue.
                    // A same-tick replacement can have different sight and command rights.
                    var rules=item.Input.Rules;
                    if(!item.Ready || rules==null || rules.Seat!=seat || rules.Tick!=game.Tick ||
                        !game.InPlay(seat) || rules.ActiveMask!=game.ActiveMask ||
                        rules.SightMask!=game.SightMask(seat) ||
                        rules.ControlMask!=(game.Participants.ControlMask(seat)&game.ActiveMask) ||
                        (item.Input.Patrol ? item.Plan!=null : !ReferenceEquals(item.Plan?.View,rules)))
                        throw new InvalidOperationException("Incomplete controller cut.");
                    item.Selection.Check(rules);
                }
                foreach(int seat in seats.Rows)
                {
                    var item=work[seat]!;
                    game.RidgeThink(item.Input,item);
                    item.Discard();
                }
            }

            internal void End()
            {
                foreach(int seat in seats.Rows)
                {
                    var item=work[seat];
                    if(item==null) continue;
                    item.Discard();
                    item.Input=default;
                    item.Scratch.End();
                    item.Selection.End();
                }
                seats.Clear();
                active=false;
            }
        }

        private void RidgeThink(ControllerInput input,ControllerBatch.Work? prepared=null)
        {
            if (!input.Rules.InPlay(input.Rules.Seat)) return;
            // Preparation has joined. Plan memory and its nested commands
            // form one decision until the controller row has been recorded.
            RequireAuthority();
            recording?.BeforeWrite();
            settlingPlan=true;
            try { SettlePlan(input,prepared); }
            catch
            {
                InterruptAuthority();
                throw;
            }
            finally { settlingPlan=false; }
        }

        private void SettlePlan(ControllerInput input,ControllerBatch.Work? prepared)
        {
            var view=input.Rules;
            var opponent = opponents[view.Seat] ??= new RidgeOpponent();
#if CROSSING_PROBE
            Probe.Audit?.Decision(view);
            bool Issue(int seat, Directive order)
            {
                bool ok=Submit(seat,order,InputOrigin.Controller,out var result);
                if(!ok) Probe.Audit?.Refusal(order,result);
                return ok;
            }
#else
            Func<int,Directive,bool> Issue=BotOrder;
#endif
            // A shared tick runs one plan. An intervening patrol check cannot
            // spend stock, update raid memory or move the planning clock.
            var scratch=prepared?.Scratch ?? controllerScratch.Single;
            if(prepared==null) scratch.Begin(this,input);
            try
            {
                if(!input.Patrol) opponent.Think(view,Issue,scratch,prepared?.Plan,new PlanWriter(this));
                else if(prepared==null) RidgeOpponent.React(view,scratch,Issue);
                else foreach(var pick in scratch.Picks.Span.Slice(0,prepared.Reactions))
                    Issue(view.Seat,pick.Order);
            }
            finally
            {
                opponent.ReleaseCarriers();
                if(prepared==null) scratch.End();
            }
            // React and Think may change memory even when no order was issued.
            recording?.Decision(view.Seat);
        }

        private readonly struct GuardRank
        {
            internal readonly int Rank;
            internal readonly long Distance;
            internal GuardRank(int rank,long distance) { Rank=rank; Distance=distance; }

            // Keep the least suitable selected guard at the root. Only a
            // better candidate descends the heap. Sorting the survivors
            // would change neither membership nor original command order.
            internal static void Retain(Span<GuardRank> chosen,ref int count,Contact[] army,GuardRank item)
            {
                bool Better(GuardRank a,GuardRank b)
                {
                    if(a.Distance!=b.Distance) return a.Distance<b.Distance;
                    int left=army[a.Rank].Id,right=army[b.Rank].Id;
                    return left!=right ? left<right : a.Rank<b.Rank;
                }
                if(count<chosen.Length)
                {
                    int pos=count++;
                    while(pos>0)
                    {
                        int parent=(pos-1)/2;
                        if(!Better(chosen[parent],item)) break;
                        chosen[pos]=chosen[parent]; pos=parent;
                    }
                    chosen[pos]=item;
                    return;
                }
                if(count==0 || !Better(item,chosen[0])) return;
                int index=0;
                for(int child=1;child<count;child=2*index+1)
                {
                    if(child+1<count && Better(chosen[child],chosen[child+1])) child++;
                    if(!Better(item,chosen[child])) break;
                    chosen[index]=chosen[child]; index=child;
                }
                chosen[index]=item;
            }
        }

        // After the seat join only the writer can rent space or prime
        // routes. Never expose authoritative actors or route results.
        private readonly struct PlanWriter
        {
            private readonly Duel? game;
            internal PlanWriter(Duel game) => this.game=game;

            // A successful build can route its owner to a different target
            // before this same decision assigns haulers. Read only that
            // worker's current seat report, never the proposed building centre.
            internal Contact? Builder(DuelView view,Contact worker)
            {
                if(game==null || worker.Seat!=view.Seat || worker.Kind!=Hull.Worker) return null;
                var row=game.RuleContact(view.Seat,worker.Id);
                return row!=null && row.Seat==view.Seat && row.Kind==Hull.Worker && row.State==Work.Build ?
                    row : null;
            }

            // Grow only the seat's selected screen. Each assignment fills
            // its own prefix before reading it, so no old ranks are live.
            internal Span<GuardRank> Guards(PhaseColumn<GuardRank>? column,int count)
            {
                if(count==0) return Span<GuardRank>.Empty;
                return game!=null && column!=null ? column.Reserve(game,count) : new GuardRank[count];
            }

            // Allocate only for an actual repeated query. Never size a
            // clinic layer from the population of a healthy seat.
            private RidgeOpponent.InfluenceField? Reserve(RidgeOpponent.InfluenceField? field,int count)
            {
                if(game==null || field==null || count<CandidateGrid.MinRoster) return null;
#if CROSSING_CHECKS
                if(field.ForceScan) return null;
#endif
                field.Reserve(game,count);
                return field;
            }

            internal RidgeOpponent.InfluenceField? Prepare(RidgeOpponent.InfluenceField? field,
                DuelView view,Contact[] rows,RidgeOpponent.Influence layer)
            {
                var active=Reserve(field,rows.Length);
                active?.Refresh(view,rows,layer);
                return active;
            }

            internal RidgeOpponent.InfluenceField? Placement(RidgeOpponent.InfluenceField? field,
                DuelView view,in RidgeSite site,int extent)
            {
                var active=Reserve(field,view.Units.Length);
                active?.Placement(view,site,extent);
                return active;
            }

            internal ScoutBatch? Open(int scouts,int sites)
            {
                if(game==null || scouts<2) return null;
                var batch=game.controllerScratch.Scouts;
#if CROSSING_CHECKS
                if(batch.Serial) return null;
#endif
                batch.Begin(game,scouts,sites);
                return batch;
            }

            internal int Prepare(int seat,ReadOnlySpan<Directive> orders)
            {
                game!.BeginPreparedMarch(seat,orders);
                return game.recording?.InputCount ?? -1;
            }

#if CROSSING_CHECKS
            internal int ScoutInput => game?.recording?.InputCount ?? -1;

            internal void ScoutMarch(DuelView view,int building,(int X,int Y) point,int last,bool district,
                Directive order,bool accepted,int input) =>
                game?.ScoutMarchSubmitted(view.Seat,view.Tick,building,point,last,district,order,accepted,input);
#endif

            internal void Finish(int start,ReadOnlySpan<Directive> orders)
            {
                game!.EndPreparedMarch();
                if(start>=0) game.recording?.CompleteMarch(start,orders);
            }
        }

        private sealed class ScoutBatch
        {
            internal struct Choice
            {
                internal int Goal,Slot;
            }

            internal struct Lookout
            {
                internal int X,Y;
                internal sbyte Side;
                internal bool Blocked;
            }

            internal readonly PhaseColumn<Choice> Choices=new(ColumnUse.Planning);
            internal readonly PhaseColumn<Lookout> Sites=new(ColumnUse.Planning);
            internal readonly PhaseList<Directive> Orders=new(ColumnUse.Planning);
            internal readonly HashSet<int> Claims=new();
            private bool active;
#if CROSSING_CHECKS
            internal bool Serial { get; set; }
            internal int Batches,Hints,Revisions;
            internal bool Retired => !active && Orders.Count==0 && Claims.Count==0;
#endif
            internal void Begin(Duel game,int scouts,int sites)
            {
                if(active) throw new InvalidOperationException("Overlapping scout orders.");
                Choices.Reserve(game,scouts);
                Sites.Reserve(game,sites).Clear();
                Orders.Begin(game,scouts);
                active=true;
            }

            internal void End()
            {
                Claims.Clear();
                Orders.Clear();
                active=false;
            }
        }

        // One per planning seat. The only match inputs are the same filtered
        // snapshot and command validator used by a player. No live Unit refs.

        private sealed partial class RidgeOpponent
        {
            // Picks are either the ordered patrol response or a provisional
            // tactical choice. Only a committed attack may issue a directive.
            internal readonly struct Pick
            {
                internal readonly int Unit,Foe;
                internal readonly bool Defend;
                internal Pick(int unit,int foe,bool defend)
                { Unit=unit; Foe=foe; Defend=defend; }
                internal Directive Order => new Directive(Maneuver.Attack,Unit,Foe);
            }

            // A producer, survey or construction site is overrun on a tie.
            // Count only the current report's armed enemies and the remaining
            // army. Boarding and field service can shrink that army mid-plan.
            private static int PressureRange(DuelView view,Contact c,bool enemy) => enemy
                ? view.Config.Reach(c.Kind)+view.Config.Speed(c.Kind,view.FactionOf(c.Seat))*ChaseSeconds
                : RidgeAdvance.Sight(view,c.Kind);

            private static bool Covers(Contact c,bool enemy,int x,int y,long square) =>
                (enemy ? RidgeTargeting.PointLine(c,x,y).Square : Distance(c,x,y))<=square;

            // One query stream per role per decision. A short scan must not
            // build a field. Charge only rows actually tested before a result.
            private struct PressureQuery
            {
                private readonly InfluenceField? field;
                private readonly bool enemy;
                private Contact[]? indexed;
                private long tested;
#if CROSSING_CHECKS
                internal long Scanned => tested;
#endif

                internal PressureQuery(bool enemy,InfluenceField? field)
                {
#if CROSSING_CHECKS
                    if(field?.ForceScan==true) field=null;
#endif
                    this.enemy=enemy; this.field=field; indexed=null; tested=0;
                }

                internal int Count(DuelView view,Contact[] rows,int x,int y,int limit=int.MaxValue)
                {
                    // Preparing a layer visits every row for ranges and tiles.
                    if(field!=null && rows.Length>=CandidateGrid.MinRoster && tested>=2L*rows.Length)
                    {
                        if(indexed!=rows)
                        {
                            field.Refresh(view,rows,enemy ? Influence.Threat : Influence.Support);
                            indexed=rows;
                        }
                        return field.Count(rows,enemy,x,y,limit);
                    }
                    int total=0;
                    foreach(var c in rows)
                    {
                        tested++;
                        if(Covers(c,enemy,x,y,Squared(PressureRange(view,c,enemy))) && ++total>limit) break;
                    }
                    return total;
                }
            }

            internal enum Influence { Threat,Support,Pickup,Repair }

            // Keep only numeric rank memberships between cuts. A replacement
            // at the same rank may reuse the same conservative tiles, never
            // the old contact, range, orientation or sighting. Discarded plans
            // and cold restores need no serialized field state.
            internal sealed class InfluenceField
            {
                private struct Stamp
                {
                    internal long RangeSquared,Radius;
                    internal (int Left,int Top,int Right,int Bottom) Tiles;
                }

                private readonly PhaseColumn<Stamp> stamps=new(ColumnUse.Planning);
                private readonly Dictionary<(int X,int Y),Dictionary<int,uint>> tiles=new();
                private int seat=-1,count,shift;
#if CROSSING_CHECKS
                internal bool ForceScan;
                internal int Rebuilds,Added,Removed,Refined;
#endif
                internal void Reserve(Duel owner,int possible)
                {
                    if(possible>=CandidateGrid.MinRoster)
                        stamps.Reserve(owner,Math.Max(count,possible),count);
                }

                private static int Tile(long point,int shift) => (int)(point>>shift);

                // Real coordinates always come from this cut. Only membership
                // in the conservative tile ranges can survive a replan.
                private readonly ref struct Centres
                {
                    private readonly Contact[]? role;
                    private readonly bool target;
                    private readonly DuelView.ContactRows? report;
                    private readonly ReadOnlySpan<RidgeVision.Source> eyes;
                    internal readonly int Length;
                    internal Centres(Contact[] rows,bool target) : this()
                    { role=rows; this.target=target; Length=rows.Length; }
                    internal Centres(DuelView.ContactRows rows) : this()
                    { report=rows; Length=rows.Length; }
                    internal Centres(ReadOnlySpan<RidgeVision.Source> sources) : this()
                    { eyes=sources; Length=sources.Length; }

                    internal (int,int,int,int) Bounds(int i,long radius,int shift)
                    {
                        int x,y;
                        if(!eyes.IsEmpty) { x=eyes[i].X; y=eyes[i].Y; }
                        else
                        {
                            var c=role==null ? report![i] : role[i];
                            x=target ? c.TargetX : c.X;
                            y=target ? c.TargetY : c.Y;
                        }
                        return (Tile(x-radius,shift),Tile(y-radius,shift),Tile(x+radius,shift),Tile(y+radius,shift));
                    }
                }
                private void Paint(int rank,in Stamp stamp,bool add)
                {
#if CROSSING_CHECKS
                    if(add) Added++; else Removed++;
#endif
                    int word=rank>>5;
                    uint bit=1u<<(rank&31);
                    var box=stamp.Tiles;
                    for(int by=box.Top;by<=box.Bottom;by++)
                    for(int bx=box.Left;bx<=box.Right;bx++)
                    {
                        var key=(bx,by);
                        if(add)
                        {
                            if(!tiles.TryGetValue(key,out var bucket)) tiles.Add(key,bucket=new());
                            bucket.TryGetValue(word,out uint bits);
                            bucket[word]=bits|bit;
                        }
                        else
                        {
                            var bucket=tiles[key];
                            uint bits=bucket[word]&~bit;
                            if(bits!=0) bucket[word]=bits;
                            else if(bucket.Remove(word) && bucket.Count==0) tiles.Remove(key);
                        }
                    }
                }

                // Include rotated foundation corners in the repair query.
                // CivicReach refines each candidate using the reported pose.
                private static int CivicExtent(RidgeMap map,Hull kind) =>
                    RidgeDesigns.Building(kind) ? RidgeBody.Bound(kind,map.Scale) : map.Scale.Radius(kind);

                internal void Refresh(DuelView view,Contact[] rows,Influence layer)
                {
                    var data=stamps.Span;
                    bool targets=layer==Influence.Pickup;
                    long clinic=layer==Influence.Repair ? (long)view.Config.RelaySight+CivicExtent(view.Layout,Hull.Clinic) : 0;
                    long largest=0;
                    for(int i=0;i<rows.Length;i++)
                    {
                        var c=rows[i];
                        long radius;
                        if(targets) radius=view.Layout.Scale.Gap(Hull.Worker,c.Kind);
                        else if(layer==Influence.Repair) radius=clinic+CivicExtent(view.Layout,c.Kind);
                        else
                        {
                            bool enemy=layer==Influence.Threat;
                            int range=PressureRange(view,c,enemy);
                            data[i].RangeSquared=Squared(range);
                            radius=Math.Abs((long)range);
                            if(enemy) radius+=RidgeBody.Bound(c.Kind,c.Scale);
                        }
                        data[i].Radius=radius;
                        largest=Math.Max(largest,radius);
                    }
                    Spread(view.Seat,new Centres(rows,targets),largest);
                }

                internal void Survey(DuelView view,ReadOnlySpan<RidgeVision.Source> eyes)
                {
                    var data=stamps.Span;
                    long largest=0;
                    for(int i=0;i<eyes.Length;i++)
                    {
                        long radius=eyes[i].Range(view.Config).Limit;
                        data[i].Radius=radius;
                        largest=Math.Max(largest,radius);
                    }
                    Spread(view.Seat,new Centres(eyes),largest);
                }

                internal void Placement(DuelView view,in RidgeSite site,int extent)
                {
                    var rows=view.Units;
                    var data=stamps.Span;
                    long largest=0;
                    for(int i=0;i<rows.Length;i++)
                    {
                        var kind=rows[i].Kind;
                        long radius=RidgeStats.Mobile(kind) ? (long)extent+
                            site.Scale.Wall(kind) : 0;
                        data[i].Radius=radius;
                        largest=Math.Max(largest,radius);
                    }
                    Spread(view.Seat,new Centres(rows),largest);
                }

                private void Spread(int owner,Centres rows,long largest)
                {
                    var data=stamps.Span;
                    // Power-of-two pitch bounds each stamp to four tiles,
                    // including negative coordinates and wide rotated sites.
                    int nextShift=0;
                    while((1L<<nextShift)<2*largest) nextShift++;
                    int common=Math.Min(count,rows.Length);
                    bool rebuild=seat!=owner || nextShift!=shift;
                    if(!rebuild)
                    {
                        // A replacement costs one erase and one insertion.
                        int edits=Math.Abs(count-rows.Length);
                        for(int i=0;i<common && edits<rows.Length;i++)
                            if(data[i].Tiles!=rows.Bounds(i,data[i].Radius,shift)) edits+=2;
                        rebuild=edits>=rows.Length;
                    }
                    if(rebuild)
                    {
#if CROSSING_CHECKS
                        Rebuilds++;
#endif
                        tiles.Clear();
                        common=0;
                    }
                    else for(int i=rows.Length;i<count;i++) Paint(i,data[i],false);
                    shift=nextShift;
                    for(int i=0;i<rows.Length;i++)
                    {
                        var box=rows.Bounds(i,data[i].Radius,shift);
                        if(i<common)
                        {
                            if(data[i].Tiles==box) continue;
                            Paint(i,data[i],false);
                        }
                        data[i].Tiles=box;
                        Paint(i,data[i],true);
                    }
                    seat=owner;
                    count=rows.Length;
                }

                // Read-only, allocation-free traversal of one candidate tile.
                // A caller can count, reject or test existence. Actor choice
                // and retries stay in report order outside this iterator.
                internal struct Local
                {
                    private Dictionary<int,uint>.Enumerator words;
                    private uint bits;
                    private int start;
                    private readonly bool active;
                    internal Local(Dictionary<int,uint> bucket)
                    { words=bucket.GetEnumerator(); bits=0; start=0; active=true; }

                    internal int Next()
                    {
                        if(bits==0)
                        {
                            if(!active || !words.MoveNext()) return -1;
                            start=words.Current.Key<<5;
                            bits=words.Current.Value;
                        }
                        return start+RidgeBits.TakeBit(ref bits);
                    }
                }

                internal Local At(int x,int y) =>
                    tiles.TryGetValue((Tile(x,shift),Tile(y,shift)),out var bucket) ? new Local(bucket) : default;

                internal int Count(Contact[] rows,bool enemy,int x,int y,int limit)
                {
                    var local=At(x,y);
                    var data=stamps.Span;
                    int total=0;
                    for(int i=local.Next();i>=0;i=local.Next())
                    {
#if CROSSING_CHECKS
                        Refined++;
#endif
                        if(Covers(rows[i],enemy,x,y,data[i].RangeSquared) && ++total>limit) return total;
                    }
                    return total;
                }
            }

            // The commander has settled the economy, cargo, boarding and
            // field assignments. Only this remaining army can take a slot.
            // Formation ranks always refer to its original report order.
            private readonly struct WaveObjective
            {
                internal readonly int Destination,ReservePad;
                internal readonly Contact? Site;
                private readonly bool advancing,incoming,threatened;
                private readonly int screen,reinforce;
                private readonly (int X,int Y) fallback;

                internal WaveObjective(Decision plan,int members,int destination,int pad,Contact? site,
                    (int X,int Y) expansion,bool incoming,bool advancing,bool raid,bool threatened)
                {
                    Destination=destination; ReservePad=pad; Site=site;
                    this.advancing=advancing; this.incoming=incoming; this.threatened=threatened;
                    var view=plan.View;
                    // Retain the opening screen, then cover growing
                    // production, live raids and multiple crossing fronts.
                    // Emergency reinforcement never recalls the entire push.
                    int posts=Math.Max(0,plan.Works-1)+(plan.Dock ? 1 : 0);
                    int sections=members/plan.Opening;
                    int demand=Math.Max((view.Config.AttackStrength+1)/2,
                        sections+Math.Min(sections,plan.Fronts-1)+posts+plan.Pressure+plan.Depleted);
                    screen=incoming && (raid || members>=plan.Strength || threatened)
                        ? Math.Max(0,Math.Min(members/3,demand)+plan.Shift) : 0;
                    reinforce=threatened ? Math.Max(2,plan.Pressure+plan.Depleted) : 0;
                    fallback=view.Layout.FreePlacement ? (site?.X??expansion.X,site?.Y??expansion.Y)
                        : view.Layout.Pad(pad);
                }

                internal const byte Attack=0,Hold=1,Lead=2;
                internal void Assign(DuelView view,Contact[] army,Span<byte> roles,PlanWriter writer,
                    PhaseColumn<GuardRank>? guards)
                {
                    bool forward=view.Layout.FreePlacement && Site!=null && !view.Layout.InHomeland(view.HomePad,Site.X,Site.Y);
                    bool Eligible(Contact c) => c.Kind==Hull.Patrol &&
                        (forward || view.Layout.InHomeland(view.HomePad,c.X,c.Y));
                    int available=0;
                    for(int i=0;i<army.Length;i++)
                    {
                        var c=army[i];
                        roles[i]=incoming && army.Length>=3 && c.Kind==Hull.Lead ? Lead :
                            !advancing && view.Layout.InHomeland(view.HomePad,c.X,c.Y) ? Hold : Attack;
                        if(Eligible(c)) available++;
                    }
                    int keep=threatened ? Math.Max(screen,Math.Min(screen+reinforce,(available+1)/2)) : screen;
                    if(keep>0 && available>0)
                    {
                        var nearest=writer.Guards(guards,Math.Min(available,keep));
                        int count=0;
                        for(int i=0;i<army.Length;i++)
                            if(Eligible(army[i]))
                                GuardRank.Retain(nearest,ref count,army,
                                    new GuardRank(i,Distance(army[i],fallback.X,fallback.Y)));
                        for(int i=0;i<count;i++) roles[nearest[i].Rank]=Hold;
                    }
                    CheckWave(view,army,roles,screen,reinforce,fallback,Site,incoming,advancing);
                }
            }

            // Price a lost public crossing on the seat's terrain. An open
            // upstream deck need not connect either district to this reach.
            // Cache only the route result for one immutable map, warning mask,
            // direction and producer. Never hold a contact or a private order.
            private WeakReference<RidgeMap>? repairSurvey;
            private (PassageSet Open,PassageSet Lost,int Home,int Producer,int X,int Y,int Heading) repairKey;
            private PassageSet repairMask;

            private PassageSet CutOffPassages(DuelView view,Contact? producer)
            {
                var map=view.Layout;
                var lost=map.PublicMask.Except(map.OpenMask);
                if(lost.IsEmpty) return default;
                var open=map.OpenMask;
                for(int i=0;i<view.Passages.Length;i++)
                {
                    if(view.Passages[i].Warning>0) open=open.Without(i);
                    if(view.Passages[i].LastSeen<0 || view.Passages[i].Open) lost=lost.Without(i);
                }
                // Restoring a known crossing when no serviceable deck
                // remains does not rely on a route search.
                if(lost.IsEmpty || open.IsEmpty) return lost;
                var key=(open,lost,view.HomePad,producer?.Id??0,producer?.X??0,producer?.Y??0,producer?.Heading??0);
                if(key==repairKey && repairSurvey!=null && repairSurvey.TryGetTarget(out var prior) && prior==map)
                    return lost.Intersect(repairMask);
                var travel=map.WithPassages(open);
                PassageSet cut=default;
                foreach(int i in lost)
                {
                    var home=producer==null ? map.Pad(view.HomePad) : (producer.X,producer.Y);
                    int bank=RidgeBridgePermit.EndOf(map,i,home.X,home.Y);
                    var near=map.Approach(i,bank);
                    var far=map.Approach(i,1-bank);
                    Battlefield.RouteResolution Through((int X,int Y) from) =>
                        RidgeConvoy.PlanLeg(null,travel,Hull.Patrol,from.X,from.Y,far.X,far.Y).Resolution;
                    if(Through(near)==Battlefield.RouteResolution.Unreachable)
                    {
                        cut=cut.With(i);
                        continue;
                    }
                    // The reported static exits can prove a blockade. A
                    // bounded search on a fitted exit cannot establish one.
                    if(producer==null || !map.FreePlacement) continue;
                    var lot=ReportedSite(view,producer);
                    bool blocked=true;
                    for(int face=0;face<RidgeSite.ExitCount;face++)
                    {
                        var exit=RidgeConvoy.Door(lot,Hull.Patrol,face);
                        if(!RidgeConvoy.Fits(travel,Hull.Patrol,exit.X,exit.Y)) continue;
                        // Neither an available exit nor an incomplete query
                        // allows this known closure to count as isolation.
                        if(Through(exit)==Battlefield.RouteResolution.Unreachable) continue;
                        blocked=false;
                        break;
                    }
                    if(blocked) cut=cut.With(i);
                }
                if(repairSurvey==null) repairSurvey=new WeakReference<RidgeMap>(map);
                else repairSurvey.SetTarget(map);
                repairKey=key;
                return repairMask=cut;
            }

            private static RidgeMap BridgeTravel(DuelView view,Contact hand)
            {
                var map=view.Layout;
                var open=map.OpenMask;
                for(int k=0;k<view.Passages.Length;k++)
                    if(view.Passages[k].Warning>0 && !map.OnFailedSection(k,hand.X,hand.Y)) open=open.Without(k);
                return map.WithPassages(open);
            }

            // Workers and specialist rigs follow ApproachBridge. The order
            // names a reach, never an override of the first reachable face.
            private const int BridgeStands=2*RidgeBridgePermit.BridgeFaces;
            private static (int X,int Y) BridgeStand(RidgeMap map,int span,int near,int west,int east,
                Hull kind,int index,out int end)
            {
                end=index<RidgeBridgePermit.BridgeFaces ? near : 1-near;
                return RidgeBridgePermit.BridgeFace(map,span,end,west,east,kind,index%RidgeBridgePermit.BridgeFaces);
            }

            // Straight travel to a centre face, less the reach of its side
            // faces and rounding. A real route may only increase this floor.
            internal static double BridgeWorkFloor(Contact worker,RidgeMap map,int span,int west,int east,int ticks)
            {
                var first=RidgeBridgePermit.BridgeFace(map,span,0,west,east,worker.Kind,0);
                var second=RidgeBridgePermit.BridgeFace(map,span,1,west,east,worker.Kind,0);
                long square=Math.Min(Distance(worker,first.X,first.Y),Distance(worker,second.X,second.Y));
                double lower=Math.Max(0,Math.Sqrt(square)-map.FullHalfWidth(span)-2);
                return lower*Rate/worker.Speed+ticks;
            }

            private static double BridgeVisitFloor(Contact worker,RidgeMap map,int span,RidgeBridgePermit permit)
            {
                if(!permit.ChooseSite)
                    return BridgeWorkFloor(worker,map,span,map.SpanNearY(span),map.SpanFarY(span),permit.Ticks);
                // A proposed deck may move in Y. The surveyed X anchors
                // remain fixed, and both sets of faces stay within this reach.
                long first=Math.Abs((long)worker.X-map.BridgeAnchor(span,0).X);
                long second=Math.Abs((long)worker.X-map.BridgeAnchor(span,1).X);
                long reach=map.Scale.Service(worker.Kind)+map.FullHalfWidth(span)+1L;
                return Math.Max(0,Math.Min(first,second)-reach)*(double)Rate/worker.Speed+permit.Ticks;
            }

            private static double BridgeWalk(DuelView view,Contact hand,int i,int west,int east,
                out (int X,int Y) stand)
            {
                var map=view.Layout;
                var travel=BridgeTravel(view,hand);
                int near=RidgeBridgePermit.EndOf(map,i,hand.X,hand.Y,west,east);
                for(int index=0;index<BridgeStands;index++)
                {
                    var p=BridgeStand(map,i,near,west,east,hand.Kind,index,out _);
                    var path=FieldRoute(hand.X,hand.Y,p.X,p.Y,travel,hand.Kind);
                    if(path==null) continue;
                    stand=p;
                    return RidgeStanding.RouteLength(hand.X,hand.Y,path);
                }
                stand=default;
                return double.PositiveInfinity;
            }

            // An open deck end can fall inside the broad commercial shore
            // apron. Keep the crossing leg distinct from a trip to the pier.
            // Once within one body spacing on the far bank, start the next
            // leg instead of requiring the whole column to stand on one mark.
            private static bool CrossingMarch(DuelView view,Contact unit,out bool leaving)
            {
                leaving=false;
                if(unit.Kind!=Hull.Patrol || unit.State!=Work.Move || unit.EscortId!=0 ||
                    unit.RouteHeld || unit.Duty!=Duty.Off || unit.Flags!=OrderFlags.None) return false;
                var map=view.Layout;
                int gap=map.Scale.Gap(unit.Kind,unit.Kind);
                foreach(int i in map.OpenMask)
                {
                    if(view.Passages[i].Warning>0) continue;
                    int bank=HomeEnd(map,view.HomePad,i);
                    int dir=bank==0 ? 1 : -1;
                    var exit=map.BridgeAnchor(i,1-bank);
                    int offset=Math.Abs(unit.TargetY-exit.Y);
                    if((unit.TargetX,unit.TargetY)!=exit &&
                        (unit.TargetX!=exit.X+dir*gap || offset!=0 && offset!=gap)) continue;
                    leaving=dir*(unit.X-map.SpanX(i))>0 &&
                        Distance(unit,unit.TargetX,unit.TargetY)<=Squared(gap);
                    return true;
                }
                return false;
            }

            // On a long surveyed bridge, a search grid row may miss the
            // entire deck. Finish crossing on the observed lane before
            // redistributing this wave. Each leg stays inside current sight.
            private static bool DeckLeg(DuelView view,Contact unit,out (int X,int Y) leg)
            {
                var map=view.Layout;
                leg=default;
                foreach(int i in map.OpenMask)
                {
                    if(Math.Abs(unit.X-map.SpanX(i))>map.SpanHalfLength(i) ||
                        Math.Abs(unit.Y-map.SpanYAt(i,unit.X))>map.LaneClearance(i) ||
                        view.Passages[i].Warning>0) continue;
                    int bank=HomeEnd(map,view.HomePad,i);
                    var exit=map.BridgeAnchor(i,1-bank);
                    int dx=exit.X-unit.X,dy=exit.Y-unit.Y;
                    if(dx==0) return false;
                    // The public anchor guides a crossing. Stopping every
                    // patrol on that one point can pin the entire column.
                    // Once across the centre line let the current rank clear
                    // the mouth in its lane, if that ground really fits.
                    int dir=bank==0 ? 1 : -1;
                    if(unit.State==Work.Move && dir*(unit.X-map.SpanX(i))>0)
                    {
                        int gap=map.Scale.Gap(unit.Kind,unit.Kind);
                        int through=exit.X+dir*gap;
                        // A detour can still occupy the steel after a
                        // patrol accepts its inland order. The public
                        // crossing must not pull it back onto the anchor.
                        if(dir*(unit.TargetX-exit.X)>0 &&
                            (RidgeBridgePermit.EndOf(map,i,unit.TargetX,unit.TargetY)!=bank ||
                             unit.TargetX==through && Math.Abs(unit.TargetY-exit.Y)<=gap))
                        {
                            leg=(unit.TargetX,unit.TargetY);
                            return true;
                        }
                        if((unit.TargetX,unit.TargetY)==exit)
                        {
                            double offset=unit.Y-map.SpanYAt(i,unit.X);
                            int shift=map.LaneClearance(i)-map.Scale.Wall(unit.Kind)>=gap &&
                                Math.Abs(offset)*2>=gap ? Math.Sign(offset)*gap : 0;
                            int reach=RidgeAdvance.Sight(view,unit.Kind);
                            for(int lane=0;lane<(shift==0 ? 1 : 2);lane++)
                            {
                                int y=exit.Y+(lane==0 ? shift : 0);
                                if(Squared(through-unit.X)+Squared(y-unit.Y)>Squared(reach) ||
                                    !RidgeConvoy.Clear(map,unit.Kind,unit.X,unit.Y,through,y)) continue;
                                leg=(through,y);
                                return true;
                            }
                        }
                    }
                    if(unit.State==Work.Move && (unit.TargetX-unit.X)*Math.Sign(dx)>0 &&
                        Math.Abs(unit.TargetX-exit.X)<Math.Abs(dx) &&
                        Math.Abs(unit.TargetY-map.SpanYAt(i,unit.TargetX))<=map.LaneClearance(i))
                    {
                        leg=(unit.TargetX,unit.TargetY);
                        return true;
                    }
                    int sight=RidgeAdvance.Sight(view,unit.Kind);
                    if(sight<=0) return false;
                    double distance=Battlefield.Length(dx,dy);
                    leg=distance<=sight ? exit :
                        (unit.X+(int)(dx*(sight/distance)),unit.Y+(int)(dy*(sight/distance)));
                    return leg.X!=unit.X && RidgeConvoy.Clear(map,unit.Kind,unit.X,unit.Y,leg.X,leg.Y);
                }
                return false;
            }

            // Keep a surveyed leg that advances on either of the two
            // currently usable exits. Sort the pair by public crossing ID
            // so a change in objective priority cannot swap both columns.
            // The current plan removes unsafe or closed crossings up front.
            private static (int X,int Y) PatrolEntry(RidgeMap map,int home,Contact unit,
                int rank,int main,int wing)
            {
                (int X,int Y) Exit(int span)=>map.BridgeAnchor(span,1-HomeEnd(map,home,span));
                if(wing<0) return Exit(main);
                var a=Exit(Math.Min(main,wing));
                var b=Exit(Math.Max(main,wing));
                if(unit.State==Work.Move)
                {
                    var target=(unit.TargetX,unit.TargetY);
                    if(target==a || target==b) return target;
                    bool Nearer((int X,int Y) end)=>
                        Squared(unit.TargetX-end.X)+Squared(unit.TargetY-end.Y)<Distance(unit,end.X,end.Y);
                    bool first=Nearer(a);
                    if(first!=Nearer(b)) return first ? a : b;
                }
                return (rank&1)==0 ? a : b;
            }

            // A single far-bank objective otherwise pulls the whole wave
            // through the same shortest lane. Find the nearest two usable
            // exits once per wave, excluding fire in this seat's report.
            private (int Main,int Wing) PatrolCrossings(Decision plan,int objective)
            {
                var map=plan.View.Layout;
                if (!map.FreePlacement || objective<0 || map.OpenMask.Count<2) return (-1,-1);
                var goal=search[objective].Point;
                int home=plan.View.HomePad;
                int first=-1,second=-1;
                long best=long.MaxValue,next=long.MaxValue;
                foreach (int i in map.OpenMask)
                {
                    int bank=HomeEnd(map,home,i);
                    if(RidgeBridgePermit.EndOf(map,i,goal.X,goal.Y)==bank) continue;
                    var from=map.BridgeAnchor(i,bank);
                    var to=map.BridgeAnchor(i,1-bank);
                    long gap=Squared(goal.Y-to.Y)+Squared(goal.X-to.X);
                    if (gap>=next || plan.View.Passages[i].Warning>0 || !RidgeConvoy.Clear(map,Hull.Patrol,from.X,from.Y,to.X,to.Y) ||
                        plan.UnderFire(from.X,from.Y) || plan.UnderFire(to.X,to.Y) ||
                        plan.UnderFire(map.SpanX(i),map.SpanY(i))) continue;
                    if (gap<best) { second=first; next=best; first=i; best=gap; }
                    else { second=i; next=gap; }
                }
                return (first,second);
            }

            static partial void CheckLanes(DuelView view,int[] assigned,int total,int alloy);

            static partial void CheckWave(DuelView view,Contact[] army,ReadOnlySpan<byte> roles,int screen,
                int reinforce,(int X,int Y) fallback,Contact? site,bool incoming,bool advancing);

            // Every simultaneous preparation has a distinct lease.
            internal sealed class Columns
            {
                internal readonly RoleArena Roles=new();
                internal readonly InfluenceField Threat=new(),Support=new(),Pickup=new(),Repair=new(),Placement=new();
                internal readonly SurveySight Sight=new();
                internal readonly PhaseColumn<SupplyRank> Supply=new(ColumnUse.Planning);
                internal readonly PhaseColumn<GuardRank> Guards=new(ColumnUse.Planning);
                internal readonly PhaseColumn<Pick> Picks=new(ColumnUse.Planning);
                internal readonly PhaseColumn<byte> Tags=new(ColumnUse.Planning);
                internal readonly PhaseColumn<uint> Areas=new(ColumnUse.Planning,bits:true);
                internal readonly PhaseColumn<FireIndex.Branch> Branches=new(ColumnUse.Planning);
                private bool active;
                private int sites;

                internal void Begin(Duel owner,ControllerInput input)
                {
                    if(active) throw new InvalidOperationException("Controller scratch is already in use.");
                    Picks.Reserve(owner,input.Rules.Contacts.Length-input.Foreign);
                    if(!input.Patrol)
                    {
                        Tags.Reserve(owner,input.Rules.Contacts.Length);
                        if(input.Foreign>0)
                        {
                            Threat.Reserve(owner,input.Foreign);
                            Support.Reserve(owner,input.Rules.Contacts.Length-input.Foreign);
                        }
                        Supply.Reserve(owner,input.Rules.Layout.SiteTotal);
                        sites=input.Rules.Layout.SiteTotal;
                        Areas.Reserve(owner,CandidateWords(input.Foreign));
                    }
                    if(input.Foreign>=CandidateGrid.MinRoster)
                        Branches.Reserve(owner,checked(2*input.Foreign));
                    // Publish the sight bound only after all allocations
                    // have succeeded, including on single-seat retries.
                    if(!input.Patrol && input.Rules.Layout.FreePlacement) Sight.Reserve(owner,input);
                    active=true;
                }
                internal void End()
                {
                    Roles.End();
                    Sight.End();
                    if(sites!=0) Supply.Span.Slice(0,sites).Clear();
                    sites=0;
                    active=false;
                }
            }

            private readonly int[] inspected = new int[RidgeLayout.PadCount];
            private readonly bool[] lastOccupied = new bool[RidgeLayout.PadCount];
            private readonly bool[] exhausted = new bool[RidgeLayout.MaxSites];
            private bool advancing;

            // Two distinct reported intruders per producer suffice. Never use
            // a remembered enemy as a target or a reason to keep chasing.
            internal struct Watch
            {
                internal int First, Second, Last;
                internal bool Heavy;
            }
            private readonly Dictionary<int, Watch> watches = new Dictionary<int, Watch>();
            private const int AlertRange=16000;
            static partial void AlertSurface();
            private Contact? Threatened(Decision plan)
            {
                var view=plan.View;
                Contact? candidate=null;
                int newest=-1;
                if(view.Config.AIMemory==0) { watches.Clear(); return null; }
                // A replacement on the same ground has no inherited sightings.
                if (watches.Count != 0)
                    foreach (var id in watches.Keys.ToArray())
                        if (plan.Own(id)==null) watches.Remove(id);
                for(int i=0;i<plan.Producers.Length;i++)
                {
                    var baseUnit=plan.Producers[i];
                    if(baseUnit.BuildTicks!=0) continue;
                    watches.TryGetValue(baseUnit.Id, out var watch);
                    if(view.Tick<watch.Last || view.Tick-watch.Last>view.Config.AIMemory) watch=default;
                    bool present=plan.Observe(i,ref watch);
                    if(!present && view.Tick-watch.Last>=view.Config.AIMemory) watch=default;
                    if (watch.First != 0) watches[baseUnit.Id] = watch;
                    else watches.Remove(baseUnit.Id);
                    if(watch.Second!=0 && watch.Last>newest)
                    {
                        candidate=baseUnit;
                        newest=watch.Last;
                    }
                }
                return candidate;
            }

            // Tactical policy. Do not extend visibility, even when an ally
            // designates a target. A defence may pursue for two seconds past
            // its own sight. Carriers favour jobs within a short local haul.
            private const int ChaseSeconds=FrontierCampus.ReactionSeconds, LocalHaulSeconds=17;
            private static long Squared(long n) => n*n;
            private static long Distance(Contact unit, int x, int y)
            {
                long dx = unit.X - x, dy = unit.Y - y;
                return dx * dx + dy * dy;
            }

            // Probe the closest service stand on the caller's chart. An intact
            // chassis blocks its own centre. Keep all other obstacles in place.
            private static bool SalvageApproach(RidgeMap map,Contact worker,Wreck wreck,long distance)
            {
                int reach=WreckStand(map,wreck,false);
                int x=worker.X,y=worker.Y;
                if (distance>Squared(reach))
                {
                    double bearing=Math.Atan2(y-wreck.Y,x-wreck.X);
                    x=wreck.X+Round((reach-1)*Math.Cos(bearing));
                    y=wreck.Y+Round((reach-1)*Math.Sin(bearing));
                    if (!RidgeConvoy.Clear(map,worker.Kind,worker.X,worker.Y,x,y)) return false;
                }
                return map.Visible(x,y,wreck.X,wreck.Y) && map.WoodlandSight(x,y,wreck.X,wreck.Y);
            }

            // A firing position can require a detour beyond chase range.
            // Preserve an accepted attack on the newly chosen visible site.
            // Pursuit owns sight loss, route renewal and firing positions.
            private static bool KeepSiteAttack(DuelView view,Contact unit,Contact? foe) =>
                unit.Seat==view.Seat && unit.Kind==Hull.Patrol && unit.State==Work.Attack &&
                unit.Fire==FirePolicy.Free && unit.AttackId>0 && foe!=null && unit.AttackId==foe.Id &&
                foe.Health>0 && view.Hostile(foe.Seat) && RidgeDesigns.Building(foe.Kind) && foe.Kind!=Hull.Dock;

            // A spotter seeing the very building we are already approaching
            // must not divert us to an arbitrary terrain sample. Recheck
            // against the current seat report every decision. On sight loss
            // only ordinary exploration of a remembered site may continue.
            private static bool ApproachSite(DuelView view,Contact unit,RidgeSite? reported,
                bool exploring,Contact? foe,bool distant)
            {
                if(unit.Seat!=view.Seat || unit.Kind!=Hull.Patrol || reported is not RidgeSite site ||
                    !view.Hostile(site.Seat)) return false;
                if(foe==null) return exploring;
                if(!distant || foe.Health<=0 || foe.Seat!=site.Seat || unit.Fire!=FirePolicy.Free ||
                    unit.Duty!=Duty.Off || unit.EscortId!=0 || unit.BoardingId!=0 || unit.RouteHeld ||
                    unit.Flags!=OrderFlags.None || unit.AttackId>=0) return false;
                if(foe.Id==site.Id)
                    return foe.Kind==site.Kind && foe.X==site.X && foe.Y==site.Y &&
                        !RidgeStats.Mobile(foe.Kind) && foe.Kind!=Hull.Dock;
                // A distant defender appearing beside the works does not
                // change the column's destination. Approach the known site,
                // never the last position of a mobile. Local threats and
                // contacts outside this frontage still take precedence.
                return foe.Id>0 && RidgeStats.Mobile(foe.Kind) && !RidgeStats.Marine(foe.Kind) &&
                    site.Blocks(foe.X,foe.Y,RidgeAdvance.Sight(view,unit.Kind));
            }

            private static long ChaseSquare(DuelView view,Contact unit) =>
                Squared(RidgeAdvance.Sight(view,unit.Kind)+ChaseSeconds*unit.Speed);

            private static long CombatGap(Contact a,Contact b) =>
                RidgeTargeting.Line(a,b).Square;

            private static RidgeSite ReportedSite(DuelView view,Contact contact) =>
                new RidgeSite(contact);

            // Determine direction independently on each crossing. A seat can
            // approach one outlet from the left and another from the right.
            private static int HomeEnd(RidgeMap map,int home,int span)
            {
                var p=map.Pad(home);
                return RidgeBridgePermit.EndOf(map,span,p.X,p.Y);
            }

            private static bool HomePatrol(DuelView view, Contact unit) =>
                unit.Seat == view.Seat && unit.Kind == Hull.Patrol && view.Layout.InHomeland(view.HomePad,unit.X,unit.Y) &&
                unit.BoardingId == 0 && unit.EscortId == 0 && unit.Duty == Duty.Off &&
                unit.Detail.Mode == FieldOp.None && unit.Fire == FirePolicy.Free &&
                (unit.State is Work.Idle or Work.Attack ||
                    unit.State == Work.Move && view.Layout.InHomeland(view.HomePad,unit.TargetX,unit.TargetY));

            internal static int React(DuelView view,Columns scratch,Func<int,Directive,bool>? apply=null)
            {
                int seat=view.Seat,count=0;
                var intruders = view.Units.FindAll(c => view.Hostile(c.Seat) && view.Layout.InHomeland(view.HomePad,c.X,c.Y) &&
                    RidgeStats.Mobile(c.Kind) && RidgeStanding.Armed(c.Kind) && !RidgeStats.Marine(c.Kind));
                if (intruders.Length == 0) return 0;
                var search=new FireSearch { Scratch=scratch };
                try
                {
                    foreach (var unit in view.Units)
                    {
                        if (!HomePatrol(view, unit)) continue;
                        var foe = search.Target(unit,intruders,true,view);
                        if(foe==null || unit.AttackId==foe.Id) continue;
                        var pick=new Pick(unit.Id,foe.Id,true);
                        if(apply==null) scratch.Picks[count++]=pick;
                        else apply(seat,pick.Order);
                    }
                }
                finally { search.Dispose(); }
                return count;
            }

            internal void Think(DuelView view,Func<int,Directive,bool> apply,Columns? scratch=null,Decision? prepared=null,
                PlanWriter writer=default)
            {
                int seat = view.Seat;
                using var immediate=prepared==null ? new Decision(view,apply,scratch) : null;
                var plan=prepared ?? immediate!;
                prepared?.Bind(apply);
                apply=plan.Issue;
                Contact[] ours=plan.Team, seen=plan.Seen;
                var threatened=Threatened(plan);
                bool free = view.Layout.FreePlacement;
                if (free) ObservePickups(ours);
                // Preserve mobile obstruction and temporary-route holds. A
                // revealed deposit prevents this foundation permanently while
                // present. Use the same Stop as a player and never speculate
                // with the refund inside this frozen planning cut.
                if(free)
                    foreach(var hand in ours)
                        if(hand.RouteHeld && hand.Placement && hand.Flags==OrderFlags.None &&
                            hand.OrderInputs.Length==0 && view.DepositBlocksPlan(hand.Id))
                            apply(seat,new Directive(Maneuver.Stop,hand.Id));
                if (free) apply = ClearBlockedBays(plan,ours,apply);
                bool Available(Contact c) => c.BoardingId == 0 && c.State != Work.Board;
                Contact[] workers=plan.Workers, scouts=plan.Scouts, army=plan.Army;
                bool InHome(Contact c) => view.Layout.InHomeland(view.HomePad,c.X,c.Y);
                var repair=CutOffPassages(view,plan.Base);
                bool severed=!repair.IsEmpty || view.Layout.OpenMask.IsEmpty;
                bool raid = plan.Raid();
                bool Exposed(int x,int y,int buffer=0)=>plan.UnderFire(x,y,buffer);
                void Prioritise(int category)
                {
                    if (view.GridPriority != category) apply(seat, new Directive(Maneuver.Grid, 0, category));
                }
                bool canPowerStudy = view.PowerSupply >= view.Config.StudyPower &&
                    view.ComputeSupply >= view.Config.StudyCompute;
                bool canPowerTower=plan.CanPowerTower;
                int workforce = plan.Roster.LiveWorkers;
                // Only refund an impossible project when its occupied lab is
                // the last source of workers. Any other shortage can recover
                // without destroying paid progress.
                if (view.Research != 0 && !canPowerStudy && workforce == 0 && plan.Works == 1 &&
                    plan.Roster.Queued == 0 &&
                    apply(seat, new Directive(Maneuver.CancelResearch, view.ResearchSite)))
                {
                    Prioritise(RidgeGrid.Production);
                    return;
                }

                // A targeted evacuation leaves other reservations intact.
                // Keep workers inside until the local doors are out of fire.
                bool DoorsSafe(Contact works, int clearance = 0)
                {
                    int count = free ? RidgeSite.ExitCount : RidgeLayout.SlotCount;
                    for (int i = 0; i < count; ++i)
                    {
                        var exit = free ? ReportedSite(view,works).Exit(i) : view.Layout.ExitAt(works.Pad,i);
                        if (free && view.Layout.Blocked(exit.X,exit.Y)) continue;
                        if (Exposed(exit.X, exit.Y, clearance)) return false;
                    }
                    return true;
                }
                foreach (var resident in view.Residents)
                {
                    if (resident.Leaving) continue;
                    var host = plan.Own(resident.Host);
                    if (host != null && host.Kind!=Hull.Ferry && !host.HoldPost && !Exposed(host.X, host.Y) &&
                        DoorsSafe(host, view.Config.Speed(resident.Kind, view.Own) * ChaseSeconds))
                        apply(seat, new Directive(Maneuver.Evacuate, host.Id, resident.Id));
                }
                if (raid && plan.ShelterWorker(DoorsSafe,apply) is Contact sheltered)
                    workers=Array.FindAll(workers,c=>c!=sheltered);
                var threat=new PressureQuery(true,scratch?.Threat);
                var support=new PressureQuery(false,scratch?.Support);
                bool OverrunAt(int x,int y)
                {
                    int attackers=threat.Count(view,plan.Guns,x,y);
                    return attackers!=0 && support.Count(view,army,x,y,attackers)<=attackers;
                }
                bool Overrun(int pad)
                {
                    var p = view.Layout.Pad(pad);
                    return OverrunAt(p.X,p.Y);
                }
                bool escort = army.Any(c => c.Kind != Hull.Lead);

                // These are player orders. The same reported availability, sight and
                // Treasury must cover the subsequent construction and training pass.
                var site=view.HomeWorks;
                bool shop=view.Own==Side.FarShore;
                bool hasRack=site.HasNorthernOre(view.Own);
                bool needsCrew=site.Phase==SitePhase.Disabled || hasRack;
                bool Eligible(Contact w) => CampusReport.EmptyWorker(w.Kind,w.Cargo,w.Scrap,w.AmmoPack) &&
                    w.Duty==Duty.Off && w.WorkTicks==0 && !w.RouteHeld &&
                    (w.State==Work.Idle || w.State==Work.Gather);

                // The crew needs a route through known gun envelopes. A
                // district label neither grants nor rules out this work.
                bool SafeApproach(Contact w,(int X,int Y) goal) => FrontierCampus.TryPlan(view,w,goal)!=null;
                bool SendCrew(WorksAction action,int fee,bool localAlloy=false)
                {
                    if(plan.Alloy<fee) return false;
                    var goal=site.CrewGoal(view.Layout,seat,view.Own,action);
                    if(Exposed(goal.X,goal.Y)) return false;
                    if(action==WorksAction.Harvest)
                    {
                        var door=site.Door(view.Layout,seat,true);
                        if(Exposed(door.X,door.Y)) return false;
                    }
                    // A full shift plus another productive lane is not a spare hand.
                    // While local ore lasts, only idle surplus may leave for a distant rack.
                    bool spare=localAlloy && workers.Length>RidgeLayout.SlotCount &&
                        plan.Alloy<view.Config.Price(Hull.Depot);
                    foreach(var w in workers.Where(Eligible)
                        .OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>Distance(c,goal.X,goal.Y)).ThenBy(c=>c.Id))
                    {
                        if(localAlloy && !(spare && w.State==Work.Idle) &&
                            Distance(w,goal.X,goal.Y)>Squared(w.Speed*LocalHaulSeconds)) continue;
                        if(!SafeApproach(w,goal) || !apply(seat,new Directive(Maneuver.Found,w.Id,(int)action))) continue;
                        plan.Alloy-=fee;
                        workers=Array.FindAll(workers,c=>c!=w);
                        return true;
                    }
                    return false;
                }
                bool ChooseWorks(bool rich)
                {
                    // Commissioning and free relocation share their preview with
                    // the panel. Do not budget a worker twice in this decision.
                    bool SiteOrder(int worker)
                    {
                        if (!CampusReport.TryDestination(view,worker,rich,out int x,out int y) ||
                            Exposed(x,y) || CampusReport.Preview(view,worker,x,y).Length!=0) return false;
                        return apply(seat,new Directive(Maneuver.SiteWorks,worker,x,y));
                    }
                    if (shop) return SiteOrder(0);
                    int price=view.Config.WorksBuildPrice;
                    if (plan.Alloy<price) return false;
                    foreach (var worker in workers.Where(Eligible).OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>c.Id))
                    {
                        if (!SiteOrder(worker.Id)) continue;
                        workers=Array.FindAll(workers,c=>c!=worker);
                        plan.Alloy-=price;
                        return true;
                    }
                    return false;
                }
                RidgeSite? anchoring=null;
                void Commission()
                {
                    if(site.Builder!=0 || site.Busy || site.Phase==SitePhase.None || plan.Works==0 ||
                        free && site.Pending) return;
                    var cfg=view.Config;
                    if(site.Phase==SitePhase.Disabled)
                    {
                        // A cold wreck has no paid installation to replace. Hold a
                        // repair quote while an empty hand finishes unloading.
                        int fee=site.RecoveryCost(cfg);
                        if(!SendCrew(WorksAction.Rebuild,fee) && !raid && workers.Any(c=>c.Cargo>0 || c.WorkTicks>0))
                            plan.Alloy=Math.Max(0,plan.Alloy-fee);
                        return;
                    }
                    if(site.Phase!=SitePhase.Cold) return;
                    int defence=cfg.Price(Hull.Tower);
                    if(shop)
                    {
                        // Cold processing holds all receipts. Only a well supplied
                        // defensive opening can cover a depot and a local screen.
                        bool improve=cfg.AIStyle==2 && !raid && workers.Length>=2 &&
                            cfg.WorksPrime>cfg.WorksStock && plan.Alloy>=cfg.Price(Hull.Depot)+defence+cfg.Price(Hull.Patrol);
                        if (improve && !CampusReport.PrimeAt(view.Layout,site.X,site.Y) && ChooseWorks(true)) return;
                        if (CampusReport.AnchorPreview(view).Length!=0) { ChooseWorks(false); return; }
                    }
                    else if(!raid && workers.Length>=2)
                    {
                        int demand=view.PowerDemand+cfg.TowerPower+cfg.TrainPower+cfg.StudyPower;
                        int output=view.PowerSupply+cfg.WorksPower;
                        bool brownout=cfg.WorksReserve>cfg.WorksPower;
                        bool useful=cfg.WorksReserve>0 && demand>output-cfg.WorksReserve;
                        if(brownout || (cfg.AIStyle==2 && useful && plan.Alloy>=cfg.WorksBuildPrice+defence))
                        {
                            if(ChooseWorks(true)) return;
                        }
                    }
                    // The accepted order unfolds our shop immediately. Account
                    // for its new wall in later legs without taking another
                    // observation or changing the simultaneous controller cut.
                    if(apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission)) && shop && free)
                        anchoring=CampusReport.Proposed(seat,view.Own,site.X,site.Y,true,site.Heading,view.Layout.Scale);
                }
                Commission();

                // Only the current report owns claims. Hold every paid
                // worker and target out of the remaining plan, including
                // deliveries already on the road when this decision began.
                HashSet<int>? servicing=null;
                void Book(int worker,int gun)
                {
                    servicing??=new HashSet<int>();
                    servicing.Add(worker);
                    servicing.Add(gun);
                }
                foreach(var c in workers)
                    if(c.State==Work.Resupply) Book(c.Id,c.ResupplyId);
                bool NeedsPack(Contact c)=>c.Kind==Hull.Heavy && c.Rounds*2<=view.Config.Magazine &&
                    servicing?.Contains(c.Id)!=true && !c.RouteHeld &&
                    (c.State==Work.Idle || c.Rounds==0 && c.State is Work.Move or Work.Attack);
                // Keep two hands for the opening economy. Later, protect a
                // working pickup frontage and borrow idle hands before haulers.
                int unassignedHands=workers.Count(c=>c.State!=Work.Resupply);
                int budget=unassignedHands-Math.Max(2,Math.Min(RidgeLayout.SlotCount,workers.Length/2));
                if(budget>0 && army.Any(NeedsPack))
                {
                    var guns=army.Where(NeedsPack).OrderBy(c=>c.Rounds).ThenBy(c=>c.Id).ToArray();
                    bool FreeHand(Contact c)=>c.Duty==Duty.Off && !c.RouteHeld && !c.Placement &&
                        c.WorkTicks==0 && c.Cargo==0 && c.Scrap==0 && c.OrderInputs.Length==0 &&
                        c.Flags==OrderFlags.None && c.State is Work.Idle or Work.Gather;
                    // Index a report once. A hand is tested at most once, even
                    // after a failed route. Prefer a local crew at each front,
                    // then the best remaining candidate for this urgent wave.
                    var available=workers.Where(FreeHand).OrderByDescending(c=>c.AmmoPack>0)
                        .ThenBy(c=>c.State!=Work.Idle).ThenBy(c=>Distance(c,guns[0].X,guns[0].Y))
                        .ThenBy(c=>c.Id).ToArray();
                    int pitch=view.Config.Speed(Hull.Worker,view.Own)*LocalHaulSeconds;
                    (int,int) Region(Contact c)=>((c.X-RidgeLayout.OriginX+view.Layout.Margin)/pitch,(c.Y-view.Layout.Top)/pitch);
                    var local=new Dictionary<(int,int),Queue<Contact>>();
                    foreach(var c in available)
                    {
                        var key=Region(c);
                        if(!local.TryGetValue(key,out var line)) local[key]=line=new();
                        line.Enqueue(c);
                    }
                    int next=0;
                    var tried=new HashSet<int>();
                    Contact? Take(Contact gun)
                    {
                        if(local.TryGetValue(Region(gun),out var line))
                            while(line.Count>0)
                            {
                                var c=line.Dequeue();
                                if(tried.Add(c.Id)) return c;
                            }
                        while(next<available.Length)
                        {
                            var c=available[next++];
                            if(tried.Add(c.Id)) return c;
                        }
                        return null;
                    }
                    bool stores=plan.Producers.Any(c=>c.AmmoPack>0);
                    foreach(var gun in guns)
                    {
                        if(budget<=0 || tried.Count==available.Length) break;
                        bool funded=stores || plan.Alloy>=view.Config.PackCost;
                        if(Exposed(gun.X,gun.Y)) continue;
                        if(gun.State!=Work.Idle)
                        {
                            if((funded || available[0].AmmoPack>0) && apply(seat,new Directive(Maneuver.Stop,gun.Id)))
                            {
                                (servicing??=new HashSet<int>()).Add(gun.Id);
                                budget--;
                            }
                            continue;
                        }
                        var hand=Take(gun);
                        if(hand==null || !funded && hand.AmmoPack==0 || Exposed(hand.X,hand.Y) ||
                            !apply(seat,new Directive(Maneuver.Resupply,hand.Id,gun.Id))) continue;
                        if(hand.AmmoPack==0) plan.Alloy=Math.Max(0,plan.Alloy-view.Config.PackCost);
                        Book(hand.Id,gun.Id);
                        budget--;
                    }
                }
                if(servicing!=null)
                {
                    workers=Array.FindAll(workers,c=>!servicing.Contains(c.Id));
                    army=Array.FindAll(army,c=>!servicing.Contains(c.Id));
                }
                bool CanPay(Hull kind) => plan.Alloy >= view.Config.Price(kind) && plan.Rare >= view.Config.RareCost(kind);

                // Finish an interrupted paid site before buying another one.
                // Preserve incoming loads. A builder can leave an empty ore lane.
                Contact? builder = Array.Find(workers, c => c.State == Work.Build);
                var baseWorks = plan.Base;
                var depot = plan.Depot;
                var unfinished = plan.Unfinished;
                // The seat records dated surveys between planning cuts. A
                // resurvey can replace a previous zero even after sight lapses.
                for (int i = 0; i < view.Layout.SiteTotal; i++)
                    exhausted[i] = view.KnownSeam(i) && view.Remaining[i] == 0;
                // Both construction policies share the same dated surveys,
                // actual service faces, worker profiles and pickup claims.
                bool commissioning=false;
                var logistics=new SupplyMap(plan,exhausted,OverrunAt,reconsider,scratch,writer);
                int home=view.HomePad;
                bool source=logistics.LocalAlloy;
                if(hasRack && site.Builder==0) SendCrew(WorksAction.Harvest,0,source);
                if (free)
                {
                    var coast=view.Layout.Coast;
                    // One treasury and population ledger. A hired hand or
                    // boarding guard must not get a second order this pass.
                    var embarked=FleetOrders(plan,coast,army,apply);
                    if (embarked!=null) army=Array.FindAll(army,c=>c!=embarked);
                    if (plan.Works!=0 && workforce>=3 && !raid)
                    {
                        bool dock=RidgeSiting.Count(view,Hull.Dock)>0;
                        bool invest=dock || logistics.Mills>0 || severed ||
                            plan.Alloy>=view.Config.Price(Hull.Depot)+view.Config.Price(Hull.Dock);
                        if (invest)
                        {
                            var hand=BeachWork(plan,coast,workers,dock,CanPay(Hull.Dock),apply,out bool paid);
                            if (hand!=null) workers=Array.FindAll(workers,c=>c!=hand);
                            if (paid) plan.Spend(Hull.Dock);
                            else if (!dock && view.Config.BuildingLimit(Hull.Dock)>0 && !CanPay(Hull.Dock) &&
                                workers.Any(c=>c.Cargo>0 || c.NodeId>=0) && logistics.Mills>0)
                                plan.Alloy=Math.Max(0,plan.Alloy-view.Config.Price(Hull.Dock));
                            commissioning=OrderShips(plan,army,severed,apply,out int shipReserve);
                            if(shipReserve>0 && workers.Any(c=>c.Cargo>0 || c.NodeId>=0))
                                plan.Alloy=Math.Max(0,plan.Alloy-shipReserve);
                        }
                    }
                }
                if (free)
                    logistics.FieldOrders(bridgeAccess,seen,ref workers,ref army,ref scouts,ref plan.Alloy,ref plan.Roster,apply);
                // Only the seat's last observed losses justify diverting a
                // crew. Leave a working economy, a rebuilding HQ and every
                // active job intact. An idle worker on either bank can mend
                // an original span from its own approach.
                bool bridgeRecruit = false;
                if (!repair.IsEmpty && baseWorks != null && baseWorks.BuildTicks == 0 && unfinished == null &&
                    workers.Length > 0 && !ours.Any(c => c.State == Work.Engineer))
                {
                    int fee = view.Config.BridgePrice(view.Own, false);
                    bool Free(Contact c) => c.State == Work.Idle && c.Duty == Duty.Off &&
                        c.Cargo == 0 && c.NodeId < 0 && c.WorkTicks == 0 && !c.RouteHeld;
                    // Repairs still win ties. On free surveys a worker can also
                    // restore a local field deck or lay one where it has sight.
                    // Compare the walk and quoted work, without remote probing.
                    Contact? fitter = null;
                    Directive bridge = default;
                    double best = double.PositiveInfinity;
                    int quoted = 0;
                    var map=view.Layout;
                    var candidates=Enumerable.Range(0,view.Passages.Length)
                        .Where(i=>(map.IsField(i) || repair.Contains(i)) && view.Passages[i].Builder==0)
                        .Select(i=>(Span:i,Quote:RidgeBridgePermit.Preview(view,i)))
                        .Where(candidate=>candidate.Quote.Alloy<=plan.Alloy).ToArray();
                    // Establish a feasible incumbent before routing distant
                    // crews. Visit order does not replace the exact score,
                    // permission checks, or span and worker tie breaks.
                    double Floor(Contact worker,(int Span,RidgeBridgePermit Quote) candidate) =>
                        BridgeVisitFloor(worker,map,candidate.Span,candidate.Quote);
                    double First(Contact worker) => candidates.Length==0 ? double.PositiveInfinity :
                        candidates.Min(candidate=>Floor(worker,candidate));
                    foreach (var worker in workers.Where(c=>Free(c) && c.Speed>0 && !Exposed(c.X,c.Y)).OrderBy(First))
                    {
                        foreach (var (i,quote) in candidates.OrderBy(candidate=>Floor(worker,candidate)))
                        {
                            bool field=map.IsField(i);
                            if (!quote.CanSelect(worker) || quote.Ticks>best) continue;
                            int west=map.SpanNearY(i),east=map.SpanFarY(i);
                            if (quote.ChooseSite)
                            {
                                if(!quote.SuggestedLanding(worker,out west,out east)) continue;
                            }
                            if (field && (quote.UnavailableAtBank(worker) ||
                                !plan.Current(map.SpanX(i),west+(east-west)/2))) continue;
                            var order=quote.ChooseSite ? RidgeBridgePermit.Place(map,worker.Id,i,west,east)
                                                       : new Directive(Maneuver.Engineer,worker.Id,i);
                            // Evaluate the actual proposed pair before pruning.
                            // A blocked centre or indirect walk is not a veto.
                            if(BridgeWorkFloor(worker,map,i,west,east,quote.Ticks)>best) continue;
                            double walk=BridgeWalk(view,worker,i,west,east,out var stand);
                            if (double.IsPositiveInfinity(walk) || Exposed(stand.X,stand.Y)) continue;
                            double score=walk*Rate/worker.Speed+quote.Ticks;
                            if (score>best || score==best && fitter!=null &&
                                (i>bridge.X || i==bridge.X && worker.Id>=fitter.Id) ||
                                !RidgeBridgePermit.Allows(view,order)) continue;
                            best=score;
                            bridge=order;
                            quoted=quote.Alloy;
                            fitter=worker;
                        }
                    }
                    if (workers.Length>1 && fitter!=null && apply(seat,bridge))
                    {
                        plan.Alloy-=quoted;
                        workers=Array.FindAll(workers,c=>c!=fitter);
                    }
                    else if (!raid && (workers.Length == 1 || !workers.Any(Free)))
                    {
                        // Keep the quote available while a paid worker is
                        // queued, including behind another job or blocked.
                        bool pending = ours.Any(c => c.Jobs.Any(j => j.Kind == Hull.Worker && !j.Returning));
                        bridgeRecruit = !pending && plan.Alloy >= fee + view.Config.Price(Hull.Worker);
                        if (pending || bridgeRecruit) plan.Alloy = Math.Max(0, plan.Alloy - fee);
                    }
                }
                Hull? desired = null;
                if (free)
                {
                    // Keep paid crews on their existing work. A different
                    // eligible worker can still place or resume a separate job.
                    desired = logistics.Plan(workers, threatened, raid, canPowerTower, out var focus);
                    if (desired is Hull role && (focus.Resume != 0 || CanPay(role)))
                    {
                        var assignedBuilder = logistics.Dispatch(this, role, focus, workers, apply);
                        if (assignedBuilder != null)
                        {
                            builder = assignedBuilder;
                            logistics.ReserveBuilder(builder);
                            if (focus.Resume == 0) plan.Spend(role);
                        }
                        else if (logistics.CanAssign(workers)) desired = null;
                    }
                }
                else if(builder==null)
                {
                    // Surveyed lots restrict what can be built, never who
                    // can expand in a direction. Rank by the actual crew and
                    // observed work. The authority checks every travel face.
                    var chart=view.Layout;
                    var known=Enumerable.Range(0,chart.DrySites)
                        .Where(id=>!exhausted[id] && RidgeStanding.SupplyReason(view,id).Length==0 &&
                            chart.TrySite(id,out _)).Select(chart.Site).ToArray();
                    long Haul(int pad)
                    {
                        var p=chart.Pad(pad);
                        return known.Length==0 ? 0 : known.Min(q=>Squared(q.X-p.X)+Squared(q.Y-p.Y));
                    }
                    bool Candidate(int pad)
                    {
                        if(!RidgeLayout.Allowed(home,pad) || Overrun(pad)) return false;
                        if(unfinished!=null) return pad==unfinished.Pad;
                        if(view.Units.Any(c=>c.Pad==pad && !RidgeStats.Mobile(c.Kind))) return false;
                        return RidgeLayout.Structure(pad) switch
                        {
                            Hull.Base=>baseWorks==null && (depot==null || workers.Length>=3),
                            Hull.Depot=>known.Length>0 && (workers.Length>=4 || !source),
                            Hull.Tower=>canPowerTower && (raid || workers.Length>=7),
                            _=>false
                        };
                    }
                    foreach(var pad in Enumerable.Range(0,chart.ActivePads).Where(Candidate)
                        .OrderBy(p=>RidgeLayout.Structure(p)==Hull.Base ? 0 :
                            RidgeLayout.Structure(p)==Hull.Depot ? 1 : 2)
                        .ThenBy(Haul).ThenBy(p=>p))
                    {
                        var building=RidgeLayout.Structure(pad);
                        desired=building;
                        if(unfinished==null && !CanPay(building)) break;
                        var goal=chart.BuildAt(pad);
                        foreach(var candidate in workers.Where(c=>c.State!=Work.Repair && c.State!=Work.Salvage &&
                            (c.Cargo==0 || (baseWorks==null && depot==null)))
                            .OrderBy(c=>c.State!=Work.Idle && c.State!=Work.Move)
                            .ThenBy(c=>Distance(c,goal.X,goal.Y)).ThenBy(c=>c.Id))
                        {
                            if(!apply(seat,new Directive(Maneuver.Build,candidate.Id,pad,(int)building))) continue;
                            builder=candidate;
                            if(unfinished==null) plan.Spend(building);
                            break;
                        }
                        if(builder!=null) break;
                        desired=null;
                    }
                }

                // One engineer can protect a damaged production site without
                // pulling a laden carrier or the last ore crew off its route.
                var engineer = Array.Find(workers, c => c.State == Work.Repair);
                if (engineer == null && workers.Length >= 3 && plan.Alloy >= view.Config.RepairCost)
                {
                    var structure = plan.Facilities.Where(c => !RidgeStats.Mobile(c.Kind) && c.BuildTicks == 0 &&
                        c.Maximum - c.Health >= Math.Min(view.Config.RepairAmount, c.Maximum / 4))
                        .OrderBy(c => c.Kind == Hull.Tower).ThenBy(c => (double)c.Health / c.Maximum)
                        .FirstOrDefault();
                    if (structure != null)
                    {
                        var helper = workers.Where(c => c != builder && !c.Placement && c.State != Work.Build && c.State != Work.Salvage && c.Cargo == 0)
                            .OrderBy(c => c.State != Work.Idle && c.State != Work.Move)
                            .ThenBy(c => Distance(c, structure.X, structure.Y)).FirstOrDefault();
                        if (helper != null && apply(seat, new Directive(Maneuver.Repair, helper.Id, structure.Id)))
                            engineer = helper;
                    }
                }
                // Repairs charge on the server's patch cycle, not on assignment.
                // Keep one patch available before considering a new queue item.
                if (engineer != null) plan.Alloy = Math.Max(0, plan.Alloy - view.Config.RepairCost);

                // Give each occupied lane one owner. A repeated decision must
                // not interrupt a pickup, a delivery or a paid build.
                int[] assigned = new int[view.Layout.SiteTotal];
                int allocated=0,alloyHands=0;
                void ChangeLane(int node,int delta)
                {
                    assigned[node]+=delta;
                    allocated+=delta;
                    if(!RidgeLayout.IsRare(view.Layout.DepositClass(node).Type)) alloyHands+=delta;
                }
                foreach (var c in workers)
                    if (c != builder && c != engineer && c.NodeId >= 0) ChangeLane(c.NodeId,1);
                foreach(var c in workers)
                    if(c!=builder && c!=engineer && logistics.YieldApproach(c,assigned) &&
                        apply(seat,new Directive(Maneuver.Stop,c.Id)))
                        ChangeLane(c.NodeId,-1);
                CheckLanes(view,assigned,allocated,alloyHands);
                if (free) ObserveReturns(ours, view.Tick);
                bool clearedDelivery=false;
                var expansion=logistics.Forward;
                Span<SupplyRank> choices=scratch==null ? new SupplyRank[assigned.Length] :
                    scratch.Supply.Span.Slice(0,assigned.Length);
                bool spareForRare = free && logistics.NeedsRareCrew(workers,builder,engineer,
                    alloyHands,allocated);
                foreach (var worker in workers.OrderByDescending(c =>
                    logistics.DispatchOrder(c,expansion.X,expansion.Y)))
                {
                    int oreHands=alloyHands;
                    bool rareWorker=worker.NodeId>=0 && RidgeLayout.IsRare(view.Layout.DepositClass(worker.NodeId).Type);
                    bool restoreOre = oreHands == 0 && source && rareWorker && worker.Cargo == 0;
                    bool offerRare = spareForRare && allocated==oreHands && logistics.SpareGatherer(worker,assigned);
                    if (worker == builder || worker == engineer || worker.Placement || worker.State == Work.Build ||
                        (!offerRare && !restoreOre && worker.State != Work.Idle &&
                        worker.State != Work.Move)) continue;
                    bool Assign(int node, int limit)
                    {
                        if (assigned[node]>=limit || exhausted[node] ||
                            RidgeStanding.WorkerGatherEligibility(view,worker,node).Length!=0) return false;
                        // A loaded worker can always request a delivery-only trip.
                        if (free && worker.Cargo == 0 && !logistics.HasPickup(this,worker,node,assigned[node]))
                            return false;
                        if (!apply(seat, new Directive(Maneuver.Gather, worker.Id, node))) return false;
#if CROSSING_PROBE
                        Probe.Audit?.Assignment(view.Tick,seat,worker.Id,worker.NodeId,node,
                            restoreOre ? "restore alloy" : worker.Cargo>0 ? "return cargo" :
                            free ? "open haul lane" : "open surveyed lane");
#endif
                        // Only an accepted order releases an old lane.
                        if(worker.NodeId>=0) ChangeLane(worker.NodeId,-1);
                        ChangeLane(node,1);
                        CheckLanes(view,assigned,allocated,alloyHands);
                        return true;
                    }

                    int options=logistics.Rank(worker,assigned,oreHands,allocated,choices);
                    bool gathered=false;
                    for(int i=0;i<options;i++)
                    {
                        int node=choices[i].Id;
                        if(offerRare && !logistics.NearbyRare(worker,node)) continue;
                        if(Assign(node,RidgeLayout.SlotCount)) { gathered=true; break; }
                    }
                    if(gathered || offerRare) continue;
                    // A final load can outlive its source or the pickup slots.
                    if (worker.Cargo>0 && worker.Duty==Duty.Off && worker.AmmoPack==0 &&
                        apply(seat,new Directive(Maneuver.Duty,worker.Id,
                            (int)(worker.CargoKind==0 ? Duty.Alloy : Duty.Rare)))) continue;
                    // Only spare, empty crews recover scrap. Require a clear
                    // approach within this worker's own sight, a local receiver
                    // and enough clearance from every visible weapon to cover
                    // the approach. The server arbitrates the actual claim.
                    if (worker.Cargo == 0 && worker.State == Work.Idle && view.Wrecks.Length > 0)
                    {
                        bool recovered = false;
                        foreach (var wreck in plan.Salvage(worker))
                        {
                            long distance = Distance(worker, wreck.X, wreck.Y);
                            if (distance > Squared(RidgeAdvance.Sight(view,worker.Kind)) ||
                                !SalvageApproach(view.Layout,worker,wreck,distance) ||
                                Exposed(wreck.X, wreck.Y, Math.Max(RepairStand, (int)Math.Ceiling(Math.Sqrt(distance)))) ||
                                !plan.Producers.Any(c => c.BuildTicks == 0 && !Exposed(c.X, c.Y) &&
                                    Distance(c, wreck.X, wreck.Y) <= Squared(RidgeAdvance.Sight(view,c.Kind)) &&
                                    view.Layout.FireLine(c.X, c.Y, wreck.X, wreck.Y))) continue;
                            if (!apply(seat, new Directive(Maneuver.Recover, worker.Id, wreck.Id))) continue;
                            recovered = true;
                            break;
                        }
                        if (recovered) continue;
                    }
                    // Reserve at most one new muster point per report.
                    if (!clearedDelivery && free)
                        foreach (var waiting in waitingCarriers)
                            if (logistics.ClearDelivery(worker, waiting, apply))
                            {
                                clearedDelivery = true;
                                break;
                            }
                }

                // Include paid tail jobs as well as housed and boarding crews.
                // Only deployed forces can sortie.
                int working = plan.Roster.Strength(Hull.Worker);
                int fielded = plan.Roster.Live;
                int wanted=logistics.Wanted;
                if(needsCrew) wanted=Math.Max(wanted,1);
                // Small presets must leave room for combatants after replacements.
                wanted = Math.Min(wanted, Math.Max(4, plan.Roster.MobileLimit - view.Config.AttackStrength));
                int donor = working == 0 && wanted > 0 ? plan.Roster.RetrainId : -1;
                if (donor > 0 && plan.Own(donor) is Contact crew && !Available(crew)) donor = -1;
                bool emergency = donor > 0;
                bool incoming = workers.Any(c => c.Cargo > 0 && c.CargoKind == 0) ||
                    alloyHands>0 ||
                    workers.Any(c => c.NodeId >= 0 && !RidgeLayout.IsRare(view.Layout.DepositClass(c.NodeId).Type));

                // A threatened settlement favors a local defense doctrine.
                // At peace invest in faster freight (FS) or reserve training (CU).
                bool pressure = raid || plan.Facilities.Any(c => !RidgeStats.Mobile(c.Kind) &&
                    c.BuildTicks == 0 && c.Health * 2 < c.Maximum);
                int doctrine = view.Own == Side.FarShore ? (pressure ? 2 : 1) : (pressure ? 1 : 2);
                int project = view.Doctrine==0 ? doctrine : !view.Siege ? 3 :
                    view.Fit==0 ? (pressure ? RidgeAdvance.Optics : RidgeAdvance.Tools) :
                    view.NetworkReady && !view.NetworkBuilt ? RidgeAdvance.Network : 0;
                int studying = view.ResearchSite;
                bool preparing = false;
                if (canPowerStudy && project>0 && view.Config.Progression && view.Research == 0 && working >= 3 &&
                    view.Delivered >= view.Config.RequiredAlloy(project) &&
                    view.DeliveredRare >= view.Config.RequiredRare(project) &&
                    plan.Rare >= view.Config.ProjectRare(project))
                {
                    // Leave the safest mill free for study. Earmark only
                    // resources we can replace. Never buy and study there together.
                    var lab = plan.Facilities.Where(c => c.Kind == Hull.Depot && c.BuildTicks == 0 && !OverrunAt(c.X,c.Y))
                        .OrderBy(c => c.Queued != 0).ThenBy(c => c != logistics.Rear).FirstOrDefault();
                    if (lab != null && (!raid || army.Length >= 3))
                    {
                        int fee = view.Config.ProjectAlloy(project);
                        preparing = incoming && (plan.Alloy < fee || lab.Queued != 0);
                        if (plan.Alloy >= fee && RidgeAdvance.CanStudy(view, lab, project) &&
                            apply(seat, new Directive(Maneuver.Research, lab.Id, project)))
                        {
                            studying = lab.Id;
                            plan.Alloy -= fee;
                            plan.Rare -= view.Config.ProjectRare(project);
                        }
                    }
                }

                // The roster includes residents and every paid ticket.
                // Send a first observer before distant purchases absorb the
                // treasury, then cover independent open routes as the escort
                // grows. Replace losses from this report alone.
                int scoutGoal=view.Config.Fog && escort && working>=3 && !raid && incoming &&
                    !seen.Any(c=>c.Kind==Hull.Base) ?
                    Math.Min(plan.Fronts,1+army.Length/plan.Opening) : 0;
                int specialistSite=0;
                if (free && !emergency && !preparing && working>=RidgeLayout.SlotCount &&
                    army.Length>=3 && !plan.Roster.Full && (desired==null || builder!=null))
                {
                    logistics.Specialist(plan.Alloy,plan.Rare,studying,raid,incoming,apply,out specialistSite,out preparing);
                }
                // Train at the front when possible, keeping home output
                // available under a raid. Heavies need a covering screen.
                foreach (var works in plan.Facilities.OrderBy(c=>c.Queued!=0)
                    .ThenBy(logistics.Priority))
                {
                    if (works.Kind==Hull.Dock || works.Id==specialistSite) continue;
                    var offers=plan.Quote(studying);
                    if (!offers.Accepting(works, emergency) || !NextShift(works,raid,view.Config.ThinkTicks)) continue;

                    // From a single worker bootstrap the short home lanes,
                    // then field an escort before sending a builder north.
                    // Rebuild a broken supply line at the surviving works.
                    // A distant incursion must not suppress every replacement.
                    bool localRecovery = raid && !OverrunAt(works.X,works.Y) && army.Length >= 2 &&
                        working < Math.Min(wanted,RidgeLayout.SlotCount * Math.Max(1,logistics.Mills));
                    bool recruit = emergency || bridgeRecruit || localRecovery || working < Math.Min(3, wanted) ||
                        (working < wanted && !raid && escort &&
                            (working < 8 || army.Length >= view.Config.AttackStrength - 1));
                    bool save = desired != null && builder == null && unfinished == null &&
                        incoming && working >= 4 && (!raid || army.Length >= 3);
                    int eyes=plan.Roster.Strength(Hull.Scout);
                    bool observe=eyes<scoutGoal && !emergency && !bridgeRecruit &&
                        (!recruit || eyes==0) && CanPay(Hull.Scout) &&
                        offers.Check(works,Hull.Scout,false)==Standby.Ready;
                    if ((save || preparing) && (!recruit || preparing && working >= 3) &&
                        !(observe && eyes==0 && !preparing)) continue;

                    Hull product = recruit ? Hull.Worker : Hull.Patrol;
                    if (observe) product = Hull.Scout;
                    else if (!recruit && RidgeAdvance.CanTrain(view, works.Kind, Hull.Heavy) &&
                        army.Count(c => c.Kind == Hull.Heavy) * 3 < army.Length &&
                        plan.Rare >= view.Config.RareCost(Hull.Heavy) &&
                        (!raid || army.Length >= 3) && (incoming || CanPay(Hull.Heavy)))
                        product = Hull.Heavy;
                    if(!recruit && threatened==works && watches[works.Id].Heavy && CanPay(Hull.Patrol))
                        product=Hull.Patrol;
                    if (product == Hull.Heavy && !CanPay(product) && incoming && (!raid || army.Length >= 5))
                        break; // reserve the quoted purchase, do not spend it on an HQ patrol
                    if (offers.Check(works, product, emergency) != Standby.Ready) continue;
                    if (!apply(seat, new Directive(Maneuver.Train, works.Id, (int)product,
                        emergency ? donor : 0))) continue;
                    // An emergency conversion removes the donor immediately.
                    // Resume from a fresh roster at the next decision.
                    if (emergency)
                    {
                        Prioritise(RidgeGrid.Production);
                        return;
                    }
                    if (product == Hull.Worker) { working++; bridgeRecruit = false; }
                }

                // Switch a paid job's allocation without stopping its queue.
                // Defence is useful only with a live target in a tower's arc.
                bool towerContact = canPowerTower && plan.TowerContact();
                // On a long expansion the first collector can overlap
                // paid research. Give its production a turn when the
                // two cannot run together, then resume the lab automatically.
                // Never change a site's priority or cancel either ticket.
                var grid=view.Config;
                bool launch=studying>0 && canPowerStudy && free && !raid &&
                    view.PowerSupply>=grid.TrainPower && view.ComputeSupply>=grid.TrainCompute &&
                    (view.PowerSupply<grid.TrainPower+grid.StudyPower ||
                     view.ComputeSupply<grid.TrainCompute+grid.StudyCompute) &&
                    (commissioning || ours.Any(c=>LaunchingDock(c) && c.Next==Hull.Skimmer &&
                        RidgeGrid.DrawsProduction(c.Queued,c.QueueTicks,c.DeployTicks)));
                Prioritise(workforce == 0 && working > 0 ? RidgeGrid.Production :
                    towerContact ? RidgeGrid.Defence :
                    studying > 0 && canPowerStudy && !launch ? RidgeGrid.Research : RidgeGrid.Production);

                // Commit a wave by strength, never elapsed time. Losses on the
                // approach do not send the survivors marching back and forth.
                bool producer = baseWorks != null || depot != null;
                // A screened reconnaissance party can leave before a
                // full assault. Regroup on depleted fighting strength,
                // without sending an advancing formation back across a deck.
                int strength=plan.Strength;
                if(free && scouts.Length>0 && !raid && threatened==null && seen.Length==0)
                    strength=Math.Min(strength,Math.Max(1,view.Config.AttackStrength+plan.Shift));
                int ready=Math.Max(0,army.Length-plan.Depleted);
                if ((!escort || ready<=strength/2) && incoming) advancing = false;
                if (ready >= strength ||
                    fielded >= plan.Roster.MobileLimit ||
                    !producer || (!incoming && !CanPay(Hull.Patrol) && !ours.Any(c => c.Queued > 0))) advancing = true;
                bool priorSurvey=observedTick>0;
                Survey(view, seen,plan);
                ScoutOrders(plan,scouts,apply,writer,anchoring);
                var wave=new WaveObjective(plan,army.Length,Destination(view,null),
                    threatened?.Pad ?? logistics.Front?.Pad ?? home,
                    threatened ?? logistics.Front ?? baseWorks ?? depot,expansion,
                    incoming,advancing,raid,threatened!=null);
                // Decision finished its report classification before any
                // commands. Reuse those bytes for the settled group roles.
                Span<byte> roles=scratch==null ? new byte[army.Length] : scratch.Tags.Span.Slice(0,army.Length);
                wave.Assign(view,army,roles,writer,scratch?.Guards);
                var (main,wing)=advancing ? PatrolCrossings(plan,wave.Destination) : (-1,-1);
                int patrol=0;
                // An occupied survey stop can make an incoming column face
                // the wrong way down a one-body pass. Use only our own
                // settled troops in the same authorized report.
                HashSet<(int X,int Y)>? held=null;
                if(advancing && free)
                    foreach(var ally in army)
                        if(ally.State==Work.Idle) (held??=new()).Add((ally.X,ally.Y));
                using var stops=advancing && free && army.Length>1 ? new PatrolStops(view,army) : null;
                bool March(Contact actor,int x,int y)
                {
                    if(stops!=null && actor.Kind==Hull.Patrol && !anchoring.HasValue)
                        return stops.Offer(view,actor,x,y,apply);
                    return (actor.TargetX,actor.TargetY)==(x,y) ||
                        Reposition(view,actor,x,y) && apply(seat,new Directive(Maneuver.March,actor.Id,x,y));
                }
                GuardBerths? berths=null;
                // Resolve the surveyed footprint once per wave. Its centre
                // is neither a legal stopping point nor a target under fog.
                RidgeSite? reported=null;
                if(free && wave.Destination>=0 && search[wave.Destination].BuildingId>0)
                    foreach(var reportLot in view.Layout.Structures)
                        if(reportLot.Id==search[wave.Destination].BuildingId)
                        {
                            reported=reportLot;
                            break;
                        }
                bool refusedLookout=false,foundLookout=false;
                bool hostileWorks=false;
                for (int owner=0; owner<view.SeatCount; owner++)
                    if (view.Hostile(owner) && view.WorksFor(owner).Health>0) { hostileWorks=true; break; }
                for (int i = 0; i < army.Length; i++)
                {
                    var unit = army[i];
                    // Use the full reported patrol order. Roles, sight and
                    // a preceding patrol entering a deck can change every
                    // decision and must not renumber all following ranks.
                    int patrolRank=unit.Kind==Hull.Patrol ? patrol++ : -1;
                    if (unit.Detail.Mode==FieldOp.Sweep) continue;
                    if (free && unit.Kind==Hull.Heavy && DenyCrossing(view,unit,seen,apply)) continue;
                    bool guard=roles[i]==WaveObjective.Lead;
                    bool defend=roles[i]!=WaveObjective.Attack;
                    // A plan between patrol checks can reposition a guard.
                    // It cannot retarget or cancel its current engagement.
                    bool wait=plan.WaitForPatrol(unit);
                    if (wait && unit.AttackId > 0) continue;
                    var foe=wait ? null : plan.SettledTarget(unit,defend);
                    // A remote spotter can report a high-priority target across
                    // a mountain range. Keep the target ranking, but close on it
                    // in surveyed legs before requesting exact firing positions.
                    bool distant=free && !defend && foe!=null && unit.Speed>0 &&
                        CombatGap(unit,foe)>Math.Max(Squared(unit.Reach),ChaseSquare(view,unit));
                    if(distant && KeepSiteAttack(view,unit,foe)) continue;
                    bool leaving=false;
                    if(free && !defend && (foe==null || distant) &&
                        !CrossingMarch(view,unit,out leaving) && CoastMarch(view,unit)) continue;
                    // A sweeper without a contact can scout the approach
                    // too. Its actual sweep, duty and escort remain explicit.
                    bool exploring=free && !defend && foe==null && unit.AttackId<0 &&
                        unit.Duty==Duty.Off && unit.EscortId==0 && (unit.Kind==Hull.Patrol ||
                        unit.Kind==Hull.Eccentric && unit.Detail.Mode==FieldOp.None &&
                        unit.BoardingId==0 && unit.Flags==OrderFlags.None && !unit.RouteHeld);
                    // A surveyed building gives us a real land destination.
                    // Let the hull planner choose the approach from either
                    // bank. The chosen route may even double back to use a
                    // different crossing. A landing is not a new objective.
                    if(!anchoring.HasValue && ApproachSite(view,unit,reported,exploring,foe,distant))
                    {
                        var objective=search[wave.Destination].Point;
                        if(unit.State==Work.Move && stops?.Open(unit,unit.TargetX,unit.TargetY)!=false &&
                            Squared(unit.TargetX-objective.X)+Squared(unit.TargetY-objective.Y)
                            <=Squared(RidgeAdvance.Sight(view,unit.Kind)))
                        {
                            foundLookout=true;
                            continue;
                        }
                        var goal=Lookout(view,unit,wave.Destination,i,out bool full,reported,stops);
                        if(!full && March(unit,goal.X,goal.Y))
                            foundLookout=true;
                        else refusedLookout=true;
                        continue;
                    }
                    // Another rank may own the approaching patrol's stop.
                    // Resolve that local conflict on the formation grid. A
                    // refused berth is not a request for two distant marches.
                    if(exploring && !leaving && !anchoring.HasValue && unit.State==Work.Move &&
                        stops!=null && !stops.Open(unit,unit.TargetX,unit.TargetY))
                    {
                        stops.Offer(view,unit,unit.TargetX,unit.TargetY,apply);
                        continue;
                    }
                    // Commit alternate patrols to the other entrance. Keep a
                    // march already en route when ranks or objectives change.
                    // A nearby target or a threat on our bank takes priority.
                    if (free && !defend && !leaving && unit.Kind==Hull.Patrol && (foe==null ||
                        !InHome(foe) && CombatGap(unit,foe)>ChaseSquare(view,unit)))
                    {
                        bool crossing=DeckLeg(view,unit,out var entry);
                        if(!crossing && main>=0 && InHome(unit))
                        {
                            entry=PatrolEntry(view.Layout,view.HomePad,unit,patrolRank,main,wing);
                            if(unit.State==Work.Move && (unit.TargetX,unit.TargetY)==entry) continue;
                            crossing=true;
                        }
                        if(crossing && (!exploring && !distant || SurveyLeg(view,unit,ref entry.X,ref entry.Y,anchoring,held:held,crossing:true)))
                        {
                            if(!Reposition(view,unit,entry.X,entry.Y) ||
                                apply(seat,new Directive(Maneuver.March,unit.Id,entry.X,entry.Y))) continue;
                        }
                    }
                    if (foe != null)
                    {
                        if(distant)
                        {
                            int x=foe.X,y=foe.Y;
                            if(SurveyLeg(view,unit,ref x,ref y,anchoring,approach:true,leaving:leaving))
                                March(unit,x,y);
                            continue;
                        }
                        if (unit.Kind==Hull.Eccentric && TrySweep(view,unit,foe,apply)) continue;
                        if (unit.AttackId != foe.Id)
                            apply(seat, new Directive(Maneuver.Attack, unit.Id, foe.Id));
                        continue;
                    }

                    // A reported industrial target is strictly secondary. Do
                    // not send a weapon there, chase a lost contact or recall
                    // a guard. The host rechecks line, station and ammunition.
                    if(hostileWorks && unit.State==Work.Idle && unit.Fire==FirePolicy.Free &&
                        unit.Duty==Duty.Off && unit.EscortId==0 && !InHome(unit) &&
                        (unit.Kind!=Hull.Heavy || unit.Rounds>0) && !Exposed(unit.X,unit.Y))
                    {
                        if(RidgeTargeting.WithinWorks(view,unit) &&
                            apply(seat,new Directive(Maneuver.Found,unit.Id,(int)WorksAction.Attack))) continue;
                    }

                    // Form up at both mouths, covering the exposed north haul.
                    // A lead stays near the workshops while replacements exist.
                    bool blocked=false;
                    if(defend && free)
                    {
                        // Keep the near service lanes available when this
                        // headquarters is sharing a pickup row. The report
                        // predates the Gather orders issued above.
                        berths??=new GuardBerths(view,priorSurvey,logistics.SharedHome);
                        berths.Assign(unit,guard ? baseWorks ?? wave.Site : wave.Site,i,apply);
                        continue;
                    }
                    var point=!defend ? Lookout(view,unit,wave.Destination,i,out blocked,reported)
                        : Reserve(view,unit,guard ? home : wave.ReservePad,i);
                    if(!defend && free && wave.Destination>=0)
                    {
                        if(blocked) refusedLookout=true;
                        else foundLookout=true;
                    }
                    if(exploring)
                    {
                        if(blocked || wave.Destination<0) continue;
                        if(!SurveyLeg(view,unit,ref point.X,ref point.Y,anchoring,held:held,leaving:leaving)) continue;
                    }
                    March(unit,point.X,point.Y);
                }
                // Approaches depend on rank and hull. One blocked lookout
                // cannot cancel another patrol's accepted approach.
                if(refusedLookout && !foundLookout) Retry(view,wave.Destination);
            }

            // One frozen seat report plus marches granted in this wave.
            // A distant waypoint is still shared. Reserve actual stopping
            // space as the column enters sight, using the formation grid.
            private sealed class PatrolStops : IDisposable
            {
                private readonly RidgeFormation.Reservations slots;
                private readonly RidgeScaleSnapshot scale;
                private readonly int pitch;
                private readonly long nearby;
                private int next;

                internal PatrolStops(DuelView view,Contact[] army)
                {
                    scale=view.Layout.Scale;
                    pitch=Math.Max(RidgeFormation.DefaultPitch,scale.Gap(Hull.Patrol,Hull.Patrol));
                    nearby=Squared(Math.Max(pitch,RidgeAdvance.Sight(view,Hull.Patrol)));
                    int width=pitch;
                    foreach(var c in army) width=Math.Max(width,scale.Gap(c.Kind,Hull.Patrol));
                    // Each member has at most one initial claim and one new
                    // order. Earlier claims expire with this single report.
                    slots=new RidgeFormation.Reservations(checked(2*army.Length),width);
                    foreach(var c in army)
                        if(c.State==Work.Idle) Add(c,c.X,c.Y);
                    // Protect arrivals first. Distant ranks must not take
                    // the place of a body already in its final spacing.
                    for(int pass=0;pass<2;pass++)
                        foreach(var c in army)
                            if(c.State==Work.Move && c.Kind==Hull.Patrol)
                            {
                                long d=Distance(c,c.TargetX,c.TargetY);
                                if(d<=nearby && (d<=Squared(pitch))==(pass==0) && Open(c,c.TargetX,c.TargetY))
                                    Add(c,c.TargetX,c.TargetY);
                            }
                }

                public void Dispose()=>slots.Dispose();

                private void Add(Contact c,int x,int y) =>
                    slots.Reserve(next++,new RidgeFormation.Member(c.Id,c.Kind,x,y));

                internal bool Open(Contact c,int x,int y)=>c.Kind!=Hull.Patrol || Distance(c,x,y)>nearby ||
                    slots.Clear(new RidgeFormation.Member(c.Id,c.Kind,x,y),scale,RidgeFormation.DefaultPitch,
                        null,exceptSelf:true);

                // Reuse the formation lattice out to the local sight radius.
                // Keep each approach on the same clear ground as its goal.
                // Only an accepted order earns a berth on this report.
                internal bool Offer(DuelView view,Contact c,int x,int y,Func<int,Directive,bool> apply)
                {
                    if(!Open(c,x,y))
                    {
                        int px=x,py=y;
                        long best=long.MaxValue;
                        var map=view.Layout;
                        var cursor=new RidgeFormation.RingCursor { Ring=1 };
                        while(cursor.Ring<=RidgeFormation.DiamondRings && Squared(cursor.Ring*pitch)<=nearby)
                        {
                            int ring=cursor.Ring;
                            do
                            {
                                var (col,row)=cursor.Current();
                                cursor.Advance();
                                int tx=px+col*pitch,ty=py+row*pitch;
                                long distance=Distance(c,tx,ty);
                                if(distance>=best || distance>nearby || Squared(tx-px)+Squared(ty-py)>nearby ||
                                    !Open(c,tx,ty) || !RidgeConvoy.Clear(map,c.Kind,px,py,tx,ty)) continue;
                                x=tx; y=ty; best=distance;
                            } while(cursor.Ring==ring);
                            if(best!=long.MaxValue) break;
                        }
                        if(best==long.MaxValue) return false;
                    }
                    if((c.TargetX,c.TargetY)==(x,y)) return true;
                    if(!Reposition(view,c,x,y) || !apply(view.Seat,new Directive(Maneuver.March,c.Id,x,y))) return false;
                    if(Distance(c,x,y)<=nearby) Add(c,x,y);
                    return true;
                }
            }

            private static bool Reposition(DuelView view,Contact unit,int x,int y) =>
                (unit.TargetX!=x || unit.TargetY!=y) &&
                view.Layout.ConvoyWalls(unit.Kind).Portals?.Disconnected(view.Layout,unit.X,unit.Y,x,y)!=true;

            // Only ordinary scouting trips are predictable. Crossing duties
            // and receipts can change the next choice. Submit them normally,
            // rebuild subsequent claims on the first divergence and let the
            // solver validate every proposed trip against live terrain.
            private void ScoutOrders(Decision plan,Contact[] scouts,Func<int,Directive,bool> apply,PlanWriter writer,
                RidgeSite? anchoring)
            {
                var view=plan.View;
                bool free=view.Layout.FreePlacement;
                var batch=writer.Open(scouts.Length,free ? search.Count : view.Layout.ActivePads);
                int? prepared=null;
                bool complete=false;
                try
                {
                    var claims=batch?.Claims ?? (scouts.Length>1 ? new HashSet<int>() : null);
                    var committed=free && !anchoring.HasValue ? ScoutCommitments(view,scouts) : null;
                    if(committed!=null) claims?.UnionWith(committed.Values);
                    var choices=batch==null ? default : batch.Choices.Span;
                    var sites=batch==null ? default : batch.Sites.Span;
                    if(batch!=null)
                    {
                        for(int i=0;i<scouts.Length;i++)
                        {
                            var step=ScoutChoice(view,scouts[i],claims,sites,out var order,anchoring,committed);
                            if(step.Slot>=0)
                            {
                                step.Slot=batch.Orders.Count;
                                batch.Orders.Add(order);
                            }
                            choices[i]=step;
                        }
                        claims!.Clear();
                        if(committed!=null) claims.UnionWith(committed.Values);
                        if(batch.Orders.Count>1)
                        {
                            prepared=writer.Prepare(view.Seat,batch.Orders.Rows);
#if CROSSING_CHECKS
                            batch.Batches++;
                            batch.Hints+=batch.Orders.Count;
#endif
                        }
                    }

                    var orders=batch==null ? default : batch.Orders.Rows;
                    bool changed=batch==null;
                    for(int i=0;i<scouts.Length;i++)
                    {
                        var scout=scouts[i];
                        if(free && WatchCrossing(plan,scout,plan.Seen,apply))
                        {
                            changed=true;
                            continue;
                        }
                        ScoutBatch.Choice step;
                        Directive order;
                        if(changed)
                        {
                            step=ScoutChoice(view,scout,claims,sites,out order,anchoring,committed);
#if CROSSING_CHECKS
                            if(batch!=null) batch.Revisions++;
#endif
                        }
                        else
                        {
                            step=choices[i];
                            if(step.Goal>=0) claims!.Add(step.Goal);
                            order=step.Slot<0 ? default : orders[step.Slot];
                        }
                        if(step.Slot<0) continue;
#if CROSSING_CHECKS
                        var goal=free ? search[step.Goal] : null;
                        var point=goal?.Point ?? view.Layout.Pad(step.Goal);
                        int building=goal?.BuildingId ?? 0, last=goal?.Last ?? inspected[step.Goal];
                        bool district=districts.Contains(point);
                        int input=writer.ScoutInput;
#endif
                        bool accepted=apply(view.Seat,order);
#if CROSSING_CHECKS
                        writer.ScoutMarch(view,building,point,last,district,order,accepted,input);
#endif
                        if(!accepted && free)
                        {
                            Retry(view,step.Goal);
                            changed=true;
                        }
                    }
                    complete=true;
                }
                finally
                {
                    try { if(prepared.HasValue) writer.Finish(complete ? prepared.Value : -1,batch!.Orders.Rows); }
                    finally { batch?.End(); }
                }
            }

            // The accepted destination is the lookout. Recover its claim
            // from the same seat report on every plan, including after restore.
            private Dictionary<int,int>? ScoutCommitments(DuelView view,Contact[] scouts)
            {
                int pitch=RidgeAdvance.Sight(view,Hull.Scout);
                if(pitch<=0) return null;
                HashSet<(int X,int Y)>? targets=null;
                HashSet<(int X,int Y)>? nearby=null;
                Contact? example=null;
                foreach(var scout in scouts)
                {
                    if(scout.State!=Work.Move || scout.RouteHeld || (scout.X,scout.Y)==(scout.TargetX,scout.TargetY)) continue;
                    example??=scout;
                    (targets??=new()).Add((scout.TargetX,scout.TargetY));
                    nearby??=new();
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                        nearby.Add((scout.TargetX/pitch+i,scout.TargetY/pitch+j));
                }
                if(example==null) return null;

                var matches=new Dictionary<(int X,int Y),int>();
                for(int i=0;i<search.Count;i++)
                {
                    var goal=search[i];
                    var p=goal.Point;
                    if(goal.BuildingId==0 || !nearby!.Contains((p.X/pitch,p.Y/pitch))) continue;
                    for(int side=-1;side<=1;side+=2)
                    {
                        var q=Lookout(view,example,i,0,out bool blocked,side:side);
                        if(blocked || !targets!.Contains(q)) continue;
                        if(matches.TryGetValue(q,out int previous))
                        {
                            var prior=search[previous].Point;
                            if(RidgeSpan(q.X,q.Y,prior.X,prior.Y)<=RidgeSpan(q.X,q.Y,p.X,p.Y)) continue;
                        }
                        matches[q]=i;
                    }
                }
                if(matches.Count==0) return null;
                var committed=new Dictionary<int,int>();
                foreach(var scout in scouts)
                    if(scout.State==Work.Move && !scout.RouteHeld &&
                        matches.TryGetValue((scout.TargetX,scout.TargetY),out int goal))
                        committed.Add(scout.Id,goal);
                return committed;
            }

            // Prefer a clear local leg towards distant objectives. If the
            // hillside forces a retreat, the normal command solver can take
            // the long way round. Use this seat's report throughout.
            private static bool SurveyLeg(DuelView view,Contact unit,ref int x,ref int y,
                RidgeSite? anchoring=null,bool approach=false,HashSet<(int X,int Y)>? held=null,bool leaving=false,
                bool crossing=false)
            {
                var map=view.Layout;
                int sx=unit.X,sy=unit.Y;
                var portals=map.ConvoyWalls(unit.Kind).Portals;
                bool Blocked(int ax,int ay,int bx,int by)
                {
                    if(!anchoring.HasValue) return false;
                    int wall=map.Scale.Wall(unit.Kind);
                    return anchoring.Value.IntersectsPath(ax,ay,bx,by,wall,wall,false);
                }
                bool Valid(int a,int b)=>!Blocked(a,b,a,b) && RidgeConvoy.Fits(map,unit.Kind,a,b) &&
                    portals?.Disconnected(map,sx,sy,a,b)!=true;
                int sight=RidgeAdvance.Sight(view,unit.Kind);
                long remaining=Squared(x-sx)+Squared(y-sy);
                // A hostile building is an objective, never a waypoint.
                // Only the actual destination must admit this hull.
                if(sight<=0 || remaining<=Squared(sight)) return Valid(x,y);
                if(!approach && !Valid(x,y)) return false;
                if(!leaving && unit.State==Work.Move && held?.Contains((unit.TargetX,unit.TargetY))==true &&
                    !approach && !anchoring.HasValue) return true;
                // Let an accepted leg finish unless it no longer advances
                // towards this objective. The movement system owns detours.
                if(!leaving && unit.State==Work.Move && (sx!=unit.TargetX || sy!=unit.TargetY) &&
                    Squared(x-unit.TargetX)+Squared(y-unit.TargetY)<remaining &&
                    Valid(unit.TargetX,unit.TargetY))
                {
                    x=unit.TargetX; y=unit.TargetY;
                    return true;
                }
                // Align nearby units to the same public survey grid.
                // Half a sight radius retains overlap between observations.
                // Scouts must see gaps in the terrain lattice. Half-sight
                // grid points alone can leave two opposing steps on a ridge.
                int pitch=unit.Kind==Hull.Scout ? RidgeMap.ReliefPitch : Math.Max(RidgeMap.ReliefPitch,sight/2);
                int gridX=RidgeLayout.OriginX+(int)Math.Round((sx-RidgeLayout.OriginX)/(double)pitch)*pitch;
                int gridY=map.MainY+(int)Math.Round((sy-map.MainY)/(double)pitch)*pitch;
                int reach=(sight+pitch-1)/pitch;
                int bestX=0,bestY=0;
                long best=remaining;
                bool direct=false;
                for(int j=-reach;j<=reach;j++)
                for(int i=-reach;i<=reach;i++)
                {
                    int px=gridX+i*pitch,py=gridY+j*pitch;
                    long gap=Squared(x-px)+Squared(y-py);
                    if(gap>=remaining || direct && gap>=best ||
                        Squared(px-sx)+Squared(py-sy)>Squared(sight) || !Valid(px,py)) continue;
                    bool clear=!Blocked(sx,sy,px,py) && RidgeConvoy.Clear(map,unit.Kind,sx,sy,px,py);
                    if(!clear && (direct || gap>=best)) continue;
                    best=gap;bestX=px;bestY=py;direct=clear;
                }
                // A nearly tangential leg can reach its closest point to
                // the deck mid-step. The next decision then reverses the
                // patrol to the previous sample. Only bypass the local
                // survey when abandoning a leg still in progress. A fresh
                // patrol can take a short first step without reversing.
                // The authority still checks the entire proposed route.
                if(crossing && !anchoring.HasValue && unit.Kind==Hull.Patrol &&
                    unit.State==Work.Move && (sx!=unit.TargetX || sy!=unit.TargetY) &&
                    Math.Sqrt(remaining)-Math.Sqrt(best)<pitch/2.0) return true;
                // Let a reachable lookout keep its detour when there is no
                // useful local leg. Skip a proven dead end so another goal
                // can be tried in this decision. An incomplete search still
                // goes to authority for normal resolution and retry.
                if(!approach && !anchoring.HasValue && unit.Kind==Hull.Scout &&
                    (!direct || Math.Sqrt(remaining)-Math.Sqrt(best)<pitch/2.0))
                    return RidgeConvoy.PlanLeg(null,map,unit.Kind,sx,sy,x,y).Resolution!=
                        Battlefield.RouteResolution.Unreachable;
                // An idle patrol can oscillate across a contour when
                // reports alternate between objectives on the far side.
                // A move that gains less than half a survey cell is not
                // enough to distinguish two neighbouring stops. Follow
                // the surveyed route round the spur instead. Commit to
                // the first useful bend, never the contact itself. A
                // clipped retreat to the near side immediately reverses.
                if(approach && !anchoring.HasValue && unit.Kind==Hull.Patrol &&
                    unit.State==Work.Idle && !map.InHomeland(view.HomePad,sx,sy) &&
                    Math.Sqrt(remaining)-Math.Sqrt(best)<pitch/2.0)
                {
                    var route=RidgeConvoy.Plan(map,unit.Kind,sx,sy,x,y);
                    if(route==null) return false;
                    foreach(var q in route)
                    {
                        if((q.X==x && q.Y==y) || !Valid(q.X,q.Y) ||
                            Math.Sqrt(remaining)-Math.Sqrt(Squared(x-q.X)+Squared(y-q.Y))<pitch/2.0) continue;
                        x=q.X;y=q.Y;
                        return true;
                    }
                    return false;
                }
                // An open grid centre can be stranded on a ledge. When
                // every nearer leg is obstructed, request the actual legal
                // destination instead of a detour to that arbitrary point.
                // Enemy bodies are never destinations, and a just-unfolded
                // workshop still needs the conservative local cut.
                if(best==remaining) return false;
                if(!direct && !approach && !anchoring.HasValue &&
                    RidgeConvoy.Plan(map,unit.Kind,sx,sy,bestX,bestY)==null) return true;
                x=bestX;y=bestY;
                return true;
            }

            private ScoutBatch.Choice ScoutChoice(DuelView view,Contact scout,HashSet<int>? claimed,
                Span<ScoutBatch.Lookout> sites,out Directive order,RidgeSite? anchoring=null,
                Dictionary<int,int>? committed=null)
            {
                order=default;
                var map=view.Layout;
                if(committed?.TryGetValue(scout.Id,out int current)==true)
                    return new ScoutBatch.Choice { Goal=current,Slot=-1 };
                // Finish an accepted local survey step instead of reversing
                // halfway when distant prospects change rank. WatchCrossing
                // still handles urgent observations before orders settle.
                if(map.FreePlacement && !anchoring.HasValue && scout.State==Work.Move &&
                    !scout.RouteHeld && (scout.X,scout.Y)!=(scout.TargetX,scout.TargetY) &&
                    Distance(scout,scout.TargetX,scout.TargetY)<=Squared(RidgeAdvance.Sight(view,scout.Kind)) &&
                    RidgeConvoy.Clear(map,scout.Kind,scout.X,scout.Y,scout.TargetX,scout.TargetY))
                    return new ScoutBatch.Choice { Goal=-1,Slot=-1 };
                HashSet<int>? unavailable=null;
                bool share=false;
                while(true)
                {
                    int next=Destination(view,scout,share ? null : claimed,unavailable,share);
                    if(next<0 && !share && (claimed is { Count:>0 } || prospector!=0 && prospector!=scout.Id))
                    {
                        // Scouts can share when they have no independent task.
                        // Keep existing claims and the designated supply scout.
                        share=true;
                        continue;
                    }
                    var choice=new ScoutBatch.Choice { Goal=next,Slot=-1 };
                    if(next<0) return choice;

                    // Scouts on the same side of a goal try the same lookout
                    // samples. Keep route failures local to the current scout.
                    var side=LookoutSide(scout.X,LookoutPoint(view,next).X);
                    var site=sites.IsEmpty ? default : sites[next];
                    if(site.Side!=side)
                    {
                        var point=Lookout(view,scout,next,0,out site.Blocked,side:side);
                        if(!site.Blocked) (site.X,site.Y)=point;
                        site.Side=side;
                        if(!sites.IsEmpty) sites[next]=site;
                    }
                    int x=site.X,y=site.Y;
                    bool tactical=map.FreePlacement && !anchoring.HasValue && search[next].BuildingId!=0;
                    if(site.Blocked || (tactical ? !RidgeConvoy.Fits(map,scout.Kind,x,y) ||
                        map.ConvoyWalls(scout.Kind).Portals?.Disconnected(map,scout.X,scout.Y,x,y)==true :
                        map.FreePlacement && !SurveyLeg(view,scout,ref x,ref y,anchoring)))
                    {
                        (unavailable??=new HashSet<int>()).Add(next);
                        continue;
                    }
                    // A short route towards a lower-ranked objective can undo
                    // the last leg entirely. Keep the chosen observation and
                    // let normal movement resolve its actual detour or refuse.
                    claimed?.Add(next);
                    if(!Reposition(view,scout,x,y)) return choice;
                    order=new Directive(Maneuver.March,scout.Id,x,y);
                    choice.Slot=0;
                    return choice;
                }
            }

            // Every neutral bay has the same public geometry, occupied or not.
            // Remember a building only after a positive sighting. Erase that
            // report only when an observer can see the empty position again.
            internal void Survey(DuelView view, Contact[] seen,Decision? plan=null)
            {
                if (view.Layout.FreePlacement) { ObserveTerrain(view,seen,plan); return; }
                for (int i = 0; i < view.Layout.ActivePads; i++)
                {
                    if (view.Units.Any(c=>c.Seat==view.Seat && c.Pad==i && !RidgeStats.Mobile(c.Kind))) continue;
                    var p = view.Layout.Pad(i);
                    bool found = seen.Any(c => !RidgeStats.Mobile(c.Kind) && c.X == p.X && c.Y == p.Y);
                    if (!found && !RidgeVision.Current(view,p.X,p.Y)) continue;
                    lastOccupied[i] = found;
                    inspected[i] = view.Tick + 1;
                }
            }

            // Recon checks the least surveyed terrain first, nearest first
            // among unknowns. Combatants investigate observed sites or follow
            // the same sweep if the scout was lost. No opposing start key.
            internal int Destination(DuelView view, Contact? scout,HashSet<int>? claimed=null,
                HashSet<int>? unavailable=null,bool shareProspects=true)
            {
                if (view.Layout.FreePlacement) return ScoutTerrain(view,scout,claimed,unavailable,shareProspects);
                int best = -1;
                long shortest = long.MaxValue;
                int oldest = int.MaxValue;
                for (int i = 0; i < view.Layout.ActivePads; i++)
                {
                    if (claimed?.Contains(i)==true || view.Units.Any(c=>c.Seat==view.Seat && c.Pad==i && !RidgeStats.Mobile(c.Kind))) continue;
                    var p = view.Layout.Pad(i);
                    long distance = scout != null ? Distance(scout, p.X, p.Y)
                        : Squared(p.X-view.Layout.Pad(view.HomePad).X)+Squared(p.Y-view.Layout.Pad(view.HomePad).Y);
                    int age = scout == null && lastOccupied[i] ? -1 : inspected[i];
                    if (age > oldest || age == oldest && distance >= shortest) continue;
                    best = i;
                    shortest = distance;
                    oldest = age;
                }
                return best;
            }

            private static (int X,int Y) Reserve(DuelView view,Contact unit,int pad,int index)
            {
                var map=view.Layout;
                var p=map.Pad(pad);
                var site=new RidgeSite(pad,view.Seat,RidgeLayout.Structure(pad),p.X,p.Y,scale:map.Scale);
                for(int i=0;i<RidgeLayout.BerthCount;i++)
                {
                    var q=site.Muster((i+index)%RidgeLayout.BerthCount);
                    if(RidgeConvoy.Fits(map,unit.Kind,q.X,q.Y) &&
                        FieldRoute(unit.X,unit.Y,q.X,q.Y,map,unit.Kind)!=null) return q;
                }
                return (unit.X,unit.Y);
            }

            // A refused live order can succeed after traffic moves.
            private void Retry(DuelView view,int objective) =>
                search[objective].RetryAfter=view.Tick+view.Config.ThinkTicks;

            private (int X,int Y) LookoutPoint(DuelView view,int objective) =>
                view.Layout.FreePlacement ? search[objective].Point : view.Layout.Pad(objective);

            private static sbyte LookoutSide(int actorX,int goalX) =>
                (sbyte)(actorX<goalX ? -1 : 1);

            private (int X, int Y) Lookout(DuelView view, Contact unit, int objective, int index,
                out bool blocked,RidgeSite? reported=null,PatrolStops? stops=null,int side=0)
            {
                blocked=false;
                // Public sightlines only. Look from outside a footprint,
                // spread arrivals and use the opposite approach when obstructed.
                if (objective<0) return (unit.X,unit.Y);
                var p=LookoutPoint(view,objective);
                int dir=side!=0 ? side : LookoutSide(unit.X,p.X);
                int sight = RidgeAdvance.Sight(view,unit.Kind);
                int distance = unit.Kind == Hull.Scout ? sight * 4 / 5 : Math.Min(sight - 1000, 5200 + 2150 * (index / 7));
                bool inspect=unit.Kind==Hull.Patrol && reported.HasValue;
                // A view-range lookout can never measure an unsurveyed
                // deposit. Only close in once its exact position is known.
                if(unit.Kind==Hull.Scout && view.Layout.FreePlacement && search[objective].BuildingId==0)
                {
                    if(search[objective].Prospect && RidgeConvoy.Fits(view.Layout,unit.Kind,p.X,p.Y))
                        return p;
                    for(int id=0;id<view.Layout.DrySites;id++)
                    {
                        if(!view.KnownSeam(id) || view.Remaining[id]>=0 || !view.Layout.TrySite(id,out var seam)) continue;
                        if(p!=(seam.X,seam.Y)) continue;
                        sight=Math.Min(sight,view.SeamSurveyRange(id));
                        distance=Math.Min(distance,sight);
                        inspect=true;
                        break;
                    }
                }
                for (int i = 0; i < 16; i++)
                {
                    // Check the clear centre line first for a lone scout.
                    // End with four close cardinal sightlines for tight bays.
                    int depth = i < 6 ? distance : Math.Min(distance, 4300);
                    // Short ranks can fall entirely inside a large foundation.
                    // Use its rotated extents plus this hull's service clearance.
                    if(inspect && reported is RidgeSite known)
                        depth=Math.Max(depth,(i<14 ? known.HalfX : known.HalfY)+known.Scale.Service(unit.Kind));
                    int rank = unit.Kind == Hull.Scout ? 3 : index;
                    int offset = i >= 12 ? 0 : ((rank + i / 2) % 7 - 3) * 2150;
                    int x = p.X + (i % 2 == 0 ? dir : -dir) * depth;
                    int y = p.Y + offset;
                    if (i >= 14) (x, y) = (p.X, p.Y + (i == 14 ? depth : -depth));
                    if ((long)depth * depth + (long)offset * offset > (long)sight * sight ||
                        stops?.Open(unit,x,y)==false || view.Layout.Blocked(x, y) ||
                        inspect && !RidgeConvoy.Fits(view.Layout,unit.Kind,x,y) ||
                        !view.Layout.FireLine(x, y, p.X, p.Y)) continue;
                    return (x, y);
                }
                if (!view.Layout.Blocked(p.X,p.Y)) return p;
                // A blocked scouting destination is not an empty sighting.
                // Defer this inspection so a different area can be checked.
                blocked=true;
                return (unit.X,unit.Y);
            }

            // Test assemblies count report classifications separately from
            // the range and firing-line checks that depend on the attacker.
            static partial void ClassifiedTarget();

            private static HashSet<int> Jammers(DuelView view)
            {
                var ids=new HashSet<int>();
                foreach(var c in view.Units)
                    if(c.Seat==view.Seat && c.JammerId>0) ids.Add(c.JammerId);
                return ids;
            }
        }
    }
}
