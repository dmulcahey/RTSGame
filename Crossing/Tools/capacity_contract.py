"""Check capacity relationships and external readers before compiling a player.

The catalogue owns sizes. Require direct use of the shared symbols at each
registered boundary, even when a copied number would happen to fit today.
Only the system capacity field belongs to this tool in the hand-authored graph.
"""

import hashlib
import io
import struct
import tokenize
import re


GRAPH = 'Crossing/Assets/Resources/RidgeTrace.vfx'
# These are binding checks. Arithmetic and the actual allocation, codec,
# shader and last-live-slot tests are independent of this source lint.
BINDINGS = {
    'Crossing/Server/Program.cs': ('size>RecordedMatch.FileLimit)',),
    'Crossing/Tests/ScenarioFixtures.cs': ('Duel.CheckStateSize(buffer.Length);',),
    'Crossing/Tests/TransitWireChecks.cs': (
        'int backlog=BattleEvent.NetworkLimit;',
        'long woodland=(long)RidgeMap.CutCapacity*4*sizeof(int)+ForestCue.Sectors*(sizeof(int)+sizeof(byte));',
        'long reserved=woodland+',
        '(long)RidgeCapacity.Wire.Contacts*(DirectiveCodec.QueueLimit*DirectiveCodec.Size+mark)',
        '(long)DuelOrders.OutcomeLimit*receipt;',
        '(long)backlog*(row+bore)+reserved<=DuelTransport.MaxReport,'),
    'Crossing/Tests/RecordingChecks.cs': ('body.Length<=MaximumBytes,', 'output.Length<=FileLimit,'),
    'Crossing/Tests/ScenarioFiles.cs': ('int maximum=RecordedMatch.FileLimit)', 'if(file.Length>maximum)'),
    'Crossing/Server/HostCadence.cs': ('heartbeat=newlong[RidgeCapacity.Participants];',
                                        'lastReport=newint[RidgeCapacity.Participants];',
                                        'seat*Stride/duel.SeatCount'),
    'Crossing/Server/DuelHost.cs': (
        'bySeat=newPeer?[game.SeatCount];',
        'events.Length>BattleEvent.HistoryLimit||', 'int backlog=BattleEvent.NetworkLimit;',
        'if(pending.Count==backlog) expired=pending.Dequeue().Event.Serial;'),
    'Crossing/Tests/ActiveRosterChecks.cs': (
        'participants!=RidgeCapacity.PairedSeats&&participants!=RidgeCapacity.Participants)',
        'int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default);'
        'if(active/participants<RidgeCapacity.OpeningMobiles(standard)+(computers?1:0)||'
        'active>(long)participants*limit)',
        'int capacity=RidgeWatchWorkload.RequiredCapacity(active,participants,shares);',
        'if(total<(minimum+1L)*participants||total>(limit+1L)*participants)',
        'if(target<=minimum||target>limit+1L)',
        'var plan=game.StageMovementRoster(active);',
        'var plan=new(int,Directive,Directive)[active];',
        '(ticks-1)/leg>DirectiveCodec.QueueLimit)'),
    'Crossing/Tests/ScenarioCommand.cs': ('RidgeMap.PairedDrawCount-1', '?RecordedMatch.FileLimit:Limit);',
                                         'int[]? shares=combined>=0?DuelChecks.CombinedShares(combined,participants,a.Shares()):null;',
                                         'if(shares!=null&&workload.Population.Opening!=combined)'),
    'Crossing/Tests/RoleHost.cs': ('start<RidgeMap.PairedDrawCount',),
    'Crossing/Tests/ScaleOpenings.cs': ('draw<RidgeMap.PairedDrawCount','starts<RidgeMap.PairedDrawCount'),
    'Crossing/Tests/WatchParity.cs': ('RidgeMap.PairedDrawCount-1',),
    'Crossing/Tests/ScenarioScript.cs': ('TrackSeat(Number(e,0,RidgeCapacity.Participants-1))',
                                          'e.GetArrayLength()>RidgeCapacity.Participants',
                                          'id>=RidgeCapacity.Participants'),
    'Core/RidgeFelling.cs': (
        'CutCapacity=ushort.MaxValue;',
        'MaxWidth=LargestTurn();',
        'width=Math.Max(width,GroupWidth(scale,kind));',
        'Width(d)>=MinWidth&&Width(d)<=MaxWidth&&',
        'n<=CutCapacity-cutLayer.Cuts.Length;',
        'map.SpaceFor(laneWork.Count+1)',
        'wireCount??io.Count(source?.Count??0,CutCapacity);',
        'MatchStream.Check(!pending||map.SpaceFor(n),'),
    'Core/RidgeParticipants.cs': ('declarations.Length>RidgeCapacity.Participants',),
    'Core/Duel.cs': ('(uint)deployments>=RidgeMap.PairedDrawCount', 'stream.Pending(orders.items,',
                     'seamHistory=new SeamReading[SeatCount,layout.SiteTotal];',
                     'RidgeStats.Mobile(actor.Kind)?DirectiveCodec.QueueLimit:0);'),
    'Editor/Package.cs': ('"paired-draws.txt"', 'RidgeMap.PairedDrawCount.ToString(',),
    'Core/RidgeWatchWorkload.cs': ('size<=RecordedMatch.FileLimit,', 'CheckSaved(bytes,CanonicalHash);','participants==RidgeCapacity.PairedSeats||participants==RidgeCapacity.Participants',
                                   'extent=Math.Max(extent,checked(u.Key.Slot+1));', 'cohort=new Entry[extent];',
                                   'var counts=new int[SeatCount];',
                                   'counts[seat]==RidgeWatchWorkload.MobileAt(active,SeatCount,seat,shares),',
                                   'active/participants+(seat<active%participants?1:0);',
                                   'game.Config.Capacity==RequiredCapacity(active,participants,shares),',
                                   'Check(shares.Length==participants,', 'Check(sum==active,',
                                   'seats=new RidgeWatchSeat[game.SeatCount];',
                                   'if(slot>=cohort.Length)Array.Resize(ref cohort,checked(Math.Max(slot+1,2*cohort.Length)));',
                                   'Check(Population.OpeningMobile==active,',
                                   'Population.Row()!=live.WorkloadPopulation.Row()',
                                   'Check(opening.Count==active,',
                                   'InputCount==(long)active*MovementLegs&&',
                                   'Check(row<active&&u.Kind==Hull.Worker',
                                   'source.Input(active+row).Order;',
                                   'for(int cut=0;cut<RidgeWatchWorkload.MovementLegs;cut++)',
                                   'source.Input(cut*active+row);', 'Check(row==active,',
                                   'Activity.ActorTicks==(long)active*ticks&&',
                                   '(uint)key.Slot<(uint)cohort.Length', 'private long actorTicks;'),
    'Core/RidgeDeployment.cs': ('!RidgeCapacity.Admits(roster.Count,config,Map.Scale.Profile)',),
    'Core/RidgeSites.cs': ('(uint)candidate.Seat>=RidgeCapacity.Participants',),
    'Core/RidgeDocks.cs': ('(uint)site.Seat>=RidgeCapacity.Participants',),
    'Core/MatchIssue.cs': ('size>RecordedMatch.FileLimit)',),
    'Core/MatchLibrary.cs': ('HeaderLimit=512+PlanRow.MaximumBytes,', 'buffer.Length<=HeaderLimit,',
                             'size>0&&size<=HeaderLimit,', 'length<=RecordedMatch.FileLimit&&',
                             'file.BaseStream.Length-file.BaseStream.Position==length,',
                             'seats<=RidgeCapacity.Participants','io.Count(0,RidgeCapacity.Participants)'),
    'Link/ReportChanges.cs': ('(uint)seat>=RidgeCapacity.Participants',),
    'Core/RidgeConfig.cs': (
        '"capacity"=>new RidgeSetting(this,profile.Mobile,RidgeCapacity.InitialMobile)',
        'RidgeCapacity.Mobile,',
        'Stat==RidgeStat.BuildingLimit?new RidgeSetting(this,profile.Sites,Initial)',
        '"siteLimit"=>new RidgeSetting(this,profile.Sites,Initial)',
        'SiteLimit=>values[Slot.SiteLimit];',
        'long estimate=mobiles*Capacity*siteCount+sites*SiteLimit*mobileCount;',
        'long roster=RidgeCapacity.Contacts;',
        '"queueLimit"=>new RidgeSetting(this,profile.Queue,RidgeCapacity.InitialMobile)'),
    'Core/RidgeCapacity.cs': (
        'Live=checked(seats*map.Scale.Profile.Sites);Layer=checked(Live+Remembered);',
        'WithMemory(int live)=>checked(Math.Min(live,Live)+Remembered);',
        '(uint)live<=Live&&(uint)stale<=Remembered;',
        'config.SiteLimit<=profile.Sites&&'),
    'Core/RidgeStanding.cs': ('Recruit((Hull)x)&&(uint)y<=RidgeCapacity.Mobile,',),
    'Core/ActorState.cs': ('cold.Pad<game.layout.ActivePads', 'row.LoadNode<game.layout.SiteTotal',
                           'units.Transfer(stream,actors.RosterEntry,RidgeCapacity.Save.Contacts);',
                           'MatchStream.Check((uint)cold.Maintain<=RidgeCapacity.Mobile,',
                           'stream.List(quarters,actors.Room,RidgeCapacity.Save.Contacts);',
                           'Training.Transfer(s,ticket,donor?0:RidgeCapacity.Save.Queue);',
                           '},RidgeCapacity.Save.Mobile);'),
    'Core/MatchTerrain.cs': ('Math.Min(RidgeCapacity.Save.SiteLayerCapacity,observed?limits.Layer:limits.Live)',
                             'roster.Paired?roster.Count*RidgeSiting.EquipmentPerSeat:0,equipment:true)',
                             'Sites(layer?.Structures,maximum)', 'io.Count(source?.Length??0,maximum)'),
    'Core/RidgeSiting.cs': ('newRidgeCapacity.SiteLimits(layout,SeatCount,Participants.Paired).WithMemory(siteBuffer.Count)',
                            'int sites=Math.Min(v.Config.SiteLimit,v.Layout.Scale.Profile.Sites);',
                            'if(RidgeCapacity.SiteCount(v,worker)>=sites)',
                            'if(siteBuffer.Count>=limit)break;'),
    'Core/MatchDirective.cs': ('Size=1+6*sizeof(int)+1;', 'QueueLimit=byte.MaxValue;'),
    'Core/MatchStream.cs': ('PendingLimit=checked(RidgeCapacity.Walkers*DirectiveCodec.QueueLimit);',
                            'int extra=actorOrders?Math.Max(0,Duel.ExtraOrders-pending):0;',
                            'n<=limit&&n-extra<=remaining&&', '(!actorOrders||n<=PendingLimit-pending),',
                            'remaining-=Math.Max(0,n-extra);',
                            'if(actorOrders)pending+=n;', 'Queue(values,transfer,limit,true);'),
    'Core/MatchInputs.cs': ('if(at>=RecordedMatch.MaximumEntries)', 'Count=checked(at+1);'),
    'Core/MatchPlayback.cs': ('MaximumBytes=checked(2*Duel.StateLimit);',
                              'MaximumEntries=MatchStream.CollectionBudget;',
                              'SnapshotReserve=60*60*Duel.Rate/MatchRecording.DefaultSnapshotEvery;',
                              'const long ExpandedLimit=checked(MaximumBytes+(long)Duel.StateLimit*SnapshotReserve);',
                              'mark!=0&&snapshot.Bytes>Duel.BlockLimit)', 'bytes+snapshot.Bytes>Duel.BlockLimit)'),
    'Core/MatchRecording.cs': ('RemainingEntries<=RidgeCapacity.Command.Orders||',
                               'Duel.CheckStateSize(expanded);',
                               'block==null?expanded==0:block.Length>0&&block.Length<=expanded,',
                               'new RecordedMatch.InflatedBody(source,StateBytes)',
                               'using var reader=Open();return MatchRecording.Fingerprint(reader.BaseStream);',
                               'using var reader=Open();return Duel.InspectCheckpoint(reader,scale,expectedRules,ref opening);',
                               'long CapturedBytes=>expanded;',
                               'long work=checked((long)bytes+savings);',
                               'work>RecordedMatch.ExpandedLimit-RecordedMatch.BodyBytes(seed)-spare*RecordedMatch.MarkBytes-expanded;',
                               'entries>RecordedMatch.MaximumEntries-spare-inputs.Count-marks.Count)',
                               'expanded=checked(expanded+work);',
                               'RemainingBytes=>Math.Max(0,RecordedMatch.MaximumBytes-RecordedMatch.BodyBytes(seed)'
                               '-RecordedMatch.MarkBytes-size);',
                               'bytes>RecordedMatch.MaximumBytes-RecordedMatch.BodyBytes(seed)'
                               '-spare*RecordedMatch.MarkBytes-size;',
                               'Duel.CheckStateSize(nextLength);',
                               'value<=Duel.BlockLimit,', 'length<=Duel.BlockLimit&&',
                               'data.Length<=Duel.BlockLimit&&'),
    'Core/MatchFile.cs': ('FileLimit=checked(MaximumBytes+1024*1024);',
                          'Block(input,kind==InputOrigin.Fixture?Duel.StateLimit:Duel.BlockLimit);',
                          'Block(input,Duel.StateLimit);', 'bytes.Length<=Duel.BlockLimit,',
                          'int limit=Duel.BlockLimit)', 'size<=limit&&', 'Exact(reader,size,limit);',
                          'if(checkpoint)Duel.CheckStateSize(nextLength);', 'CheckBodySize(nextLength);',
                          'nextLength<=FileLimit,', 'output.Length<=FileLimit-HashLength,',
                          'size<=MaximumBytes,', 'size<=FileLimit,', 'CheckBodySize(length);', 'long length=checked(source.Length-start);CheckFileSize(length);',
                          'if(length>2*Duel.BlockLimit)Probe(source,length);',
                          'ArrayPool<byte>.Shared.Rent(ArchiveBuffer.PageSize);',
                          'Duel.CheckStateSize(length);using var source=new MemoryStream(block,false);',
                          'if(position==Length)MatchStream.Check(data.ReadByte()==-1,',
                          'mark.Digest().SequenceEqual(hash)&&mark.Inspect(scale,i==0?expectedRules:null,ref opening)',
                          'size>0&&size<=ExpandedLimit,',
                          'expanded=reader.ReadInt64();', 'CheckBodySize(length);CheckExpandedSize(expanded);',
                          'WriteInt64LittleEndian(pages[0].AsSpan(Header-sizeof(int)-sizeof(long)),expanded);',
                          'Math.Min(MaximumEntries,length/(InputBytes+DirectiveCodec.Size))',
                          'Math.Min(MaximumEntries-count,remaining/MarkBytes)',
                          'canonical=checked(canonical+mark.Savings);',
                          'MatchStream.Check(canonical<=expanded,', 'MatchStream.Check(canonical==expanded,',
                          'io.Count(current.Length,RidgeCapacity.Save.SiteLayerCapacity)',
                          'serial<=(ulong)int.MaxValue*RidgeCapacity.Save.Contacts'),
    'Core/RidgeArmyGesture.cs': (
        'MaximumMembers=>Math.Min(RidgeCapacity.Walkers,Math.Min(RidgeCapacity.Command.Orders,RidgeCapacity.Wire.Orders));',
        'int retryWindow=RidgeCapacity.Wire.Orders)', 'retryWindow<MaximumMembers)',
        'Receive(byte[] frame,int budget=RidgeCapacity.Walkers)',
        'Continue(int budget=RidgeCapacity.Walkers)', 'Interrupt()=>Drain(RidgeCapacity.Walkers,true);',
        'return checked(Header+count*sizeof(int));',
        'int count=reader.ReadInt32();if((uint)count>MaximumMembers||reader.BaseStream.Length!=FrameLength(count)',
        'writer.Write(members.Length);', 'writer.Write(frame.Length);',
        'length=reader.ReadInt32();if(tick<0||length<Header||length>FrameLength(MaximumMembers)||'),
    'Core/RidgeFormation.cs': ('(uint)eligible>RidgeCapacity.Walkers||',
                               'pending.Count>RidgeCapacity.Walkers||pending.Count>view.Contacts.Length',
                               'count>RidgeCapacity.Walkers||count>contacts.Length'),
    'Core/MatchPlan.cs': ('remaining=RidgeCapacity.Command.Orders;', 'remaining=RidgeCapacity.Save.Orders;',
                          'n>0&&n<=remaining);', 'remaining-=n;', 'Check(needsWide==wide);',
                          'row.Orders.Count<=RidgeCapacity.Command.Orders-size)',
                          '+RidgeCapacity.Save.Orders*DirectiveCodec.Size;'),
    'Core/DuelTypes.cs': ('WordBits=sizeof(ulong)*8;', 'Capacity=2*WordBits;',
                           '(uint)id<Layout.SiteTotal && ObservedSeams.Contains(id);',
                           'High&(1UL<<(id-WordBits))', 'if((uint)id>=Capacity)',
                           'checked(2*actors+2*Duel.FlightLimit)',
                           'HistoryLimit=>Reserve(Limit);','NetworkLimit=>Reserve(Backlog);',
                           'Limit=RidgeCapacity.Contacts,',
                           'int mobile=roster.Paired?Math.Max(RidgeCapacity.PairedMobileFloor,rules.Capacity):rules.Capacity;',
                           'int sites=roster.Paired?Math.Max(RidgeCapacity.PairedSiteFloor,rules.SiteLimit):rules.SiteLimit;',
                           'returnroster.Count*(mobile+sites);',
                          'Backlog=RidgeCapacity.Wire.Contacts>RidgeCapacity.ObserverFloor'
                          '?RidgeCapacity.Wire.Contacts:RidgeCapacity.ObserverFloor;'),
    'Core/Ridge.cs': ('words=CandidateWords(game.units.Count);','membership.Reserve(game,checked(3*words));',
                      'Rows=hot.RosterRows(out prefix);', 'boxes=grid.routes.Span.Slice(0,grid.marchCount);',
                      'pages=grid.pages.Span.Slice(0,CandidateWords(grid.marchCount));',
                      'neighbors=grid.neighbors.Span.Slice(0,checked(grid.allocatedPages*PageRanks*NeighborSlots));',
                      'neighbors.Slice(NeighborOffset(page,slot),NeighborSlots);',
                      'Slots=batch.Slots.Slice(0,count);', 'jobs=batch.legs.Rows;',
                      'starts=batch.Start.Slice(0,count);','results=batch.steps.Span.Slice(0,jobs.Length);'),
    'Core/RidgeActorColumns.cs': ('OwnerWrites=Create<uint>(old?.OwnerWrites ?? default,CandidateWords(size),CandidateWords(count),true);',
                                  'OwnerWrites=>data.OwnerWrites.Span.Slice(0,CandidateWords(count));',
                                  'Escort=Create<uint>(old?.Escort ?? default,CandidateWords(size),CandidateWords(count),true);',
                                  'EscortRanks=>data.Escort.Span.Slice(0,CandidateWords(count));',
                                  'Intent=Create<uint>(old?.Intent ?? default,CandidateWords(size),CandidateWords(count),true);',
                                  'IntentRanks=>data.Intent.Span.Slice(0,CandidateWords(count));',
                                  'Order=Create<int>(old?.Order ?? default,size,count);',
                                  'Coordinate(actor,row,ref xs[row],x,ref marks);',
                                  'Coordinate(actor,row,ref data.Y.Span[row],y,ref marks);',
                                  'PoseField(row,ref data.AvoidId.Span[row],0,false,ref marks);',
                                  'PoseField(row,ref data.Turn.Span[row],0,false,ref marks);',
                                  'PoseField(row,ref data.Stalled.Span[row],0,false,ref marks);',
                                  'PoseField(row,ref data.FaceX.Span[row],x,true,ref marks);',
                                  'PoseField(row,ref data.FaceY.Span[row],y,true,ref marks);',
                                  'prefix=identityPrefix;',
                                  'return prefix==count ? default : data.Order.Span.Slice(0,count);'),
    'Core/RidgeDueWork.cs': ('words=CandidateWords(game.units.Count);',
                              'SurvivorGroup=3, FarGroups=4;',
                              'int length=checked(words*(FarGroups+2*game.SeatCount));',
                              'bits.Reserve(game,length).Clear();', 'foreach(int health in game.units.Hot.Health)',
                              'output[SurvivorGroup*words+word]=survivors;',
                              'survivors|=output[SurvivorGroup*words+i];'),
    'Core/RidgeRoster.cs': ('int words=CandidateWords(Count),handlers=0;', 'masks[2*words+word]=land;'),
    'Core/RidgeTactics.cs': ('int reach=GradedSight(bonus,grade,samples[spot],Radius);',),
    'Core/RidgeAuthority.cs': ('int count=hot.Count;var dirty=hot.KnowledgeDirty;',
                               'int width=RidgeExploration.Columns(survey),height=RidgeExploration.Rows(survey);',
                               'var plane=new int[checked(width*height)];',
                               'plane[row*width+col]=survey.SupportGrade(left+col*cell+cell/2,y);',
                               'range.Contains(map!,ox,oy,square,ref grade,heights,spot)',
                               'int bound=checked(count+removed);', 'var rows=store.Reserve(game,capacity);reserved=capacity;return rows.Slice(0,bound);',
                               'var changes=journal.Rows(game,count,removed);', 'changes=journal.Rows(game,count);',
                               'x=grid.sensorX.Span.Slice(0,grid.positionCount);', 'y=grid.sensorY.Span.Slice(0,grid.positionCount);',
                               'pass.NextObserver.Reserve(game,count);', 'NextObserver=pass.NextObserver.Span.Slice(0,grid.positionCount);',
                               'next[slot]=group.Prepend(slot,', 'for(int link=group.Head;link!=0;link=next[link-1])',
                               'var x=hot.X;var y=hot.Y;var heading=hot.Heading;var faceX=hot.FaceX;var faceY=hot.FaceY;',
                               'var health=hot.Health;var build=hot.BuildTicks;',
                               'if(row>=count) continue;int i=hot.Rank(row);var actor=hot.At(row);ref var before=ref inputs[i];'),
    'Core/RidgeCandidates.cs': ('var firing=travel ? default : new FiringColumns(hot);',
                                'var classification=FiringClass(game,actor,i,in firing);',
                                'ReadOnlySpan<int> proposals=defer ? cut!.Slots.Slice(0,marchCount) : default;',
                                'var travelLinks=travel ? links.Span : default;',
                                'MarkPrefix(boxes.Slice(0,i),ref travelLinks,ref fine);',
                                'MarkPrefix(routes.Span.Slice(0,marchCount),ref entries,ref fine);',
                                'MarkTravel(i,in box,ref travelLinks,ref fine);',
                                'Mark(i,Column(sx-r),Row(sy-r),Column(sx+r),Row(sy+r),ref travelLinks,ref fine);',
                                'Mark(i,Column(rider.X-r),Row(rider.Y-r),Column(rider.X+r),Row(rider.Y+r),ref travelLinks,ref fine);',
                                'var writer=new Writer(this);writer[cell]=value;',
                                'narrow=cells.Short==null ? default : cells.Short.Span.Slice(0,cells.length);',
                                'full=cells.Short!=null ? default : cells.Full.Span.Slice(0,cells.length);',
                                'full=cells.Full.Reserve(cells.owner,cells.length);',
                                'for(int i=0;i<narrow.Length;i++) full[i]=narrow[i];',
                                'var fine=new CellHeads.Writer(heads);',
                                'var large=new CellHeads.Writer(coarse);',
                                'var writer=new CellHeads.Writer(cells);',
                                'MarkCell(ref cells,y*stride+x,word,bit,ref entries);',
                                'var combatLinks=travel ? default : links.Span;',
                                'int word=i>>5;uint bit=1u<<(i&31);points[word]|=bit;MarkCell(ref fine,Row(y)*width+Column(x),word,bit,ref combatLinks);',
                                'Mark(i,Column(x-bound),Row(y-bound),Column(x+bound),Row(y+bound),ref combatLinks,ref fine);',
                                'entries=links.Reserve(owner,Math.Max(MaxCells,used+used/2),used);',
                                'ResetMasks(3*game.SeatCount);','int count=game.SeatCount*hulls*2;', 'opticsProfiles.Reserve(game,count);','FitsCandidateGrid(int count)=>(uint)count<=RidgeCapacity.Contacts;',
                                'int capacity=routes.Length<n ? Math.Max(n,Math.Min(RidgeCapacity.Contacts,routes.Length*2)) : n;',
                                'routes.Reserve(game,capacity,same ? n : 0);',
                                'pages.Reserve(game,CandidateWords(capacity),same ? words : 0).Slice(0,words);',
                                'int demand=checked((allocatedPages+requestedPages)*PageRanks);',
                                'neighbors.Reserve(game,checked(slots*NeighborSlots),checked(allocatedPages*PageRanks*NeighborSlots));'),
    'Core/RidgeFlightLedger.cs': ('checked(RidgeCapacity.Walkers*RidgeFlightPath.LongestLife)', 'if(count>=FlightLimit)', 'Math.Min(FlightLimit,Math.Max(1,checked(count*2)))', 'Math.Min(FlightLimit,Math.Max(count,checked(cut.steps.Length*2)))',),
    'Core/RidgeFlightState.cs': ('i-first<RidgeCapacity.Walkers', 'io.Count(flights?.count??0,FlightLimit)', 'seat<RidgeCapacity.Participants',),
    'Core/RidgeFlightPath.cs': ('Travel(RidgeConfig.MaximumGuardReach)', 'Duel.Rate+Duel.GuardProjectileSpeed.Min-1',),
    'Core/RidgeFlightContacts.cs': ('!FitsCandidateGrid(units.Count)',
                                    'var rows=bodies.Reserve(game,game.units.Count);',
                                    'Grid.BuildFlights(game,bodies.Span.Slice(0,game.units.Count));'),
    'Core/RidgeCombat.cs': ('var rows=hot.RosterRows(out int prefix);', 'var attacks=hot.AttackId;',
                            'int row=i<prefix ? i : rows[i],id=attacks[row];',
                            'Damage=hot.Damage;Cue=hot.FiringAt;Pending=hot.Pending;',
                            'int row=actor.Row;',
                            'var type=originTraits[slot].Eligible ? LiveAim(actor.Kind,firing.Damage[row]>0) : ClassifyAim(actor);',
                            'if((type&AimClass.Armed)!=0 || firing.Cue[row]!=-1 || actor.ShotRevealUntil!=0) volley.Add(slot);',
                            'discharges.Begin(this,count);',
                            'if(firing.Pending[row]!=0) MarkWounded(slot);',
                            'sensorKeys.Span.Slice(0,positionCount) : default;',
                            'var sensors=index.FiringSensors(game);', 'config.BoundSensor(sensors[i])?.Radius;',
                            'shots.Begin(units.Count,BattleEvent.Limit);',
                            'shots.Begin(units.Count,BattleEvent.Limit,count);',
                            'window=BattleEvent.SeatWindow(Config,Participants);',
                            'BattleEvent.Retain(events,item,window,BattleEvent.HistoryLimit);'),
    'Core/RidgeRules.cs': ('if(seen)observed=observed.With(i);', 'unassigned=unassigned.With(i);',
                           'if(all?unassigned.Contains(i):Opening&&',
                           'observed=observed.With(i);amounts[i]=Remaining[i];dates[i]=eyes.Clock.Tick;',
                           'rows=hot.RosterRows(out int prefix);', 'x=hot.X; y=hot.Y; faceX=hot.FaceX; faceY=hot.FaceY;',
                           'heading=hot.Heading; health=hot.Health; maximum=hot.Maximum; firing=hot.FiringAt;',
                           'Row(int rank) => (uint)rank<(uint)Prefix ? rank : rows[rank];'),
    'Core/RidgeWatchLedger.cs': ('view.SeatCount==RidgeCapacity.PairedSeats',),
    'Core/RidgeWatch.cs': ('LiveControl(Side west,RidgeMap map,int starts)=>new RidgeWatch(west,RidgeConfig.Standard,map,starts);',
                           'RulesDigest=>game.Config.Digest;', 'window=BattleEvent.ObserverWindow(Config,Participants);',
                           'BattleEvent.Retain(log,item,window,BattleEvent.NetworkLimit);'),
    # Each survey selects its own resource extent. Keep the public map,
    # private observations and the controller's persistent rows in agreement.
    'Core/LandscapeAudience.cs': ('new int[layout.SiteTotal]', 'seams=seams.With(i);'),
    'Core/RidgeLayout.cs': ('PairedMaxSites=PairedInlandSites+RidgeMap.MaxShoreSeams+RidgeMap.MaxWaterShoals;',
                            'MaxInlandSites=PairedInlandSites+RidgeMap.Banks*(RidgeCapacity.Participants-RidgeMap.StartsPerBank);',
                            'MaxSites=MaxInlandSites+RidgeMap.MaxShoreSeams+RidgeMap.MaxWaterShoals;'),
    'Core/RidgeFrontier.cs': ('Seams=new (int,int)[MaxShoreSeams];','Shoals=new (int,int)[MaxWaterShoals];',
                              'm.SiteTotal>m.ResourceSlots||m.ResourceSlots>MaxSites||m.ResourceSlots>SeamMask.Capacity',
                              'ResourceSlots=>PairedMaxSites+(FoundingSites-SiteCount);'),
    'Core/RidgeGrid.cs': ('renewal = new int[RidgeLayout.MaxSites];',
                          'wrecks=new List<Wreck>(RidgeEconomy.WreckLimit);',
                          'if(wrecks.Count==RidgeEconomy.WreckLimit)',
                          'if(rows.Count>RidgeEconomy.WreckLimit)',
                          'if(visible.Length>RidgeEconomy.WreckLimit)',
                          'int count=io.Count(layer?.Centres.Length??0,RidgeEconomy.WreckLimit);'),
    'Core/RidgeAI.cs': ('exhausted = new bool[RidgeLayout.MaxSites];',
                        'inspected = new int[RidgeLayout.PadCount];',
                        'lastOccupied = new bool[RidgeLayout.PadCount];'),
    'Core/RidgeAdvance.cs': ('int slots=Math.Max(c.SiteLimit,heldBases+heldDepots);',),
    'Core/RidgeAIPlacement.cs': ('if(RidgeCapacity.SiteCount(view)>=view.Config.SiteLimit)return null;',
                                'view.Config.Capacity-plan.Roster.Occupied<round||'),
    'Core/OpponentState.cs': ('Transfer(stream,layout.ResourceSlots,layout.ActivePads);',
                              'i<activePads;i++) stream.Field(ref inspected[i]);',
                              'i<activePads;i++) stream.Field(ref lastOccupied[i]);',
                              'i<resourceSlots;i++) stream.Field(ref exhausted[i]);'),
    'Core/MatchState.cs': ('layout.AcceptsHome(BankOf(seat),homePads[seat],Participants.Paired)',
                           'i<layout.ResourceSlots;i++) io.Field(ref renewal[i]);',
                           'for(int node=0;node<layout.SiteTotal;node++)',
                           'return item;},RidgeEconomy.WreckLimit);ActorState(io);',
                           'bytes<=StateLimit,', 'CheckStateSize(checkpoint.Length);', 'BlockLimit=BlockMiB*1024*1024;',
                           'ExtraQueues=RidgeCapacity.Walkers>IncludedQueues?RidgeCapacity.Walkers-IncludedQueues:0;',
                           'ExtraOrders=checked(ExtraQueues*DirectiveCodec.QueueLimit);',
                           'StateLimit=checked(BlockLimit+ExtraQueues*sizeof(int)+ExtraOrders*DirectiveCodec.Size);',
                           'layers.Transfer(reports[seat],observed:true);if(view!=null&&view.Structures.Length>RidgeCapacity.Remembered)',
                           '++stale<=RidgeCapacity.Remembered',
                           'io.Count(source?.SeatCount??0,RidgeCapacity.Participants)','EventState(io,recentShots[seat],BattleEvent.HistoryLimit);',
                           'EventState(io,stream,BattleEvent.NetworkLimit);'),
    'Link/DuelTransport.cs': (
        'w.Write(RidgeCapacity.Participants);', 'if(participants!=RidgeCapacity.Participants)return false;',
        'MaxReport=1024*1024+RidgeCapacity.Wire.Contacts*(4096+DirectiveCodec.QueueLimit*DirectiveCodec.Size);',
        'GetBytes(RidgeScale.Default.PhysicalRevision);',
        'w.Write(RidgeCapacity.Default.Version);w.Write(RidgeCapacity.Mobile);'
        'w.Write(RidgeCapacity.Sites);w.Write(RidgeCapacity.Wire.Orders);',
        'w.Write(Physical);',
        'int version=r.ReadInt32(),mobile=r.ReadInt32(),sites=r.ReadInt32(),maximum=r.ReadInt32();',
        'foreach(byte expected in Physical)physical&=r.ReadByte()==expected;',
        'return valid&&physical&&(gzip||mode==Report)&&version==RidgeCapacity.Default.Version&&'
        'mobile==RidgeCapacity.Mobile&&sites==RidgeCapacity.Sites&&maximum==RidgeCapacity.Wire.Orders;'),
    'Link/DuelOrders.cs': ('count<=RidgeCapacity.Wire.Orders-Count',
                           'orders.Count>RidgeCapacity.Walkers||!Fits(1)',
                           'Count>=RidgeCapacity.Wire.Orders)', 'Window=2*RidgeCapacity.Wire.Orders;',
                           'TransitionReserve=3*RidgeCapacity.Wire.Mobile;'),
    'Link/DuelLink.cs': ('count>RidgeCapacity.Participants','buildings=stackallocint[RidgeCapacity.Participants];',
                         'v.SurveyTicks=new int[v.Layout.SiteTotal];',
                         '!v.Layout.AcceptsHome(v.BankOf(seat),pad,v.Paired)', 'c.Pad>=v.Layout.ActivePads',
                         '!v.Layout.AcceptsRoster(Math.Max(westSeats,v.SeatCount-westSeats),v.Paired)',
                         'WriteSeams(w,v.ObservedSeams,v.Layout.SiteTotal);',
                         'v.ObservedSeams=ReadSeams(r,v.Layout.SiteTotal);',
                         'if(count>SeamMask.WordBits)w.Write(mask.High);',
                         'new SeamMask(r.ReadUInt64(),count>SeamMask.WordBits?r.ReadUInt64():0UL);if(!mask.Fits(count))',
                         'if((uint)c.Maintain>RidgeCapacity.Mobile)',
                         'int count=r.ReadInt32();if((uint)count>Math.Min(RidgeCapacity.Wire.Contacts,scale.Profile.Contacts))',
                         'seats*(scale.Profile.Mobile+scale.Profile.Sites);',
                         'v.Contacts.Length>ContactLimit(v.Layout.Scale,v.SeatCount))',
                         'if(count>ContactLimit(scale,seats))',
                         'using var counters=new RidgeCapacity.Scratch<int>(2*seats);counters.Items.Clear();',
                         'var occupied=counters.Items.Slice(0,seats);var buildings=counters.Items.Slice(seats,seats);',
                         '++occupied[c.Seat]>scale.Profile.Mobile:++buildings[c.Seat]>scale.Profile.Sites;',
                         '(occupied[c.Seat]+=c.Queued)>scale.Profile.Mobile)',
                         'newRidgeCapacity.SiteLimits(v.Layout,v.SeatCount,v.Paired)',
                         'if(sites.Length>limits.Layer||sites.Length>RidgeCapacity.Wire.SiteLayerCapacity)',
                         '!limits.Fits(live,stale.Count)', 'stale.Count>RidgeCapacity.Wire.Remembered',
                         'newList<RidgeSite>(Math.Min(limits.Live,v.Units.Length)+count)',
                         '!limits.Fits(sites.Count,count)||sites.Count+count>RidgeCapacity.Wire.SiteLayerCapacity)',
                         'new MemoryStream(RidgeCapacity.Wire.Orders*DuelTransport.CommandBytes)',
                         'w.Write(RidgeTag);w.Write(v.Contacts.Length);',
                         'records.Length>RidgeMap.CutCapacity-used)',
                         'writer.Write(checked((ushort)records.Length));',
                         'int count=reader.ReadUInt16();if((uint)used>RidgeMap.CutCapacity||count>RidgeMap.CutCapacity-used)',
                         'WriteCutRows(w,v.Layout,v.LaneWork,true,cuts.Length);',
                         'ReadCutRows(r,v.Layout,true,known.Length);',
                         'CheckFeature(v,i,f);w.Write((ushort)f.Health);w.Write(f.Seen);w.Write((ushort)f.WorkTicks);',
                         'if(view.ForestCues.Length>ForestCue.Sectors)',
                         'int count=r.ReadByte();if(count>ForestCue.Sectors)',
                         'if(v.Wrecks.Length>RidgeEconomy.WreckLimit)', 'w.Write((byte)v.Wrecks.Length);',
                         'int scraps=r.ReadByte();if(scraps>RidgeEconomy.WreckLimit)',
                         'if(v.Residents.Length>RidgeCapacity.Mobile)', 'w.Write(v.Residents.Length);',
                         'int count=r.ReadInt32();if(count<0||count>v.Layout.Scale.Profile.Mobile-occupied)',
                         'w.Write(c.Queued);', 'c.Queued=r.ReadInt32();',
                         'w.Write(c.Maintain);', 'c.Maintain=r.ReadInt32();',
                         'int eventCount=batch?.Length ?? v.Events.Length;',
                         'eventCount > (batch==null ? BattleEvent.HistoryLimit : BattleEvent.NetworkLimit))',
                         'w.Write(eventCount);', 'int count=r.ReadInt32();if((uint)count>BattleEvent.NetworkLimit||',
                         'if(inbox.Count==BattleEvent.NetworkLimit) expired=inbox.Dequeue().Serial;'),
    'Client/WatchDiagnostics.cs': ('watch=RidgeWatch.LiveControl(side,board,starts);','rules={watch.RulesDigest}',
                                   'int.Parse(Setting("PAIRED_DRAWS"))!=RidgeMap.PairedDrawCount',
                                   'workload=RidgeWatchWorkload.Read(source,int.Parse(Setting("ACTIVE")),int.Parse(Setting("SEATS")),ticks,movement=="1",shares);',
                                   'workload.Population.Row()!=Setting("EXPECTED_POPULATION")',
                                   'if(workload.MovementProof!=proof)throw',
                                   'varbytes=workload.ReadCompletedCycle(path);',
                                   'watch=workload.Open(outaudienceCapture);',
                                   'for(intseat=0;seat<watch.SeatCount;++seat)','watch.PrivateReport(seat)',
                                   'for(intseat=0;seat<replay.SeatCount;seat++)',
                                   'seats={watch.SeatCount}','draw={RidgeOutcome.Draw}'),
    'Client/WatchReplayDiagnostics.cs': ('!player.CanObserve(pov)','seats=player.SeatCount','paired=player.Paired'),
    'Crossing/Diagnostics/Probe.cs': ('scenario=="live"?RidgeWatch.LiveControl(west,map,starts):',
                                      'RidgeMap.PairedDrawCount-1',
                                      'rulesDigest=game.Config.Digest,','serials=newint[game.SeatCount+1];',
                                      'seats=game.SeatCount','draw=RidgeOutcome.Draw'),
    'Crossing/Tools/Atlas/inspection/WatchSequence.cs': ('!player.CanObserve(shot.pov)','seats=player.SeatCount'),
    'Crossing/Tools/watch_stops.py': ('limits=scale.check(scale.ROOT,scale.decode(scale.SOURCE.read_bytes()))["limits"]',
                                      'returnlimits["players"],limits["participants"]',
                                      'count=roster_size(case.get("seats"),case.get("paired"))',
                                      'paired,maximum=participant_limits()'),
    'Crossing/Tools/watch.py': ('seats=stops.seat_rows(', 'stops.viewpoint(args.view,bool(args.replay))',
                                'rows=population["seats"]require(isinstance(rows,list)andlen(rows)==countand',
                                'row["complete"]==row["mobile"]+row["buildings"]',
                                'row["live"]==row["complete"]+row["foundations"]',
                                'population["openingMobile"]==ref["active"]',
                                '"paired-draws.txt"', 'args.paired_draws=paired_draws(args.starts)',
                                'count,draw=stops.case_roster(ref)', 'count,_=stops.case_roster(roster)',
                                'countinstops.participant_limits()',
                                'stops.check_packets(ref["seatsHash"],count)', 'stops.viewpoint(args.view,True)<args.seats'),
    'Crossing/Tools/positions.py': ('_,maximum=stops.participant_limits()', "count=stops.declared_roster(source)"),
    'Crossing/Tools/watch_experiment.py': ('_,maximum=participant_limits()', 'count=roster_size(frame.get("seats"),frame.get("paired"))'),
    'Crossing/Diagnostics/compare.py': ('rows=stops.seat_rows(', 'stops.case_roster(expected)'),
    'Crossing/Diagnostics/verify.py': ('seats,draw=stops.case_roster(a)', 'stops.check_packets(row.get("seats"),seats)'),
    'Crossing/Diagnostics/discovery.py': ('*stops.case_roster(case)',),
    'Crossing/Diagnostics/pairs.py': ('*stops.case_roster(c)',),
    'Client/RidgeCompany.cs': ('new RidgeProjectionJobs(poses.Length)',
                               'main.ReserveMotion(projection.Count);',
                               'now=new Frame[Math.Min(Capacity,Math.Max(count,checked(now.Length*2)))];',
                                 'Capacity=RidgeCapacity.Render.Walkers;', 'Limit=RidgeCapacity.Render.DrawBatch;',
                               'new RidgeRoles.TrayJobs(this,poses.Length,verify)'),
    'Client/RidgeMetalWalkers.cs': ('inputs=new NativeArray<RidgeWalkerCompute.Input>(Capacity,Allocator.Persistent);',
                                    'packed=new NativeArray<RidgeMetalPose>(Capacity,Allocator.Persistent);',
                                    'Selected=new NativeBitArray(Capacity,Allocator.Persistent,NativeArrayOptions.ClearMemory);',
                                    'count*commands+RidgeWalkerCompute.ScratchCount(count)'),
    'Client/RidgeMetalTable.cs': ('Prior=new NativeArray<T>(count,Allocator.Persistent);',
                                  'Dirty=new NativeBitArray(count,Allocator.Persistent,NativeArrayOptions.ClearMemory);',
                                  'Ranges=new NativeList<UploadRange>((count+1)/2,Allocator.Persistent);'),
    'Client/RidgeOrders.cs': ('Math.Min(ids.Count,RidgeCapacity.Walkers)',
                              'pending.Count==0||pending.Count>RidgeCapacity.Walkers)'),
    'Client/RidgePlans.cs': ('used>=RidgeCapacity.Command.Orders||', 'orders>RidgeCapacity.Command.Orders)'),
    'Client/RidgeFleetView.cs': ('idle.Count<RidgeCapacity.Render.Contacts)',
                                 'shoals = new Transform?[RidgeMap.MaxWaterShoals];',
                                 'shoalPlaced = new bool[RidgeMap.MaxWaterShoals];'),
    'Client/RidgeSelection.cs': ('Occupied=new bool[RidgeLayout.PadCount];',
                                 'int padCount=v.Layout.FreePlacement ? 0 : v.Layout.ActivePads;',
                                 'stackalloc bool[RidgeLayout.PadCount] : rows.Occupied;'),
    'Client/RidgeIndustry.cs': ('Capacity=RidgeCapacity.Render.SiteCapacity;',
                                'DryLimit = RidgeLayout.MaxSites - RidgeMap.MaxWaterShoals;',
                                'trays = new Transform[DryLimit];','loads = new Transform[DryLimit, Batches];'),
    'Client/RidgeRoles.cs': ('Limit=RidgeCapacity.Render.Walkers;',),
    'Client/RidgeCollectors.cs': ('if(i>=Limit)throw','Array.Resize(ref Rows,Math.Min(Limit,',
                                  'if(registered>=Count)throw','Array.Resize(ref Instruments,Math.Min(Limit,',
                                  'this.capacity=capacity;', 'work=new NativeArray<Work>(capacity,Allocator.Persistent,',
                                  'poses=new CollectorTransform[RidgeCompany.PropertyRows(Limit)];',
                                  'history=new float[RidgeCompany.PropertyRows(Limit)];'),
    'Client/RidgeEffects.cs': ('Works=RidgeCapacity.Render.SiteCapacity;',),
    'Client/RidgeRemains.cs': ('remains=new Remains?[RidgeEconomy.WreckLimit];',),
    'Client/RidgeShroud.cs': ('Buildings=new(RidgeCapacity.Render.SiteLayerCapacity);',
                              'prior=new(RidgeCapacity.Render.SiteLayerCapacity),', 'next=new(RidgeCapacity.Render.SiteLayerCapacity);'),
    'Client/RidgeProjection.cs': ('mirror.Capture(reflection,true,continuing,actors.Length,SameInputs,frozen)',
                                 'direct.Capture(primary,false,continuing,actors.Length,available>0,frozen)',
                                 'count == actors.Length',
                                 'levels ??= new int[capacity];',),
    'Client/RidgeMotion.cs': ('Capacity=RidgeCapacity.Render.Contacts;',),
    'Client/RidgeIntent.cs': ('Limit=RidgeCapacity.Render.Walkers;',),
    'Client/ViewRig.cs': ('apertures=new Vector4[RidgeCapacity.Render.Apertures];', 'apertureIndex.Upload(apertures,Apertures)', 'TextureFormat.RGBAFloat'),
    'Valley/DeckShelter.cs': ('Capacity=RidgeMap.MaxPassages*ValleyCollapse.Sections;', 'Columns=2;',
                              'new Vector4[Columns*Capacity]', 'if(count>=Capacity) throw',
                              'new Texture2D(Columns,Capacity,TextureFormat.RGBAFloat,',
                              'new Vector4(count,top,right,0)'),
    'Valley/Resources/Valley/RidgeWeather.hlsl': ('TEXTURE2D(_DeckRoofs);', 'i<(int)_DeckBounds.x;',
                                                 'LOAD_TEXTURE2D(_DeckRoofs,int2(1,i))'),
    'Valley/Resources/Valley/RidgeAperture.hlsl': ('#include"RidgeCapacity.hlsl"', 'TEXTURE2D(_RidgeApertures);', '_RidgeApertureCount<=RIDGE_APERTURES'),
    'Client/RidgeImpulses.cs': ('BurstCapacity=TracePool.BatchLimit;',),
    'Client/RidgeTraceBatch.cs': ('BatchLimit=Math.Max(BattleEvent.Limit,BattleEvent.Backlog);',
                                  'Samples=new NativeArray<RidgeTraceSample>(TracePool.BatchLimit,Allocator.Persistent)'),
    'Client/RidgeTraceGraph.cs': ('new GraphicsBuffer(GraphicsBuffer.Target.Structured,capacity,',
                                  'Effect.SetFloat("TraceSlots",capacity);'),
}
SOURCES = tuple(name if name.startswith('Crossing/') else 'Crossing/Assets/' + name for name in
                (*BINDINGS, 'Core/RidgeBoard.cs'))


