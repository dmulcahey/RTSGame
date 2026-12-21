#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
#define CROSSING_MAC_HOST
#endif
#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading;
#if CROSSING_MAC_HOST
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
#else
using System.Diagnostics;
#endif

namespace Crossing
{
    // Own exactly one local game helper. IL2CPP's Process.CreateProcess_internal
    // is unimplemented. Use the app's native spawn and pipe primitives in the
    // Mac player, and the system process API in the Editor and .NET tools.
    internal sealed class ServerProcess : IDisposable
    {
        internal int Id { get; }
        internal Stream Input { get; }
        internal StreamReader Output { get; }
        private readonly StreamReader? errors;
        private readonly Thread? drain;
        private int closed;

#if CROSSING_MAC_HOST
        [DllImport("CrossingWindow")]
        private static extern int CrossingServerSpawn(string path,byte[] args,int length,int library,
            out int pid,out int input,out int output,out int errors);
        [DllImport("CrossingWindow")]
        private static extern int CrossingServerWait(int pid,int timeoutMs,int force);
        [DllImport("CrossingWindow")]
        private static extern int CrossingServerRead(int fd,[In,Out] byte[] buffer,int offset,int count);
        [DllImport("CrossingWindow")]
        private static extern int CrossingServerWrite(int fd,byte[] buffer,int offset,int count);
        [DllImport("CrossingWindow")]
        private static extern int CrossingServerClose(int fd);

        private static IOException Failure(string action,int code) =>
            new IOException($"Local server {action} failed (errno {-code}).");

        // A FileStream expects a runtime handle. Keep each Unix descriptor
        // alive until its last synchronous read or write releases it, even
        // when a shutdown overlaps a blocked worker.
        private sealed class Endpoint : SafeHandleMinusOneIsInvalid
        {
            internal Endpoint(int fd) : base(true) => SetHandle(new IntPtr(fd));
            protected override bool ReleaseHandle() => CrossingServerClose(handle.ToInt32())==0;
        }

        private sealed class Pipe : Stream
        {
            private readonly Endpoint endpoint;
            private readonly bool reading;
            internal Pipe(int descriptor,bool read) { endpoint=new Endpoint(descriptor); reading=read; }
            public override bool CanRead => reading && !endpoint.IsClosed;
            public override bool CanWrite => !reading && !endpoint.IsClosed;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }
            public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Flush() { }

            private int Transfer(byte[] data,int offset,int count,bool read)
            {
                if(reading!=read) throw new NotSupportedException();
                if(data==null) throw new ArgumentNullException(nameof(data));
                if((uint)offset>(uint)data.Length || (uint)count>(uint)(data.Length-offset))
                    throw new ArgumentOutOfRangeException(nameof(count));
                bool held=false;
                try
                {
                    endpoint.DangerousAddRef(ref held);
                    if(count==0) return 0;
                    int fd=endpoint.DangerousGetHandle().ToInt32();
                    int result=read ? CrossingServerRead(fd,data,offset,count) :
                        CrossingServerWrite(fd,data,offset,count);
                    if(result<0) throw Failure(read ? "read" : "write",result);
                    return result;
                }
                finally { if(held) endpoint.DangerousRelease(); }
            }

            public override int Read(byte[] buffer,int offset,int count) => Transfer(buffer,offset,count,true);
            public override void Write(byte[] buffer,int offset,int count) => Transfer(buffer,offset,count,false);

            protected override void Dispose(bool disposing)
            {
                if(disposing) endpoint.Dispose();
                base.Dispose(disposing);
            }
        }
#else
        private readonly Process child;
#endif

        internal ServerProcess(string executable,string[] arguments,Action<string>? status=null)
        {
            string path=Path.GetFullPath(executable);
            // Only the local launcher builds these arguments. Save IDs, names
            // and user paths travel over the private protocol after launch.
            foreach(string argument in arguments)
                if(string.IsNullOrEmpty(argument) || argument.IndexOfAny(new[]{'\0',' ','\t','\r','\n','"'})>=0)
                    throw new ArgumentException("Invalid local server argument.");
#if CROSSING_MAC_HOST
            var bytes=Encoding.UTF8.GetBytes(string.Join("\0",arguments)+"\0");
            int result=CrossingServerSpawn(path,bytes,bytes.Length,status==null ? 0 : 1,
                out int pid,out int input,out int output,out int error);
            if(result!=0) throw Failure("start",result);
            Id=pid;
            Input=new Pipe(input,false);
            Output=new StreamReader(new Pipe(output,true),Encoding.UTF8);
            if(status!=null) errors=new StreamReader(new Pipe(error,true),Encoding.UTF8);
#else
            var info=new ProcessStartInfo
            {
                FileName=path, Arguments=string.Join(" ",arguments), UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=status!=null
            };
            if(status!=null) info.EnvironmentVariables[DuelSession.LibraryPipe]="1";
            else info.EnvironmentVariables.Remove(DuelSession.LibraryPipe);
            child=Process.Start(info) ?? throw new IOException("Server unavailable.");
            Id=child.Id;
            Input=child.StandardInput.BaseStream;
            Output=child.StandardOutput;
            if(status!=null) errors=child.StandardError;
#endif
            if(status==null) return;
            drain=new Thread(() =>
            {
                try { while(errors!.ReadLine() is string line) status(line); }
                catch(Exception e) when(e is IOException or ObjectDisposedException) { }
            }) { IsBackground=true, Name="Local server status" };
            try { drain.Start(); }
            catch { Stop(0); throw; }
        }

        // A connected server can finish its recording after the link closes.
        // An abandoned handshake has no peer and can be stopped immediately.
        internal bool Stop(int graceMs)
        {
            if(Interlocked.Exchange(ref closed,1)!=0) return true;
            try
            {
#if CROSSING_MAC_HOST
                int result=CrossingServerWait(Id,graceMs,0);
                if(result==0) result=CrossingServerWait(Id,500,1);
                if(result<0) throw Failure("wait",result);
                // A slow kernel exit must still be reaped. Only this worker
                // owns the outstanding wait, and never signals the pid again.
                if(result==0)
                {
                    int pending=Id;
                    new Thread(() => { while(CrossingServerWait(pending,1000,0)==0) { } })
                        { IsBackground=true, Name="Local server exit" }.Start();
                }
                return result>0;
#else
                if(child.WaitForExit(graceMs)) return true;
                try { child.Kill(); }
                catch(InvalidOperationException) when(child.HasExited) { return true; }
                return child.WaitForExit(500);
#endif
            }
            finally
            {
                if(drain?.IsAlive==true) drain.Join(500);
                errors?.Dispose();
                Input.Dispose();
                Output.Dispose();
#if !CROSSING_MAC_HOST
                child.Dispose();
#endif
            }
        }

        public void Dispose() => Stop(0);
    }
}
