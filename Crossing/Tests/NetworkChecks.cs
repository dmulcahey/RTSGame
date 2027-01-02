#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Crossing;

internal static partial class NetworkChecks
{
    // The hello is a little-endian four-byte ASCII tag. Report the actual
    // compiled peer identity even in suites that never open a socket.
    internal static readonly string WireLabel = FormatWireLabel(DuelWire.Version);

    private static string FormatWireLabel(uint version)
    {
        Span<byte> tag = stackalloc byte[sizeof(uint)];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tag, version);
        return Encoding.ASCII.GetString(tag);
    }

    internal static void CheckWireLabel()
    {
        // Independent protocol assertion. A new peer requires a deliberate
        // update here and an old-peer refusal in StalledReader.
        // Keep every arena id separate from the physical packet tag.
        foreach(Arena arena in Enum.GetValues(typeof(Arena)))
            Require(((byte)arena & 0xf8)==0,$"arena {arena} overlaps the DL46 packet tag");
        const uint expected = 0x36344C44u;
        Require(DuelWire.Version == expected, $"expected peer 0x{expected:X8}, got {WireLabel} (0x{DuelWire.Version:X8})");
        using var bytes = new MemoryStream();
        using var hello = new BinaryWriter(bytes);
        hello.Write(expected);
        Require(WireLabel == Encoding.ASCII.GetString(bytes.ToArray()) && WireLabel != FormatWireLabel(0x35344C44u),
            $"wire label {WireLabel} disagrees with the hello or also labels a retired peer");
    }

    private static void Require(bool ok, string why,
        [System.Runtime.CompilerServices.CallerArgumentExpression("ok")] string? predicate = null,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "",
        [System.Runtime.CompilerServices.CallerMemberName] string member = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        Scenario.Situation.ObservePreparationAssertion(ok,predicate,why,file,member,line);
        if (!ok) throw new InvalidOperationException(why);
    }

    private static void Wait(Func<bool> condition, string why, int seconds = 6) =>
        Wait(condition, why, TimeSpan.FromSeconds(seconds));

    private static void Wait(Func<bool> condition, string why, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > timeout) throw new TimeoutException(why);
            Thread.Sleep(5);
        }
    }

    // The ordinary action and lobby waits never borrow time from terrain.
    // Check each seat at its own first report on the same admission clock.
    // A waiting heartbeat starts a new wire frame. The receiver polices
    // each frame and its local build. This wait still bounds the whole opening.
    // The first preparation header completes a frame. Time before it
    // and after the report tag belongs to separate wire frames.
    private static int OpeningWireAllowance(bool preparing) =>
        preparing ? 2 * DuelLink.FrameTimeoutMs : DuelLink.FrameTimeoutMs;

    internal static bool OpeningInTime(long elapsed,long local,long preparation=-1) =>
        local>=-1 && local<DuelSession.StartupTimeoutMs &&
        preparation>=-1 && preparation<DuelSession.StartupTimeoutMs &&
        elapsed<OpeningWireAllowance(preparation>=0)+Math.Max(0,local)+Math.Max(0,preparation);

    internal static int OpeningLimit(bool preparing) => OpeningWireAllowance(preparing) +
        DuelSession.StartupTimeoutMs + (preparing ? DuelSession.StartupTimeoutMs : 0);

    private static void WaitForOpenings(string why,params DuelLink[] links) =>
        WaitForOpenings(why,link=>link.Latest!=null,links);

    private static void WaitForOpenings(string why,Func<DuelLink,bool> received,params DuelLink[] links)
    {
        var pending=links.ToList();
        var clock=Stopwatch.StartNew();
        while(pending.Count!=0)
        {
            for(int i=pending.Count-1;i>=0;i--)
            {
                var link=pending[i];
                bool ready=received(link);
                bool published=link.Latest!=null;
                long elapsed=clock.ElapsedMilliseconds, local=link.OpeningSurveyMs;
                if(link.Closed && !ready) throw new IOException(why+": "+link.Status);
                long preparation=link.OpeningPreparationMs;
                if(elapsed>=OpeningLimit(link.OpeningPreparation) ||
                    (ready || published) && !OpeningInTime(elapsed,local,preparation))
                    throw new TimeoutException($"{why}: elapsed {elapsed}ms, preparation {preparation}ms, survey {local}ms");
                if(ready) pending.RemoveAt(i);
            }
            if(pending.Count!=0) Thread.Sleep(5);
        }
    }

    // These raw peers deliberately bypass DuelLink. While validating the
    // opening, send only its pre-session pulse, never an acknowledgement.
    internal static void ReadOpening(Task read,params BinaryWriter[] writers)
    {
        while(!((IAsyncResult)read).AsyncWaitHandle.WaitOne(1000))
            foreach(var output in writers)
                DuelTransport.WriteCommand(output,0,0,new Directive((Maneuver)DuelWire.Pulse));
        read.GetAwaiter().GetResult();
    }

    // READY includes building or restoring the public survey. Poll owns its
    // startup deadline and precise refusal. Only a live link starts the
    // separate first-frame wait. Later reports keep the ordinary action wait.
    private static void WaitForHost(DuelSession session, Func<DuelLink,bool> received, string why, bool lobby=false)
    {
        while (session.Link == null)
        {
            if (session.HostExit != null) throw new IOException(why + ": retired before READY");
            session.Poll();
            if (session.Link == null) Thread.Sleep(5);
        }
        var link = session.Link;
        if(!lobby && link.Latest==null)
        {
            WaitForOpenings(why,received,link);
            return;
        }
        if (link.Latest != null)
        {
            Wait(() => received(link), why);
            return;
        }
        Wait(() =>
        {
            if (received(link)) return true;
            if (link.Closed && link.Latest == null) throw new IOException(why + ": " + link.Status);
            return false;
        }, why, TimeSpan.FromMilliseconds(DuelLink.FrameTimeoutMs));
    }

    // Advance a monotonic clock without sleeping. A legitimate local build
    // can outlast a full frame. It cannot renew a partial or expired packet.
    private static void OpeningDeadline()
    {
        long now=0;
        const int frame=DuelLink.FrameTimeoutMs;
        const int local=DuelSession.StartupTimeoutMs-1;
        bool[] admissions={OpeningInTime(frame-1,-1),OpeningInTime(frame,-1),
            OpeningInTime(frame+local-1,local),OpeningInTime(frame+local,local),OpeningInTime(frame,local+1)};
        Require(admissions.SequenceEqual(new[]{true,false,true,false,false}),
            "Opening wait renewed wire time or accepted an overrun");
        using var budget=new DuelLink.FrameDeadline(()=>{},()=>now);
        now=frame/2;
        budget.BeginSurvey();
        now+=frame+1;
        budget.EndSurvey();
        Require(budget.SurveyMs==frame+1,"Guest reconstruction used the network budget");
        int rejected=0;
        void Reject(Action action,string detail)
        {
            try { action(); }
            catch(Exception e) when(e is IOException or InvalidDataException) { rejected++; return; }
            throw new InvalidOperationException(detail);
        }
        Reject(budget.BeginSurvey,"Guest requested a second startup window");
        now+=frame-frame/2;
        Reject(budget.NextFrame,"A partial packet obtained a fresh wire deadline");
        using var slow=new DuelLink.FrameDeadline(()=>{},()=>now);
        now+=frame;
        Reject(slow.BeginSurvey,"A late survey header restarted the network timer");
        using var stuck=new DuelLink.FrameDeadline(()=>{},()=>now);
        stuck.BeginSurvey();
        now+=DuelSession.StartupTimeoutMs;
        Reject(stuck.EndSurvey,"A stalled opening exceeded the startup bound");
        using var waiting = new DuelLink.FrameDeadline(()=>{},()=>now);
        now += frame - 1;
        Require(waiting.AcceptPrelude(DuelWire.Waiting, true), "lobby heartbeat was not recognized");
        now += frame - 1;
        Require(waiting.AcceptPrelude(DuelWire.Preparing, true), "authenticated preparation was not recognized");
        Reject(() => waiting.AcceptPrelude(DuelWire.Waiting, true), "preparation returned to the invite lobby");
        Reject(() => waiting.AcceptPrelude(DuelWire.Preparing, false), "bound view accepted an opening phase");
        now += frame;
        Reject(() => waiting.AcceptPrelude(DuelWire.Preparing, true),
            "A stalled frame could renew itself after a valid preparation heartbeat");
        using var inviting = new DuelLink.FrameDeadline(()=>{},()=>now);
        for (int i = 0; i < 7; i++)
        {
            now += frame - 1000;
            Require(inviting.AcceptPrelude(DuelWire.Waiting, true), "invitation reused the preparation deadline");
        }
        using var preparing = new DuelLink.FrameDeadline(()=>{},()=>now);
        Require(preparing.AcceptPrelude(DuelWire.Preparing, true), "preparation phase did not start");
        for (int i = 0; i < 6; i++)
        {
            now += frame - 1000;
            if (i < 5) Require(preparing.AcceptPrelude(DuelWire.Preparing, true), "preparation expired early");
        }
        Reject(preparing.BeginOpeningReport, "valid heartbeats renewed the absolute preparation budget");
        using var separate = new DuelLink.FrameDeadline(()=>{},()=>now);
        Require(separate.AcceptPrelude(DuelWire.Preparing, true), "preparation phase did not start");
        for (int i = 0; i < 5; i++)
        {
            now += frame - 1000;
            Require(separate.AcceptPrelude(DuelWire.Preparing, true), "preparation did not retain its frame deadline");
        }
        now += 4000;
        separate.BeginOpeningReport();
        separate.BeginSurvey();
        now += DuelSession.StartupTimeoutMs-1;
        separate.EndSurvey();
        Require(separate.PreparationMs==29000 && separate.SurveyMs==local &&
            OpeningInTime(29000+local,local,29000), "preparation consumed the independent guest survey budget");
        long start=now;
        using var split = new DuelLink.FrameDeadline(()=>{},()=>now);
        now+=frame-1;
        Require(split.AcceptPrelude(DuelWire.Preparing,true),"Missing authenticated preparation frame");
        now+=1;
        split.BeginOpeningReport();
        now+=frame-2;
        split.NextFrame();
        bool splitAccepted=OpeningInTime(now-start,-1,split.PreparationMs);
        bool splitOverrun=OpeningInTime(2L*frame+split.PreparationMs,-1,split.PreparationMs);
        Require(splitAccepted && !splitOverrun,
            "Opening helper combined the prelude and the final report into one frame or lost its deadline");
        Scenario.ObserveOutcome(nameof(OpeningDeadline),new
        {
            FrameMs=frame,StartupMs=DuelSession.StartupTimeoutMs,Admissions=admissions,
            FirstSurveyMs=budget.SurveyMs,PreparationMs=separate.PreparationMs,
            GuestSurveyMs=separate.SurveyMs,SplitElapsedMs=now-start,
            SplitAccepted=splitAccepted,SplitOverrun=splitOverrun,Rejected=rejected
        },casePrefix:"RIDGE_FOCUS."+nameof(NetworkChecks)+"."+nameof(Run)+".Transport");
        Console.WriteLine("PASS guest survey, partial frame, waiting heartbeat and independent local deadline");
    }

    private static void WaitForLobby(DuelSession host, string why) =>
        WaitForHost(host, link => link.Status == "Waiting for opponent", why, lobby:true);

    // Wait for the decision on this connection, including when the clock is
    // stopped at deployment. Earlier receipts cannot serve as an order barrier.
    private static void Refused(DuelLink link, Directive order)
    {
        Require(link.Send(order, out long sequence), $"could not submit {order.Action} for refusal");
        Wait(() =>
        {
            while (link.TryReadReceipt(out var reply))
            {
                if (reply.Sequence < sequence) continue;
                Require(reply.Sequence == sequence && reply.Order.Equals(order) &&
                    reply.Result.Stage == RidgeOrderStage.Refused, $"host accepted {order.Action} #{sequence}");
                return true;
            }
            return false;
        }, $"no refusal for {order.Action} #{sequence}");
    }

    private static Contact Actor(DuelView view, int id) =>
        view.Units.Find(c => c.Id == id) ??
        throw new InvalidOperationException($"seat {view.Seat} lost actor {id} at {view.Tick}");

    private static Contact Opening(DuelView view, int index)
    {
        return Actor(view,RidgeHomestead.OpeningId(view.Seat,index));
    }

    private static Contact Headquarters(DuelView view) =>
        view.Units.Find(c => c.Seat == view.Seat && c.Kind == Hull.Base) ??
        throw new InvalidOperationException($"seat {view.Seat} missing headquarters");

    private static int PairedOpponent(DuelView view)
    {
        Require(view.SeatCount==RidgeCapacity.PairedSeats && view.IsParticipantSeat(view.Seat),"missing paired viewer");
        for(int seat=0;seat<view.SeatCount;seat++)
            if(seat!=view.Seat) return seat;
        throw new InvalidDataException();
    }

    internal static void PrivateView(DuelView view)
    {
        Require(view.Map == Arena.Ridge && view.Remaining.Length == view.Layout.SiteTotal,
            "expected finite Ridge deposits");
        // Independent of the production predicates used by both codecs.
        Require(!view.Layout.HasPrivateDeposits && !view.Layout.DepositProposal,
            "private or proposed deposits reached a seat");
        for(int i=0;i<view.Remaining.Length;i++)
        {
            bool known=i==RidgeLayout.HomeNode(view.HomePad) || view.Observed(i) || view.SurveyTicks[i]>=0;
            Require(view.Layout.TrySite(i,out _)==known && (known || view.Remaining[i]<0),
                "deposit geometry or stock crossed the disclosure boundary");
        }
        var speed=Duel.GuardProjectileSpeed;
        Require(view.GuardSpeedMmPerSecond>=speed.Min && view.GuardSpeedMmPerSecond<=speed.Max &&
            (view.GuardSpeedMmPerSecond-speed.Min)%speed.Step==0,"invalid projectile speed");
        var ids = new HashSet<int>();
        foreach (var c in view.Units)
        {
            Require(c.Id > 0 && ids.Add(c.Id) && c.Health > 0 && c.Health <= c.Maximum,
                $"duplicate or dead contact {c.Id}");
            var braces=c.Detail.DamagedBraces;
            Require(braces==GuardBrace.None ||
                c.Kind==Hull.Patrol && braces is GuardBrace.Port or GuardBrace.Starboard or GuardBrace.Both,
                $"invalid brace condition for {c.Id}");
            if (c.Seat == view.Seat) continue;
            Require(c.TargetX == c.X && c.TargetY == c.Y && c.Cargo == 0 && c.Queued == 0 &&
                c.QueueTicks == 0 && c.NodeId == -1 && c.AttackId == -1 && c.RepairId == -1 &&
                c.BoardingId == 0 && !c.HoldPost && !c.BlockedExit && !c.Evacuating &&
                c.GridHeld == 0 && c.Scrap == 0 && c.WreckId == 0 &&
                !c.Placement && (c.Bay!=0 ||
                    c.PlannedX==0 && c.PlannedY==0 && c.PlannedHeading==0) && c.FoundationId==0 && c.BuildTotal==0 &&
                c.Flags==OrderFlags.None && c.Orders.Length==0 && c.GridMode==0 && c.Lab.Equals(default(RidgeStudy)) &&
                c.QueueTotal == 0 && c.PaidAlloy == 0 && c.PaidRare == 0 &&
                c.State == Work.Idle && c.RallyX == 0 && c.RallyY == 0 && c.WorkTicks == 0,
                $"opponent orders or economy leaked for {c.Id}");
        }
        long serial = 0;
        Require(view.Events.Length <= BattleEvent.NetworkLimit, "unbounded event list");
        foreach (var hit in view.Events)
        {
            Require((serial == 0 ? hit.Serial > 0 : hit.Serial == serial + 1) && hit.Tick <= view.Tick,
                "invalid event sequence");
            serial = hit.Serial;
            // Each of the three normalized components rounds by at most half
            // a unit. Check the received vector independently of ValidPayload.
            long square=(long)hit.BoreX*hit.BoreX+(long)hit.BoreY*hit.BoreY+(long)hit.BoreZ*hit.BoreZ;
            Require(hit.Phase == RidgeEventPhase.Launch ?
                Math.Abs(Math.Sqrt(square)-short.MaxValue) <= Math.Sqrt(3)/2 : square == 0,
                "missing, malformed or undisclosed launch bore");
            bool braceHit=hit.Outcome==RidgeImpactOutcome.BraceHit, fixedBrace=hit.Outcome==RidgeImpactOutcome.BraceRepair;
            Require((hit.Brace!=GuardBrace.None)==(braceHit || fixedBrace) && hit.IsRepair==(fixedBrace || hit.Repaired>0),
                "wrong brace or repair classification");
            if(braceHit || fixedBrace)
                Require(!hit.Lethal && hit.Damage==0 && hit.Repaired==0 &&
                    (braceHit ? hit.Phase==RidgeEventPhase.Impact && hit.Brace is GuardBrace.Port or GuardBrace.Starboard :
                        hit.Phase==RidgeEventPhase.Instant && hit.Brace is GuardBrace.Port or GuardBrace.Starboard) &&
                    (view.ReportedContact(hit.Target) is not { } target || target.Kind==Hull.Patrol),
                    "invalid brace consequence");
            if (hit.Phase == RidgeEventPhase.Instant)
                Require(hit.LaunchSerial == 0 && hit.Z == 0 && hit.TZ == 0, "instant event acquired a flight");
            else
            {
                bool launch = hit.Phase == RidgeEventPhase.Launch;
                bool contact = hit.Phase == RidgeEventPhase.Impact;
                bool point = (hit.X,hit.Y,hit.Z) == (hit.TX,hit.TY,hit.TZ);
                Require(hit.Repaired == 0 &&
                    (launch ? hit.Source > 0 && hit.LaunchSerial == serial :
                        hit.Source == -1 && hit.LaunchSerial >= 0 && hit.LaunchSerial < serial) &&
                    (contact ? hit.Target > 0 : hit.Target == -1) &&
                    (point ? launch || contact || hit.Phase == RidgeEventPhase.Expire :
                        hit.Phase == RidgeEventPhase.Segment), "unauthorized physical endpoints or link");
                if (!contact)
                {
                    Require(hit.Damage == 0 && !hit.Lethal && hit.Outcome == RidgeImpactOutcome.None,
                        "flight carried a hit");
                    continue;
                }
            }
            Require(hit.Target > 0, "missing target");
            if (braceHit) continue;
            if (!fixedBrace && hit.Repaired == 0)
                Require((hit.Damage==0 ? hit.Outcome==RidgeImpactOutcome.ZeroHull && !hit.Lethal :
                        hit.Damage>0 && hit.Outcome==RidgeImpactOutcome.Hull) && (hit.Source > 0 ||
                    hit.Source == -1 && hit.X == hit.TX && hit.Y == hit.TY), "invalid impact or hidden muzzle leak");
            else
            {
                Require((fixedBrace || hit.Repaired is >= 1 and <= 100 && hit.Outcome==RidgeImpactOutcome.None) &&
                    hit.Source > 0 && (hit.Source != hit.Target || !fixedBrace && (hit.X, hit.Y) == (hit.TX, hit.TY)) &&
                    hit.Damage == 0 && !hit.Lethal, "mixed attack and repair payload");
                // Queued events can outlive either actor. IDs are never reused.
                foreach (var c in view.Units)
                {
                    if (c.Id == hit.Source) Require(c.Seat == view.Seat &&
                        (fixedBrace ? c.Kind is Hull.Worker or Hull.Workshop or Hull.Cradle :
                            c.Kind is Hull.Worker or Hull.Thimble or Hull.Workshop or Hull.Ward or Hull.Cradle),
                        "repair was disclosed to a rival or came from an invalid operator");
                    if (c.Id == hit.Target) Require(c.Seat == view.Seat, "foreign patient in repair event");
                }
            }
        }
        Require(serial == 0 || serial == view.EventSerial, "missing final event in batch");
    }

    // Compare only at a stable tick. Each participant has its own roster and
    // private work orders. A jointly visible contact still has one physical state.
    private static void RidgePair(DuelView west, DuelView east)
    {
        Require(west.Seat == 0 && east.Seat == 1 && west.Tick == east.Tick && west.Winner == east.Winner &&
            west.Own == east.FactionOf(west.Seat) && east.Own == west.FactionOf(east.Seat) &&
            RidgeRoster.PairedLobby(west,west.Own,false) && RidgeRoster.PairedLobby(east,east.Own,false) &&
            !west.Paused && !east.Paused && west.ConfigRevision == 0 && east.ConfigRevision == 0 &&
            west.Config.Equals(east.Config), "inconsistent paired Ridge snapshots");
        PrivateView(west);
        PrivateView(east);
        foreach (var c in west.Units)
        {
            var other = east.Units.Find(u => u.Id == c.Id);
            if (other == null) continue;
            Require(c.Seat == other.Seat && c.Kind == other.Kind && c.X == other.X && c.Y == other.Y &&
                c.Maximum == other.Maximum && c.Health == other.Health && c.Detail.DamagedBraces==other.Detail.DamagedBraces,
                $"physical disagreement on {c.Id}");
        }
    }

    private static void SiegeOverTcp(DuelLink west, DuelLink east)
    {
        var layout = west.Latest!.Layout;
        int depot = west.Latest!.Units.Find(c => c.Seat == 0 && c.Kind == Hull.Depot && c.BuildTicks == 0)!.Id;
        // Ordinary rallies can choose a nearby berth. An exact order sends
        // the heavy to the surveyed approach before it crosses the span.
        var yard=Actor(west.Latest!,depot);
        var crossing=Enumerable.Range(0,layout.SpanCount).Where(layout.Open)
            .SelectMany(i=>new[]{0,1}.Select(end=>(Near:layout.Approach(i,end),Far:layout.Approach(i,1-end))))
            .OrderBy(c=>Math.Abs(c.Near.X-yard.X)+Math.Abs(c.Near.Y-yard.Y))
            .First(c=>RidgeConvoy.Fits(layout,Hull.Heavy,c.Near.X,c.Near.Y) &&
                RidgeConvoy.Fits(layout,Hull.Heavy,c.Far.X,c.Far.Y) &&
                RidgeConvoy.Clear(layout,Hull.Heavy,c.Near.X,c.Near.Y,c.Far.X,c.Far.Y));
        var home=crossing.Near;
        var far=crossing.Far;
        Require(west.Send(new Directive(Maneuver.Rally, depot, home.X, home.Y, flags:OrderFlags.Exact)) &&
            west.Send(new Directive(Maneuver.Train, depot, (int)Hull.Heavy)), "siege rally and training");
        Wait(() => west.Latest!.Units.Exists(c => c.Seat == 0 && c.Kind == Hull.Heavy),
            "siege production", 20);
        int heavy = west.Latest!.Units.Find(c => c.Seat == 0 && c.Kind == Hull.Heavy)!.Id;

        var issued = Actor(west.Latest!, heavy);
        Require((issued.TargetX, issued.TargetY) == home && !issued.RouteHeld,
            "siege heavy did not receive the exact surveyed approach");

        // Use the player's route and actual speed. The longer banks can take
        // more than a minute to cross before accounting for network delivery.
        int target = 0;
        void Travel(int x, int z, string reason, bool scout = false)
        {
            var v = west.Latest!;
            var gun = Actor(v, heavy);
            var route = Duel.FieldRoute(gun.X, gun.Y, x, z, v.Layout, gun.Kind) ??
                throw new InvalidOperationException($"No siege route to ({x},{z}) at tick {v.Tick}");
            int seconds = (int)Math.Ceiling(RidgeStanding.RouteLength(gun.X, gun.Y, route) / gun.Speed);
            try
            {
                Wait(() =>
                {
                    var live = west.Latest!;
                    var c = Actor(live, heavy);
                    if (scout)
                        target = live.Units.Find(u => u.Seat == 1 && u.Kind == Hull.Base)?.Id ?? 0;
                    return target > 0 || (c.X, c.Y) == (x, z);
                }, reason, seconds + 6);
            }
            catch (TimeoutException)
            {
                var live = west.Latest!;
                var c = Actor(live, heavy);
                Console.Error.WriteLine($"{reason} tick={live.Tick} heavy={heavy} at=({c.X},{c.Y}) " +
                    $"expected=({x},{z}) order=({c.TargetX},{c.TargetY}) state={c.State} speed={c.Speed} rounds={c.Rounds}");
                throw;
            }
        }
        Travel(home.X, home.Y, "siege rally did not reach the surveyed approach");
        Require(west.Send(new Directive(Maneuver.March, heavy, far.X, far.Y)), "siege march");
        Travel(far.X, far.Y, "siege did not cross the surveyed span");

        // Sweep the surveyed starting basins from the north, keeping every
        // round for the HQ. Only the west player's own sight supplies its ID.
        int own=west.Latest!.HomePad;
        var sites=layout.Homelands.ToArray().Where(pad=>pad!=own).Select(pad=>layout.Pad(pad)).ToArray();
        Array.Sort(sites, (a, b) => a.Y.CompareTo(b.Y));
        Require(west.Send(new Directive(Maneuver.Stance, heavy, (int)FirePolicy.Hold)), "siege hold");
        int sight = west.Latest!.Config.Sight(Hull.Heavy);
        foreach (var site in sites)
        {
            // Approach a public site from supported ground. The target still
            // has to be acquired through live sight.
            int radius=(sight+issued.Reach)/2;
            var gun=Actor(west.Latest!,heavy);
            var approaches=new[]{(X:site.X-radius,site.Y),(X:site.X+radius,site.Y),
                (site.X,Y:site.Y-radius),(site.X,Y:site.Y+radius)};
            var approach=approaches.OrderBy(p=>Math.Abs(p.X-gun.X)+Math.Abs(p.Y-gun.Y))
                .First(p=>RidgeConvoy.Fits(layout,Hull.Heavy,p.X,p.Y) &&
                    Duel.FieldRoute(gun.X,gun.Y,p.X,p.Y,layout,Hull.Heavy)!=null);
            Require(west.Send(new Directive(Maneuver.March,heavy,approach.X,approach.Y)),"siege sweep");
            Travel(approach.X,approach.Y,"siege did not reach the next homeland",scout:true);
            if (target > 0) break;
        }
        Require(target > 0, "siege did not acquire headquarters");
        Require(west.Send(new Directive(Maneuver.Attack, heavy, target)), "siege order");
        Wait(() => Actor(west.Latest!, heavy).AttackId == target, "siege focus");
        Wait(() => west.Latest!.Winner >= 0 && east.Latest!.Winner >= 0, "siege did not resolve", 35);
        var a = west.Latest!;
        var b = east.Latest!;
        RidgePair(a, b);
        Require(a.Winner == 0 && !b.Units.Exists(c => c.Id == target || c.Seat == 1 && c.Kind == Hull.Base) &&
            a.Events.Exists(e => e.Target == target && e.Lethal && e.Tick == a.Tick) &&
            b.Events.Exists(e => e.Target == target && e.Lethal && e.Tick == b.Tick),
            "expected a terminal lethal impact on the last structure");
        var clearReserve = new Directive(Maneuver.Reserve, 0);
        Require(!west.Send(clearReserve) && !east.Send(clearReserve), "postgame siege order accepted");
        Console.WriteLine($"PASS Ridge two-seat victory by structure destruction at tick {b.Tick}");
    }

    // The funded case also exercises two private, independently cancellable crossings.
    public static void LiveCrossings(string exe)=>Frontier(exe,true);
    public static void Frontier(string exe,bool free=false)
    {
        var config=RidgeConfig.Standard;
        var survey=RidgeMap.Generate(68231,false,config.CoverCount);
        Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var loaded) && loaded.SameSurvey(survey) &&
            loaded.SiteTotal==loaded.ResourceSlots && loaded.Expanded && loaded.Rich,"Fresh coastal survey");
        if (free)
        {
            int key=0;
            while (key<RidgeConfig.Count && RidgeConfig.Setting(key).Key!="startAlloy") key++;
            Require(config.TrySet(key,500,out var funded),"Fund paired crossing trial");
            key=0;
            while (key<RidgeConfig.Count && RidgeConfig.Setting(key).Key!="outerLimit") key++;
            Require(funded.TrySet(key,2,out config),"Set two outer bridge permits");
        }
        // The linked yards can lie far beyond every legal opening district.
        // Pair a blind refusal with the same two expansion orders on an open
        // survey. Neither match can lift fog for the other's crossing orders.
        FrontierPair(exe,loaded,config,funded:free,checkPermits:free);
        Require(config.TrySet(RidgeConfig.FogIndex,0,out var clear),"Open expansion survey");
        FrontierPair(exe,loaded,clear,funded:free,checkPermits:false);
    }

    // Select two real survey projects using only this seat's knowledge.
    // A skew proposal must change a footing so a hidden leak is detectable.
    private static (Directive First,Directive Angled) PairedProjects(DuelView seat,int first,int other)
    {
        var map=seat.Layout;
        IEnumerable<Directive> Options(int worker,bool angled)
        {
            for(int i=map.PublicCount;i<map.SpanCount;i++)
            {
                int y=map.SpanNearY(i), far=map.SpanFarY(i);
                if(!angled && map.TryBridgeSite(i,y,out int across))
                {
                    var straight=RidgeBridgePermit.Place(map,worker,i,across,across);
                    if(RidgeBridgePermit.Allows(seat,straight)) yield return straight;
                }
                foreach(int delta in new[] { 0, RidgeLayout.Clearance, -RidgeLayout.Clearance, 1, -1 })
                {
                    if(angled && (delta==0 || y==far+delta)) continue;
                    var order=RidgeBridgePermit.Place(map,worker,i,y,far+delta);
                    if(RidgeBridgePermit.Allows(seat,order)) yield return order;
                }
            }
        }
        var candidates=Options(other,true).ToArray();
        foreach(var a in Options(first,false))
        foreach(var b in candidates)
            if(a.X!=b.X && !map.DecksOverlap(a.X,a.Y,a.Y2,b.X,b.Y,b.Y2)) return (a,b);
        throw new InvalidOperationException($"No two independent crossing projects on {map.Code}, seat {seat.Seat}, {map.FieldCount} reaches");
    }

    private static DuelView BridgeDecision(DuelLink owner,DuelLink peer,Directive order,int span,
        string phase,Func<DuelView,bool> appears)
    {
        var submission=owner.Latest!;
        Require(owner.Send(order,out long sequence),phase+" could not enqueue");
        OrderReceipt? accepted=null;
        DuelView? observed=null;
        try
        {
            Wait(()=>
            {
                while (owner.TryReadReceipt(out var receipt))
                {
                    // A work transition is independent of the command decision.
                    if (!receipt.Decision || receipt.Sequence<sequence) continue;
                    Require(receipt.Sequence==sequence && receipt.Order.Same(order) &&
                        receipt.Result.Unit==order.Unit,
                        phase+" returned a different command decision");
                    Require(receipt.Result.Stage==RidgeOrderStage.Accepted,
                        $"{phase} refused at tick {receipt.Result.Tick}: {receipt.Result.Stage}/{receipt.Result.Reason}");
                    accepted=receipt;
                }
                if(owner.Closed || peer.Closed) throw new IOException(phase+" lost its live connection");
                var view=owner.Latest;
                if(view==null || accepted is not { } decision || view.Tick<=decision.Result.Tick || !appears(view))
                    return false;
                observed=view;
                return true;
            },phase);
        }
        catch (Exception error) when (error is TimeoutException or IOException)
        {
            var view=owner.Latest ?? submission;
            string facts=$"{phase} seat {submission.Seat}, command {sequence}, actor {order.Unit}, span {span}, " +
                $"submitted after tick {submission.Tick}, accepted tick {accepted?.Result.Tick}, " +
                $"owner tick {view.Tick}, peer tick {peer.Latest?.Tick}, " +
                $"stock {submission.Stock}->{view.Stock}, delivered {submission.Delivered}->{view.Delivered}, " +
                $"reported builder {view.Passages[span].Builder}, owner {owner.Status}, peer {peer.Status}";
            if(error is TimeoutException) throw new TimeoutException(facts,error);
            throw new IOException(facts,error);
        }
        return observed!;
    }

    private static IEnumerable<int> FrontierProspects(DuelView view,bool inlandOnly) =>
        Enumerable.Range(view.Layout.FoundingSites,view.Layout.DrySites-view.Layout.FoundingSites)
            .Where(i=>(!inlandOnly || !view.Layout.CoastNode(i)) && view.Layout.DepositClass(i).Type!=0 &&
                view.Layout.Active(view.Config,i) && view.TryProspect(i,out _));

    private static int SurveyedExpansion(DuelView view,Contact worker,IEnumerable<int> prospects)
    {
        var map=view.Layout;
        long Distance((int X,int Y) point)
        {
            long x=(long)worker.X-point.X,y=(long)worker.Y-point.Y;
            return x*x+y*y;
        }
        var choices=new List<(int Node,(int X,int Y) Stand,long Distance,bool Mainland)>();
        foreach(int node in prospects)
        {
            if(!view.Observed(node) || view.SurveyTick(node)!=view.Tick || !map.TrySite(node,out _) ||
                RidgeStanding.WorkerGatherEligibility(view,worker,node).Length!=0) continue;
            var stand=Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>map.PickupAt(node,i))
                .Where(p=>RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y) &&
                    !view.Units.Exists(c=>c.Id!=worker.Id && c.Seat==view.Seat &&
                        Duel.TargetOverlap(Hull.Worker,p.X,p.Y,c.Kind,c.TargetX,c.TargetY,map.Scale)))
                .OrderBy(Distance).Select(p=>((int X,int Y)?)p).FirstOrDefault();
            if(stand is { } goal)
                choices.Add((node,goal,Distance(goal),map.MainlandAccess(view.HomePad,goal.X,goal.Y)));
        }
        // Prefer local natural access when ranking reports. The real swept
        // route and disclosed firing positions decide which claim can work.
        var ranked=choices.OrderByDescending(c=>c.Mainland).ThenBy(c=>c.Distance).ThenBy(c=>c.Node).ToArray();
        foreach(var choice in ranked)
        {
            var (x,y)=choice.Stand;
            if(!RidgeConvoy.Clear(map,Hull.Worker,worker.X,worker.Y,x,y)) continue;
            var direct=new Stack<(int X,int Y)>();
            direct.Push(choice.Stand);
            if(FrontierCampus.Safe(view,worker.Speed,worker.X,worker.Y,direct)) return choice.Node;
        }
        // Allow short planned alternatives without turning the native
        // disclosure check into a whole-map route search.
        foreach(var choice in ranked.Take(2))
            if(FrontierCampus.TryPlan(view,worker,choice.Stand)!=null) return choice.Node;
        throw new InvalidOperationException($"No safe surveyed nonstarter berth in the bounded opening check, " +
            $"seat {view.Seat}, pad {view.HomePad}, {ranked.Length} fitting reported dry proposals.");
    }

    private static RidgeOrderStage FrontierDecision(DuelLink owner,DuelLink peer,Directive claim,RidgeOrderStage stage)
    {
        var before=owner.Latest!;
        Require(owner.Send(claim,out long sequence),"Frontier dispatch");
        string Context()=>$"node {claim.X}, seat {before.Seat}, pad {before.HomePad}, command {sequence}, " +
            $"submission tick {before.Tick}, owner tick {owner.Latest?.Tick} {owner.Status}, " +
            $"peer tick {peer.Latest?.Tick} {peer.Status}";
        RidgeOrderResult decision=default;
        try
        {
            Wait(()=>
            {
                while(owner.TryReadReceipt(out var reply))
                {
                    if(!reply.Decision || reply.Sequence<sequence) continue;
                    Require(reply.Sequence==sequence && reply.Order.Same(claim) &&
                        reply.Result.Unit==claim.Unit && reply.Result.Stage==stage,
                        $"Frontier claim {Context()}: expected {stage}, got {reply.Result.Stage}/{reply.Result.Reason}");
                    decision=reply.Result;
                    return true;
                }
                if(owner.Closed || peer.Closed) throw new IOException("Frontier connection closed: "+Context());
                return false;
            },"Frontier command decision");
        }
        catch(TimeoutException error) { throw new TimeoutException("Missing Frontier decision: "+Context(),error); }
        return decision.Stage;
    }

    private static void FrontierPair(string exe,RidgeMap survey,RidgeConfig config,bool funded,bool checkPermits)
    {
        using var host=new DuelSession(exe,Side.FarShore,Arena.Ridge,false,"127.0.0.1",config,survey);
        WaitForLobby(host, "Frontier host");
        using var guest=DuelSession.Join(Side.Custodians,host.Invite);
        var a=host.Link!;var b=guest.Link!;
        WaitForOpenings("Frontier lobby",a,b);
        RidgePair(a.Latest!,b.Latest!);
        foreach(var v in new[]{a.Latest!,b.Latest!})
            Require(v.Config.Equals(config) && v.Layout.Blueprint()==survey.Blueprint() &&
                v.Layout.SurveyStamp==survey.SurveyStamp && v.Remaining.Length==survey.SiteTotal &&
                v.HomeFor(PairedOpponent(v))==-1 && v.Layout.AcceptsHome(v.HomePad) &&
                v.Layout.Homelands.ToArray().Where(p=>p!=v.HomePad).All(p=>v.Remaining[RidgeLayout.HomeNode(p)]<0),
                "Frontier private opening");
        Require(a.Send(new Directive(Maneuver.Commit,1)) && b.Send(new Directive(Maneuver.Commit,1)),"Frontier commit");
        Wait(()=>a.Latest!.Tick>0 && b.Latest!.Tick>0,"Frontier start");
        var shoalControls=new List<DuelView>();
        var seatOutcomes=new List<object>(2);
        foreach(var (link,peer) in new[]{(a,b),(b,a)})
        {
            var v=link.Latest!;
            var controlView=v;
            var carrier=v.Units.Find(c=>c.Kind==Hull.Worker && c.Seat==v.Seat)!;
            Require(!v.Paused && v.Winner==RidgeOutcome.Playing,"Frontier claim requires ordinary live play");
            int node,controlNode,unassignedNode;
            RidgeOrderStage refused;
            if(config.Fog)
            {
                int unseen=FrontierProspects(v,inlandOnly:true).First(i=>!v.KnownSeam(i));
                Require(!v.Observed(unseen) && !v.Layout.TrySite(unseen,out _) &&
                    v.Remaining[unseen]<0 && v.SurveyTick(unseen)<0,"Expected a blind prospect "+unseen);
                controlNode=unseen;
                refused=FrontierDecision(link,peer,new Directive(Maneuver.Gather,carrier.Id,unseen),RidgeOrderStage.Refused);
                unassignedNode=Actor(link.Latest!,carrier.Id).NodeId;
                Require(unassignedNode<0,"Blind claim retained an assignment");
                node=RidgeLayout.HomeNode(v.HomePad);
            }
            else
            {
                // The open report knows this real shoal, but a land worker
                // cannot reserve its water berth.
                int shoal=v.Layout.SiteTotal-1;
                Require(v.Layout.WetNode(shoal) && v.Observed(shoal) && v.Remaining[shoal]>0 &&
                    v.Layout.TrySite(shoal,out _),"Expected the surveyed upper shoal");
                shoalControls.Add(v);
                controlNode=shoal;
                refused=FrontierDecision(link,peer,new Directive(Maneuver.Gather,carrier.Id,shoal),RidgeOrderStage.Refused);
                v=link.Latest!;
                carrier=Actor(v,carrier.Id);
                unassignedNode=carrier.NodeId;
                Require(unassignedNode<0,"Wet claim retained a land-worker assignment");
                node=SurveyedExpansion(v,carrier,FrontierProspects(v,inlandOnly:false));
            }
            Require(v.KnownSeam(node) && v.Layout.TrySite(node,out _) && v.Remaining[node]>0 &&
                (config.Fog || v.Observed(node) && v.SurveyTick(node)==v.Tick),
                "Missing authorized stock "+node);
            var accepted=FrontierDecision(link,peer,new Directive(Maneuver.Gather,carrier.Id,node),RidgeOrderStage.Accepted);
            Wait(()=>Actor(link.Latest!,carrier.Id).NodeId==node,"Frontier claim "+node);
            var assignedView=link.Latest!;
            var assigned=Actor(assignedView,carrier.Id);
            bool pickupBerth=Enumerable.Range(0,RidgeLayout.SlotCount)
                .Any(slot=>assignedView.Layout.PickupAt(node,slot)==(assigned.TargetX,assigned.TargetY));
            Require(assigned.State==Work.Gather && pickupBerth,"Worker did not claim a real berth at "+node);
            PrivateView(assignedView);
            seatOutcomes.Add(new
            {
                controlView.Seat,Worker=carrier.Id,ControlNode=controlNode,
                ControlObserved=controlView.Observed(controlNode),ControlRemaining=controlView.Remaining[controlNode],
                ControlSurveyTick=controlView.SurveyTick(controlNode),Refused=refused.ToString(),UnassignedNode=unassignedNode,
                HomeNode=RidgeLayout.HomeNode(controlView.HomePad),AssignedNode=assigned.NodeId,
                Accepted=accepted.ToString(),Work=assigned.State.ToString(),PickupBerth=pickupBerth
            });
        }
        var permits=new List<object>(2);
        if(checkPermits)
        {
            var packetControls=new List<(DuelView View,int Span)>();
            foreach(var pair in new[]{(owner:a,peer:b),(owner:b,peer:a)})
            {
                var own=pair.owner.Latest!;
                var crew=own.Units.FindAll(c=>c.Seat==own.Seat && c.Kind==Hull.Worker && c.NodeId<0 && c.Cargo==0);
                Require(crew.Length>=2 && own.Config.Equals(config) && own.Config.OuterLimit==2 &&
                    own.Stock==config.StartAlloy+own.Delivered &&
                    own.Layout.FreePlacement && own.Passages.Length==survey.SpanCount && survey.FieldCount>=2,
                    "Funded match settings and independently selectable reaches");
                int id=crew[0].Id, other=crew[1].Id;
                var (first,angled)=PairedProjects(own,id,other);
                int price=own.Config.BridgePrice(own.Own,true);
                // The earlier Gather is still active. Measure the exact
                // change from bridge escrow independently of earned alloy.
                void Balance(DuelView view,int reservations,string phase) =>
                    Require(view.Stock-own.Stock-(view.Delivered-own.Delivered)==-reservations*price,
                        $"{phase} seat {view.Seat} tick {view.Tick}: " +
                        $"stock {own.Stock}->{view.Stock}, delivered {own.Delivered}->{view.Delivered}, " +
                        $"expected escrow {reservations*price}");
                (int Builder,int Left,int Total) Held(DuelView view,Directive order)
                {
                    var booking=view.Passages[order.X];
                    return (booking.Builder,booking.Left,booking.Total);
                }
                void Booked(DuelView view,Directive order)
                {
                    var booking=view.Passages[order.X];
                    Require(booking.Builder==order.Unit && booking.Y==order.Y && booking.FarY==order.Y2 &&
                        booking.Total>0 && booking.Left==booking.Total && !view.Layout.Open(order.X) &&
                        Actor(view,order.Unit).PaidAlloy==price,
                        $"Seat {view.Seat} lost refundable booking for actor {order.Unit} on span {order.X}");
                }
                var request=BridgeDecision(pair.owner,pair.peer,first,first.X,"First acknowledgement",
                    view=>view.Passages[first.X].Builder==id);
                Booked(request,first);
                Balance(request,1,"First reservation");
                Require(RidgeBridgePermit.Allows(request,angled),"Angled permit changed after the first booking");
                request=BridgeDecision(pair.owner,pair.peer,angled,angled.X,"Angled acknowledgement",
                    view=>view.Passages[angled.X].Builder==other);
                Booked(request,first);
                Booked(request,angled);
                Balance(request,2,"Second reservation");
                Require(request.Layout.OpenMask==own.Layout.OpenMask,"Second reservation opened a crossing early");
                packetControls.Add((request,angled.X));
                // A same-tick peer report can predate the accepted command.
                Wait(()=>pair.peer.Latest!.Tick>request.Tick,"Hidden landing");
                var remote=pair.peer.Latest!;
                var booked=request;
                int[] spans={first.X,angled.X};
                int[] builders={id,other};
                foreach(int i in spans)
                {
                    var hidden=remote.Passages[i];
                    Require(hidden.Builder==0 && hidden.Total==0 && hidden.Left==0 &&
                        hidden.Y==survey.SpanNearY(i) && hidden.FarY==survey.SpanFarY(i) &&
                        remote.Layout.SpanNearY(i)==hidden.Y && remote.Layout.SpanFarY(i)==hidden.FarY,
                        "Undisclosed work or landing changed");
                }

                DuelView Refund(Directive booking,int remaining,string phase)
                {
                    var beforeStop=pair.owner.Latest!;
                    Booked(beforeStop,booking);
                    Balance(beforeStop,remaining+1,phase+" before Stop");
                    var afterStop=BridgeDecision(pair.owner,pair.peer,new Directive(Maneuver.Stop,booking.Unit),booking.X,
                        phase,view=>view.Passages[booking.X].Builder==0);
                    Require(afterStop.Stock-beforeStop.Stock-(afterStop.Delivered-beforeStop.Delivered)==price &&
                        Held(afterStop,booking)==(0,0,0) && !afterStop.Layout.Open(booking.X) &&
                        Actor(afterStop,booking.Unit).PaidAlloy==0,
                        $"{phase} failed to refund exactly {price} alloy and release its booking");
                    Balance(afterStop,remaining,phase);
                    return afterStop;
                }

                request=Refund(angled,1,"Angled refund");
                Booked(request,first);
                request=Refund(first,0,"First refund");
                Require(Held(request,angled)==(0,0,0),"First refund reopened the cancelled booking");
                Wait(()=>pair.peer.Latest!.Tick>request.Tick,"order barrier");
                permits.Add(new
                {
                    own.Seat,Spans=spans,Builders=builders,Price=price,
                    Escrow=own.Stock-booked.Stock+booked.Delivered-own.Delivered,
                    PeerBuilders=spans.Select(i=>remote.Passages[i].Builder).ToArray(),
                    PeerRemaining=spans.Select(i=>remote.Passages[i].Left).ToArray(),
                    PeerTotals=spans.Select(i=>remote.Passages[i].Total).ToArray(),
                    Refund=request.Stock-booked.Stock-(request.Delivered-booked.Delivered),
                    FinalBuilders=spans.Select(i=>request.Passages[i].Builder).ToArray(),
                    FinalPaid=builders.Select(i=>Actor(request,i).PaidAlloy).ToArray(),
                    Open=spans.Select(i=>request.Layout.Open(i)).ToArray()
                });
            }
            // Each read uses a captured pre-Stop view. Expensive reconstruction
            // and malformed packet controls need no live host or game clock.
            guest.Dispose();
            host.Dispose();
            foreach(var (view,span) in packetControls) CrossingFrames(view,span);
            Console.WriteLine($"PASS {WireLabel} survey {survey.Code} native pair, two private outer coordinates and payments, independent refunds for both seats");
        }
        else if(!config.Fog)
        {
            // These packet checks consume immutable prior reports and do not
            // keep the live authority running while the tests decode them.
            guest.Dispose();
            host.Dispose();
            foreach(var view in shoalControls) SurveyedShoal(view);
        }
        if(funded)
        {
            string member=config.Fog ? "frontier/pair-funded-fog" : "frontier/pair-funded-clear";
            var outcome=new
            {
                Wire=WireLabel,Board=survey.Code,Survey=survey.SurveyStamp,config.Fog,
                survey.SiteTotal,survey.FoundingSites,survey.DrySites,Seats=seatOutcomes,
                config.StartAlloy,config.OuterLimit,Permits=permits
            };
            Scenario.ObserveDirectOutcome("TRAIL_HOST",member,outcome);
            Scenario.ObserveOutcome(member,outcome,"RIDGE_FOCUS.NetworkChecks.Run.LiveCrossings");
        }
        else
        {
            string member=config.Fog ? "frontier/pair-unfunded-fog" : "frontier/pair-unfunded-clear";
            var outcome=new
            {
                Wire=WireLabel,Board=survey.Code,Survey=survey.SurveyStamp,config.Fog,
                survey.SiteTotal,survey.FoundingSites,survey.DrySites,Seats=seatOutcomes
            };
            Scenario.ObserveOutcome(member,outcome,"FRONTIER.NetworkChecks.Frontier");
            Scenario.ObserveOutcome(member,outcome,"RIDGE_FOCUS.NetworkChecks.Run.Frontier");
        }
        if(!checkPermits)
            Console.WriteLine($"PASS {WireLabel} native pair, {survey.SiteTotal} seams, private reports, "+
                (config.Fog ? "both blind claims refused and home berths assigned" :
                    "both wet claims refused and surveyed expansion berths assigned"));
    }

    private static (int X,int Y) NetworkLot(DuelView view,int worker)
    {
        var baseSite=Headquarters(view);
        for(int distance=12197;distance<=38000;distance+=3047)
        foreach(var offset in new[]{(1,0),(-1,0),(0,-1),(0,1),(1,-1),(-1,-1)})
        {
            var lot=RidgeSiting.Site(view.Layout,0,view.Seat,Hull.Depot,baseSite.X+offset.Item1*distance,baseSite.Y+offset.Item2*distance);
            if(RidgeSiting.Probe(view,worker,Hull.Depot,lot.X,lot.Y).Length==0 &&
               !view.Units.Exists(c=>lot.Blocks(c.X,c.Y) || lot.Blocks(c.TargetX,c.TargetY)))
                return (lot.X,lot.Y);
        }
        throw new InvalidOperationException("No free lot in the lobby expansion trial");
    }

    internal static void FreeHost()
    {
        var exe=System.IO.Path.GetFullPath("Builds/Host/CrossingServer");
        Frontier(exe,true);
        Ridge(exe,guardControl:true);
    }

    // The lobby draws an eligible pair privately. Pick a distinct, exact
    // centre using the founding survey's scaled crew and worker route checks.
    // The live host must still accept it and the worker must actually deliver.
    private static (int X,int Y) OpeningMove(DuelView view)
    {
        var home=Headquarters(view);
        var field=view.Layout;
        for(int step=RidgeLayout.Clearance;step>0;step/=2)
        foreach(var (dx,dy) in new[]{(step,-step),(step,step),(-step,-step),(-step,step),
            (step,0),(-step,0),(0,-step),(0,step)})
        {
            int x=home.X+dx,y=home.Y+dy;
            if(RidgeHomestead.Survey(view,x,y).Allowed) return (x,y);
        }
        throw new InvalidOperationException($"No supported HQ relocation with a clear haul on {field.Code}, seat {view.Seat}, pad {view.HomePad}");
    }

    // Use actual open geometry for the paired march. Tests exercising
    // contact encoding or repair can use any clear reach of connected ground.
    internal static ((int X,int Y) West,(int X,int Y) Middle,(int X,int Y) East) FiringLane(
        RidgeMap map,Hull hull,int gap,bool crossing=false)
    {
        foreach(var lane in CrossingFiringLanes(map,hull,gap))
        {
            // A slanted deck changes the distance between workers. The
            // repair fixture requires actual separation equal to one gap.
            if(hull==Hull.Worker && (lane.West.Y!=lane.Middle.Y || lane.East.Y!=lane.Middle.Y)) continue;
            return lane;
        }
        if(!crossing)
            foreach(int pad in map.Homelands)
                foreach(var p in map.MainlandSites(pad))
                    if(FiringLaneClear(map,hull,gap,p.X,p.Y,p.Y,p.Y)) return ((p.X-gap,p.Y),p,(p.X+gap,p.Y));
        throw new InvalidOperationException($"No firing lane on {map.Code} for {hull}, gap {gap}, crossing {crossing}");
    }

    private static bool FiringLaneClear(RidgeMap map,Hull hull,int gap,int x,int a,int b,int c) =>
        RidgeConvoy.Fits(map,hull,x-gap,a) && RidgeConvoy.Fits(map,hull,x,b) && RidgeConvoy.Fits(map,hull,x+gap,c) &&
        map.FireLine(x-gap,a,x+gap,c) && map.FireLine(x+gap,c,x-gap,a);

    private static IEnumerable<((int X,int Y) West,(int X,int Y) Middle,(int X,int Y) East)> CrossingFiringLanes(
        RidgeMap map,Hull hull,int gap)
    {
        for(int i=0;i<map.SpanCount;i++)
        {
            if(!map.Open(i)) continue;
            int x=map.SpanX(i), y=map.SpanY(i);
            int a=(int)Math.Round(map.SpanYAt(i,x-gap)), c=(int)Math.Round(map.SpanYAt(i,x+gap));
            if(FiringLaneClear(map,hull,gap,x,a,y,c)) yield return ((x-gap,a),(x,y),(x+gap,c));
        }
    }

    private static long GuardDistance((int X,int Y) from,(int X,int Y) to)
    {
        long x=(long)to.X-from.X,y=(long)to.Y-from.Y;
        return x*x+y*y;
    }

    private static ((int X,int Y) HostStart,(int X,int Y) HostEnd,(int X,int Y) GuestStart,(int X,int Y) GuestEnd)
        JointGuardLane(DuelView host,DuelView guest,Action<string> progress)
    {
        var first=Opening(host,6);
        var second=Opening(guest,6);
        var portals=host.Layout.ConvoyWalls(first.Kind).Portals ??
            throw new InvalidOperationException("The Guard crossing needs surveyed approach turns.");
        var spans=portals.Forward.ToArray();
        var approaches=new Dictionary<(int Seat,(int X,int Y) Turn),(int X,int Y)[]?>();
        var starts=new Dictionary<(int Seat,(int X,int Y) End,(int X,int Y) Turn),(int X,int Y)?>();
        var homeland=new Dictionary<int,(int X,int Y)[]>();
        var placement=new Dictionary<(int Seat,(int X,int Y) Point),bool>();
        int routes=0, incomplete=0, placements=0, legal=0;

        Battlefield.Leg Route(DuelView view,Contact guard,(int X,int Y) start,(int X,int Y) end)
        {
            routes++;
            var leg=RidgeConvoy.PlanLeg(null,view.Layout,guard.Kind,start.X,start.Y,end.X,end.Y);
            if(leg.Resolution==Battlefield.RouteResolution.Incomplete) incomplete++;
            return leg;
        }

        bool CanPlace(DuelView view,Contact guard,(int X,int Y) point)
        {
            var key=(view.Seat,point);
            if(placement.TryGetValue(key,out bool allowed)) return allowed;
            placements++;
            allowed=RidgeHomestead.CanPlaceCrew(view,guard.Id,point.X,point.Y);
            if(allowed) legal++;
            placement.Add(key,allowed);
            return allowed;
        }

        (int X,int Y)[] Homeland(DuelView view,Contact guard)
        {
            if(homeland.TryGetValue(view.Seat,out var points)) return points;
            var field=view.Layout;
            var local=new List<(int X,int Y)>();
            // Survey sites cover the district. Add nearby spokes so an HQ
            // or a terrain edge cannot hide a narrow exit between samples.
            for(int step=RidgeLayout.Clearance;step<=RidgeMap.AccessPitch;step+=RidgeLayout.Clearance)
            for(int y=-1;y<=1;y++)
            for(int x=-1;x<=1;x++)
                if(x!=0 || y!=0) local.Add((guard.X+x*step,guard.Y+y*step));
            points=field.MainlandSites(view.HomePad).Concat(local).Distinct()
                .Where(p=>p!=(guard.X,guard.Y) && field.InHomeland(view.HomePad,p.X,p.Y) &&
                    RidgeConvoy.Fits(field,guard.Kind,p.X,p.Y)).ToArray();
            homeland.Add(view.Seat,points);
            return points;
        }

        (int X,int Y)? Along(DuelView view,Contact guard,(int X,int Y) end,(int X,int Y)[] path)
        {
            var field=view.Layout;
            var muster=(guard.X,guard.Y);
            var examined=new HashSet<(int X,int Y)>();
            for(int j=path.Length-1;j>=0;j--)
            {
                var prior=j==0 ? muster : path[j-1];
                int dx=path[j].X-prior.X,dy=path[j].Y-prior.Y;
                int n=1+Math.Max(Math.Abs(dx),Math.Abs(dy))/RidgeLayout.Clearance;
                for(int i=n;i>0;i--)
                {
                    var point=(prior.X+(int)((long)i*dx/n),prior.Y+(int)((long)i*dy/n));
                    if(point==muster || point==end || !field.InHomeland(view.HomePad,point.Item1,point.Item2) ||
                        !examined.Add(point)) continue;
                    if(CanPlace(view,guard,point) &&
                        Route(view,guard,point,end).Resolution==Battlefield.RouteResolution.Found)
                        return point;
                }
            }
            return null;
        }

        (int X,int Y)? Start(DuelView view,Contact guard,int span,int side,(int X,int Y) end)
        {
            var field=view.Layout;
            var turn=field.ConvoyWalls(guard.Kind).Portals!.Forward.ToArray()
                .Where(leg=>leg.Span==span).Select(leg=>side==0 ? leg.From.Turn : leg.To.Turn)
                .Select(point=>((int X,int Y)?)point).FirstOrDefault();
            if(!turn.HasValue) return null;
            var key=(view.Seat,end,turn.Value);
            if(starts.TryGetValue(key,out var prior)) return prior;
            var muster=(guard.X,guard.Y);
            var direct=Route(view,guard,muster,end).AsStack();
            var candidate=direct==null ? null : Along(view,guard,end,direct.ToArray());
            if(!candidate.HasValue && RidgeConvoy.Clear(field,guard.Kind,turn.Value.X,turn.Value.Y,end.X,end.Y))
            {
                // Reuse one approached portal across all contact poses on
                // its deck. Check the physical direction into the deck.
                var approachKey=(view.Seat,turn.Value);
                if(!approaches.TryGetValue(approachKey,out var path))
                {
                    path=(Route(view,guard,muster,turn.Value).AsStack() ??
                        Battlefield.GuardOpeningStrip(field,muster.X,muster.Y,turn.Value.X,turn.Value.Y))?.ToArray();
                    approaches.Add(approachKey,path);
                }
                if(path!=null) candidate=Along(view,guard,end,path);
            }
            if(!candidate.HasValue)
            {
                // The original muster need not reach the deck. The lobby
                // allows an independently legal start in this same homeland.
                // Prefer starts with a straight local sweep, then try a few
                // distinct indirect approaches through the normal planner.
                var district=Homeland(view,guard).Where(p=>p!=end)
                    .OrderBy(p=>GuardDistance(p,turn.Value)).ToArray();
                foreach(var p in district)
                {
                    if(!RidgeConvoy.Clear(field,guard.Kind,p.X,p.Y,end.X,end.Y) || !CanPlace(view,guard,p))
                        continue;
                    if(Route(view,guard,p,end).Resolution!=Battlefield.RouteResolution.Found) continue;
                    candidate=p;
                    break;
                }
                if(!candidate.HasValue)
                {
                    // Bound expensive searches per firing pose. Spread them
                    // across survey cells; a miss is only a fixture failure.
                    int cell=RidgeMap.AccessPitch*3;
                    const int indirectStarts=4;
                    foreach(var p in district.Where(p=>CanPlace(view,guard,p))
                        .DistinctBy(p=>((p.X-RidgeLayout.OriginX+field.Margin)/cell,(p.Y-field.Top)/cell))
                        .Take(indirectStarts))
                    {
                        if(Route(view,guard,p,end).Resolution!=Battlefield.RouteResolution.Found) continue;
                        candidate=p;
                        break;
                    }
                }
            }
            starts.Add(key,candidate);
            return candidate;
        }

        // D0 called for a live crossing. Derive its shooting positions from
        // the actual oblique deck, with room inside the stock weapon reach.
        // Try the centre and each approach, including both seat directions.
        double halfReach=.41*Math.Min(host.Config.Range(first.Kind),guest.Config.Range(second.Kind));
        var options=new List<(int Span,int HostSide,(int X,int Y) Host,(int X,int Y) Guest)>();
        foreach(var span in spans)
        {
            var a=span.From.Anchor;
            var b=span.To.Anchor;
            double dx=(double)b.X-a.X,dy=(double)b.Y-a.Y;
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length<=0) continue;
            double half=Math.Min(halfReach,length/2);
            foreach(double centre in new[]{length/2,half,length-half}.Distinct())
            {
                (int X,int Y) At(double offset) =>
                    ((int)Math.Round(a.X+dx*offset/length),(int)Math.Round(a.Y+dy*offset/length));
                var left=At(centre-half);
                var right=At(centre+half);
                if(left==right) continue;
                foreach(int side in new[]{0,1})
                {
                    var p=side==0 ? left : right;
                    var q=side==0 ? right : left;
                    if(host.Layout.CheckLandPassage(first.Kind,p.X,p.Y,q.X,q.Y)!=RidgeMap.LandPassage.Clear ||
                        guest.Layout.CheckLandPassage(second.Kind,q.X,q.Y,p.X,p.Y)!=RidgeMap.LandPassage.Clear ||
                        !host.Layout.FireLine(p.X,p.Y,q.X,q.Y) || !guest.Layout.FireLine(q.X,q.Y,p.X,p.Y))
                        continue;
                    options.Add((span.Span,side,p,q));
                }
            }
        }
        progress($"guard-lane-options count={options.Count}");
        int tested=0;
        foreach(var option in options.OrderBy(o=>GuardDistance((first.X,first.Y),o.Host)+
            GuardDistance((second.X,second.Y),o.Guest)))
        {
            if((++tested&(tested-1))==0)
                progress($"guard-lane-progress options={tested} routes={routes} incomplete={incomplete} placements={placements} legal={legal}");
            if(Start(host,first,option.Span,option.HostSide,option.Host) is { } start &&
                Start(guest,second,option.Span,1-option.HostSide,option.Guest) is { } other)
            {
                progress($"guard-lane-proof span={option.Span} options={tested} routes={routes} incomplete={incomplete} placements={placements} legal={legal}");
                return (start,option.Host,other,option.Guest);
            }
        }
        throw new InvalidOperationException($"No legal joint Guard crossing was proved on {host.Layout.Code}. "+
            $"Options={tested}, routes={routes}, incomplete={incomplete}, placements={placements}, legal={legal}. "+
            "A missing fixture witness does not establish disconnected terrain.");
    }

    internal static int GuardMarchTicks(DuelView view,int id,int tx,int ty) =>
        TravelTicks(view,Actor(view,id),tx,ty);

    private static int TravelTicks(DuelView view,Contact unit,int tx,int ty)
    {
        var route=Duel.FieldRoute(unit.X,unit.Y,tx,ty,view.Layout,unit.Kind) ??
            throw new InvalidOperationException($"No {unit.Kind} route on {view.Layout.Code} from {(unit.X,unit.Y)} to {(tx,ty)}");
        int x=unit.X,y=unit.Y,ticks=0;
        foreach(var p in route)
        {
            double length=Battlefield.Length((double)p.X-x,(double)p.Y-y);
            ticks+=checked((int)Math.Ceiling(length*Duel.Rate/unit.Speed));
            x=p.X; y=p.Y;
        }
        return ticks;
    }


    private static Duel GuardOpening(RidgeMap pinned,RidgeConfig rules,int draw)
    {
        var cut=ScenarioCase.OpenOccupied($"ridge-guard-draw-{draw}",615,0,false,draw:draw);
        var opening=cut.Open(0,0);
        var game=opening.VerifiedGame;
        Require(opening.RestoredTick==0 && opening.Applied==0 && game.StartDraw==draw &&
            game.CheckpointTerrain.Code=="9735E28B" && game.CheckpointTerrain.SurveyStamp==0x7A90A48EEDA54605UL &&
            game.CheckpointTerrain.SameSurvey(pinned) && game.Config.Equals(rules) &&
            !game.StagedSource && !game.Solo && !game.AllActiveSeatsReady && game.Winner==RidgeOutcome.Playing,
            "The Guard control lost its original pre-order deployment.");
        return game;
    }

    // Replay the pre-combat approach that failed in this opening. Keep the
    // refusal, retained local order and other seat's movement observable.
    private static void GuardApproach(RidgeMap pinned,RidgeConfig rules)
    {
        var game=GuardOpening(pinned,rules,1);
        using var trace=Scenario.Record(game,seed:615);
        var homes=new[]{(X:-1255850,Y:-1100150),(X:-135850,Y:-238150)};
        for(int seat=0;seat<homes.Length;seat++)
        {
            var view=RoundTrip(game.View(seat),preparedSurvey:pinned);
            var destination=homes[seat];
            Require(OpeningMove(view)==destination &&
                game.Apply(seat,new Directive(Maneuver.FoundHome,0,destination.X,destination.Y)),
                $"The draw-1 seat {seat} lost its original accepted HQ move.");
            var changed=game.View(seat);
            var guard=Opening(changed,6);
            var forbidden=changed.Layout.Homelands.ToArray().Where(pad=>pad!=changed.HomePad)
                .Select(pad=>changed.Layout.Pad(pad)).First(p=>!changed.Layout.InHomeland(changed.HomePad,p.X,p.Y));
            Require(guard.Id==15+seat && !game.Apply(seat,new Directive(Maneuver.FoundHome,guard.Id,
                forbidden.X,forbidden.Y,flags:OrderFlags.Exact)),"The foreign deployment was accepted.");
        }
        Require(game.Apply(0,new Directive(Maneuver.Commit,1)) && game.Apply(1,new Directive(Maneuver.Commit,1)) &&
            game.AllActiveSeatsReady,"Draw 1 did not commit.");
        game.Step();
        int orderTick=game.Tick;
        var westGoal=(X:-531158,Y:-344000);
        var eastGoal=(X:29181,Y:-300819);
        var west=GuardAtApproach(0,westGoal,true);
        var westStart=(west.X,west.Y);
        var local=(X:west.X+RidgeLayout.Clearance,Y:west.Y);
        bool localAccepted=game.Apply(0,new Directive(Maneuver.March,west.Id,local.X,local.Y),out var localOrder);
        var prior=Actor(game.View(0),west.Id);
        var priorTarget=(prior.TargetX,prior.TargetY);
        var priorPath=game.OrderedNorth(west.Id);
        Require(localAccepted && localOrder.Stage==RidgeOrderStage.Accepted && priorTarget==local && priorPath.Length>0,
            "The closed approach disabled a local movement order.");

        int observed=west.Id;
        RidgeRouteSignal? routeSignal=null;
        void ObserveRoute(int id,RidgeRouteSignal signal)
        {
            if(id==observed) routeSignal=signal;
        }
        long operation=game.Operation;
        game.RouteObserved+=ObserveRoute;
        bool westAccepted=game.Apply(0,new Directive(Maneuver.March,west.Id,westGoal.X,westGoal.Y),out var westOrder);
        var westSignal=routeSignal;
        var afterRefusal=Actor(game.View(0),west.Id);
        var retainedTarget=(afterRefusal.TargetX,afterRefusal.TargetY);
        bool retained=retainedTarget==priorTarget && (afterRefusal.X,afterRefusal.Y)==westStart &&
            afterRefusal.State==prior.State && afterRefusal.RouteHeld==prior.RouteHeld &&
            game.Operation==operation && priorPath.SequenceEqual(game.OrderedNorth(west.Id));
        Require(!westAccepted && westOrder.Stage==RidgeOrderStage.Refused && westOrder.Reason==RidgeReason.Position &&
            westSignal==RidgeRouteSignal.Failed && retained,
            "The closed approach erased the local order or returned the wrong refusal.");

        var east=GuardAtApproach(1,eastGoal,false);
        var eastStart=(east.X,east.Y);
        observed=east.Id;
        routeSignal=null;
        bool eastAccepted=game.Apply(1,new Directive(Maneuver.March,east.Id,eastGoal.X,eastGoal.Y),out var eastOrder);
        var eastSignal=routeSignal;
        game.RouteObserved-=ObserveRoute;
        var afterAcceptance=Actor(game.View(1),east.Id);
        var eastTarget=(afterAcceptance.TargetX,afterAcceptance.TargetY);
        Require(eastAccepted && eastOrder.Stage==RidgeOrderStage.Accepted && eastOrder.Reason==RidgeReason.None &&
            eastSignal==RidgeRouteSignal.Planned && eastTarget==eastGoal && (afterAcceptance.X,afterAcceptance.Y)==eastStart,
            "The other Guard lost its usable approach.");

        var eastNext=game.OrderedNorth(east.Id).First(point=>point!=eastStart);
        var westAfter=westStart;
        var eastAfter=eastStart;
        // Step the actual orders, without supplying route hints, forcing a
        // position, or enabling the simulator's route observer during movement.
        for(int i=0;i<Duel.Rate;i++)
        {
            game.Step();
            var westMoved=Actor(game.View(0),west.Id);
            var eastMoved=Actor(game.View(1),east.Id);
            westAfter=(westMoved.X,westMoved.Y);
            eastAfter=(eastMoved.X,eastMoved.Y);
            if(Forward(westStart,westAfter,local) && Forward(eastStart,eastAfter,eastNext)) break;
        }
        Require(game.Tick>orderTick && Forward(westStart,westAfter,local) && Forward(eastStart,eastAfter,eastNext),
            $"Accepted Guard orders made no forward progress: west {westStart} to {westAfter} toward {local}, " +
            $"east {eastStart} to {eastAfter} toward {eastNext}.");

        Scenario.ObserveOutcome("ridge-guard/approach",new
        {
            Draw=game.StartDraw, Tick=orderTick, ProgressTick=game.Tick,
            Board=game.CheckpointTerrain.Code, Survey=game.CheckpointTerrain.SurveyStamp,
            West=new
            {
                Actor=west.Id, Goal=Point(westGoal), Accepted=westAccepted, Stage=westOrder.Stage.ToString(),
                Reason=westOrder.Reason.ToString(), Signal=westSignal.ToString(), LocalAccepted=localAccepted,
                LocalStage=localOrder.Stage.ToString(), LocalTarget=Point(local),
                TargetBeforeRefusal=Point(priorTarget), TargetAfterRefusal=Point(retainedTarget), Retained=retained,
                Start=Point(westStart), After=Point(westAfter)
            },
            East=new
            {
                Actor=east.Id, Goal=Point(eastGoal), Accepted=eastAccepted, Stage=eastOrder.Stage.ToString(),
                Reason=eastOrder.Reason.ToString(), Signal=eastSignal.ToString(), Target=Point(eastTarget),
                Start=Point(eastStart), Next=Point(eastNext), After=Point(eastAfter)
            }
        });

        Contact GuardAtApproach(int seat,(int X,int Y) goal,bool pocket)
        {
            var actor=Actor(game.View(seat),15+seat);
            var map=game.TestTravelDeposits(seat);
            Require(actor.Seat==seat && actor.HasOwnerFacts && actor.Kind==Hull.Patrol &&
                RidgeConvoy.Fits(map,actor.Kind,actor.X,actor.Y) &&
                RidgeConvoy.Fits(map,actor.Kind,goal.X,goal.Y) &&
                (map.ConvoyWalls(actor.Kind).Portals!.Forward.ToArray().Any(leg=>
                    leg.From.Anchor==goal || leg.To.Anchor==goal || leg.From.Turn==goal || leg.To.Turn==goal) ||
                 map.TravelApproaches.ToArray().Any(road=>(road.X,road.Y)==goal || (road.TX,road.TY)==goal)) &&
                Battlefield.ClosedPatrolPocket(map,(actor.X,actor.Y),goal)==pocket,
                "The recorded Patrol approach lost its endpoint or production pocket diagnostic.");
            return actor;
        }

        static int[] Point((int X,int Y) point)=>new[]{point.X,point.Y};
        static bool Forward((int X,int Y) start,(int X,int Y) after,(int X,int Y) next)=>
            ((long)after.X-start.X)*((long)next.X-start.X)+((long)after.Y-start.Y)*((long)next.Y-start.Y)>0;
    }

    private static void Ridge(string exe,bool guardControl)
    {
        var clock=Stopwatch.StartNew();
        DuelLink? hostReport=null, guestReport=null;
        int? draw=null;
        // The case runner retains stdout on timeout. Report only scalar
        // diagnostics from these synthetic clients, never invites or views.
        void Progress(string phase)
        {
            var hostView=hostReport?.Latest;
            var guestView=guestReport?.Latest;
            Console.WriteLine($"RIDGE DIAGNOSTIC {phase} ms={clock.ElapsedMilliseconds} draw={draw} " +
                $"hostTick={hostView?.Tick} guestTick={guestView?.Tick} " +
                $"hostClosed={hostReport?.Closed} guestClosed={guestReport?.Closed}");
            Console.Out.Flush();
        }

        // Use the normal host settings path. Shorter queues and faster travel
        // bound the loopback check without skipping the physical return trip.
        // In the default check the two purchases cannot clear without a delivery.
        // The optional siege also reserves enough stock to purchase a heavy.
        bool siege = Environment.GetEnvironmentVariable("CROSSING_FULL_RIDGE") == "1" &&
            Environment.GetEnvironmentVariable("CROSSING_RIDGE_FOCUS") != "1";
        var draft = RidgeConfig.Standard.ToArray();
        int[] overrides = { siege ? 460 : 320, 40, 50, 200, 50, 50, 100, 200, 50, 200 };
        overrides.CopyTo(draft, 0);
        int speed=RidgeConfig.IndexOf("Patrol.speedMm");
        draft[speed]=RidgeConfig.Setting(speed).Max;
        if (siege) { draft[97]=0; draft[80]=0; }
        Require(RidgeConfig.TryCreate(draft, out var rules), "invalid fast Ridge preset");
        Progress("survey");
        var saved=RidgeMap.Generate(615,true,rules.CoverCount).WithCapacity(siege?5:4);
        Require(RidgeMap.TryBlueprint(saved.Blueprint(),out var pinned),"board round trip");
        Progress($"host-launch survey={pinned.Code} stamp={pinned.SurveyStamp:X16}");
        using var host = new DuelSession(exe, Side.FarShore, Arena.Ridge, false, "127.0.0.1", rules,pinned);
        Progress("host-lobby");
        WaitForLobby(host, "Ridge host");
        var a = host.Link!;
        hostReport=a;
        Require(a.Latest == null, "open seat filled without a guest");
        Progress("wrong-invite");
        string wrongToken = host.Invite[..^1] + (host.Invite[^1] == '0' ? "1" : "0");
        using (var wrong = DuelSession.Join(Side.FarShore, wrongToken))
        {
            Wait(() => wrong.Link!.Closed, "bad invite still connected");
            Require(wrong.Link!.Status == "Invite rejected" && wrong.Link.Latest == null && a.Latest == null,
                "bad invite received a view or occupied the open seat");
        }
        Progress("guest-opening");
        using var guest = DuelSession.Join(Side.FarShore, host.Invite);
        var b = guest.Link!;
        guestReport=b;

        draw=RidgeSetup(a,b,pinned,rules,Progress);
        if(!guardControl)
        {
            RidgeExchange(a,b,siege,false,Progress);
            return;
        }

        // The shipped executable still draws a private opening after both
        // invitations. It need not draw a particular bridge to pass admission.
        Require(a.Send(new Directive(Maneuver.Commit,1)) && b.Send(new Directive(Maneuver.Commit,1)),
            "Unforced paired commitment");
        Wait(()=>a.Latest!.Tick>0 && b.Latest!.Tick>0,"Unforced paired clock");
        Require(b.Send(new Directive(Maneuver.Concede)),"Unforced paired concession");
        Wait(()=>a.Latest!.Winner==0 && b.Latest!.Winner==0,"Unforced paired results");
        RidgePair(a.Latest!,b.Latest!);

        GuardApproach(pinned,rules);
        // The two authenticated clients must play the complete exchange.
        // Keep the occupied survey and its hidden deposits from the original
        // host failure. A draw number alone cannot recover either.
        using var lobby=new OpeningLobby();
        using var first=lobby.Join(Side.FarShore,pinned);
        using var firstPeer=lobby.Admit().Peer;
        using var second=lobby.Join(Side.FarShore,pinned);
        using var secondPeer=lobby.Admit().Peer;
        var game=GuardOpening(pinned,rules,11);
        using var seats=new DuelHost.MatchPeers(game);
        using var capture=Scenario.Record(game,watch:true,seed:615);
        Require(seats.Bind(0,firstPeer) && seats.Bind(1,secondPeer),"Authenticated Guard seats did not bind");
        hostReport=first;
        guestReport=second;
        var server=Task.Run(()=>seats.Play(null,null));
        try
        {
            draw=RidgeSetup(first,second,pinned,rules,Progress);
            Require(draw==11,"The opening changed before the crossing orders.");
            RidgeExchange(first,second,false,true,Progress);
        }
        finally
        {
            first.Dispose();
            second.Dispose();
            Require(server.Wait(TimeSpan.FromSeconds(10)),"Guard host did not retire after client exit.");
        }
    }

    private static int RidgeSetup(DuelLink a,DuelLink b,RidgeMap pinned,RidgeConfig rules,Action<string> Progress)
    {
        WaitForOpenings("Ridge seats",a,b);
        var west = a.Latest!;
        var east = b.Latest!;
        RidgePair(west, east);
        int draw=RidgeDeployment.PairedDraw(pinned,west.HomePad,east.HomePad);
        Progress($"openings-received assigned={draw}");
        Require(west.Own == Side.FarShore && east.Own == Side.Custodians &&
            west.Config.Equals(rules), "guest did not receive host rules before ready");
        foreach (var opening in new[] { west, east })
        {
            Require(opening.Layout.Blueprint()==pinned.Blueprint() && opening.Tick == 0 && opening.Plan == 0 && opening.Winner == -1 &&
                opening.Stock == rules.StartAlloy && opening.Rare == rules.StartRare && opening.Units.Length == 10 &&
                opening.Units.All(c => c.Seat == opening.Seat) &&
                opening.HomeFor(PairedOpponent(opening))<0 && opening.Remaining[RidgeLayout.HomeNode(opening.HomePad)] > 0 &&
                opening.Layout.Homelands.ToArray().Where(p=>p!=opening.HomePad)
                    .All(p=>opening.Remaining[RidgeLayout.HomeNode(p)]==-1),
                "Ridge opening inventory, readiness or fog");
            var lead = Opening(opening, 0);
            Require(lead.Kind == Hull.Lead && lead.Maximum == RidgeStats.Hits(Hull.Lead) / 2 &&
                lead.Health == lead.Maximum, "host HP not applied or stock substituted for health");
        }
        // Same signed client path as the field chooser. Its first
        // authorized report acknowledges the exact point before commitment.
        foreach(var link in new[]{a,b})
        {
            var prior=link.Latest!;
            Progress($"hq-relocation seat={prior.Seat}");
            var current=Headquarters(prior);
            var ore=prior.Layout.Site(RidgeLayout.HomeNode(prior.HomePad));
            Require(prior.Layout.FreePlacement && !RidgeHomestead.Survey(prior,ore.X,ore.Y).Allowed,
                "Opening HQ permitted on its ore seam");
            Refused(link,new Directive(Maneuver.FoundHome,0,ore.X,ore.Y));
            var heldHome=Headquarters(link.Latest!);
            Require((heldHome.Id,heldHome.X,heldHome.Y)==(current.Id,current.X,current.Y),
                "Rejected site moved the opening HQ");
            Progress($"hq-site-search seat={prior.Seat}");
            var (x,y)=OpeningMove(prior);
            Progress($"hq-site-submit seat={prior.Seat}");
            Require(link.Send(new Directive(Maneuver.FoundHome,0,x,y)),"Relocate an opening HQ");
            Wait(()=>
            {
                var selected=Headquarters(link.Latest!);
                return (selected.X,selected.Y)==(x,y);
            },"opening HQ confirmation");
            var changed=link.Latest!;
            Require(changed.Layout.Structures.Length==1 && changed.Tick==0 && changed.Plan==0 &&
                changed.HomeFor(PairedOpponent(changed))<0 && Headquarters(changed).Y==y &&
                Headquarters(changed).Id==current.Id && changed.Layout.Blocked(x,y),"private setup lost its chosen centre");
            int guard=Opening(changed,6).Id;
            var forbidden=changed.Layout.Homelands.ToArray().Where(pad=>pad!=changed.HomePad)
                .Select(pad=>changed.Layout.Pad(pad)).First(p=>!changed.Layout.InHomeland(changed.HomePad,p.X,p.Y));
            Require(!RidgeHomestead.Survey(changed,forbidden.X,forbidden.Y).Allowed &&
                !RidgeHomestead.CanPlaceCrew(changed,guard,forbidden.X,forbidden.Y),"Foreign territory admitted");
            Refused(link,new Directive(Maneuver.FoundHome,0,forbidden.X,forbidden.Y));
            Refused(link,new Directive(Maneuver.FoundHome,guard,forbidden.X,forbidden.Y,flags:OrderFlags.Exact));
            Progress($"hq-relocation-complete seat={prior.Seat}");
        }
        return draw;
    }

    private static void RidgeExchange(DuelLink a,DuelLink b,bool siege,bool guardControl,Action<string> Progress)
    {
        var west=a.Latest!;
        var east=b.Latest!;
        var rules=west.Config;
        Progress("guard-lane-search");
        var meet=JointGuardLane(a.Latest!,b.Latest!,Progress);
        Progress("guard-lane-selected");
        var (westX,westY)=meet.HostEnd;
        var (eastX,eastY)=meet.GuestEnd;
        foreach(var (link,start) in new[]{(a,meet.HostStart),(b,meet.GuestStart)})
        {
            var changed=link.Latest!;
            Progress($"guard-deployment seat={changed.Seat}");
            int guard=Opening(changed,6).Id;
            Require(link.Send(new Directive(Maneuver.FoundHome,guard,start.X,start.Y,flags:OrderFlags.Exact)),
                "Place the opening Guard");
            Wait(()=>
            {
                var unit=Actor(link.Latest!,guard);
                return (unit.X,unit.Y)==start;
            },"Guard deployment");
            Require(link.Latest!.Tick==0 && link.Latest!.Units.All(c=>c.Seat==changed.Seat),
                "Guard deployment advanced time or disclosed the rival");
        }
        west=a.Latest!;east=b.Latest!;
        var ready = new Directive(Maneuver.Commit, 1);
        var patrol = Opening(east, 6);
        var foreign = Opening(west, 6);
        Progress("guard-march-budget");
        int march=Math.Max(GuardMarchTicks(west,foreign.Id,westX,westY),GuardMarchTicks(east,patrol.Id,eastX,eastY));
        Progress($"readiness marchTicks={march}");
        var foreignMarch = new Directive(Maneuver.March, foreign.Id, eastX, eastY);
        Refused(b, foreignMarch);
        Require(b.Send(ready), "guest ready");
        Wait(() => b.Latest!.Plan == 1, "guest commitment");
        Refused(b, new Directive(Maneuver.March, patrol.Id, eastX, eastY));
        Refused(b, new Directive(Maneuver.Train, Headquarters(east).Id, (int)Hull.Patrol));
        var held = Actor(b.Latest!, patrol.Id);
        Require(b.Latest!.Tick == 0 && b.Latest!.Stock == east.Stock && Headquarters(b.Latest!).Queued == 0 &&
            (held.X, held.Y, held.TargetX, held.TargetY) == (patrol.X, patrol.Y, patrol.TargetX, patrol.TargetY),
            "guest advanced without the host");
        Require(!b.Send(new Directive(Maneuver.Pause, 1)) && !b.Send(new Directive(Maneuver.Tune, 8, 100)) &&
            !a.Send(new Directive(Maneuver.TuneActor,1,RidgeScope.Pack(29,300))) &&
            !b.Send(new Directive(Maneuver.TuneFuture,29,300)) &&
            !a.Send(new Directive(Maneuver.Step)), "normal PvP link exposed admin control");
        Require(a.Send(ready), "host ready");
        Wait(() => a.Latest!.Tick > 0 && b.Latest!.Tick > 0, "Ridge clock");
        Progress("commission");
        Require(a.Send(new Directive(Maneuver.Found,0,1)) && b.Send(new Directive(Maneuver.Found,0,1)),
            "Both seats must be able to commission support");
        Wait(()=>a.Latest!.HomeWorks.Phase!=SitePhase.Cold && b.Latest!.HomeWorks.Phase!=SitePhase.Cold,"production commissioning");
        Require(a.Latest!.WorksFor(east.Seat).Phase==SitePhase.None && b.Latest!.WorksFor(west.Seat).Phase==SitePhase.None,"unknown support disclosed");
        Console.WriteLine("PASS Two live seats commissioned independent private supports");
        Progress("standing-orders");
        Require(b.Latest!.Stock == east.Stock && Headquarters(b.Latest!).Queued == 0,
            "guest acquired a prestart queue");

        // Issue independent orders through both connections. Each foreign
        // command precedes a valid march on that same connection.
        int gatherer = Opening(west, 3).Id, builder = Opening(west, 1).Id;
        int attacker = foreign.Id, defender = patrol.Id;
        int westIdle = Opening(west, 2).Id, eastIdle = Opening(east, 2).Id;
        int node=RidgeLayout.HomeNode(west.HomePad);
        // Real helper, distinct choices, no purchase. A later instruction from
        // the other socket may not override the owner's accepted fire policy.
        int westHQ=Headquarters(west).Id, eastHQ=Headquarters(east).Id;
        Require(a.Send(new Directive(Maneuver.Reserve,0,west.Stock,west.Rare)) &&
            b.Send(new Directive(Maneuver.Reserve,0,east.Stock+1,0)) &&
            a.Send(new Directive(Maneuver.Maintain,westHQ,(int)Hull.Worker,8)) &&
            b.Send(new Directive(Maneuver.Maintain,eastHQ,(int)Hull.Patrol,6)) &&
            a.Send(new Directive(Maneuver.Stance,attacker,(int)FirePolicy.Hold)) &&
            b.Send(new Directive(Maneuver.Stance,defender,(int)FirePolicy.ArmedOnly)) &&
            a.Send(new Directive(Maneuver.RallyNode,westHQ,node)), "standing controls send");
        Wait(()=>a.Latest!.KeepAlloy==west.Stock && a.Latest.KeepRare==west.Rare &&
            b.Latest!.KeepAlloy==east.Stock+1 && b.Latest.KeepRare==0 &&
            Headquarters(a.Latest).RallyNode==node && Headquarters(a.Latest).Maintain==8 &&
            Headquarters(b.Latest).Maintain==6 && Headquarters(a.Latest).Standby==Standby.Budget &&
            Headquarters(b.Latest).Standby==Standby.Budget && Actor(a.Latest,attacker).Fire==FirePolicy.Hold &&
            Actor(b.Latest,defender).Fire==FirePolicy.ArmedOnly,"standing order acknowledgements");
        Require(b.Send(new Directive(Maneuver.Stop,attacker,flags:OrderFlags.Reset)) &&
            b.Send(new Directive(Maneuver.Stop,eastHQ)) && a.Send(new Directive(Maneuver.Stop,westHQ)),
            "order stop send");
        Wait(()=>Headquarters(b.Latest!).Maintain==0 && Headquarters(a.Latest!).Maintain==0,"stop acknowledgement");
        Require(Actor(a.Latest!,attacker).Fire==FirePolicy.Hold && Headquarters(a.Latest!).Queued==0 &&
            Headquarters(b.Latest!).Queued==0 && Headquarters(a.Latest!).RallyNode<0,"foreign stop or paid despite reserve");
        Require(a.Send(new Directive(Maneuver.Stop,attacker,flags:OrderFlags.Reset)) &&
            b.Send(new Directive(Maneuver.Stop,defender,flags:OrderFlags.Reset)) &&
            a.Send(new Directive(Maneuver.Reserve,0)) && b.Send(new Directive(Maneuver.Reserve,0)), "clear policies");
        Wait(()=>a.Latest!.KeepAlloy==0 && b.Latest!.KeepAlloy==0 && Actor(a.Latest!,attacker).Fire==FirePolicy.Free &&
            Actor(b.Latest!,defender).Fire==FirePolicy.Free, "clear acknowledgement");
        Console.WriteLine("Standing orders acknowledged on both clients, foreign stop refused, production reserves held.");

        Progress("field-orders");
        Refused(b, foreignMarch);
        var idle = Actor(a.Latest!, attacker);
        Require((idle.TargetX, idle.TargetY) == (foreign.TargetX, foreign.TargetY), "foreign march applied");
        // Construction and the delivery proceed while the Guards cross their own territory.
        // Hold automatic fire until the test issues explicit attack orders.
        Require(a.Send(new Directive(Maneuver.Stance,attacker,(int)FirePolicy.Hold)) &&
            b.Send(new Directive(Maneuver.Stance,defender,(int)FirePolicy.Hold)) &&
            a.Send(new Directive(Maneuver.Gather, eastIdle, RidgeLayout.HomeNode(east.HomePad))) &&
            b.Send(new Directive(Maneuver.Gather, westIdle, node)) &&
            a.Send(new Directive(Maneuver.March, attacker, westX, westY)) &&
            b.Send(new Directive(Maneuver.March, defender, eastX, eastY)) &&
            a.Send(new Directive(Maneuver.Gather, gatherer, node)), "Ridge field orders");
        Wait(() =>
        {
            var first=Actor(a.Latest!,attacker);
            var second=Actor(b.Latest!,defender);
            return (first.TargetX,first.TargetY)==(westX,westY) && (second.TargetX,second.TargetY)==(eastX,eastY)
                && Actor(a.Latest!,gatherer).NodeId==node;
        },"Ridge order barriers");
        int barrier = Math.Max(a.Latest!.Tick, b.Latest!.Tick) + 1;
        Wait(() => a.Latest!.Tick >= barrier && b.Latest!.Tick >= barrier, "ownership barrier");
        Require(Actor(a.Latest!, westIdle).NodeId == -1 && Actor(b.Latest!, eastIdle).NodeId == -1,
            "opponent controlled a worker");
        var outbound=a.Latest!;
        var collector=Actor(outbound,gatherer);
        Progress("haul");
        int loadTicks=collector.Cargo==0 ? TravelTicks(outbound,collector,collector.TargetX,collector.TargetY)+rules.GatherTicks : 0;
        Wait(() => Actor(a.Latest!, gatherer).Cargo > 0,"worker failed to load",6+(loadTicks+Duel.Rate-1)/Duel.Rate);
        var loaded = a.Latest!;
        int cargo = Actor(loaded, gatherer).Cargo;
        Require(loaded.Stock == west.Stock && cargo == rules.Load(false) &&
            west.Remaining[node] - loaded.Remaining[node] == cargo &&
            Actor(loaded, gatherer).CargoKind == 0, "pickup credited undelivered alloy");
        var carrier=Actor(loaded,gatherer);
        int returnTicks=TravelTicks(loaded,carrier,carrier.TargetX,carrier.TargetY);
        Wait(() => a.Latest!.Stock == west.Stock + cargo,"cargo failed to reach the depot",6+(returnTicks+Duel.Rate-1)/Duel.Rate);
        int hq = Headquarters(west).Id;
        Progress("expansion-lot");
        var site=NetworkLot(a.Latest!,builder);
        Require(a.Send(new Directive(Maneuver.Stop, gatherer)) &&
            a.Send(new Directive(Maneuver.Train, hq, (int)Hull.Patrol)) &&
            a.Send(new Directive(Maneuver.PlaceDepot, builder, site.X, site.Y)), "production and expansion");
        Wait(() => Actor(a.Latest!, hq).Queued == 1 && Actor(a.Latest!, builder).State == Work.Build,
            "training queue or worker build");
        int paid = west.Stock + cargo - rules.Price(Hull.Patrol) - rules.Price(Hull.Depot);
        Wait(() => a.Latest!.Stock == paid, "incorrect debit for expansion and patrol");
        // Add the actual march to the action deadline on this generated map.
        Progress("guard-contact");
        Wait(() =>
        {
            var first=a.Latest!;
            var second=b.Latest!;
            var hostGuard=Actor(first,attacker);
            var guestGuard=Actor(second,defender);
            return (hostGuard.X,hostGuard.Y)==(westX,westY) && (guestGuard.X,guestGuard.Y)==(eastX,eastY)
                && first.Units.Exists(c=>c.Id==defender) && second.Units.Exists(c=>c.Id==attacker);
        },"guards failed to reach and reveal each other at the crossing",60+(march+Duel.Rate-1)/Duel.Rate);
        Require(Actor(a.Latest!,attacker).Health==foreign.Health && Actor(b.Latest!,defender).Health==patrol.Health &&
            Actor(a.Latest!,attacker).Fire==FirePolicy.Hold && Actor(b.Latest!,defender).Fire==FirePolicy.Hold,
            "Guards failed to hold before the explicit exchange");
        Require(a.Send(new Directive(Maneuver.Attack, attacker, defender)) &&
            b.Send(new Directive(Maneuver.Attack, defender, attacker)), "explicit attacks");
        Wait(() => Actor(a.Latest!, attacker).AttackId == defender &&
            Actor(b.Latest!, defender).AttackId == attacker, "attack focus missing");
        PrivateView(a.Latest!);
        PrivateView(b.Latest!);
        Wait(() => Actor(b.Latest!,defender).Health < Actor(east,defender).Health,
            "shared impact");
        int hitBoundary = Math.Max(a.Latest!.Tick, b.Latest!.Tick) + 2;
        Wait(() => a.Latest!.Tick > hitBoundary && b.Latest!.Tick > hitBoundary, "impact retention boundary");
        var westDamage = a.Consume()!;
        var eastDamage = b.Consume()!;
        PrivateView(westDamage);
        PrivateView(eastDamage);
        // Correlate within each seat. An impact never names the shooter and
        // the two viewers need not assign the same serial to a common launch.
        bool SawHit(DuelView report) => report.Events.Exists(hit =>
            hit.Phase==RidgeEventPhase.Impact && hit.Source==-1 && hit.Target==defender && hit.Damage>0 &&
            report.Events.Exists(launch => launch.Phase==RidgeEventPhase.Launch && launch.Target==-1 &&
                launch.Source==attacker && launch.Serial==hit.LaunchSerial && launch.Tick<hit.Tick));
        Require(Actor(eastDamage, defender).Health < Actor(east, defender).Health &&
            SawHit(westDamage) && SawHit(eastDamage),"damage or linked launch lost across snapshots");
        Wait(() => !b.Latest!.Units.Exists(c => c.Id == defender), "missing lethal volley", 9);
        int casualtyTick = b.Latest!.Tick;
        Wait(() => a.Latest!.Tick >= casualtyTick, "host did not reach casualty tick");
        Require(a.Consume()!.Events.Exists(e => e.Target == defender && e.Lethal) &&
            b.Consume()!.Events.Exists(e => e.Target == defender && e.Lethal),
            "terminal hit missing after the patrol left sight");
        Require(!b.Latest!.Units.Exists(c => c.Id == defender) &&
            Actor(b.Latest!, eastIdle).Kind == Hull.Worker && b.Latest!.Winner == -1,
            "patrol loss ended the match or changed surviving identities");
        Wait(() => a.Latest!.Units.Exists(c => c.Kind == Hull.Depot && c.Pad == -1 && c.X==site.X && c.Y==site.Y && c.BuildTicks == 0) &&
            a.Latest!.Units.Exists(c => c.Seat == 0 && c.Kind == Hull.Patrol &&
                !west.Units.Exists(old => old.Id == c.Id)), "new identities or build completion", 55);
        Require(a.Latest!.Stock == paid && b.Latest!.Stock == east.Stock && a.Latest!.Winner == -1 &&
            b.Latest!.Winner == -1 && Actor(a.Latest!, hq).Queued == 0, "stock or queue isolation");
        Require(a.Latest!.HomePad==west.HomePad && b.Latest!.HomePad==east.HomePad &&
            a.Latest!.HomeFor(east.Seat)<0 && b.Latest!.HomeFor(west.Seat)<0, "patrol contact revealed private HQ");
        for(int i=0;i<RidgeMap.Fields;i++)
            Require(a.Latest!.Layout[i]==b.Latest!.Layout[i],"survey disagreement");
        Console.WriteLine($"PASS {WireLabel} paired rules, fog, legal commands, physical delivery, training, expansion, focused fire and loss");
        Progress(siege ? "siege" : "concession");
        if (siege)
        {
            SiegeOverTcp(a, b);
            return;
        }
        Require(b.Send(new Directive(Maneuver.Concede)), "Ridge concede");
        Wait(() => a.Latest!.Winner == 0 && b.Latest!.Winner == 0, "Ridge results");
        RidgePair(a.Latest!, b.Latest!);
        Require(!a.Send(ready) && !b.Send(ready) &&
            !a.Send(new Directive(Maneuver.Train, hq, (int)Hull.Patrol)), "postgame order accepted");
        if(guardControl)
            Scenario.ObserveOutcome("ridge-guard/exchange",new
            {
                Draw=RidgeDeployment.PairedDraw(west.Layout,west.HomePad,east.HomePad),
                Board=west.Layout.Code, Survey=west.Layout.SurveyStamp,
                Tick=casualtyTick, Attacker=attacker, Defender=defender,
                Opening=west.Stock, Pickup=loaded.Stock, Cargo=cargo, Depot=rules.Price(Hull.Depot),
                Guard=rules.Price(Hull.Patrol), Paid=a.Latest!.Stock,
                Built=a.Latest.Units.Exists(c=>c.Kind==Hull.Depot && c.Pad==-1 &&
                    c.X==site.X && c.Y==site.Y && c.BuildTicks==0),
                Trained=a.Latest.Units.Exists(c=>c.Seat==0 && c.Kind==Hull.Patrol &&
                    !west.Units.Exists(old=>old.Id==c.Id)),
                WestLinked=SawHit(westDamage), EastLinked=SawHit(eastDamage),
                WestResult=a.Latest!.Winner, EastResult=b.Latest!.Winner
            });
        Console.WriteLine("PASS paired Ridge concession, shared result and postgame command lock");
    }

    private const string FocusNetwork = "RIDGE_FOCUS." + nameof(NetworkChecks) + "." + nameof(Run) + ".";
    private const string DeadPositionOwner = "RIDGE_SCENARIOS." + nameof(NetworkChecks) + "." + nameof(DeadPosition);

    internal static void ObserveFocusTransport(string name, object facts) =>
        Scenario.ObserveOutcome(name, facts, casePrefix:FocusNetwork + "Transport");

    private static void ObserveFocusVolley(string name, object facts) =>
        Scenario.ObserveOutcome(name, facts, casePrefix:FocusNetwork + "Volley");

    internal static void DeadPosition() => DeadPosition(DeadPositionOwner);

    private static void DeadPosition(string owner)
    {
        foreach (bool exhausted in new[] { false, true })
        {
            var d = Duel.NoForces(-1, exhausted);
            foreach(int seat in new[]{0,1})
            {
                var opening=d.View(seat);
                int hq=Headquarters(opening).Id;
                // An HQ may no longer see the seam after the last scout is lost.
                // The reported opening allowance is not an extraction balance.
                int node=RidgeLayout.HomeNode(opening.HomePad);
                int remaining=d.SeamStock(node);
                Require((remaining==0)==exhausted && remaining>=0, $"Wrong terminal reserve for seat {seat}");
                Require(opening.KnownSeam(node) && (opening.Observed(node)
                        ? opening.Remaining[node]==remaining
                        : opening.Remaining[node]>0),
                    $"Unobserved depletion leaked or current reading lost for seat {seat}");
                bool trained=d.Apply(seat,new Directive(Maneuver.Train,hq,(int)Hull.Worker));
                bool recovered=d.Apply(seat,new Directive(Maneuver.Operate,hq,(int)FieldOp.Recover));
                Require(!trained && !recovered,
                    $"Unexpected last purchase={trained} or emergency crew={recovered} for seat {seat}");
            }
            d.Step();
            Require(d.Winner == RidgeOutcome.Draw && d.Tick == 1, "No-action position still running");
            foreach (int seat in new[] { 0, 1 })
            {
                var v = RoundTrip(d.View(seat));
                Require(v.Winner == RidgeOutcome.Draw && v.DeadPosition, "Missing reason on a seat");
                v.Winner = -1;
                Invalid(v, "Dead position accepted in a live match");
            }
            Scenario.ObserveOutcome(exhausted ? "NoAction/exhausted" : "NoAction/remaining",
                new { Exhausted = exhausted, d.Winner, d.Tick }, owner);
        }
        foreach(int seat in new[]{0,1})
        {
            var d = Duel.NoForces(seat, false);
            string delivery = $"PaidWorkerDelivery/seat-{seat}";
            var gameplay = Scenario.TimedGameplay(d, delivery, DeadPositionOwner);
            d.Step();
            var opening=d.View(seat);
            int node=RidgeLayout.HomeNode(opening.HomePad);
            int hq=Headquarters(opening).Id;
            int before=d.SeamStock(node);
            Require(before>=d.Config.Load(false) && opening.KnownSeam(node), "No working home seam for paid recovery");
            Require(d.Winner<0 && opening.Layout.FreePlacement && opening.Stock==d.Config.Price(Hull.Worker) &&
                d.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission)) &&
                d.Apply(seat,new Directive(Maneuver.Train,hq,(int)Hull.Worker)), "Affordable worker did not preserve recovery");
            var paid=d.View(seat);
            Require(paid.Stock==0 && Actor(paid,hq).Queued==1,"Last worker was not paid and queued");
            for(int i=0;i<d.Config.Duration(Hull.Worker)+d.Config.DeployTicks;i++) d.Step();
            var worker=d.View(seat).Units.Single(c=>c.Kind==Hull.Worker && c.Seat==seat);
            Require(d.Winner<0 && d.View(seat).Stock==0 &&
                d.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)), "Lost paid worker");

            // This worker starts at a training exit, not the founding haul slot.
            // Fix each leg once at dispatch. A turn can consume the remainder of
            // a movement tick. Waiting or choosing a new path earns no extension.
            int Travel(Contact hand) => checked(DuelChecks.WorkLegTicks(d,seat,hand) +
                Math.Max(0,d.OrderedNorth(hand.Id).Length-1));
            var assigned=Actor(d.View(seat),worker.Id);
            var pickup=(assigned.TargetX,assigned.TargetY);
            int load=d.Config.Load(false);
            Require(assigned.State==Work.Gather && assigned.NodeId==node && assigned.Cargo==0 &&
                Enumerable.Range(0,RidgeLayout.SlotCount).Any(i=>opening.Layout.PickupAt(node,i)==pickup),
                "Recovery order missed surveyed pickup");
            Scenario.Until(d,checked(Travel(assigned)+d.Config.GatherTicks),()=>
            {
                var v=d.View(seat);
                var hand=Actor(v,worker.Id);
                Require(v.Delivered==0 && v.Stock==0 && before-d.SeamStock(node)==hand.Cargo,
                    "Recovery paid before delivery or lost cargo");
                return hand.Cargo>0;
            },$"Recovery pickup failed for seat {seat}, worker {worker.Id}, seam {node}");
            var loaded=Actor(d.View(seat),worker.Id);
            var target=(loaded.TargetX,loaded.TargetY);
            var home=new RidgeSite(Headquarters(opening));
            Require(loaded.State==Work.Return && loaded.Cargo==load && (loaded.X,loaded.Y)==pickup &&
                DuelChecks.ReceivingPoints(home).Contains(target),"Invalid recovery pickup or return face");
            Scenario.Until(d,Travel(loaded),()=>
            {
                var v=d.View(seat);
                if(v.Delivered>0) return true;
                var hand=Actor(v,worker.Id);
                Require(hand.State==Work.Return && hand.Cargo==load && v.Stock==0 &&
                    d.SeamStock(node)==before-load,"Recovery paid in transit or lost its load");
                return false;
            },$"Recovery delivery failed for seat {seat}, worker {worker.Id}, seam {node}");
            var received=RoundTrip(d.View(seat));
            var returned=Actor(received,worker.Id);
            int rack=opening.Own==Side.Custodians ? d.Config.WorksRelease : 0;
            int expected=(d.Config.Load(false)+rack)*d.Config.RecoveryRate(false)/100;
            Require((returned.X,returned.Y)==target && returned.Cargo==0 && received.Stock==expected &&
                received.Delivered==expected && received.Layout.Visible(returned.X,returned.Y,home.X,home.Y) &&
                d.SeamStock(node)==before-d.Config.Load(false) &&
                received.SurveyTicks[node]>=0 && received.Remaining[node]==d.SeamStock(node) && d.Winner<0,
                $"Seat {seat} tick {d.Tick}, expected {expected}, stock {received.Stock}, delivered {received.Delivered}");
            Require(d.Apply(seat,new Directive(Maneuver.Concede)) && d.IsParticipantSeat(d.Winner) && d.Winner!=seat,"No concession");
            gameplay.Dispose();
            Scenario.ObserveOutcome(delivery, new
            {
                Seat = seat, d.Winner, d.Tick, Worker = worker.Id, Node = node,
                received.Stock, received.Delivered, returned.Cargo
            }, owner);
            foreach(var role in new[]{Hull.Worker,Hull.Lead,Hull.Heavy,Hull.Patrol})
            {
                d=Duel.NoForces(seat,true,role); d.Step();
                Require(d.Winner<0, "Last "+role+" was ignored");
                Scenario.ObserveOutcome($"Survivor/seat-{seat}/{role}",
                    new { Seat = seat, Role = role.ToString(), d.Winner, d.Tick }, owner);
            }
        }
        var guns=Duel.NoForces(-1,true,null,true);
        guns.Step();
        Require(guns.Winner<0, "Gun on cooldown ignored");
        for(int i=0;i<5;i++) guns.Step();
        long events = guns.View(0).EventSerial;
        Require(events>0 && guns.Winner<0,"Static gun failed to fire");
        Scenario.ObserveOutcome("CooldownGun", new { guns.Winner, guns.Tick, Events = events }, owner);
        Console.WriteLine("PASS mutual incapacity on spent or remaining seams, two-seat reason, affordable orders, pending queue, actual delivery, survivors, guns and concession");
    }

    // Withhold the rest of frame two until both orders arrive. A sender driven
    // by completed reads cannot pass, even if the first read races Send().
    private static void ImmediateOrders()
    {
        var duel = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", port, token, Side.FarShore, false,
            preparedSurvey:duel.View(0).Layout.Survey);
        Wait(listener.Pending, "order probe connection");
        using var peer = listener.AcceptTcpClient();
        peer.NoDelay = true;
        peer.ReceiveTimeout = peer.SendTimeout = 2000;
        using var stream = peer.GetStream();
        using var input = new BinaryReader(stream);
        using var output = new BinaryWriter(stream);
        Require(input.ReadUInt32() == DuelWire.Version && Encoding.ASCII.GetString(input.ReadBytes(32)) == token &&
            input.ReadByte() == (byte)Side.FarShore && DuelTransport.Compatible(input, out bool gzip, out _) && gzip, "order probe hello");
        WriteOpening(output, duel.View(0));
        output.Write(DuelTransport.Report);
        Wait(() => link.Latest != null, "order probe first view");
        void Expect(Directive order)
        {
            var clock = Stopwatch.StartNew();
            Require(link.Send(order), "queue order on quiet link");
            while (true)
            {
                Wait(() => peer.Available >= DuelTransport.CommandBytes, "order waited for next view", 2);
                var received = DuelTransport.ReadCommand(input).Order;
                byte code = (byte)received.Action;
                Require(clock.ElapsedMilliseconds < 750, "order waited for heartbeat");
                if (code == DuelWire.Pulse) continue;
                int expectedX = order.Action == Maneuver.Commit ? duel.BoardAgreement : order.X;
                int expectedY = order.Action == Maneuver.Commit ? duel.ConfigRevision : order.Y;
                Require(code == (byte)order.Action && received.Unit == order.Unit && received.X == expectedX &&
                    received.Y == expectedY && received.Heading == order.Heading && received.Flags == order.Flags &&
                    received.X2 == order.X2 && received.Y2 == order.Y2,
                    "wrong order on quiet link");
                return;
            }
        }
        Expect(new Directive(Maneuver.Commit, 1));
        Expect(new Directive(Maneuver.March, 1, 6000, 4000));
        // Exercise independent transport of both exact coordinates while
        // the peer is stalled. This tests frame shape, not an accepted permit.
        Expect(new Directive(Maneuver.SiteBridge,5,RidgeMap.MaxPassages-1,-18491,0,OrderFlags.Exact,5318,-19491));
        Expect(new Directive(Maneuver.PlaceDepot, 5, -122317, -8721, 3599, OrderFlags.Direct));
        Require(!link.Send(new Directive(Maneuver.March, 1, 6000, 4000, 3600)),
            "invalid heading entered the send queue");
        Console.WriteLine("PASS independent orders during incomplete inbound view");
    }

    private sealed class DelayedStream : MemoryStream
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stream? Destination;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            if (Destination != null) await Destination.WriteAsync(buffer, cancellationToken);
            else await base.WriteAsync(buffer, cancellationToken);
        }
    }

    // Prepare the match before starting the real connection and first-frame
    // deadlines. Survey construction is independent of the inbound packet.
    private static void VolleyConnection(Duel duel, Action<Duel, DuelLink, Stream> check)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", port, token, Side.FarShore, duel.Solo,
            preparedSurvey:duel.View(0).Layout.Survey);
        Wait(listener.Pending, "volley client connection");
        using var peer = listener.AcceptTcpClient();
        peer.NoDelay = true;
        peer.ReceiveTimeout = peer.SendTimeout = 2000;
        using var stream = peer.GetStream();
        using var input = new BinaryReader(stream);
        Require(input.ReadUInt32() == DuelWire.Version && Encoding.ASCII.GetString(input.ReadBytes(32)) == token &&
            input.ReadByte() == (byte)Side.FarShore && DuelTransport.Compatible(input, out bool gzip, out _) && gzip, "volley probe hello");
        check(duel, link, stream);
    }

    private static void SubmitGuardPlan(DuelLink link, int guard, int tick)
    {
        var orders = new[] { new Directive(Maneuver.Stance,guard,(int)FirePolicy.Hold),
            new Directive(Maneuver.Reserve,0,20,10) };
        long before = link.SubmittedOrders;
        void Refuse(Directive[] rejected, int at, string reason)
        {
            Require(!link.SubmitPlan(rejected,at,out long first) && first==0 && link.SubmittedOrders==before,
                $"{reason} plan changed the submission cursor");
        }
        Refuse(orders,tick-1,"Stale");
        Refuse(new[] { orders[0], new Directive(Maneuver.Step) },tick,"Embedded admin");
        Refuse(new[] { orders[0], new Directive(Maneuver.Stop,0) },tick,"Malformed stop");
        int limit = Math.Min(link.Latest!.Layout.Scale.Profile.PlanBudget,RidgeCapacity.Command.Orders);
        Refuse(Enumerable.Repeat(orders[0],limit+1).ToArray(),tick,"Over-budget");
        Require(link.SubmitPlan(orders,tick,out long accepted) && accepted==before+1 &&
            link.SubmittedOrders==before+orders.Length+1, "Rejected plan prevented a valid retry at the same tick");
        before=link.SubmittedOrders;
        Refuse(orders,tick,"Duplicate");
    }

    // Use the real link with a paused in-range pair. The native helper
    // rematch below tests the same plan from normal (distant) starts.
    private static void PlannedVolley(Duel duel, DuelLink link, Stream stream)
    {
        var (guard, rival) = duel.PlanningGuards();
        int tick=duel.Tick;
        using var output=new BinaryWriter(stream,Encoding.ASCII,true);
        using var input=new BinaryReader(stream,Encoding.ASCII,true);
        WriteOpening(output,duel.View(0));
        Wait(()=>link.Latest?.Paused==true,"paused guard view");
        SubmitGuardPlan(link,guard,tick);
        // A trailing ordinary command is a fence. Any extra command from
        // the rejected plans will be visible before this frame.
        var fence=new Directive(Maneuver.Grid,0,RidgeGrid.Defence);
        Require(link.Send(fence),"plan fence");
        void Read(Maneuver action,int unit,int x=0,int y=0)
        {
            int pulses=0;
            Directive received;
            do { received=DuelTransport.ReadCommand(input).Order; }
            while ((byte)received.Action==DuelWire.Pulse && ++pulses<3);
            Require(received.Action==action && received.Unit==unit && received.X==x && received.Y==y &&
                !DirectiveCodec.Extended(received) && duel.Apply(0,received), $"plan wire order at {action}");
        }
        Read(Maneuver.Stance,guard,(int)FirePolicy.Hold);
        duel.Step();
        Read(Maneuver.Reserve,0,20,10);
        duel.Step();
        Require(duel.Paused && duel.Tick==tick && duel.View(0).EventSerial==0, "advance inside plan");
        Read(Maneuver.Pause,0);
        duel.Step();
        var first=duel.View(0);
        Require(!first.Paused && first.Tick==tick+1 && Actor(first,guard).Fire==FirePolicy.Hold &&
            first.KeepAlloy==20 && first.KeepRare==10 && first.Events.Length==1 &&
            first.Events[0].Source==rival && first.Events[0].Target==-1 && first.Events[0].Phase==RidgeEventPhase.Launch &&
            Actor(first,rival).Health==Actor(first,rival).Maximum, "unwanted first volley on resume");
        Read(fence.Action,fence.Unit,fence.X);
        ObserveFocusVolley(nameof(PlannedVolley),new
        {
            BeforeTick=tick,first.Tick,first.Paused,first.KeepAlloy,first.KeepRare,
            Held=Actor(first,guard).Fire.ToString(),Launches=first.Events.Length,
            Shooter=first.Events[0].Source,Target=first.Events[0].Target
        });
        Console.WriteLine("Two commands once before resume, only the opposing guard fired on the first tick.");
    }

    // The exact unread wire tail needs no copy. A caller-supplied replacement
    // must remain isolated even if the caller keeps and edits its source array.
    private static void SingleVolley(Duel duel, DuelLink link, Stream stream)
    {
        duel.Step();
        var frame = duel.View(0);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        WriteOpening(writer, frame);
        Wait(() => link.Latest != null, "single volley opening");
        var wire = link.Latest!;
        long copies = ReportRows<BattleEvent>.CopiedRows;
        var first = link.Consume();
        Require(wire.IsPublished && wire.Events.Closed && wire.Events.Length > 0 &&
            first == wire && link.Consume() == null && ReportRows<BattleEvent>.CopiedRows == copies &&
            wire.Events.SequenceEqual(frame.Events), "single volley copied, changed or redelivered");
        long copyDelta=ReportRows<BattleEvent>.CopiedRows-copies;
        var source = wire.Events.ToArray();
        var attached = wire.WithEvents(source);
        source[0] = default;
        Require(attached.IsPublished && attached.Events.Closed && attached.Units == wire.Units &&
            attached.Events != wire.Events && attached.Events.SequenceEqual(frame.Events),
            "borrowed array escaped or event attachment copied contacts");
        ObserveFocusVolley(nameof(SingleVolley),new
        {
            frame.Tick,Events=wire.Events.Length,wire.IsPublished,Closed=wire.Events.Closed,
            CopyDelta=copyDelta
        });
    }

    // Use exactly the same authority, sender, TCP client and consumer that play
    // uses. Hold back the initial write until the first volley has already aged
    // out of the local history. Then let the client skip every intermediate view.
    private static void ReliableVolley(Duel duel, DuelLink link, Stream stream)
    {
        var expected = new List<BattleEvent>();
        int victim;
        (DuelView Before, DuelView Owner, DuelView Rival, long RivalSerial) service;
        using var gate = new DelayedStream { Destination = stream };
        var writer = new DuelHost.ViewWriter();
        void Advance(int until)
        {
            while (duel.Tick < until)
            {
                int next = duel.Tick + 1;
                duel.Step();
                var frame = duel.View(0);
                Require(frame.Tick == next && frame.Winner == -1, "unexpected volley result");
                foreach (var hit in frame.Events)
                {
                    if (hit.Tick != frame.Tick) continue;
                    Require(hit.Serial == expected.Count + 1, "authority lost an event before transmission");
                    expected.Add(hit);
                }
                Require(frame.EventSerial == expected.Count, "authority serial did not include every event");
                if (!writer.Send(frame))
                    throw new InvalidOperationException($"Volley rejected at tick {frame.Tick}, serial {frame.EventSerial}, writer '{writer.Failure}'");
            }
        }
        writer.Start(gate);
        try
        {
            Require(writer.Send(duel.View(0)) && gate.Entered.Task.Wait(2000), "opening write never stalled");
            Advance(1);
            var shooters = new HashSet<int>();
            foreach (var shot in expected)
                Require(shot.Source > 0 && shot.Tick == 1 && shot.Phase==RidgeEventPhase.Launch &&
                    shot.Target==-1 && shot.Damage==0 && shot.Repaired==0 && shot.LaunchSerial==shot.Serial &&
                    shooters.Add(shot.Source),"duplicate, hidden or premature first volley");
            victim=duel.View(0).Units.Single(c=>c.Kind==Hull.Patrol && c.Health==1).Id;
            Require(shooters.Count==70 && shooters.Contains(victim),"lost a simultaneous Guard launch");
            Advance(duel.Config.RepairTicks - 1);
            var before = duel.View(0);
            long rivalSerial = duel.View(1).EventSerial;
            Advance(duel.Config.RepairTicks);
            // Freeze both perspectives at the service tick. Independent codec
            // probes rebuild the survey and must run outside the stalled write.
            service = (before, duel.View(0), duel.View(1), rivalSerial);
            Advance(62);
            Require(expected.Any(hit=>hit.Lethal && hit.Phase==RidgeEventPhase.Impact && hit.Tick>1 &&
                hit.Target==victim && hit.LaunchSerial>0 && hit.Source==-1) &&
                !duel.View(0).Units.Exists(c=>c.Id==victim),"missing delayed lethal impact");
            int firstBatch = expected.Count;
            Require(firstBatch > duel.View(0).Events.Length && link.Latest == null &&
                !duel.View(0).Events.Exists(e => e.Serial == 1), "stall failed to outlast local history");
            gate.Release.TrySetResult();
            Wait(() => link.Latest?.Tick == 62, "reader did not reach replacement snapshot");
            Require(link.Latest!.EventSerial == firstBatch, "first network batch was truncated");
            Advance(92);
            Wait(() => link.Latest?.Tick == 92, "reader did not receive subsequent volley");
            Require(expected.Count > firstBatch && duel.Apply(1, new Directive(Maneuver.Concede)) &&
                writer.Send(duel.View(0)), "missing final state after volley");
        }
        finally
        {
            gate.Release.TrySetResult();
            writer.Complete();
        }
        Wait(() => link.Closed, "volley stream did not close");
        var wire = link.Latest!;
        long cursor = wire.EffectsThrough;
        long copies = ReportRows<BattleEvent>.CopiedRows;
        var delivered = link.Consume() ?? throw new InvalidOperationException("terminal frame lost");
        Require(wire.IsPublished && delivered.IsPublished && delivered.Events.Closed &&
            delivered != wire && delivered.Units == wire.Units && wire == link.Latest &&
            wire.Events.Length == 0 && wire.EffectsThrough == cursor &&
            ReportRows<BattleEvent>.CopiedRows - copies == delivered.Events.Length,
            "event aggregation edited the baseline, copied contacts or recopied an unread batch");
        PrivateView(delivered);
        int retired = expected.FindLastIndex(e=>delivered.Tick-e.Tick>=BattleEvent.NetworkTicks)+1;
        Require(retired>0 && retired<expected.Count && delivered.EffectsThrough==retired &&
            delivered.Winner == 0 && delivered.Tick == 92 && delivered.Events.Length == expected.Count-retired &&
            delivered.EventSerial == expected.Count, "lost final view or wrong event expiry");
        var final = duel.View(0);
        Require(final.Stock==delivered.Stock && final.Units.Length==delivered.Units.Length &&
            final.Units.All(actor=>Actor(delivered,actor.Id).Health==actor.Health) &&
            !delivered.Units.Exists(c=>c.Id==victim), "lost repair charge, health or destruction");
        for (int i = retired; i < expected.Count; i++)
        {
            var a = expected[i];
            var b = delivered.Events[i-retired];
            Require(a.Equals(b),
                $"event {i + 1} was changed, dropped or delivered out of order");
        }
        int repairs = delivered.Events.FindAll(e => e.Repaired > 0).Length;
        Require(expected.FindAll(e=>e.Repaired>0).Count==1 &&
            repairs==expected.GetRange(retired,expected.Count-retired).FindAll(e=>e.Repaired>0).Count,
            "paid service missing or replayed across skipped snapshots");
        Require(link.Consume() == null, "consumer replayed an unchanged terminal batch");
        RepairFrame(service.Before, service.Owner, service.Rival, service.RivalSerial);
        ObserveFocusVolley(nameof(ReliableVolley),new
        {
            delivered.Tick,delivered.Winner,delivered.EventSerial,delivered.EffectsThrough,
            Delivered=delivered.Events.Length,Repairs=expected.Count(e=>e.Repaired>0)
        });
        Console.WriteLine($"PASS 70 simultaneous shooters, destruction and paid repair preserved, {retired} cues expired, {delivered.Events.Length} delivered once");
    }

    // Synthetic snapshots share passage arrays with the source report.
    // Stamp current observations without advancing hidden memories.
    private static void StampPacket(DuelView view, int tick)
    {
        view.Tick = tick;
        view.Passages = view.Passages.ToArray();
        for (int i = 0; i < view.Passages.Length; ++i)
            if (view.Passages[i].Seen)
            {
                var passage=view.Passages[i];
                passage.LastSeen=tick;
                view.Passages[i]=passage;
            }
    }

    // Repeat a recorded first volley with fresh serials to hit the transport
    // boundary exactly, independent of fire rate or which actors survive.
    // Count the first write against the backlog even while it is in flight.
    private static void EventOverflow(Duel duel, DuelLink link, Stream stream, bool server)
    {
        duel.Step();
        var first = duel.View(0);
        int serial = 0, tick = 0;
        DuelView Batch(int count)
        {
            var view = first.WithEvents(new BattleEvent[count]);
            StampPacket(view, ++tick);
            for (int i = 0; i < count; i++)
            {
                var hit = first.Events[i % first.Events.Length];
                hit.Tick = tick;
                hit.Serial = ++serial;
                hit.LaunchSerial = hit.Serial;
                view.Events[i] = hit;
            }
            view.EventSerial = serial;
            return view;
        }
        using var gate = new DelayedStream { Destination = stream };
        var writer = new DuelHost.ViewWriter();
        writer.Start(gate);
        try
        {
            Require(first.Events.Length == 70 && first.Events.All(e=>e.Phase==RidgeEventPhase.Launch) &&
                writer.Send(Batch(first.Events.Length)) &&
                gate.Entered.Task.Wait(2000), "overflow probe did not block its first volley");
            // Reserve ticks for the last slot and its overflow. Repeating a small
            // volley once per tick at wider capacities would test age expiry
            // before reaching either the writer's or the reader's count limit.
            int fillTicks = BattleEvent.NetworkTicks - tick - 2;
            int fill = Math.Max(first.Events.Length, (BattleEvent.NetworkLimit - 1 - serial + fillTicks - 1) / fillTicks);
            Require(fill <= BattleEvent.HistoryLimit, "overflow probe cannot fill the backlog inside a cue lifetime");
            while (serial < BattleEvent.NetworkLimit - 1)
                Require(writer.Send(Batch(Math.Min(fill, BattleEvent.NetworkLimit - 1 - serial))),
                    "sender rejected a batch within its advertised capacity");
            Require(serial == BattleEvent.NetworkLimit-1 && writer.Send(Batch(1)) &&
                serial == BattleEvent.NetworkLimit, "last event slot lost");
            var extra = Batch(1);
            Require(tick <= BattleEvent.NetworkTicks, "overflow probe expired its first volley by age");
            extra.Winner = 0;
            if (!server)
            {
                gate.Release.TrySetResult();
                Wait(() => link.Latest?.EventSerial == BattleEvent.NetworkLimit, "inbox rejected its last valid event");
            }
            Require(!link.Closed && writer.Send(extra), "lost winner on effect overflow");
        }
        finally
        {
            gate.Release.TrySetResult();
            writer.Complete();
        }
        Wait(() => link.Closed, "missing terminal frame after overflow");
        Require(link.Status == "Match complete", $"wrong combat overflow result: {link.Status}");
        var saved = link.Consume() ?? throw new InvalidOperationException("lost final snapshot");
        PrivateView(saved);
        Require(saved.IsPublished && saved.Events.Closed && saved.Units == link.Latest!.Units &&
            saved.EventSerial==BattleEvent.NetworkLimit+1 && saved.EffectsThrough==1 &&
            saved.Events.Length==BattleEvent.NetworkLimit && saved.Events[0].Serial==2 &&
            saved.Winner==0 && link.Consume()==null, "overflow lost terminal state or replayed an expired event");
        ObserveFocusVolley(server ? "EventOverflow/server" : "EventOverflow/client",new
        {
            Server=server,AuthorityTick=first.Tick,Launches=first.Events.Length,saved.Tick,saved.Winner,
            saved.EventSerial,saved.EffectsThrough,Retained=saved.Events.Length
        });
        Console.WriteLine($"PASS {(server ? "sender" : "client")} pressure at {BattleEvent.NetworkLimit+1}, oldest cue retired and winner delivered once");
    }

    // Hold the production writer inside its first write. All subsequent
    // snapshots, including the result, arrive before the stream can drain.
    private static void BoundedWriter()
    {
        using var stream = new DelayedStream();
        var writer = new DuelHost.ViewWriter();
        var duel = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians);
        writer.Start(stream);
        try
        {
            Require(writer.Send(duel.View(1)) && stream.Entered.Task.Wait(2000), "first write never blocked");
            var ready = new Directive(Maneuver.Commit, 1);
            Require(duel.Apply(0, ready) && duel.Apply(1, ready), "writer readiness");
            for (int i = 0; i < 2701; i++)
            {
                duel.Step();
                Require(writer.Send(duel.View(1)), "blocked writer refused replacement");
            }
            Require(duel.Tick == 2701 && duel.Winner == -1 && duel.View(1).Stock > 60,
                "old relay time or score limit ended an idle match");
            Require(duel.Apply(0, new Directive(Maneuver.Concede)) && writer.Send(duel.View(1)),
                "blocked writer refused result");
            Require(stream.Length == 0, "write bypassed stall");
        }
        finally
        {
            stream.Release.TrySetResult();
            writer.Complete();
        }
        stream.Position = 0;
        using var input = new BinaryReader(stream);
        var reports = new DuelTransport.Receiver();
        Require(input.ReadByte() == DuelTransport.Report, "missing in-flight view");
        var first = reports.Read(input, null, out _);
        Require(first.Tick == 0 && first.Winner == -1 && input.ReadByte() == DuelTransport.Report, "damaged first view");
        var final = reports.Read(input, first, out _);
        Require(final.Tick == 2701 && final.Winner == 1 && final.Stock == first.Stock &&
            stream.Position == stream.Length,
            "expected only the in-flight view and latest result");
        ObserveFocusVolley(nameof(BoundedWriter),new
        {
            OpeningTick=first.Tick,final.Tick,final.Winner,OpeningStock=first.Stock,final.Stock
        });
        Console.WriteLine("PASS no idle relay deadline or income, bounded production writer drained only first and result");
    }

    // The host draws terrain and occupancy independently. Keep a real two-metre
    // Guard march while the guest is stalled, even on a blocked eastern flank.
    private static (Contact Guard,Directive March) StallMarch(DuelView view)
    {
        var map = view.Layout;
        const int stride = 2000, bearings = 16;
        foreach (var guard in view.Units)
        {
            if (guard.Seat != view.Seat || guard.Kind != Hull.Patrol) continue;
            for (int i = 0; i < bearings; i++)
            {
                var axis = RidgeHeading.At(i * RidgeHeading.Turn / bearings);
                int x = guard.X + (int)Math.Round(stride * axis.Cos);
                int y = guard.Y + (int)Math.Round(stride * axis.Sin);
                if (map.Blocked(x, y) || !RidgeConvoy.Fits(map, guard.Kind, x, y) ||
                    !RidgeConvoy.Clear(map, guard.Kind, guard.X, guard.Y, x, y) ||
                    view.Units.Exists(c => c.Id != guard.Id && RidgeStats.Mobile(c.Kind) &&
                        RidgeFleet.Obstructs(c.X, c.Y, guard.X, guard.Y, x, y, map.Scale.Gap(guard.Kind, c.Kind)))) continue;
                return (guard, new Directive(Maneuver.March, guard.Id, x, y));
            }
        }
        throw new InvalidOperationException($"No clear Guard stride on {map.Code}, seat {view.Seat}, pad {view.HomePad}");
    }

    private static bool StallProgress(Contact start, Directive march, DuelView view)
    {
        var now = Actor(view, start.Id);
        long dx = march.X - start.X, dy = march.Y - start.Y;
        return (now.TargetX, now.TargetY) == (march.X, march.Y) &&
            (now.X - start.X) * dx + (now.Y - start.Y) * dy > 0;
    }

    // A paused application reader can still have a growing TCP receive window.
    // Check progress and recovery here. BoundedWriter forces actual pressure.
    private static void StalledReader(string exe)
    {
        using var host = new DuelSession(exe, Side.FarShore, Arena.Ridge, false, "127.0.0.1");
        WaitForLobby(host, "stall lobby");
        var active = host.Link!;
        string[] invite = host.Invite.Split('/');
        // DUL4 expects a fixed roster and DUL5 cannot interpret repairs.
        // An otherwise valid invite must leave the guest seat available.
        foreach (uint version in new[]
        {
            0x334C5544u, 0x344C5544u, 0x354C5544u, 0x364C5544u, 0x374C5544u, 0x384C5544u, 0x394C5544u,
            0x30314C44u, 0x31314C44u, 0x32314C44u, 0x33314C44u, 0x34314C44u,
            0x35314C44u, 0x36314C44u, 0x37314C44u, 0x38314C44u, 0x39314C44u,
            0x30324C44u, 0x31324C44u, 0x32324C44u, 0x33324C44u, 0x34324C44u,
            0x35324C44u, 0x36324C44u, 0x37324C44u, 0x38324C44u, 0x39324C44u, 0x30334C44u, 0x31334C44u, 0x32334C44u, 0x33334C44u, 0x34334C44u, 0x35334C44u, 0x36334C44u, 0x37334C44u, 0x38334C44u, 0x39334C44u, 0x30344C44u, 0x31344C44u, 0x32344C44u, 0x33344C44u, 0x34344C44u, 0x35344C44u
        })
        using (var old = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = 2000 })
        {
            old.Connect(IPAddress.Loopback, int.Parse(invite[3]));
            using var hello = new BinaryWriter(old.GetStream());
            hello.Write(version);
            hello.Write(Encoding.ASCII.GetBytes(invite[4]));
            hello.Write((byte)Side.Custodians);
            Require(old.GetStream().ReadByte() == DuelWire.Denied, $"legacy guest {version:X8} accepted");
        }
        foreach(int survey in new[]{RidgeMap.Version-1,RidgeMap.Version+1})
        {
            using var incompatible=new TcpClient(AddressFamily.InterNetwork) {ReceiveTimeout=2000};
            incompatible.Connect(IPAddress.Loopback,int.Parse(invite[3]));
            using var hello=new BinaryWriter(incompatible.GetStream());
            hello.Write(DuelWire.Version);
            hello.Write(Encoding.ASCII.GetBytes(invite[4]));
            hello.Write((byte)Side.Custodians);
            using var bytes=new MemoryStream();
            using var offer=new BinaryWriter(bytes);
            DuelTransport.WriteCapabilities(offer,true);
            var values=bytes.ToArray();
            const int terrain=5*sizeof(int);
            Require(BitConverter.ToInt32(values,terrain)==RidgeMap.Version,"missing terrain capability");
            BitConverter.GetBytes(survey).CopyTo(values,terrain);
            hello.Write(values);
            Require(incompatible.GetStream().ReadByte()==DuelWire.Denied,$"survey v{survey} admitted");
        }
        using var guest = new TcpClient(AddressFamily.InterNetwork)
        {
            ReceiveBufferSize = 1024, ReceiveTimeout = 2000, SendTimeout = 2000, NoDelay = true
        };
        guest.Connect(IPAddress.Loopback, int.Parse(invite[3]));
        using var stream = guest.GetStream();
        using var input = new BinaryReader(stream);
        using var output = new BinaryWriter(stream);
        output.Write(DuelWire.Version);
        output.Write(Encoding.ASCII.GetBytes(invite[4]));
        output.Write((byte)Side.Custodians);
        DuelTransport.WriteCapabilities(output);
        var budget = new DuelLink.FrameDeadline(guest.Close);
        using var reports = new DuelTransport.Receiver(deadline:budget);
        long sequence = 0;
        DuelView? previousFrame = null;
        var decisions = new Dictionary<long, RidgeOrderResult>();
        DuelView ReadGuest()
        {
            byte type = input.ReadByte();
            while (budget.AcceptPrelude(type, previousFrame == null))
                type = input.ReadByte();
            Require(type == DuelTransport.Report, "stall guest frame type");
            if (previousFrame == null) budget.BeginOpeningReport();
            var view = reports.Read(input, previousFrame, out var replies);
            Require(view.Seat == 1 && view.Map == Arena.Ridge && !view.Solo, "stall guest seat");
            foreach (var (number, result) in replies)
                if (number > 0) decisions.Add(number, result);
            previousFrame = view;
            return view;
        }
        long Order(Directive d)
        {
            DuelTransport.WriteCommand(output, reports.Epoch, ++sequence, d);
            return sequence;
        }
        var first=Task.Run(() =>
        {
            using(budget)
            {
                var initial=ReadGuest();
                budget.NextFrame();
                return initial;
            }
        });
        var local=Task.Run(()=>WaitForOpenings("stall host opening",active));
        ReadOpening(Task.WhenAll(first,local),output);
        var opening=first.Result;
        DuelTransport.WriteCommand(output,reports.Epoch,0,new Directive((Maneuver)DuelWire.Pulse));
        Require(opening.Tick == 0 && opening.Layout.Scale.PhysicalRevision == RidgeScale.Default.PhysicalRevision &&
            opening.GuardSpeedMmPerSecond == Duel.GuardProjectileSpeed.Initial && opening.Config.Equals(RidgeConfig.Standard) &&
            opening.Stock == RidgeConfig.Standard.StartAlloy, "default Ridge match inherited another session");
        Require(active.Send(new Directive(Maneuver.Commit, 1)), "stall host ready");
        Wait(() => active.Latest!.Plan == 1, "stall host did not acknowledge own rules");
        Order(new Directive(Maneuver.Commit, 1, opening.Layout.Agreement(opening.Config) ^ 1, opening.ConfigRevision));
        Order(new Directive(Maneuver.Commit, 1, opening.Layout.Agreement(opening.Config), opening.ConfigRevision + 1));
        for (int i = 0; i < 4; i++)
        {
            var prior = active.Latest;
            Wait(() => !ReferenceEquals(prior, active.Latest), "no snapshots after stale commitment");
            Require(active.Latest!.Tick == 0, "stale configuration hash or revision committed the guest");
        }
        Order(new Directive(Maneuver.Commit, 1, opening.Layout.Agreement(opening.Config), opening.ConfigRevision));
        Wait(() => active.Latest!.Tick > 0, "stall start");
        // Bypass the convenience client's refusal. The process must enforce
        // its own PvP policy and still apply the legal order that follows.
        // The guest sees only its own deployment. A fixed muster point can
        // lie inside an obstacle on a fresh chart. Do not read another frame.
        var rally = StallMarch(opening).March;
        long pause = Order(new Directive(Maneuver.Pause, 1));
        long tune = Order(new Directive(Maneuver.Tune, 8, 150, 0));
        long step = Order(new Directive(Maneuver.Step));
        long rallyOrder = Order(new Directive(Maneuver.Rally, Headquarters(opening).Id, rally.X, rally.Y));
        int start = active.Latest!.Tick;
        Wait(() => active.Latest!.Tick >= start + 75, "simulation blocked by stalled reader", 4);
        var live = active.Latest!;
        var (mover, march) = StallMarch(live);
        var hq = Headquarters(live);
        Require(!RidgeConvoy.Fits(live.Layout, mover.Kind, hq.X, hq.Y), "Missing occupied HQ");
        Refused(active, new Directive(Maneuver.March, mover.Id, hq.X, hq.Y));
        int issued = active.Latest!.Tick;
        Require(active.Send(march, out long sent), "order during stall");
        bool accepted = false;
        Wait(() =>
        {
            while (!accepted && active.TryReadReceipt(out var reply))
            {
                if (reply.Sequence < sent) continue;
                Require(reply.Sequence == sent && reply.Order.Equals(march) &&
                    reply.Result.Stage == RidgeOrderStage.Accepted,
                    $"Stalled reader on {live.Layout.Code}, Guard {mover.Id} to {(march.X,march.Y)}: {reply.Result.Stage} {reply.Result.Reason}");
                accepted = true;
            }
            var now = active.Latest!;
            return accepted && now.Tick >= issued + 15 && StallProgress(mover, march, now);
        }, $"movement stalled on {live.Layout.Code} at tick {issued}, Guard {mover.Id} to {(march.X,march.Y)}", 2);
        Require(active.Send(new Directive(Maneuver.Concede)), "concede during stall");
        Wait(() => active.Latest!.Winner == 1, "active result blocked by stalled reader", 2);
        var result = active.Latest!;

        int previous = 0;
        DuelView last;
        do
        {
            last = ReadGuest();
            Require(last.Tick >= previous && last.Tick <= result.Tick, "guest tick out of order");
            previous = last.Tick;
        } while (last.Winner < 0);
        RidgePair(result, last);
        foreach (long number in new[] { pause, tune, step })
            Require(decisions.TryGetValue(number, out var admin) && admin.Stage == RidgeOrderStage.Refused,
                $"Missing refusal of guest admin order {number}");
        Require(!last.Paused && last.ConfigRevision == opening.ConfigRevision && last.Config.Equals(RidgeConfig.Standard),
            "Guest admin changed the live match");
        var baseSite = Headquarters(last);
        Require(decisions.TryGetValue(rallyOrder, out var response) && response.Stage == RidgeOrderStage.Accepted &&
            response.Unit == baseSite.Id && baseSite.HasRally && (baseSite.RallyX, baseSite.RallyY) == (rally.X, rally.Y),
            $"Guest rally on {last.Layout.Code} at {(rally.X,rally.Y)}: {response.Stage} {response.Reason}");
        Scenario.ObserveOutcome(nameof(StalledReader),new
        {
            Issued=issued,result.Tick,PeerTick=last.Tick,result.Winner,PeerWinner=last.Winner,Guard=mover.Id,Accepted=accepted
        },"RIDGE_FOCUS.NetworkChecks.Run.StalledReader");
        Console.WriteLine($"PASS legacy, stale readiness and guest admin denied, stalled reader, shared result at {last.Tick}");
    }

    private static void RidgeRematch(string exe)
    {
        // Cancel before Poll, then abandon an open lobby. The next server
        // must remain usable while both old sessions retire.
        var starting = new DuelSession(exe, Side.FarShore, Arena.Ridge, false, "127.0.0.1");
        var first = Task.Run(starting.Dispose);
        var waiting = new DuelSession(exe, Side.FarShore, Arena.Ridge, false, "127.0.0.1");
        try
        {
            WaitForLobby(waiting, "pending Ridge lobby");
        }
        catch { waiting.Dispose(); throw; }
        var second = Task.Run(waiting.Dispose);
        using var next = new DuelSession(exe, Side.FarShore, Arena.Ridge, true, "127.0.0.1");
        WaitForHost(next, link => link.Latest != null, "Ridge rematch ready");
        Task.WhenAll(first, second).GetAwaiter().GetResult();
        Require(starting.RetirementWarning=="" && waiting.RetirementWarning=="" &&
            starting.HostExit is (ServerProcess.Exit.Exited or ServerProcess.Exit.Escalated) &&
            waiting.HostExit is (ServerProcess.Exit.Exited or ServerProcess.Exit.Escalated),
            "Abandoned startup or lobby reported a lost recording");
        var link = next.Link!;
        var initial = link.Latest!;
        Require(waiting.Link!.Closed && next.Invite.Length == 0 && initial.Solo && !initial.Paused &&
            initial.Tick == 0 && initial.Own == Side.FarShore && initial.FactionOf(PairedOpponent(initial)) == Side.Custodians &&
            initial.Layout.FreePlacement && initial.Layout.Expanded && initial.Layout.Rich &&
            initial.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
            initial.Config.Equals(RidgeConfig.Standard) && initial.ConfigRevision == 0 &&
            link.Send(new Directive(Maneuver.Commit, 1)), "Ridge rematch ownership or defaults");
        Wait(() => link.Latest!.Tick > 0, "Ridge AI did not commit");
        Require(link.Send(new Directive(Maneuver.Tune, 102, 1)), "live site edit");
        Wait(() => link.Latest!.ConfigRevision == 1 && link.Latest.Tick > 2, "live edit acknowledgement");
        var running=link.Latest!;
        Require(!running.Paused && running.Config.Fronts(false)==1 &&
            running.Layout.Active(running.Config,1)!=running.Layout.Active(running.Config,6) &&
            running.TryProspect(1,out _)!=running.TryProspect(6,out _), "real-time density change");
        Require(link.Send(new Directive(Maneuver.Pause, 1)),
            "solo pause");
        Wait(() => link.Latest!.Paused, "solo pause acknowledgement");
        var frozen = link.Latest!;
        Require(frozen.ConfigRevision == 1 && frozen.Config.Equals(running.Config),
            "lost live density on pause");
        Require(link.Send(new Directive(Maneuver.Tune, 8, 150, 1)), "solo health edit");
        Wait(() => link.Latest!.ConfigRevision == 2, "solo edit acknowledgement");
        var edited = link.Latest!;
        Require(edited.Tick == frozen.Tick && edited.Paused && edited.Config.HealthPercent == 150 &&
            Headquarters(edited).Maximum == RidgeStats.Hits(Hull.Base) * 3 / 2 &&
            Headquarters(edited).Health == Headquarters(edited).Maximum,
            "solo tuning did not change the actual actor while paused");
        Require(link.Send(new Directive(Maneuver.Tune, 8, 100, 0)) &&
            link.Send(new Directive(Maneuver.Tune, 0, 300, 2)) &&
            link.Send(new Directive(Maneuver.Step)), "solo step or stale revision submissions");
        Wait(() => link.Latest!.Tick > frozen.Tick, "single step acknowledgement");
        var stepped = link.Latest!;
        Wait(() => !ReferenceEquals(stepped, link.Latest), "no post-step snapshot");
        var held = link.Latest!;
        Require(held.Tick == frozen.Tick + 1 && held.Paused && held.ConfigRevision == 2 &&
            held.Config.Equals(edited.Config) && held.Stock == frozen.Stock, "step advanced twice or stale edit applied");
        int guard=Opening(held,6).Id;
        Require(Actor(held,guard).Fire==FirePolicy.Free && held.KeepAlloy==0 && held.KeepRare==0,
            "solo rematch inherited a plan");
        int field=0;
        while(field<RidgeConfig.Count && RidgeConfig.Setting(field).Key!="Patrol.speedMm") ++field;
        Require(field<RidgeConfig.Count &&
            link.Send(new Directive(Maneuver.TuneActor,guard,RidgeScope.Pack(field,600),2)),
            "solo personal speed");
        Wait(()=>link.Latest!.ConfigRevision==3,"personal edit receipt");
        var scoped=link.Latest!;
        Require(Actor(scoped,guard).Speed==600 && Actor(scoped,guard).ActorStats?[field]==600 &&
            scoped.Config.Equals(held.Config) && scoped.FutureStats[field]==held.Config[field] &&
            link.Send(new Directive(Maneuver.TuneFuture,field,800,3)),"personal scope or send");
        Wait(()=>link.Latest!.ConfigRevision==4,"future edit receipt");
        var future=link.Latest!;
        Require(future.Paused && future.Tick==held.Tick && Actor(future,guard).Speed==600 &&
            future.FutureStats[field]==800 && future.Config.Equals(held.Config) &&
            link.Send(new Directive(Maneuver.Tune,field,held.Config[field],4)),"future quote leaked");
        Wait(()=>link.Latest!.ConfigRevision==5,"type reset receipt");
        var reset=link.Latest!;
        Require(reset.FutureStats[field]==held.Config[field] && reset.Tick==held.Tick &&
            Actor(reset,guard).Speed==Actor(held,guard).Speed,"helper type reset lost");
        Console.WriteLine("PASS on-wire inspector edits at a frozen tick, personal 600, future 800, same-price type reset");
        SubmitGuardPlan(link,guard,held.Tick);
        Wait(() =>
        {
            var current=link.Latest!;
            if (current.Paused) return false;
            Require(current.KeepAlloy==20 && current.KeepRare==10 && Actor(current,guard).Fire==FirePolicy.Hold,
                "native helper resumed before both orders");
            return current.Tick>=held.Tick+2;
        }, "solo plan resume");
        Require(!link.SubmitPlan(Array.Empty<Directive>(),link.Latest!.Tick), "plan accepted during play");
        Require(link.Send(new Directive(Maneuver.Concede)), "Ridge rematch end");
        Wait(() => link.Closed, "Ridge rematch closure");
        Require(link.Latest!.Winner == 1, "Ridge closure hid the final result");
        var final=link.Latest!;
        Scenario.ObserveOutcome(nameof(RidgeRematch),new
        {
            initial.Solo,FrozenTick=frozen.Tick,StepTick=held.Tick,reset.ConfigRevision,final.Tick,final.Winner
        },"RIDGE_FOCUS.NetworkChecks.Run.RidgeRematch");
        Console.WriteLine("PASS startup/lobby cancel, AI rematch, live pause, edit, revision lock, step and queued plan before resume");
    }

    private static DuelView RoundTrip(DuelView source, Action<BinaryWriter>? corrupt = null, DuelView? previous = null,
        RidgeMap? preparedSurvey = null)
    {
        using var bytes = new MemoryStream();
        using var output = new BinaryWriter(bytes, Encoding.UTF8, true);
        DuelWire.WriteView(output, source);
        corrupt?.Invoke(output);
        output.Flush();
        bytes.Position = 0;
        using var input = new BinaryReader(bytes);
        Require(input.ReadByte() == DuelWire.Playing, "missing view marker");
        var result = DuelWire.ReadView(input, previous, source.Layout.Scale, preparedSurvey);
        Require(bytes.Position == bytes.Length, "trailing data in seat report");
        return result;
    }

    private static void Invalid(DuelView source, string message, Action<BinaryWriter>? corrupt = null,
        DuelView? previous = null, RidgeMap? preparedSurvey = null)
    {
        try { RoundTrip(source, corrupt, previous, preparedSurvey); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void RepairFrame(DuelView before, DuelView owner, DuelView rival, long rivalSerial)
    {
        var mine = RoundTrip(owner);
        var theirs = RoundTrip(rival);
        RidgePair(mine, theirs);
        var repairs = mine.Events.FindAll(e => e.Repaired > 0);
        Require(repairs.Length == 1 && repairs[0].Repaired == 7 && repairs[0].Tick == mine.Tick &&
            repairs[0].Damage == 0 && !repairs[0].Lethal, "missing, mixed or overfilled repair");
        var patch = repairs[0];
        var worker = Actor(mine, patch.Source);
        var patient = Actor(mine, patch.Target);
        Require(worker.Seat == mine.Seat && worker.Kind == Hull.Worker && patient.Seat == mine.Seat &&
            worker.Id != patient.Id && Actor(before, worker.Id).RepairId == patient.Id &&
            patient.Health == patient.Maximum && patient.Health - Actor(before, patient.Id).Health == patch.Repaired &&
            before.Stock - mine.Stock == mine.Config.RepairCost &&
            (patch.X, patch.Y, patch.TX, patch.TY) == (worker.X, worker.Y, patient.X, patient.Y),
            "repair event disagrees with the authorized work, cost, endpoints or actual recovery");
        Require(Actor(theirs, worker.Id).RepairId == -1 && Actor(theirs, patient.Id).Health == patient.Health &&
            !theirs.Events.Exists(e => e.Repaired != 0) &&
            theirs.EventSerial == rivalSerial + theirs.Events.FindAll(e => e.Tick == theirs.Tick).Length,
            "rival saw private service details or a hidden event serial gap");

        // Exercise the read validator independently, after the encoder has
        // accepted the genuine frame. The damage triple precedes outcome,
        // phase, launch serial and the two endpoint elevations.
        const int throughTail=4*sizeof(int)+3*sizeof(byte)+sizeof(long);
        var single = owner.WithEvents(new[] { patch });
        single.EventSerial = patch.Serial;
        foreach (var bad in new[] { (1, false, 7), (0, true, 7), (0, false, 0), (0, false, -1), (0, false, 101) })
        {
            var mixed = patch;
            (mixed.Damage, mixed.Lethal, mixed.Repaired) = bad;
            Invalid(single.WithEvents(new[] { mixed }), "invalid repair accepted by codec");
            Invalid(single, "invalid repair accepted by seat report reader", output =>
            {
                output.BaseStream.Seek(-throughTail, SeekOrigin.End);
                output.Write(mixed.Damage);
                output.Write(mixed.Lethal);
                output.Write(mixed.Repaired);
            });
        }
        { var updatedRow=single.Events[0]; updatedRow.Source = -1; single.Events[0]=updatedRow; }
        { var updatedRow=single.Events[0]; updatedRow.X = patch.TX; single.Events[0]=updatedRow; }
        { var updatedRow=single.Events[0]; updatedRow.Y = patch.TY; single.Events[0]=updatedRow; }
        Invalid(single, "anonymous repair accepted");
        Console.WriteLine($"PASS {WireLabel} owner-only service, visible recovery, exact charge and malformed repair refusals");
    }

    // Exercise the production codec independently of pathfinding. The late
    // snapshot contains two survivors in reverse seat order, and a retained
    // impact whose shooter and victim are both absent from the new roster.
    private static void SparseRoster()
    {
        var duel = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians);
        var view = duel.View(0);
        var sites = view.Layout.Structures;
        Require(view.Config.Fog && sites.Length == 1 && sites[0].Seat == view.Seat &&
            sites[0].Id == Headquarters(view).Id, "missing private headquarters footprint");
        const int guard = RidgeLayout.SlotCount + 1;
        var mine = Opening(view, guard);
        var rival = Opening(duel.View(1), guard);
        mine.Id = 201;
        rival.Id = 204;
        var lane=FiringLane(view.Layout,Hull.Patrol,3000);
        (mine.X,mine.Y)=lane.West;
        (rival.X,rival.Y)=lane.East;
        mine.AttackId = rival.Id;
        rival.AttackId = mine.Id;
        mine.State = rival.State = Work.Attack;
        StampPacket(view, 4000);
        view.Units = new[] { rival, mine };
        var impact = new BattleEvent
        {
            Serial = 117, Tick = 3996, Source = -1, Target = 199, Damage = 7, Lethal = true, Outcome = RidgeImpactOutcome.Hull,
            X = mine.X, TX = mine.X, Y = mine.Y, TY = mine.Y
        };
        view.EventSerial = impact.Serial;
        view.Events = new[] { impact };
        // Removing the headquarters contact must also remove its footprint.
        // Only foreign sites can remain as last-seen obstacles under fog.
        Invalid(view, "accepted an owner-only building memory",
            _ => throw new InvalidOperationException("wrote a retired private headquarters"));
        view.Layout = view.Layout.WithSites(Array.Empty<RidgeSite>(), view.Layout.Supports);
        var copy = RoundTrip(view);
        PrivateView(copy);
        Require(copy.Units.Length == view.Units.Length && copy.Layout.Structures.Length == 0,
            "sparse report restored a destroyed headquarters");
        Require(Actor(copy, mine.Id).AttackId == rival.Id && Actor(copy, rival.Id).AttackId == -1 &&
            copy.Events.Length == 1 && copy.Events[0].Lethal && copy.Events[0].Target == 199 &&
            copy.Events[0].Serial == 117 && copy.Events[0].Source == -1, "sparse IDs or retained impact lost");
        { var updatedRow=view.Events[0]; updatedRow.X++; view.Events[0]=updatedRow; }
        Invalid(view, "redacted shooter exposed a source position");
        { var updatedRow=view.Events[0]; updatedRow.X--; view.Events[0]=updatedRow; }
        { var updatedRow=view.Events[0]; updatedRow.Tick = view.Tick - BattleEvent.NetworkTicks; view.Events[0]=updatedRow; }
        Invalid(view, "expired impact accepted");
        view.Events = Array.Empty<BattleEvent>();
        view.EventSerial = 0;
        rival.Id = mine.Id;
        Invalid(view, "duplicate contact identity accepted");
        Console.WriteLine($"PASS {WireLabel} sparse identities, rejected own building memory, private targets, retained impacts and malformed frames");
    }

    private static void InvalidLaunch(string exe, string mode, string map, string? encoded = null)
    {
        // Probe the helper directly. Bad arguments must fail before a socket is offered.
        var info = new ProcessStartInfo
        {
            FileName = exe, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { mode, "127.0.0.1", "0", Guid.NewGuid().ToString("N"), map }
        };
        if (encoded != null) info.ArgumentList.Add(encoded);
        using var helper = Process.Start(info) ?? throw new IOException("invalid-launch probe did not start");
        try
        {
            Require(helper.WaitForExit(5000) && helper.ExitCode == 2 &&
                !helper.StandardOutput.ReadToEnd().Contains("READY ", StringComparison.Ordinal),
                $"helper accepted invalid {mode} map {map} or rules before READY");
        }
        finally
        {
            if (!helper.HasExited)
            {
                helper.Kill();
                Require(helper.WaitForExit(2000), "invalid-launch helper did not stop");
            }
        }
    }

    // Corrupt an already encoded position so the reader's checks are
    // exercised independently of outgoing validation.
    private const int MapOffset=sizeof(byte)+5*sizeof(int);
    private const int ContactsOffset=MapOffset+sizeof(byte);
    // The count, aim revision, ASCII geometry digest and startup speed
    // precede every directory. The independent hello check fixes this width.
    private const int GeometryBytes=64;
    private const int DirectoryOffset=ContactsOffset+3*sizeof(int)+GeometryBytes;
    private const int MasksOffset=DirectoryOffset+sizeof(int)+sizeof(byte);
    private const int IdentityBytes=3*sizeof(byte);
    private const int IdentitiesOffset=MasksOffset+5*sizeof(int);

    // The parser validates a signed slot against the receiver's actual survey.
    // Expected bytes below are built independently of the production codec.
    internal static void CrossingOperationBounds()
    {
        static byte[] Field(int id)
        {
            var bytes=new byte[sizeof(int)];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes,id);
            return bytes;
        }
        static byte[] Encode(int count,int id)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            DuelWire.WriteSpanId(writer,count,id);
            return bytes.ToArray();
        }
        static int Decode(int count,byte[] code)
        {
            using var input=new BinaryReader(new MemoryStream(code,false));
            int id=DuelWire.ReadSpanId(input,count);
            Require(input.BaseStream.Position==code.Length,"Wrong owner crossing field width");
            return id;
        }
        static void Refuse(Action action)
        {
            try { action(); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted an invalid or aliased crossing ID");
        }
        Require(Encode(0,-1).SequenceEqual(Field(-1)) && Decode(0,Field(-1))==-1,"No-crossing sentinel changed");
        Refuse(()=>Encode(0,0));
        Refuse(()=>Decode(0,Field(0)));
        const int limit=RidgeMap.MaxPassages;
        foreach(int count in new[]{1,32,33,64,65,128,129,255,256,257,limit})
        {
            Require(Encode(count,count-1).SequenceEqual(Field(count-1)) && Decode(count,Field(count-1))==count-1,
                $"Last owner crossing failed for {count} slots");
            Refuse(()=>Encode(count,count));
            Refuse(()=>Decode(count,Field(count)));
            Refuse(()=>Decode(count-1,Field(count-1)));
        }
        Refuse(()=>Encode(limit,-2));
        Refuse(()=>Decode(limit,Field(-2)));
        Refuse(()=>Encode(limit+1,limit));
        Refuse(()=>Decode(limit+1,Field(-1)));
        try
        {
            Decode(limit,Field(0)[..3]);
            throw new InvalidOperationException("Accepted a truncated survey slot.");
        }
        catch(EndOfStreamException) { }
    }

    // Match a whole DL46 crossing row in a genuine encoded view. Corrupt
    // the peer bytes only, so the writer cannot accidentally mask a reader bug.
    private static void CrossingFrames(DuelView source,int i)
    {
        var p=source.Passages[i];
        var map=source.Layout;
        var copy=RoundTrip(source,preparedSurvey:map.Survey);
        var received=copy.Passages[i];
        Require(copy.Layout.SpanNearY(i)==map.SpanNearY(i) && copy.Layout.SpanFarY(i)==map.SpanFarY(i) &&
            received.Y==p.Y && received.FarY==p.FarY && received.Builder==p.Builder &&
            received.Total==p.Total && received.Left==p.Left,"DL46 landing or reservation changed");
        using var bytes=new MemoryStream();
        using var field=new BinaryWriter(bytes);
        field.Write(map.SpanNearY(i)); field.Write(map.SpanFarY(i));
        field.Write(p.Built); field.Write(p.Cable); field.Write(p.Seen); field.Write(p.Open);
        field.Write(p.Health); field.Write(p.Warning); field.Write(p.LastSeen); field.Write(p.Builder);
        if(p.Builder>0)
        {
            field.Write(p.Y); field.Write(p.FarY); field.Write((byte)p.Side);
            field.Write(p.Left); field.Write(p.Total);
        }
        field.Flush();
        var row=bytes.ToArray();
        void Reject(int offset,Action<BinaryWriter> change,string reason)
        {
            Invalid(source,reason,writer=>
            {
                var encoded=((MemoryStream)writer.BaseStream).ToArray();
                int at=encoded.AsSpan().IndexOf(row);
                Require(at>0 && at==encoded.AsSpan().LastIndexOf(row),"Ambiguous encoded crossing");
                writer.BaseStream.Position=at+offset;
                change(writer);
            });
        }
        Reject(sizeof(int),w=>w.Write(int.MaxValue),"Accepted an invalid far landing");
        Reject(2*sizeof(int),w=>w.Write((byte)2),"Accepted a noncanonical crossing flag");
        Reject(2*sizeof(int)+3*sizeof(byte),w=>w.Write(!p.Open),"Accepted inconsistent crossing health");
        if(map.PublicSpan(i))
            Reject(2*sizeof(int),w=>w.Write(false),"Accepted missing public footings");
        if(!p.Built || map.PublicSpan(i))
            Reject(2*sizeof(int)+sizeof(byte),w=>w.Write(true),"Accepted a false cable installation");
        if(p.Builder>0)
        {
            Reject(row.Length-3*sizeof(int)-sizeof(byte),w=>w.Write(int.MinValue),"Accepted a false proposed landing");
            Reject(row.Length-3*sizeof(int)-sizeof(byte)+sizeof(int),w=>w.Write((byte)PairedOpponent(source)),
                "Accepted a rival builder carrying private work");
        }
    }

    private static void OpeningDirectory(DuelView v)
    {
        Require(v.Tick==0 && v.Plan==0 && v.HomeFor(PairedOpponent(v))<0,"Expected private proposals");
        int other=v.Layout.Homelands.ToArray().First(p=>p!=v.HomePad);
        var invalid=RoundTrip(v,preparedSurvey:v.Layout);
        invalid.HomePads[PairedOpponent(v)]=other;
        Invalid(invalid,"published another player's opening");
        var b=v.HomeWorks;
        if(v.Own!=Side.Custodians || b.Phase==SitePhase.None || b.Independent) return;
        Require(b.TryService(v.Seat,v.Layout,out _) && v.Layout.TryCampusForHome(v.HomePad,2,out var origin) &&
            origin==(b.X,b.Y),"Missing linked civic hall");
        // Keep the radial, heading and all economic values consistent. Only
        // the physical link is false, one millimetre off the authorized hall.
        using var data=new MemoryStream();
        using var fragment=new BinaryWriter(data);
        fragment.Write((byte)b.Phase); fragment.Write(b.Radial); fragment.Write(b.Health);
        fragment.Write(b.Committed); fragment.Write(b.Independent); fragment.Write(b.X); fragment.Write(b.Y);
        var row=data.ToArray();
        Invalid(v,"accepted a disconnected civic service",writer=>
        {
            var image=((MemoryStream)writer.BaseStream).ToArray();
            int start=image.AsSpan().IndexOf(row);
            Require(start>0 && start==image.AsSpan().LastIndexOf(row),"Ambiguous linked civic row");
            writer.BaseStream.Position=start+row.Length-sizeof(int);
            writer.Write(b.Y+1);
        },v);
    }

    private static void ParticipantFrames(DuelView source)
    {
        var copy=RoundTrip(source);
        Require(copy.Paired && copy.SeatCount==RidgeCapacity.PairedSeats &&
            copy.HomeFor(copy.Seat)==copy.HomePad && copy.WorksFor(copy.Seat).Equals(copy.HomeWorks) &&
            copy.ActiveMask==source.ActiveMask && copy.FriendlyMask==source.FriendlyMask &&
            copy.HostileMask==source.HostileMask && copy.SightMask==source.SightMask &&
            copy.ControlMask==source.ControlMask && copy.Outcome.Finish==RidgeFinish.Ongoing,
            "private participant report did not round-trip");
        if(source.Layout.SpanCount>0) CrossingFrames(source,source.Layout.SpanCount-1);
        // A complete replacement report must share only the immutable
        // survey, and only after verifying even its last field. Keep the
        // normal seat, contact and visibility checks active on both passes.
        var opening=RoundTrip(source,preparedSurvey:source.Layout);
        Require(ReferenceEquals(opening.Layout.Survey,source.Layout.Survey) &&
            !ReferenceEquals(opening.Layout,source.Layout) && opening.HomePad==copy.HomePad &&
            opening.HomeFor(PairedOpponent(source))<0 && opening.Units.Length==copy.Units.Length,
            "local survey was rebuilt or private opening state reused");
        var repeated=RoundTrip(source,previous:copy);
        Require(ReferenceEquals(copy.Layout.Survey,repeated.Layout.Survey) &&
            repeated.HomePad==source.HomePad && repeated.HomeFor(PairedOpponent(source))<0 &&
            repeated.Layout.Structures.Length==source.Layout.Structures.Length &&
            repeated.Units.Length==source.Units.Length,"repeated survey rebuilt or changed the private opening");
        using var fields=new MemoryStream();
        using var plan=new BinaryWriter(fields);
        for(int i=0;i<RidgeMap.Fields;i++) plan.Write(source.Layout[i]);
        var declared=fields.ToArray();
        int SurveyStart(BinaryWriter writer)
        {
            var bytes=((MemoryStream)writer.BaseStream).ToArray();
            int start=bytes.AsSpan().IndexOf(declared);
            Require(start>0 && start==bytes.AsSpan().LastIndexOf(declared),"missing or ambiguous public plan");
            Require(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(start+declared.Length))==
                source.Layout.Survey.SurveyStamp,"full report omitted the public geometry stamp");
            return start;
        }
        foreach(bool prepared in new[]{false,true})
        {
            try
            {
                RoundTrip(source,writer=>
                {
                    writer.BaseStream.Position=SurveyStart(writer)+(RidgeMap.Fields-1)*sizeof(int);
                    writer.Write(source.Layout[RidgeMap.Fields-1]^1);
                },prepared ? null : copy,prepared ? copy.Layout : null);
                throw new InvalidOperationException("accepted a changed public plan on a known connection");
            }
            catch(InvalidDataException e) when(e.Message=="Changed public survey.") { }
        }
        foreach(var (prior,known) in new (DuelView?,RidgeMap?)[]{(null,null),(copy,null),(null,copy.Layout)})
        {
            try
            {
                RoundTrip(source,writer=>
                {
                    writer.BaseStream.Position=SurveyStart(writer)+RidgeMap.Fields*sizeof(int);
                    writer.Write(source.Layout.Survey.SurveyStamp^(1UL<<63));
                },prior,known);
                throw new InvalidOperationException("accepted a false public geometry stamp");
            }
            catch(InvalidDataException e) when(e.Message=="Changed public survey geometry.") { }
        }
        void BadInt(int offset,int value,string message) => Invalid(source,message,writer=>
        {
            writer.BaseStream.Position=offset;
            writer.Write(value);
        });
        void BadByte(int offset,byte value,string message) => Invalid(source,message,writer=>
        {
            writer.BaseStream.Position=offset;
            writer.Write(value);
        });
        int seats=source.SeatCount, self=1<<source.Seat, foreign=1<<PairedOpponent(source);
        BadInt(sizeof(byte)+sizeof(int),seats,"unknown viewer");
        BadInt(sizeof(byte)+2*sizeof(int),seats,"unknown victor");
        BadInt(DirectoryOffset,RidgeCapacity.PairedSeats-1,"undersized roster");
        BadInt(DirectoryOffset,RidgeCapacity.Participants+1,"oversized roster");
        BadByte(DirectoryOffset+sizeof(int),2,"unknown match mode");
        BadInt(MasksOffset,source.ActiveMask | (1<<seats),"unknown active participant");
        BadInt(MasksOffset+sizeof(int),self|foreign,"foreign teammate");
        BadInt(MasksOffset+2*sizeof(int),self,"self hostility");
        BadInt(MasksOffset+3*sizeof(int),self|foreign,"foreign sight");
        BadInt(MasksOffset+4*sizeof(int),self|foreign,"foreign control");
        BadInt(MasksOffset+4*sizeof(int),0,"lost owner control");
        BadByte(IdentitiesOffset,(byte)seats,"unknown team");
        BadByte(IdentitiesOffset+1,byte.MaxValue,"unknown faction");
        BadByte(IdentitiesOffset+2,byte.MaxValue,"unknown controller");
        int firstContact=IdentitiesOffset+IdentityBytes*seats;
        BadInt(ContactsOffset,int.MaxValue,"unbounded contact count");
        BadInt(firstContact+sizeof(int),seats,"unknown contact owner");
        void BadHome(int seat,int pad,string reason)
        {
            Invalid(source,reason,writer=>
            {
                writer.BaseStream.Position=SurveyStart(writer)+RidgeMap.Fields*sizeof(int)+sizeof(ulong)+
                    2*sizeof(byte)+seat*sizeof(int);
                writer.Write(pad);
            });
        }
        BadHome(source.Seat,-1,"missing own homeland");
        BadHome(source.Seat,int.MaxValue,"nonexistent homeland");
        BadHome(PairedOpponent(source),source.HomePad,"duplicate paired homeland");
        var invalid=RoundTrip(source);
        invalid.Seat=seats;
        Invalid(invalid,"sent an unknown viewer");
        invalid=RoundTrip(source);
        invalid.HomePads=Array.Empty<int>();
        Invalid(invalid,"sent a truncated home directory");
        invalid=RoundTrip(source);
        invalid.Campuses=Array.Empty<CampusReport>();
        Invalid(invalid,"sent a truncated work directory");
    }

    private sealed class OpeningLobby : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        internal string Token { get; } = Guid.NewGuid().ToString("N");
        internal byte[] Invitation { get; }
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        internal OpeningLobby()
        {
            Invitation = Encoding.ASCII.GetBytes(Token);
            listener.Start(2);
        }

        internal DuelLink Join(Side side, RidgeMap? survey, string? token = null) =>
            new("127.0.0.1", Port, token ?? Token, side, false, preparedSurvey:survey);

        internal (TcpClient Socket, DuelHost.Peer Peer) Admit(bool accepted = true)
        {
            Wait(listener.Pending, "opening connection did not reach the host");
            var socket = listener.AcceptTcpClient();
            var peer = new DuelHost.Peer(socket);
            try
            {
                bool? result = null;
                Wait(() => (result = peer.CheckInvite(Invitation)).HasValue,
                    "opening authentication did not finish");
                Require(result == accepted && peer.AwaitingOpening == accepted, "incorrect invite decision");
                return (socket, peer);
            }
            catch
            {
                peer.Dispose();
                throw;
            }
        }

        public void Dispose() => listener.Dispose();
    }

    internal static void OpeningPreparation()
    {
        using var lobby = new OpeningLobby();
        var survey = RoleBoard();
        var game = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RoleRules(true), survey:survey);
        string wrongToken = lobby.Token[..^1] + (lobby.Token[^1] == '0' ? '1' : '0');
        using (var wrong = lobby.Join(Side.Custodians, survey, wrongToken))
        using (var denied = lobby.Admit(false).Peer)
        {
            bool started = false, refused = false;
            try { DuelHost.PrepareOpening(new[] { denied }, () => started = true); }
            catch (InvalidOperationException) { refused = true; }
            Require(refused && !started, "unauthenticated preparation ran its recording step");
        }
        foreach (string outcome in new[] { "ready", "disconnect", "expired", "before-capture", "during-capture" })
        {
            using var owner = lobby.Join(Side.FarShore, survey);
            var admittedOwner = lobby.Admit();
            using var first = admittedOwner.Peer;
            using var guest = lobby.Join(Side.Custodians, survey);
            using var second = lobby.Admit().Peer;
            using var ready = new ManualResetEventSlim();
            long elapsed = 0;
            long Elapsed() => Interlocked.Read(ref elapsed);
            var peers = new[] { first, second };
            var preparation = Task.Run(() => DuelHost.PrepareOpening(peers, ready.Wait, Elapsed));
            try
            {
                Wait(() => owner.Status == "Preparing match" && guest.Status == "Preparing match",
                    "opening preparation did not pulse both seats");
                Require(owner.Latest == null && guest.Latest == null,
                    "preparing hosts disclosed a view before binding");
                if (outcome == "disconnect") guest.Dispose();
                if (outcome == "expired") Interlocked.Exchange(ref elapsed, DuelSession.StartupTimeoutMs);
                if (outcome is "disconnect" or "expired")
                    Wait(() => owner.Closed && guest.Closed, $"preparing peers did not retire after {outcome}");
            }
            finally
            {
                ready.Set();
                preparation.GetAwaiter().GetResult();
            }
            bool continued = outcome is not ("disconnect" or "expired");
            Require(preparation.Result == continued && first.AwaitingOpening == continued &&
                second.AwaitingOpening == continued && owner.Latest == null && guest.Latest == null,
                $"opening handoff changed authenticated peer authority after {outcome}");
            if (!continued) continue;

            if (outcome == "before-capture")
            {
                Interlocked.Exchange(ref elapsed, DuelSession.StartupTimeoutMs);
                bool started = false;
                Require(!DuelHost.PrepareOpening(peers, () => started = true, Elapsed) && !started,
                    "expired deployment started capture on a renewed clock");
                Wait(() => owner.Closed && guest.Closed, "expired capture gate left peers connected");
                continue;
            }
            if (outcome == "during-capture")
            {
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var capture = Task.Run(() => DuelHost.PrepareOpening(peers, () =>
                {
                    entered.Set();
                    release.Wait();
                }, Elapsed));
                try
                {
                    Wait(() => entered.IsSet, "admitted deployment did not start its recording step");
                    Interlocked.Exchange(ref elapsed, DuelSession.StartupTimeoutMs);
                    Wait(() => owner.Closed && guest.Closed, "capture readiness renewed the preparation deadline");
                }
                finally
                {
                    release.Set();
                    capture.GetAwaiter().GetResult();
                }
                Require(!capture.Result && owner.Latest == null && guest.Latest == null,
                    "interrupted capture reached report publication");
                continue;
            }
            Require(DuelHost.PrepareOpening(peers, () => { }, Elapsed),
                "lawful capture step lost admission");
            Require(!first.Send(null), "preparation resumed the invite lobby");
            using var seats = new DuelHost.MatchPeers(game);
            Require(seats.Bind(0, first) && seats.Bind(1, second) &&
                seats.Publish(new HostCadence(Stopwatch.Frequency, TextWriter.Null), Stopwatch.StartNew(), true),
                "opening preparation did not hand off to both live reports");
            WaitForOpenings("prepared opening", owner, guest);
            RidgePair(owner.Latest!, guest.Latest!);
            Require(owner.Latest!.Tick == 0 && guest.Latest!.Tick == 0 &&
                owner.Latest.HomeFor(1) == -1 && guest.Latest.HomeFor(0) == -1,
                "prepared opening advanced or disclosed a rival start");
            Require(!first.SendPreparing(), "bound host sent a preparation control");
            var opening = owner.Latest;
            admittedOwner.Socket.GetStream().WriteByte(DuelWire.Preparing);
            Wait(() => owner.Closed, "bound client accepted a preparation control");
            Require(owner.Status == "Match disconnected. Invalid data or missing combat events." &&
                ReferenceEquals(owner.Latest, opening), "late preparation replaced the published view");
        }
        VerifyOpeningRefusal(lobby, survey, (first, second, preparing) =>
        {
            Require(DuelHost.PrepareOpening(new[] { first, second },
                () => Wait(() => preparing.IsSet, "raw peer did not receive preparation")),
                "raw refusal lost admission before the terminal response");
            first.RefuseOpening();
            second.RefuseOpening();
        });
        OpeningDeadline();
        Console.WriteLine("PASS prepared opening heartbeats, live reports, disconnect, refusal and absolute expiry");
    }

    private static (int Tag,int Tail,string Status) VerifyOpeningRefusal(OpeningLobby lobby, RidgeMap survey,
        Action<DuelHost.Peer,DuelHost.Peer,ManualResetEventSlim> refuse)
    {
        const string unavailable = "Could not find a playable opening. Choose another map or setup.";
        const byte refusal = 8;
        using (var rejected = lobby.Join(Side.FarShore, survey))
        using (var first = lobby.Admit(true).Peer)
        using (var raw = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = DuelLink.FrameTimeoutMs })
        {
            raw.Connect(IPAddress.Loopback, lobby.Port);
            using var hello = new BinaryWriter(raw.GetStream(), Encoding.ASCII, leaveOpen:true);
            hello.Write(DuelWire.Version);
            hello.Write(lobby.Invitation);
            hello.Write((byte)Side.Custodians);
            DuelTransport.WriteCapabilities(hello);
            hello.Flush();
            using var second = lobby.Admit(true).Peer;
            Require(first.Send(null), "authenticated lobby could not send its waiting pulse");
            Wait(() => rejected.Status == "Waiting for opponent", "the waiting pulse was lost");
            using var budget = new DuelLink.FrameDeadline(raw.Close);
            using var preparing = new ManualResetEventSlim();
            var clock = Stopwatch.StartNew();
            var stream = raw.GetStream();
            int ReadOpeningTag()
            {
                if (clock.ElapsedMilliseconds >= OpeningLimit(budget.Preparing))
                    throw new TimeoutException("No terminal opening response");
                return stream.ReadByte();
            }
            var terminal = Task.Run(() =>
            {
                int tag;
                do
                {
                    tag = ReadOpeningTag();
                    if (tag < 0 || !budget.AcceptPrelude((byte)tag, true)) return tag;
                    if (budget.Preparing) preparing.Set();
                } while (true);
            });
            var preparation = Task.Run(() => refuse(first, second, preparing));
            ReadOpening(Task.WhenAll(preparation, terminal), hello);
            second.Dispose();
            int tag=terminal.Result;
            int tail=tag==refusal ? ReadOpeningTag() : -2;
            Require(tag==refusal && tail==-1,
                "opening refusal did not end after its one-byte response");
            Wait(() => rejected.Closed, "unavailable opening did not close the authenticated link");
            Require(rejected.Status == unavailable && rejected.Latest == null,
                "unavailable opening was hidden by another terminal status or published a report");
            return (tag,tail,rejected.Status);
        }
    }

    private static void OpeningAvailability()
    {
        const byte refusal = 8;
        var rules = RidgeConfig.Standard;
        var authored = RidgeMap.Generate(0, false, rules.CoverCount).WithCapacity(RidgeCapacity.PairedSeats);
        Require(DuelHost.TryPublicOpening(authored.Blueprint(), rules, out var survey) &&
            survey.SameSurvey(authored), "The authored no-opening control failed public admission");
        var deposits = Enumerable.Range(0, survey.SiteTotal).Select(id =>
        {
            var point = survey.Site(id);
            return (Id: id, point.X, point.Y);
        }).ToArray();
        // The host accepts complete authored deposits through its recovery
        // authority. Keeping these placements fixed isolates opening rules.
        var authority = survey.WithDeposits(deposits, true, new ushort[deposits.Length]);
        Require(rules.TrySet(RidgeConfig.IndexOf("worksEnabled"), 0, out var noWorks) && rules.WorksEnabled &&
            DuelHost.TryPublicOpening(authored.Blueprint(), noWorks, out _), "The supported rules failed public admission");

        using var lobby = new OpeningLobby();
        DuelLink Join(string key, Side side) => lobby.Join(side, survey, key);
        var token = lobby.Token;
        string wrongInvite;

        string wrongToken = token[..^1] + (token[^1] == '0' ? '1' : '0');
        using (var wrong = Join(wrongToken, Side.FarShore))
        using (var denied = lobby.Admit(false).Peer)
        {
            Wait(() => wrong.Closed, "wrong invitation stayed connected");
            bool unauthorized = false;
            try { DuelHost.FreshOpening(authority, noWorks, true, new[] { denied }, 0); }
            catch (InvalidOperationException) { unauthorized = true; }
            Require(unauthorized && denied.Disconnect.Length != 0, "uninvited peer entered a fresh opening");
            Require(wrong.Status == "Invite rejected" && wrong.Latest == null,
                "wrong invitation obtained an opening response or a report");
            wrongInvite=wrong.Status;
        }

        // This is the actual post-lobby authority with a fixed draw, reached
        // only after both protocol hellos have been accepted.
        var unavailable=VerifyOpeningRefusal(lobby, survey, (first, second, _) =>
            Require(DuelHost.FreshOpening(authority, rules, false, new[] { first, second }, 0) == null,
                "the unserved occupied opening was admitted"));

        using var owner = Join(token, Side.FarShore);
        var acceptedOwner = lobby.Admit(true);
        using var ownerPeer = acceptedOwner.Peer;
        using var guest = Join(token, Side.FarShore);
        using var guestPeer = lobby.Admit(true).Peer;
        int invalidLobbies=0;
        void ExpectInvalidLobby(bool solo, params DuelHost.Peer[] peers)
        {
            bool refused = false;
            try { DuelHost.FreshOpening(authority, noWorks, solo, peers, 0); }
            catch (ArgumentException error) when (error.ParamName == "players") { refused = true; }
            Require(refused && ownerPeer.AwaitingOpening && guestPeer.AwaitingOpening &&
                owner.Latest == null && guest.Latest == null, "invalid lobby changed authenticated peers");
            invalidLobbies++;
        }
        ExpectInvalidLobby(false, ownerPeer);
        ExpectInvalidLobby(true, ownerPeer, guestPeer);
        ExpectInvalidLobby(false, ownerPeer, ownerPeer);
        var game = DuelHost.FreshOpening(authority, noWorks, false, new[] { ownerPeer, guestPeer }, 0)
            ?? throw new InvalidOperationException("the supported occupied control was refused");
        using var seats = new DuelHost.MatchPeers(game);
        Require(seats.Bind(0, ownerPeer) && seats.Bind(1, guestPeer) &&
            seats.Publish(new HostCadence(Stopwatch.Frequency, TextWriter.Null), Stopwatch.StartNew(), true),
            "the supported host could not publish both seats");
        WaitForOpenings("supported opening", owner, guest);
        Require(owner.Latest!.Own == Side.FarShore && guest.Latest!.Own == Side.Custodians &&
            owner.Latest.FactionOf(1) == Side.Custodians && guest.Latest.FactionOf(0) == Side.FarShore,
            "paired game failed to resolve equal faction requests");
        var reports=new[]{owner.Latest!,guest.Latest!};
        foreach (var (view, seat) in new[] { (reports[0], 0), (reports[1], 1) })
        {
            Require(view.Seat == seat && view.Tick == 0 && view.Layout.SameSurvey(survey) &&
                view.Config.Equals(noWorks) && view.Units.Single(u => u.Kind == Hull.Base).Seat == seat &&
                view.HomeFor(1 - seat) == -1, "supported opening lost its own HQ or disclosed a rival start");
        }

        // A terminal sent after the first report is an invalid frame. It
        // cannot publish another view or masquerade as an opening result.
        var opening = owner.Latest;
        bool refusedAfterBind = false;
        try { ownerPeer.RefuseOpening(); }
        catch (InvalidOperationException) { refusedAfterBind = true; }
        Require(refusedAfterBind && ownerPeer.Disconnect.Length == 0 && !owner.Closed,
            "a bound host peer accepted an opening refusal");
        acceptedOwner.Socket.GetStream().WriteByte(refusal);
        Wait(() => owner.Closed, "late opening terminal left the link running");
        bool reportRetained=ReferenceEquals(owner.Latest, opening);
        Require(owner.Status == "Match disconnected. Invalid data or missing combat events." &&
            reportRetained, "late refusal replaced the live opening or its status");
        Scenario.ObserveOutcome(nameof(OpeningAvailability),new
        {
            WrongInvite=wrongInvite,Unavailable=unavailable.Status,unavailable.Tag,unavailable.Tail,
            InvalidLobbies=invalidLobbies,Survey=survey.SurveyStamp,
            Seats=reports.Select(view=>new
            {
                view.Seat,view.Tick,Own=view.Own.ToString(),Rival=view.FactionOf(1-view.Seat).ToString(),
                Survey=view.Layout.SurveyStamp,view.Config.WorksEnabled,OwnHome=view.HomeFor(view.Seat),
                RivalHome=view.HomeFor(1-view.Seat)
            }).ToArray(),
            LateRefused=refusedAfterBind,LateStatus=owner.Status,ReportRetained=reportRetained
        },casePrefix:"RIDGE_FOCUS."+nameof(NetworkChecks)+"."+nameof(Run)+".RidgeAdmission");
        Console.WriteLine("PASS public admission, authenticated unavailable opening, invalid invite, private supported opening and late terminal refusal");
    }

    private static void RidgeAdmission(string exe)
    {
        Require((byte)Arena.Ridge == 2 && DuelSession.RidgeArgument == "2", "Ridge map id changed");
        CrossingOperationBounds();
        // The packet tag must never select an arena at the session boundary.
        const byte tag=0xD0;
        foreach (byte id in new byte[] { 0, 1, 3, 0x80 | (byte)Arena.Ridge, tag | (byte)Arena.Ridge })
        foreach (bool solo in new[] { false, true })
        {
            InvalidLaunch(exe, solo ? "--bot" : "--duel", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                using var invalid = new DuelSession(exe, Side.Custodians, (Arena)id, solo, "127.0.0.1");
                throw new InvalidOperationException($"session launched map {id}");
            }
            catch (ArgumentOutOfRangeException e) when (e.ParamName == "map") { }
        }
        var game = Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians);
        for(int seat=0;seat<game.SeatCount;seat++) OpeningDirectory(game.View(seat));
        var view=game.View(0);
        var copy = RoundTrip(view, writer =>
        {
            using var reader = new BinaryReader(writer.BaseStream, Encoding.UTF8, true);
            reader.BaseStream.Position = MapOffset;
            Require(reader.ReadByte() == ((byte)Arena.Ridge | tag) && reader.ReadInt32() == view.Units.Length &&
                reader.ReadInt32()==RidgeMountGeometry.AimRevision &&
                Encoding.ASCII.GetString(reader.ReadBytes(GeometryBytes))==RidgeMountGeometry.Identity() &&
                reader.ReadInt32()==view.GuardSpeedMmPerSecond && reader.BaseStream.Position==DirectoryOffset &&
                reader.ReadInt32()==view.SeatCount,"Ridge header changed or misplaced the participant directory");
        });
        Require(copy.Map == Arena.Ridge && copy.Layout.Scale.PhysicalRevision == view.Layout.Scale.PhysicalRevision &&
            copy.Units.Length == view.Units.Length,"Ridge frame lost its map, scale or roster");
        foreach (byte id in new byte[] { 0, 1, 3 })
        {
            Invalid(view, $"reader admitted map {id}", writer =>
            {
                writer.BaseStream.Position = MapOffset;
                writer.Write((byte)(tag | id));
            });
            view.Map = (Arena)id;
            Invalid(view, $"writer admitted map {id}", _ => throw new InvalidOperationException("wrote an invalid map"));
            view.Map = Arena.Ridge;
        }
        Console.WriteLine($"PASS {WireLabel} Ridge map, physical geometry and roster, invalid launches and packets refused");
    }

    private static void PairedShelter(DuelLink a,DuelLink b)
    {
        var west=a.Latest!;
        var east=b.Latest!;
        int left=Headquarters(west).Id, right=Headquarters(east).Id;
        // Worker one is on the river end of the home loading face, with a
        // short unobstructed path to its own entrance on every home basin.
        var worker=Opening(east,1);
        Require(!a.SubmitPlan(Array.Empty<Directive>(),west.Tick) &&
            !b.SubmitPlan(Array.Empty<Directive>(),east.Tick),"PvP admitted a solo plan");
        Require(a.Send(new Directive(Maneuver.Grid,0,RidgeGrid.Defence)) &&
            a.Send(new Directive(Maneuver.HoldPost,left,1)) &&
            b.Send(new Directive(Maneuver.Grid,0,RidgeGrid.Research)) &&
            b.Send(new Directive(Maneuver.HoldPost,right,1)) &&
            b.Send(new Directive(Maneuver.Shelter,worker.Id,right)), "paired shelter commands");
        Wait(()=>a.Latest!.GridPriority==RidgeGrid.Defence && Headquarters(a.Latest).HoldPost &&
            b.Latest!.GridPriority==RidgeGrid.Research && Headquarters(b.Latest).HoldPost &&
            b.Latest.Residents.Length==1, "private power priorities, hold and arrival");
        var inside=b.Latest!;
        var resident=inside.Residents[0];
        Require(resident.Id==worker.Id && resident.Host==right && resident.Kind==Hull.Worker &&
            resident.Health==worker.Health && !resident.Leaving &&
            !inside.Units.Exists(u=>u.Id==worker.Id), "worker duplicated or changed on admission");
        Require(a.Send(new Directive(Maneuver.Evacuate,right,worker.Id)) &&
            a.Send(new Directive(Maneuver.HoldPost,right,0)) &&
            a.Send(new Directive(Maneuver.Grid,0,RidgeGrid.Production)) &&
            b.Send(new Directive(Maneuver.HoldPost,left,0)) &&
            b.Send(new Directive(Maneuver.Grid,0,RidgeGrid.Production)), "foreign shelter probes");
        Wait(()=>a.Latest!.GridPriority==RidgeGrid.Production &&
            b.Latest!.GridPriority==RidgeGrid.Production,"shelter command barriers");
        int after=Math.Max(a.Latest!.Tick,b.Latest!.Tick);
        Wait(()=>a.Latest!.Tick>after && b.Latest!.Tick>after,"paired post-admission snapshots");
        west=a.Latest!;
        east=b.Latest!;
        Require(west.Residents.Length==0 && west.Evacuated==0 && east.Residents.Length==1 &&
            east.Residents[0].Id==worker.Id && !east.Residents[0].Leaving &&
            Headquarters(west).HoldPost && Headquarters(east).HoldPost,
            "foreign order changed shelter policy, moved a resident or exposed the roster");
        Require(b.Send(new Directive(Maneuver.Evacuate,right,worker.Id)), "owner evacuation");
        Wait(()=>b.Latest!.Residents.Length==0 && b.Latest.Evacuated==1, "worker exit");
        east=b.Latest!;
        Wait(()=>a.Latest!.Tick>=east.Tick,"other seat missed exit tick");
        west=a.Latest!;
        Require(west.Evacuated==0 && west.Residents.Length==0 && east.LostCrew==0 &&
            east.Units.FindAll(u=>u.Id==worker.Id).Length==1 &&
            Actor(east,worker.Id).Health==worker.Health && Actor(east,worker.Id).Kind==worker.Kind,
            "evacuation leaked or changed crew identity");
        Console.WriteLine($"Private grids and hold policies, worker #{worker.Id} sheltered at tick {inside.Tick}, out at {east.Tick}.");
    }

    private static void PresetLimits(string exe)
    {
        var values = new int[RidgeConfig.Count];
        for (int i = 0; i < values.Length; i++) values[i] = RidgeConfig.Setting(i).Max;
        Require(RidgeConfig.TryCreate(values, out var maximum), "maximum preset invalid");
        string encoded = maximum.Encode();
        InvalidLaunch(exe, "--duel", DuelSession.RidgeArgument, encoded + ",0");
        InvalidLaunch(exe, "--duel", DuelSession.RidgeArgument, encoded.Substring(0, encoded.LastIndexOf(',') + 1) +
            (values[^1] + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var host = new DuelSession(exe, Side.Custodians, Arena.Ridge, false, "127.0.0.1", maximum);
        WaitForLobby(host, "maximum preset lobby");
        using var guest = DuelSession.Join(Side.FarShore, host.Invite);
        var a = host.Link!;
        var b = guest.Link!;
        WaitForOpenings("maximum preset seats",a,b);
        RidgePair(a.Latest!, b.Latest!);
        foreach (var view in new[] { a.Latest!, b.Latest! })
        {
            int home=RidgeLayout.HomeNode(view.HomePad);
            int budget=view.Layout.OpeningStock(maximum,home);
            var range=Duel.DepositRange(view.Layout,maximum,home,view.SeatCount);
            Require(view.Layout.SiteTotal==view.Layout.ResourceSlots && view.Config.Equals(maximum) && view.Config.Encode() == encoded && view.Tick == 0 &&
                view.Stock == maximum.StartAlloy && view.Rare == maximum.StartRare &&
                view.Layout.Deposit(view.Config,home,view.SeatCount)==budget &&
                view.Layout.TrySite(home,out _) && view.Remaining[home]>=range.Min && view.Remaining[home]<=range.Max &&
                Headquarters(view).Maximum == maximum.Hits(Hull.Base) &&
                view.Units.FindAll(c => c.Seat == view.Seat && c.Kind == Hull.Worker).Length ==
                    maximum.StartingWorkers &&
                view.Units.FindAll(c => c.Seat == view.Seat && c.Kind == Hull.Patrol).Length ==
                    maximum.StartingGuards, "maximum host preset truncated or defaults substituted");
        }
        var ready = new Directive(Maneuver.Commit, 1);
        Require(a.Send(ready) && b.Send(ready), "maximum preset ready");
        Wait(() => a.Latest!.Tick > 0 && b.Latest!.Tick > 0, "maximum preset digest acknowledgement");
        PairedShelter(a,b);
        Require(b.Send(new Directive(Maneuver.Concede)), "maximum preset finish");
        Wait(() => a.Latest!.Winner == 0 && b.Latest!.Winner == 0, "maximum preset result");
        RidgePair(a.Latest!, b.Latest!);
        var west=a.Latest!;
        var east=b.Latest!;
        Scenario.ObserveOutcome(nameof(PresetLimits),new
        {
            west.Tick,PeerTick=east.Tick,west.Winner,PeerWinner=east.Winner,Settings=values.Length,
            Expected=maximum.Digest,Actual=west.Config.Digest,Peer=east.Config.Digest
        },"RIDGE_FOCUS.NetworkChecks.Run.PresetLimits");
        Console.WriteLine($"PASS helper rejected malformed settings before READY and sent all {values.Length} maxima to both seats");
    }

    // RIDGE_FOCUS keeps the original abbreviated network probes. The suite
    // sets its siege switch and restores recorded controls for regression.
    internal static IEnumerable<Checks.Family> FocusProbes() => NetworkFamilies(officialOpenings: false);

    public static void Run()
    {
        foreach (var family in FocusProbes()) family.Test();
    }

    // The packet, acknowledgement and retirement steps of one connection
    // always run together. Construct a fixture only inside its selected job.
    internal static IEnumerable<Checks.Family> Families() => NetworkFamilies(officialOpenings: true);

    private static IEnumerable<Checks.Family> NetworkFamilies(bool officialOpenings)
    {
        string exe = Path.GetFullPath("Builds/Host/CrossingServer");
        yield return new("Transport", () =>
        {
            CheckWireLabel();
            DeadPosition(officialOpenings ? DeadPositionOwner : FocusNetwork + "Transport");
            OpeningDeadline();
            ImmediateOrders();
            TransportChecks();
            ReportChangeChecks();
        });
        yield return new("Volley", () =>
        {
            VolleyConnection(FrozenGame(), PlannedVolley);
            BoundedWriter();
            VolleyConnection(Duel.RidgeVolleyFixture(), SingleVolley);
            VolleyConnection(Duel.RidgeVolleyFixture(repair:true), ReliableVolley);
            foreach (bool server in new[] { true, false })
                VolleyConnection(Duel.RidgeVolleyFixture(), (game, link, stream) => EventOverflow(game, link, stream, server));
        });
        if (officialOpenings) yield return new(nameof(OpeningAvailability), OpeningAvailability);
        yield return new(nameof(RidgeAdmission), () =>
        {
            if (!officialOpenings) OpeningAvailability();
            RidgeAdmission(exe);
        });
        yield return new(nameof(PresetLimits), () => PresetLimits(exe));
        yield return new(nameof(Frontier), () => Frontier(exe));
        yield return new(nameof(LiveCrossings), () => LiveCrossings(exe));
        yield return new(nameof(CoastHost), () => CoastHost(exe));
        yield return new(nameof(RoleHost), () => RoleHost(exe));
        yield return new(nameof(Ridge), () => Ridge(exe,guardControl:!officialOpenings));
        yield return new(nameof(RidgeRematch), () => RidgeRematch(exe));
        yield return new(nameof(FirstAdmission), () => FirstAdmission.Run(exe));
        yield return new(nameof(StalledReader), () => StalledReader(exe));
    }
}

namespace Crossing
{
    // This partial is compiled into Checks only. Arrange a deterministic
    // opening on a clear bank without adding a test hook to the shipped server.
    // Every shot, disclosure decision, movement and casualty uses Duel.Step.
    public sealed partial class Duel
    {
        // Stage only the terminal losses and balances. The generated HQs,
        // pickup faces and receiving lanes remain those of a normal opening.
        internal static Duel NoForces(int capable, bool depleted, Hull? survivor=null, bool crossfire=false,
            RidgeMap? survey=null)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:survey);
            foreach(int seat in new[]{0,1}) Scenario.Order(d,seat,new Directive(Maneuver.Commit,1));
            if(!d.AllActiveSeatsReady) throw new InvalidOperationException("Recovery opening conflict");
            using var edit=new Scenario.Edit(d);
            var lead=survivor.HasValue ? d.Find(RidgeHomestead.OpeningId(capable,0)) : null;
            var position=lead==null ? default : (lead.MapX,lead.MapY);
            d.units.RemoveAll(u=>u.Kind!=Hull.Base);
            // A cold Far Shore shop would otherwise still have a free
            // surveyor. Endings tests that recovery before and after loss.
            d.SpendSurveyor(0);
            d.stock[0]=21; d.stock[1]=24;
            d.rare[0]=40; d.rare[1]=75;
            if(depleted)
            {
                // Consume this host's actual remainder, including the last
                // partial load that differs from the public class budget.
                for(int i=0;i<d.mined.Length;i++) d.mined[i]=checked(d.mined[i]+d.remaining[i]);
                d.RefreshSeams();
                if(d.remaining.Any(amount=>amount!=0)) throw new InvalidOperationException("Residual terminal stock");
            }
            if(survivor.HasValue) d.RidgeAdd(capable,survivor.Value,position);
            else if(capable>=0) d.stock[capable]=d.Config.Price(Hull.Worker);
            if(crossfire) d.StageWatchTowers();
            d.RefreshBuildings();
            return d;
        }

        internal (int Guard,int Rival) PlanningGuards()
        {
            using var edit = new Scenario.Edit(this);
            var lane=NetworkChecks.FiringLane(CurrentPassages,Hull.Patrol,2000);
            var guard=RidgeAdd(0,Hull.Patrol,lane.West);
            var rival=RidgeAdd(1,Hull.Patrol,lane.East);
            if (RidgeAim(guard)!=rival || RidgeAim(rival)!=guard)
                throw new InvalidOperationException("mutual line of fire required");
            return (guard.Id,rival.Id);
        }

        internal static Duel RidgeVolleyFixture(bool repair = false, RidgeConfig? config = null,
            RidgeMap? survey = null, bool recordOpening = false)
        {
            var game = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, config, survey:survey);
            var ready = new Directive(Maneuver.Commit, 1);
            if (!game.Apply(0, ready) || !game.Apply(1, ready) || !game.AllActiveSeatsReady)
                throw new InvalidOperationException("volley fixture failed readiness");
            int pitch = game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            game.units.RemoveAll(u => u.Kind != Hull.Base);
            var field=game.CurrentPassages;
            // A turnable position need not let a Guard depress its mount
            // to the nearest rival on a slope. Keep contact and ID order,
            // and find a site where each first-choice bore can actually aim.
            bool ClearGrid(int x,int y)
            {
                for(int i=0;i<14;i++)
                for(int j=0;j<5;j++)
                {
                    int px=x-j*pitch,py=y-i*pitch;
                    int tx=i>0 ? px : j==0 ? px-pitch : px+pitch, ty=i>0 ? py+pitch : py;
                    int seat=(i+j)%2;
                    if(!RidgeConvoy.Fits(field,Hull.Patrol,px,py) || !field.FireLine(px,py,tx,ty) ||
                        !RidgeMountGeometry.TryPatrol(game.Scale,game.sides[seat],out var mount)) return false;
                    int aim=field.Grade(tx,ty)+game.Scale.For(game.sides[1-seat],Hull.Patrol).Height/2;
                    var line=new RidgeFlightSweep.Segment(px,py,field.Grade(px,py),tx,ty,aim);
                    if(!mount.TryAim(line,seat==0 ? 1 : -1,0,out _)) return false;
                }
                return true;
            }
            // Search connected ground in both axes. No particular shore or
            // line of latitude is guaranteed to support all seventy hulls.
            (int X,int Y) VolleySite()
            {
                foreach(int pad in field.Homelands)
                    foreach(var p in field.MainlandSites(pad))
                        if(ClearGrid(p.X,p.Y)) return p;
                throw new InvalidOperationException($"No supported volley grid on {field.Code}");
            }
            var (startX,startY)=VolleySite();
            for (int row = 0; row < 14; row++)
            for (int column = 0; column < 5; column++)
            {
                int x = startX - pitch * column;
                int y = startY - pitch * row;
                if (!RidgeConvoy.Fits(game.CurrentPassages,Hull.Patrol,x,y))
                    throw new InvalidOperationException($"volley fixture intersects terrain at {x}, {y}");
                var guard = game.RidgeAdd((row + column) % 2, Hull.Patrol, (x, y));
                // The second guard is the first shooter's closest rival with
                // the lowest ID. It still fires in the same simultaneous tick.
                if (row == 0 && column == 1) guard.Health = 1;
            }
            if(recordOpening)
            {
                game.MarkStagedFixture();
                Scenario.Record(game);
            }
            else Scenario.Staged(game);
            if (repair)
            {
                // In service reach, under observation by an unarmed opponent.
                var lane=NetworkChecks.FiringLane(field,Hull.Worker,game.Scale.Gap(Hull.Worker,Hull.Worker));
                var worker = game.RidgeAdd(0,Hull.Worker,lane.West);
                var patient = game.RidgeAdd(0,Hull.Worker,lane.Middle);
                game.RidgeAdd(1,Hull.Worker,lane.East);
                if(!game.RepairReach(worker,patient) || !game.RepairReach(worker,patient,planning:true))
                    throw new InvalidOperationException("Volley repair must start in physical and known service reach.");
                patient.Health -= 7;
                game.Recording?.Staged();
                if (!game.Apply(0, new Directive(Maneuver.Repair, worker.Id, patient.Id)))
                    throw new InvalidOperationException("volley fixture failed service order");
            }
            return game;
        }
    }
}