def demand(condition, message):
    if not condition:
        raise ValueError('Capacity contract: ' + message)


def trace_graph(original, slots):
    """Change just the scalar on the one particle system. Leave all other bytes intact."""
    blocks = re.split(rb'(?m)(^--- !u!\d+ &-?\d+\r?\n)', original)
    particle = b'  m_EditorClassIdentifier: Unity.VisualEffectGraph.Editor::UnityEditor.VFX.VFXDataParticle'
    matches = [i for i in range(2, len(blocks), 2) if particle in blocks[i].splitlines()]
    demand(len(matches) == 1, f'{GRAPH} needs exactly one trace particle system')
    i = matches[0]
    demand(b'  dataType: 0' in blocks[i].splitlines(), f'{GRAPH} has an unsupported particle type')
    fields = re.findall(rb'(?m)^  capacity:.*$', blocks[i])
    demand(len(fields) == 1 and re.fullmatch(rb'  capacity: [0-9]+\r?', fields[0]),
           f'{GRAPH} needs one direct particle capacity')
    blocks[i] = re.sub(rb'(?m)^  capacity: [0-9]+', f'  capacity: {slots}'.encode(), blocks[i], count=1)
    return b''.join(blocks)


def archive_limits(walkers, included, block_mib):
    # Independent wire arithmetic. The bindings above pin both bytes and
    # six Int32 fields. Plans and pending actor orders have separate owners.
    directive = struct.calcsize('<B6iB')
    per_queue = struct.calcsize('<i') + ((1 << 8) - 1) * directive
    block = block_mib << 20
    demand(0 < included * per_queue < block, 'included pending queues exhaust the private block')
    state = block + max(0, walkers - included) * per_queue
    raw = 2 * state
    compressed = raw + (1 << 20)
    demand(compressed < 1 << 31, 'compressed match exceeds signed archive lengths')
    return dict(checkpoint=state, body=raw, compressed=compressed)


