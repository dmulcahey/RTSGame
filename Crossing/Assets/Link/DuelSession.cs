#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Crossing
{
    // Own only the helper we started. Never wait on a socket or a pipe on Unity's frame loop.
    public sealed class DuelSession : IDisposable
    {
        private readonly Side side;
        private readonly Process? host;
        private readonly Task<string?>? ready;
        private readonly Stopwatch startup = Stopwatch.StartNew();
        private readonly string address, token;
        private readonly bool solo;
        public DuelLink? Link { get; private set; }
        public string Invite { get; private set; } = "";

        private DuelSession(Side side, string address, string token)
        {
            this.side = side;
            this.address = address;
            this.token = token;
        }

        public DuelSession(string path, Side side, Arena map, bool solo, string address, RidgeConfig? config = null, RidgeMap? board = null)
            : this(side, solo ? "127.0.0.1" : address, Guid.NewGuid().ToString("N"))
        {
            if (!Allowed(this.address)) throw new ArgumentException("Choose a private IPv4 address.");
            this.solo = solo;
            string mode = solo ? "--bot" : "--duel";
            // Only the process owner supplies a versioned list of validated integers.
            // An invitation contains neither settings nor administrative privileges.
            string rules = map == Arena.Ridge && config != null ? " " + config.Encode() : "";
            if(board!=null)
            {
                if(map!=Arena.Ridge || config==null || board.CoverCount!=config.CoverCount || !board.Playable())
                    throw new ArgumentException("Choose a valid board with matching cover.");
                rules+=" "+board.Blueprint();
            }
            host = Process.Start(new ProcessStartInfo
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                FileName = Path.GetFullPath(path), Arguments = $"{mode} {this.address} 0 {token} {(int)map}{rules}"
            }) ?? throw new IOException("Server unavailable.");
            ready = ReadPort(host.StandardOutput);
        }

        private static async Task<string?> ReadPort(StreamReader reader) =>
            await reader.ReadLineAsync().ConfigureAwait(false);

        public static bool Allowed(string address)
        {
            var ip = DuelWire.Address(address);
            return ip != null && ip.ToString() == address;
        }

        public static DuelSession Join(Side side, string invite)
        {
            string[] p = invite.Trim().Split('/');
            if (p.Length != 5 || p[0] != "crossing:" || p[1] != "" || !Allowed(p[2]) ||
                !int.TryParse(p[3], out int port) || port < 1 || port > 65535 ||
                !DuelWire.ValidToken(p[4]))
                throw new FormatException("Copy the complete private match link before joining.");
            return new DuelSession(side, p[2], p[4]) { Link = new DuelLink(p[2], port, p[4], side) };
        }

        public void Poll()
        {
            if (Link != null || ready == null) return;
            if (!ready.IsCompleted)
            {
                if (startup.Elapsed.TotalSeconds > 10) throw new TimeoutException("Server did not start.");
                return;
            }
            string[] parts = (ready.GetAwaiter().GetResult() ?? "").Split(' ');
            if (parts.Length != 2 || parts[0] != "READY" || !int.TryParse(parts[1], out int port) ||
                port < 1 || port > 65535) throw new IOException("Server could not open the selected address.");
            Link = new DuelLink(address, port, token, side, solo);
            if (!solo) Invite = $"crossing://{address}/{port}/{token}";
        }

        public void Dispose()
        {
            try { Link?.Dispose(); }
            finally { StopHost(); }
        }

        private void StopHost()
        {
            if (host == null) return;
            try
            {
                // Before connection there is no peer to signal a graceful
                // exit. Stop only the process started by this session.
                if (host.HasExited || (Link != null && host.WaitForExit(250))) return;
                host.Kill();
                if (!host.WaitForExit(500)) throw new TimeoutException("Match server did not exit.");
            }
            catch (InvalidOperationException) { }
            finally { host.Dispose(); }
        }
    }
}
