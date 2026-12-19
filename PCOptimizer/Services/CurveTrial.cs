using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;

namespace PCOptimizer.Services;

// Explicit, time-limited test only. No saved offsets, arbitrary addresses or driver installation.
internal static class CurveTrial
{
    const string ModuleUrl="https://raw.githubusercontent.com/seerge/g-helper/ddece35f5cb3b19b46ad88db1e06d3db036f511f/app/Pawn/RyzenSMU.bin";
    const string ModuleHash="B84ECA7F32C63B3D8C14B2C6D45482706DF8683AA6F43EB8BEAD9DC62181D38F";
    const string LibHash="320416E8549FDC1730C4DB6B37E30FA6255CF99603444DF6A02B3CD8A39E20D1";
    static readonly string Library=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PawnIO","PawnIOLib.dll");
    static readonly object Gate=new();
    static byte[]? module;
    static System.Threading.Timer? watchdog;
    static CancellationTokenSource? running;
    static volatile bool pending;
    static volatile bool closing;
    internal static bool Pending=>pending;
    internal static bool Ready=>module!=null;
    internal static string Status {get;private set;}="No FusionDeck trial started.";
    internal static bool Matches(string model,string cpu,int family,int modelId)=>
        System.Text.RegularExpressions.Regex.IsMatch(model,@"(?:^|[ _])FA506QM(?:[ _]|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
        System.Text.RegularExpressions.Regex.IsMatch(cpu,@"^AMD Ryzen 9 5900HX(?: with Radeon Graphics)?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        &&family==25&&modelId==80;
    internal static string? BlockReason()
    {
        try
        {
            if(!X86Base.IsSupported||!Environment.Is64BitProcess)return "Requires Windows x64 on AMD.";
            var id=X86Base.CpuId(1,0).Eax;
            var model=Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS","SystemProductName","") as string??"";
            if(!model.StartsWith("ASUS",StringComparison.OrdinalIgnoreCase)||
               !Matches(model,SystemMonitor.CpuName(),((id>>8)&15)+((id>>20)&255),((id>>4)&15)|((id>>12)&240)))
                return "Unavailable on this model. Trials are limited to ASUS FA506QM with a Ryzen 9 5900HX.";
            if(!File.Exists(Library))return "The supported PawnIO runtime is missing. No driver will be installed.";
            return null;
        }
        catch{return "Could not identify the CPU or system board.";}
    }
    internal static bool OnAc=>System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online;
    internal static void Preflight()
    {
        if(BlockReason() is string reason)throw new InvalidOperationException(reason);
        if(!OnAc)throw new InvalidOperationException("Plug in the charger first.");
        foreach(var name in new[]{"GHelper","ArmouryCrate","RyzenAdj","RyzenMaster","Universal x86 Tuning Utility","UXTU","AATU","PBO2 Tuner"})
        {
            var list=Process.GetProcessesByName(name);
            foreach(var p in list)p.Dispose();
            if(list.Length!=0)throw new InvalidOperationException("Close "+name+" before testing. Do not run two tuning utilities.");
        }
        if(AsusAcpi.Instance?.CpuTempC() is not (>0 and <75))throw new InvalidOperationException("A working ASUS CPU temperature sensor below 75 °C is required. Allow time to cool.");
    }
    static bool Valid(byte[] bytes)=>bytes.Length==38196&&Convert.ToHexString(SHA256.HashData(bytes))==ModuleHash;
    internal static async Task Prepare(CancellationToken token)
    {
        if(BlockReason() is string reason)throw new InvalidOperationException(reason);
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(18),MaxResponseContentBufferSize=38196};
        var bytes=await client.GetByteArrayAsync(ModuleUrl,token).ConfigureAwait(false);
        if(!Valid(bytes))throw new IOException("RyzenSMU module verification failed.");
        await Task.Run(()=>WithDevice(bytes,false,0),token).ConfigureAwait(false);
        module=bytes;
    }
    internal static uint Encode(int steps)=>steps switch
    {
        0=>0,
        >=-5 and <=-1=>(uint)(0x100000+steps),
        _=>throw new ArgumentOutOfRangeException(nameof(steps))
    };
    internal static Task Start(int steps,CancellationTokenSource owner)=>Task.Run(()=>
    {
        lock(Gate)
        {
            if(closing||pending||steps==0||module==null||StressTest.Running)throw new InvalidOperationException("Trial unavailable.");
            var value=Encode(steps);
            Preflight();
            owner.Token.ThrowIfCancellationRequested();
            running=owner;
            try
            {
                WithDevice(module,true,value,()=>{
                    owner.Token.ThrowIfCancellationRequested();
                    if(closing||!OnAc)throw new OperationCanceledException();
                    pending=true;
                    Status="Request sent. A zero reset is required.";
                });
                Status=$"Firmware accepted {steps} steps. Live voltage is unverified.";
                var clock=Stopwatch.StartNew();
                watchdog=new System.Threading.Timer(_=>{
                    try
                    {
                        lock(Gate)
                        {
                            if(running!=owner)return;
                            bool power;
                            try{power=OnAc;}catch{power=false;}
                            if(!power||owner.IsCancellationRequested||clock.Elapsed.TotalSeconds>=75)Stop();
                        }
                    }
                    catch{ /* Stop keeps the failed reset visible for retry. */ }
                },null,1000,1000);
            }
            finally{if(!pending)running=null;}
        }
    });
    static void Stop()
    {
        lock(Gate)
        {
            watchdog?.Dispose();watchdog=null;
            try{running?.Cancel();}catch(ObjectDisposedException){}
            running=null;
            if(!pending)return;
            try
            {
                WithDevice(module!,true,0);
                pending=false;
                Status="Firmware acknowledged zero. Live voltage is unverified.";
            }
            catch(Exception ex)
            {
                Status="Reset unconfirmed. Stop testing and restart Windows. "+ex.Message;
                throw new IOException(Status,ex);
            }
        }
    }
    internal static Task Restore(bool exit=false)
    {
        if(exit)closing=true;
        return Task.Run(Stop);
    }

    // PawnIOLib.h uses HRESULT and counts of 64-bit cells.
    delegate int OpenDevice(out IntPtr handle);
    delegate int LoadModule(IntPtr handle,byte[] bytes,nuint length);
    delegate int Execute(IntPtr handle,[MarshalAs(UnmanagedType.LPStr)] string name,
        ulong[] input,nuint inputs,[Out] ulong[] output,nuint outputs,out nuint count);
    delegate int CloseDevice(IntPtr handle);
    static void Check(int hr)
    {
        if(hr!=0)throw new IOException($"PawnIO returned 0x{hr:X8}.");
    }
    static void WithDevice(byte[] bytes,bool write,uint value,Action? beforeSend=null)
    {
        if(BlockReason() is string reason)throw new InvalidOperationException(reason);
        using var file=File.OpenRead(Library);
        if(!Valid(bytes)||Convert.ToHexString(SHA256.HashData(file))!=LibHash)
            throw new IOException("Unsupported PawnIO build or module. No request sent.");
        using var pci=new Mutex(false,@"Global\Access_PCI");
        try{if(!pci.WaitOne(1000))throw new IOException("PCI interface busy.");}
        catch(AbandonedMutexException){pci.ReleaseMutex();throw new IOException("PCI lock abandoned. Restart Windows.");}
        try
        {
            var lib=NativeLibrary.Load(Library,typeof(CurveTrial).Assembly,DllImportSearchPath.System32);
            try
            {
                T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib,"pawnio_"+name));
                var close=Fn<CloseDevice>("close");
                var execute=Fn<Execute>("execute");
                Check(Fn<OpenDevice>("open")(out var h));
                try
                {
                    Check(Fn<LoadModule>("load")(h,bytes,(nuint)bytes.Length));
                    ulong Call(string name,int size,params ulong[] args)
                    {
                        var result=new ulong[size];
                        Check(execute(h,name,args,(nuint)args.Length,result,(nuint)size,out var count));
                        if(count!=(nuint)size)throw new IOException("Unexpected PawnIO response length.");
                        return size==0?0:result[0];
                    }
                    Mailbox(Call("ioctl_get_code_name",1),()=>Call("ioctl_read_smu_register",1,0x03B10564),
                        (addr,data)=>Call("ioctl_write_smu_register",0,addr,data),write,value,beforeSend);
                }
                finally{close(h);}
            }
            finally{NativeLibrary.Free(lib);}
        }
        finally{pci.ReleaseMutex();}
    }

    // Cezanne MP1 only. A response of 1 is an acknowledgement, not voltage telemetry.
    internal static void Mailbox(ulong cpu,Func<ulong> read,Action<uint,uint> send,bool write,uint value,Action? beforeSend)
    {
        if(cpu!=13||value!=0&&(value<0xFFFFB||value>0xFFFFF))
            throw new InvalidOperationException("Unsupported processor or curve.");
        ulong Response()
        {
            var time=Stopwatch.StartNew();
            do
            {
                ulong status=read();
                if(status==1||status is >=0xFC and <=0xFF)return status;
                if(status!=0)throw new IOException("Unexpected firmware response.");
                Thread.Sleep(1);
            }while(time.ElapsedMilliseconds<250);
            throw new TimeoutException("Firmware did not respond.");
        }
        Response();
        if(!write)return;
        beforeSend?.Invoke();
        send(0x03B10564,0);
        for(uint i=0;i<6;i++)send(0x03B10998+i*4,i==0?value:0);
        send(0x03B10528,0x55);
        if(Response()!=1)throw new IOException("Firmware rejected the curve request.");
    }
}
