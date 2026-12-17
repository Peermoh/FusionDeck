using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Buffers.Binary;
namespace PCOptimizer.Network;

public sealed class Pacer
{
    double deadline=double.NegativeInfinity;
    public double Delay(double now,int bytes,int mbps){
        if(bytes<0||mbps is <1 or >1000)throw new ArgumentOutOfRangeException();
        // Recover from timer oversleep without accumulating credit during idle time.
        if(now-deadline>25)deadline=now;
        deadline+=bytes/(125d*mbps);
        return Math.Max(0,deadline-now);
    }
}

public sealed class DownloadLimit
{
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(nint buffer,ref int size,bool sorted,int family,int table,int reserved);
    static HashSet<int> Processes(string path){
        HashSet<int> ids=[];
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path))){
            using(p)try{if(string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))ids.Add(p.Id);}catch(Win32Exception){}catch(InvalidOperationException){}
        }
        return ids;
    }
    public static string? Match(byte[] row,HashSet<int> ids){
        bool six=row.Length==56;
        if(!six&&row.Length!=24)throw new InvalidDataException();
        if(BitConverter.ToInt32(row,six?48:0)!=5||!ids.Contains(BitConverter.ToInt32(row,row.Length-4)))return null;
        var local=new IPAddress(row.AsSpan(six?0:4,six?16:4));
        var remote=new IPAddress(row.AsSpan(six?24:12,six?16:4));
        if(IPAddress.IsLoopback(remote))return null;
        int dest=BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(six?20:8));
        int source=BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(six?44:16));
        string ip=six?"ipv6":"ip";
        return $"({ip}.DstAddr == {local} and {ip}.SrcAddr == {remote} and tcp.DstPort == {dest} and tcp.SrcPort == {source})";
    }
    static void AddConnections(int family,HashSet<int> ids,SortedSet<string> list){
        int size=0,stride=family==23?56:24;
        GetExtendedTcpTable(0,ref size,false,family,5,0);
        if(size<4)return;
        int capacity=size+65536;
        var buffer=Marshal.AllocHGlobal(capacity);
        try{
            uint status=GetExtendedTcpTable(buffer,ref capacity,false,family,5,0);
            if(status==122||status==50)return;
            if(status!=0)throw new Win32Exception((int)status);
            int count=Marshal.ReadInt32(buffer);
            var row=new byte[stride];
            for(int i=0;i<count;i++){
                Marshal.Copy(buffer+4+i*stride,row,0,stride);
                if(Match(row,ids) is {} condition)list.Add(condition);
            }
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    public static string Filter(IEnumerable<string> matches){
        var clauses=matches.Take(32).ToArray();
        return clauses.Length==0?"":"inbound and !loopback and !impostor and tcp.PayloadLength > 0 and ("+string.Join(" or ",clauses)+")";
    }
    readonly CancellationTokenSource stop=new();
    public readonly string FileName;
    public readonly int Mbps;
    public readonly string? Focus;
    public readonly Task Completion;
    public volatile string Status="Starting ...";
    long bytes;
    volatile bool draining;
    public DownloadLimit(string path,int mbps,string? focus=null){
        if(mbps is <1 or >1000||!File.Exists(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Select an application and 1 to 1000 Mbps.");
        FileName=path;Mbps=mbps;Focus=focus;
        Completion=Task.Run(Run);
    }
    public void Stop()=>stop.Cancel();
    async Task Run(){
        nint handle=0;
        Task pump=Task.CompletedTask;
        string current="";
        var token=stop.Token;
        async Task Close(){
            if(handle==0)return;
            var h=handle;handle=0;
            draining=true;
            Driver.WinDivertShutdown(h,1);
            try{await pump.ConfigureAwait(false);}finally{Driver.WinDivertClose(h);}
        }
        try{
            var watch=Stopwatch.StartNew();
            while(!token.IsCancellationRequested){
                if(pump.IsFaulted)await pump.ConfigureAwait(false);
                var targets=Processes(FileName);
                bool enabled=Focus==null||Processes(Focus).Count>0;
                SortedSet<string> connections=new(StringComparer.Ordinal);
                if(enabled&&targets.Count>0){AddConnections(2,targets,connections);AddConnections(23,targets,connections);}
                var next=Filter(connections);
                if(next!=current){
                    await Close().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    current=next;
                    if(next.Length>0){
                        var opened=Driver.WinDivertOpen(next,0,0,0);
                        if(opened==-1)throw new Win32Exception(Marshal.GetLastWin32Error());
                        handle=opened;draining=false;
                        pump=Task.Factory.StartNew(()=>Pace(opened,token),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                    }
                }
                var received=Interlocked.Exchange(ref bytes,0);
                var speed=received/125000d/Math.Max(.01,watch.Elapsed.TotalSeconds);
                watch.Restart();
                Status=!enabled?"Waiting for "+Path.GetFileName(Focus):targets.Count==0?"Waiting for app":connections.Count==0?"Waiting for TCP data":$"{speed:N2} Mbps   /   {Math.Min(32,connections.Count)} of {connections.Count} connections";
                await Task.Delay(1000,token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        finally{await Close().ConfigureAwait(false);}
    }
    void Pace(nint handle,CancellationToken token){
        var clock=Stopwatch.StartNew();
        byte[] packet=new byte[65575],address=new byte[80];
        var pacer=new Pacer();
        while(Driver.WinDivertRecv(handle,packet,(uint)packet.Length,out uint length,address)){
            double delay=pacer.Delay(clock.Elapsed.TotalMilliseconds,(int)length,Mbps);
            if(!draining&&delay>=1&&!token.IsCancellationRequested)token.WaitHandle.WaitOne((int)delay);
            if(!Driver.WinDivertSend(handle,packet,length,out _,address))throw new Win32Exception(Marshal.GetLastWin32Error());
            Interlocked.Add(ref bytes,length);
        }
        int error=Marshal.GetLastWin32Error();
        if(!draining||error!=232)throw new Win32Exception(error);
    }
}
