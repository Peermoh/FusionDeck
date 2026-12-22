using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCOptimizer.Services;

internal static class ArmouryService
{
    const string ServiceName="ArmouryCrateService";
    const uint Query=4, StartAccess=16, StopAccess=32;
    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public uint Type,State,Accepted,ExitCode,Specific,Checkpoint,WaitHint;
    }

    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool QueryServiceStatus(IntPtr service,out Status status);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool StartService(IntPtr service,int count,IntPtr args);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool ControlService(IntPtr service,uint control,out Status status);
    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(IntPtr handle);

    internal record Snapshot(string Label,bool CanStart=false,bool CanStop=false);
    internal static Snapshot Decode(uint state,uint accepted)=>state switch
    {
        1=>new("Stopped",true),
        2=>new("Starting…"),
        3=>new("Stopping…"),
        4 when (accepted&1)!=0=>new("Running",false,true),
        4=>new("Running · stop unavailable"),
        7=>new("Paused"),
        _=>new("State unavailable")
    };

    static Snapshot Read(IntPtr handle)
    {
        if(!QueryServiceStatus(handle,out var status))throw new Win32Exception();
        return Decode(status.State,status.Accepted);
    }

    static Snapshot Access(bool? start)=>Access(ServiceName,start);
    internal static Snapshot Access(string serviceName,bool? start)
    {
        var manager=OpenSCManager(null,null,1);
        if(manager==IntPtr.Zero)throw new Win32Exception();
        try
        {
            var service=OpenService(manager,serviceName,Query|(start switch{true=>StartAccess,false=>StopAccess,_=>0u}));
            if(service==IntPtr.Zero)throw new Win32Exception();
            try
            {
                var current=Read(service);
                if(start is not bool requested)return current;
                if(!(requested?current.CanStart:current.CanStop))throw new InvalidOperationException("Service state changed. Review the current status.");
                if(!(requested?StartService(service,0,IntPtr.Zero):ControlService(service,1,out _)))throw new Win32Exception();
                var watch=Stopwatch.StartNew();
                do
                {
                    Thread.Sleep(300);
                    current=Read(service);
                    if(requested?current.Label.StartsWith("Running"):current.CanStart)return current;
                }while(watch.Elapsed.TotalSeconds<12);
                throw new TimeoutException("Windows has not confirmed the change. Check the current service status.");
            }
            finally{CloseServiceHandle(service);}
        }
        finally{CloseServiceHandle(manager);}
    }
    internal static Snapshot Inspect()
    {
        try{return Access(null);}
        catch(Win32Exception ex) when(ex.NativeErrorCode==1060){return new("Not installed");}
        catch(Win32Exception ex) when(ex.NativeErrorCode==5){return new("Access denied");}
        catch{return new("Status unavailable");}
    }
    internal static Snapshot Change(bool start)=>Access(start);

    internal static bool OpenDesktop()
    {
        if(!ArmouryApp.Inspect().Clear)return false;
        using var launcher=Process.Start(new ProcessStartInfo
        {
            FileName=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
            Arguments=@"shell:AppsFolder\B9ECED6F.ArmouryCrate_qmba6cd70vzyy!App",
            UseShellExecute=false
        });
        for(int i=0;i<24;i++)
        {
            Thread.Sleep(350);
            if(ArmouryApp.Inspect().App!=null)return true;
        }
        return false;
    }
}
