#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Crossing;

// Test-only companion to NetworkChecks.StalledReader. The ordinary Host
// screen starts its own link while it creates the invitation. Start the
// same helper directly here so a guest can claim seat zero first.
internal static class FirstAdmission
{
    internal static void Run(string exe)
    {
        string token=Guid.NewGuid().ToString("N");
        int hp=Enumerable.Range(0,RidgeConfig.Count).Single(i=>RidgeConfig.Setting(i).Key=="healthPercent");
        if (!RidgeConfig.Standard.TrySet(hp,110,out var agreed)) throw new InvalidOperationException("Test setup");
        var launch=new ProcessStartInfo
        {
            FileName=exe,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            ArgumentList={"--duel","127.0.0.1","0",token,((int)Arena.Ridge).ToString(),agreed.Encode()}
        };
        // This raw wire probe does not request a capture-status pipe. Its
        // successful concession requires the retired helper's completed recording.
        Scenario.RouteNativeCapture(launch, _ => { }, requireCompletion:true);
        using var helper=Process.Start(launch) ?? throw new IOException("No helper");
        try
        {
            var ready=helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(DuelSession.StartupTimeoutMs)).GetAwaiter().GetResult();
            if(ready==null || !ready.StartsWith("READY ",StringComparison.Ordinal)) throw new IOException("No lobby");
            int port=int.Parse(ready.Substring(6));
            using var guest=new TcpClient(AddressFamily.InterNetwork) {ReceiveTimeout=2000,SendTimeout=2000,NoDelay=true};
            using var owner=new TcpClient(AddressFamily.InterNetwork) {ReceiveTimeout=2000,SendTimeout=2000,NoDelay=true};
            BinaryWriter Join(TcpClient peer,Side side)
            {
                peer.Connect(IPAddress.Loopback,port);
                var w=new BinaryWriter(peer.GetStream(),Encoding.ASCII,true);
                w.Write(DuelWire.Version);w.Write(Encoding.ASCII.GetBytes(token));w.Write((byte)side);
                DuelTransport.WriteCapabilities(w);
                return w;
            }
            using var first=Join(guest,Side.Custodians);
            using var a=new BinaryReader(guest.GetStream());
            if(a.ReadByte()!=DuelWire.Waiting) throw new IOException("Did not witness guest alone in lobby");
            using var second=Join(owner,Side.FarShore);
            using var b=new BinaryReader(owner.GetStream());
            var previous=new DuelView?[2];
            var guestBudget=new DuelLink.FrameDeadline(guest.Close);
            var ownerBudget=new DuelLink.FrameDeadline(owner.Close);
            var budgets=new[] {guestBudget,ownerBudget};
            using var guestReports=new DuelTransport.Receiver(deadline:guestBudget);
            using var ownerReports=new DuelTransport.Receiver(deadline:ownerBudget);
            var reports=new[] {guestReports,ownerReports};
            var sequence=new long[2];
            var clock=Stopwatch.StartNew();
            DuelView Read(int seat)
            {
                bool initial=previous[seat]==null;
                long lastWaiting=0;
                void InTime()
                {
                    long elapsed=clock.ElapsedMilliseconds;
                    if(initial ? elapsed>=NetworkChecks.OpeningLimit(budgets[seat].Preparing) ||
                        !NetworkChecks.OpeningInTime(elapsed-lastWaiting,budgets[seat].SurveyMs) :
                        clock.Elapsed>TimeSpan.FromSeconds(5)) throw new TimeoutException(initial ?
                        $"No initial report for seat {seat}" : "No command acknowledgement");
                }
                var input=seat==0?a:b;
                byte type;
                do
                {
                    InTime();
                    type=input.ReadByte();
                    if(budgets[seat].AcceptPrelude(type, initial))
                    {
                        lastWaiting=clock.ElapsedMilliseconds;
                    }
                } while(type is DuelWire.Waiting or DuelWire.Preparing);
                if(type!=DuelTransport.Report) throw new IOException("Missing live frame");
                if(initial) budgets[seat].BeginOpeningReport();
                var view=reports[seat].Read(input,previous[seat],out _);
                if(view.Seat!=seat || view.Solo || view.Paused || view.ConfigRevision!=0 || !view.Config.Equals(agreed))
                    throw new InvalidOperationException("Authority changed with connection order");
                InTime();
                return previous[seat]=view;
            }
            void Send(int seat,Maneuver op,int unit=0,int x=0,int y=0)
            {
                var writer=seat==0?first:second;
                DuelTransport.WriteCommand(writer,reports[seat].Epoch,++sequence[seat],new Directive(op,unit,x,y));
            }
            // Each real peer validates its own public survey concurrently.
            // Keep the guest-first handshake above and all command writes in
            // seat order. Neither decode spends the command response budget.
            DuelView Begin(int seat)
            {
                using(budgets[seat]) return Read(seat);
            }
            var pair=Task.WhenAll(Task.Run(()=>Begin(0)),Task.Run(()=>Begin(1)));
            NetworkChecks.ReadOpening(pair,first,second);
            var opening=pair.Result;
            clock.Restart();
            for(int seat=0;seat<2;seat++)
            {
                DuelTransport.WriteCommand(seat==0 ? first : second,reports[seat].Epoch,0,
                    new Directive((Maneuver)DuelWire.Pulse));
                var v=opening[seat];
                Send(seat,Maneuver.Commit,1,v.Layout.Agreement(v.Config),v.ConfigRevision);
            }
            for(int seat=0;seat<2;seat++)
            {
                while(Read(seat).Tick==0) { }
                Send(seat,Maneuver.Pause,1);
                Send(seat,Maneuver.Tune,hp,150);
                Send(seat,Maneuver.Step);
                Send(seat,Maneuver.Reserve,0,(seat+1)*RidgeStanding.ReserveStep);
            }
            for(int seat=0;seat<2;seat++)
            {
                DuelView ack;
                do { ack=Read(seat); } while(ack.KeepAlloy!=(seat+1)*RidgeStanding.ReserveStep);
                while(Read(seat).Tick<=ack.Tick) { }
            }
            Send(0,Maneuver.Concede);
            var finals=new DuelView[2];
            for(int seat=0;seat<2;seat++)
            {
                DuelView end;
                do { end=Read(seat); } while(end.Winner<0);
                if(end.Winner!=1) throw new InvalidOperationException("Seats disagree on concession");
                finals[seat]=end;
            }
            Scenario.ObserveOutcome("FirstAdmission",new
            {
                Tick=finals[0].Tick, PeerTick=finals[1].Tick, Winner=finals[0].Winner, PeerWinner=finals[1].Winner,
                Health=finals[0].Config.HealthPercent, Reserves=finals.Select(v=>v.KeepAlloy).ToArray()
            },"RIDGE_FOCUS.NetworkChecks.Run.FirstAdmission");
            Console.WriteLine("PASS invited guest connected first, both PvP seats denied admin, accepted private orders and advanced under agreed HP");
        }
        finally
        {
            if(!helper.WaitForExit(1500)) { helper.Kill(); helper.WaitForExit(2000); }
        }
    }
}