def inspect(root, capacity):
    """Return the actual input digests, derived limits and expected graph, if applicable."""
    files = {}
    def load(key):
        f = root/key
        demand(f.is_file() and not f.is_symlink(), 'missing or linked reader ' + key)
        data = f.read_bytes()
        files[key] = hashlib.sha256(data).hexdigest()
        return data

    readers = {}
    for key in SOURCES:
        raw = load(key).decode('utf-8-sig')
        if key.endswith('.py'):
            try:
                clean = ''.join(t.string for t in tokenize.generate_tokens(io.StringIO(raw).readline)
                                if t.type != tokenize.COMMENT)
            except (tokenize.TokenError, IndentationError) as exc:
                raise ValueError(f'Capacity contract cannot read {key}') from exc
        else:
            clean = re.sub(r'//[^\n]*|/\*.*?\*/', '', raw, flags=re.S)
        readers[key.removeprefix('Crossing/Assets/')] = ''.join(clean.split())
    for key, fragments in BINDINGS.items():
        for fragment in fragments:
            demand(''.join(fragment.split()) in readers[key], f'{key} must bind {fragment}')

    # Each deck reader must reach both columns at the last visible row.
    # Checking the file once lets a correct rain loop hide a short light loop.
    weather = readers['Valley/Resources/Valley/RidgeWeather.hlsl']
    for result, function, row, bound in (
        ('float', 'DeckLight', 'i', 'for(inti=0;i<(int)_DeckBounds.x;i++)'),
        ('float', 'DeckRain', 'i', 'for(inti=0;i<(int)_DeckBounds.x;i++)'),
        ('void', 'DeckOverlap', 'next', 'if(next<0||next>=(int)_DeckBounds.x)return;'),
    ):
        start = weather.partition(result + function + '(')[2]
        # Count only inside this function. Another reader may use the same loads.
        depth = 0
        for index, char in enumerate(start):
            if char == '{':
                depth += 1
            elif char == '}':
                depth -= 1
                if not depth:
                    break
        else:
            raise ValueError(f'Missing RidgeWeather {function} body')
        body = start[:index]
        loads = [f'LOAD_TEXTURE2D(_DeckRoofs,int2({col},{row}))' for col in (0, 1)]
        for token in (bound, *loads):
            demand(body.count(token) == 1, f'RidgeWeather {function} must bind {token}')
        demand(all(body.index(bound) < body.index(token) for token in loads),
               f'RidgeWeather {function} must guard both reads')
        if function == 'DeckOverlap':
            demand('outfloatoverlap){overlap=0;' in body[:body.index(bound)],
                   'DeckOverlap must return zero outside the deck')
        if function == 'DeckLight':
            demand('DeckOverlap(i,p,hinge,u,across,bed.w,n,overlap);blocked=max(0,blocked-overlap);' in body,
                   'DeckLight must remove the shared overlap')

    def number(name, field):
        values = re.findall(r'(?:constint|,)' + field + r'=([0-9_]+)[,;]', readers['Core/' + name + '.cs'])
        demand(len(values) == 1, f'expected one integer {name}.{field}')
        return int(values[0])
    seats = number('RidgeCapacity', 'PairedSeats')
    per_actor = number('MatchPlan', 'OrdersPerActor')
    demand(0 < number('RidgeRules', 'WreckLimit') <= (1 << 8) - 1,
           'wreck count does not fit the one-byte report field')
    cap = capacity
    core = readers['Core/RidgeCapacity.cs']
    # A mere reference does not bind the destination. Check the complete
    # initializer, including the owning class and the terminating delimiter.
    for group in ('', 'command', 'save', 'wire', 'render'):
        owner = group.capitalize() or 'RidgeCapacity'
        body = core.partition('publicstaticclass' + owner + '{')[2].split('}', 1)[0]
        fields = cap[group] if group else ('initialMobile', 'mobile', 'sites', 'observerFloor')
        for field in fields:
            name = field[0].upper() + field[1:]
            symbol = group.capitalize() + name
            target = 'Walkers=RidgeCapacity.PairedSeats*' if symbol == 'RenderMobile' else name + '='
            expression = re.escape(target + 'RidgeCapacityData.' + symbol)
            demand(len(re.findall(r'(?:constint|,)' + expression + r'[,;]', body)) == 1,
                   f'{owner} must directly bind {symbol}')
    demand('Walkers=RidgeCapacity.PairedSeats*Mobile;' in core, 'pending orders require both mobile rosters')
    archive = archive_limits(seats * cap['mobile'], number('MatchState', 'IncludedQueues'),
                             number('MatchState', 'BlockMiB'))
    cadence = number('MatchRecording', 'DefaultSnapshotEvery')
    demand(cadence > 0, 'recording cadence must be positive')
    reserve = 60 * 60 * number('Duel', 'Rate') // cadence
    archive['expanded'] = archive['body'] + archive['checkpoint'] * reserve
    demand(archive['body'] < archive['expanded'] < 1 << 63, 'expanded history must fit Int64')
    demand(core.count('Queue=Mobile,') + core.count('Queue=Mobile;') == 2,
           'simulation and save queues must hold the full roster')
    demand(core.count('Contacts=RidgeCapacity.PairedSeats*(Mobile+Sites)') == 3,
           'simulation, save and wire contacts must include both rosters and sites')
    demand('Walkers=RidgeCapacity.PairedSeats*RidgeCapacityData.RenderMobile;' in core and
           'Contacts=Walkers+RidgeCapacity.PairedSeats*Sites;' in core, 'renderer must cover every seat')
    participants = number('RidgeCapacity', 'Participants')
    demand(seats == 2 and seats <= participants < 31,
           'paired storage and signed participant mask must cover admitted seats')
    demand('SiteCapacity=Participants*Sites;' in core and
           'count*profile.Sites<=Render.SiteCapacity' in core and
           'Math.Min(Save.Contacts,Math.Min(Wire.Contacts,Render.Contacts))' in core and
           'Math.Min(mobile/count,total/count-profile.Sites)' in core,
           'each deployment must fit all aggregate reader limits')
    demand(core.count('SiteLayerCapacity=Participants*Sites+Remembered;') == 2 and
           'SiteLayerCapacity=SiteCapacity+Remembered;' in core and
           'count*profile.Sites+Remembered<=Math.Min(Save.SiteLayerCapacity,Math.Min(Wire.SiteLayerCapacity,Render.SiteLayerCapacity))' in core,
           'save, wire and shroud layers must include all occupied sites plus stale reports')
    orders = cap['command']['orders']
    needed = cap['mobile'] * per_actor
    demand(orders >= needed, f'command.orders {orders} cannot hold {needed} planned orders')
    demand(orders >= seats * cap['mobile'], 'command.orders must cover a shared mobile selection')
    demand(cap['save']['orders'] >= orders, f'save.orders must hold {orders} planned orders')
    demand(cap['wire']['orders'] >= orders + 1, f'wire.orders must hold {orders} orders and Resume')
    for channel in ('save', 'wire', 'render'):
        demand(cap[channel]['remembered'] >= (1 << 8) - 1, f'{channel} truncates remembered sites')
    def contacts(channel):
        return seats * (channel['mobile'] + channel['sites'])
    # Check the ordinary Admin policy as well as the reduced fixture settings.
    config = readers['Core/RidgeConfig.cs']
    # Active trials use the standard opening. Read each host default and the
    # mandatory lead directly, before checking extra staged patrol capacity.
    lead = re.findall(r'OpeningMobiles\(RidgeConfigconfig\)=>(\d+)\+config\.StartingWorkers\+config\.StartingGuards;', core)
    demand(len(lead) == 1, 'bind the opening roster before sizing active trials')
    opening = int(lead[0])
    for key in ('startingWorkers', 'startingGuards'):
        rows = re.findall(r'newRidgeSetting\("Opening","' + key + r'","[^"]+",([0-9_]+),', config)
        demand(len(rows) == 1, f'expected one standard opening {key} setting')
        opening += int(rows[0])
    for key, bound in (('capacity', 'Mobile'), ('queueLimit', 'Queue')):
        minima = re.findall(r'newRidgeSetting\("Forces","' + key +
                            r'","[^"]+",RidgeCapacity\.InitialMobile,(\d+),RidgeCapacity\.' + bound + r',', config)
        demand(len(minima) == 1 and int(minima[0]) <= cap['initialMobile'] <= cap['mobile'],
               f'opening {key} must bind initialMobile within the admitted profile')
    demand(opening <= cap['initialMobile'], 'opening crews exceed the default mobile limit')
    site_rows = re.findall(r'newRidgeSetting\("Buildings","siteLimit","[^"]+",InitialSites,1,RidgeCapacity\.Sites,1,', config)
    # The host constructs the catalogue before applying a smaller match profile.
    # Every compiled reader must admit that initial setting.
    initial_sites = number('RidgeConfig', 'InitialSites')
    demand(len(site_rows) == 1 and 1 <= initial_sites <= cap['sites'], 'site limit must bind the site profile')
    selectable = cap['render']['mobile'] if cap.get('headlessTrial') else cap['mobile']
    demand(cap['render']['apertures'] >= seats * selectable, 'renderer cannot hold a shared selection')
    burst = max(contacts(cap), contacts(cap['wire']), cap['observerFloor'])
    limits = dict(players=seats, participants=participants, openingMobiles=opening, initialSites=initial_sites,
                  historyEntries=number('MatchStream', 'CollectionBudget'),
                  archiveBytes=archive, contacts=contacts(cap), orders=orders, ordersPerActor=per_actor, backlog=burst,
                  apertures=cap['render']['apertures'], headless=cap.get('headlessTrial', False))
    if limits['headless']:
        # Render projections stay installed. Their compile-time #error prevents
        # turning a simulator-only experiment into a player.
        return files, limits, None
    original = load(GRAPH)
    return files, limits, trace_graph(original, burst)
