using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCOptimizer.Services;

/// <summary>
/// USB drives with a drive letter: safe eject through Windows Plug and Play (with Windows' own refusal reason),
/// and a best-effort answer to "what is using it?". Detection is partial by nature: Windows has no simple public
/// way to list every open handle on a drive, so this checks (1) programs started from the drive and (2) programs
/// holding open any of the first few thousand files on it, using the Restart Manager.
/// </summary>
internal static class UsbDrives
{
    internal record Drive(string Letter,string Label,string Model,long Size,long Free,string Format,bool Usb,int DiskNumber);
    /// <summary>Name is the real process name (used for safety checks); Label is what Windows shows for it (display only).
    /// AppType is the Restart Manager application type (1 main window, 2 other window, 3 service, 4 Explorer, 1000 critical; 0 unknown).</summary>
    internal record User(int Pid,string Name,string Path,string How,DateTime? Started,string Label="",int AppType=0)
    {
        internal string Display=>Label.Length>0&&!Label.Equals(Name,StringComparison.OrdinalIgnoreCase)?$"{Label} ({Name})":Name;
    }
    internal const int RmService=3,RmCritical=1000;

    // ---- listing ----------------------------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]struct StorageDeviceNumber{public int DeviceType,DeviceNumber,PartitionNumber;}
    [StructLayout(LayoutKind.Sequential)]struct PropertyQuery{public int PropertyId,QueryType;public int Extra;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr sec,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle h,uint code,IntPtr inBuf,int inSize,IntPtr outBuf,int outSize,out int returned,IntPtr overlapped);
    const uint IoctlDeviceNumber=0x2D1080,IoctlQueryProperty=0x2D1400;
    const uint ShareRw=3,OpenExisting=3;

    static int DeviceNumber(string path)
    {
        using var h=CreateFile(path,0,ShareRw,IntPtr.Zero,OpenExisting,0,IntPtr.Zero);
        if(h.IsInvalid)return -1;
        var buf=Marshal.AllocHGlobal(12);
        try{return DeviceIoControl(h,IoctlDeviceNumber,IntPtr.Zero,0,buf,12,out _,IntPtr.Zero)?Marshal.PtrToStructure<StorageDeviceNumber>(buf).DeviceNumber:-1;}
        finally{Marshal.FreeHGlobal(buf);}
    }
    static (bool Usb,string Model) Describe(string path)
    {
        using var h=CreateFile(path,0,ShareRw,IntPtr.Zero,OpenExisting,0,IntPtr.Zero);
        if(h.IsInvalid)return (false,"");
        var q=Marshal.AllocHGlobal(12);var o=Marshal.AllocHGlobal(1024);
        try{
            Marshal.StructureToPtr(new PropertyQuery(),q,false);
            if(!DeviceIoControl(h,IoctlQueryProperty,q,12,o,1024,out int got,IntPtr.Zero)||got<36)return (false,"");
            int bus=Marshal.ReadInt32(o,28);
            string Read(int offset){int at=Marshal.ReadInt32(o,offset);return at>0&&at<got?(Marshal.PtrToStringAnsi(o+at)??"").Trim():"";}
            string model=(Read(12)+" "+Read(16)).Trim();
            return (bus==7,model); // 7 = BusTypeUsb
        }finally{Marshal.FreeHGlobal(q);Marshal.FreeHGlobal(o);}
    }
    internal static List<Drive> List()
    {
        var list=new List<Drive>();
        foreach(var d in DriveInfo.GetDrives())
        {
            try{
                if(d.DriveType is not (DriveType.Removable or DriveType.Fixed)||!d.IsReady)continue;
                string letter=d.Name.TrimEnd('\\');
                if(string.Equals(letter,Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))continue;
                var (usb,model)=Describe(@"\\.\"+letter);
                if(!usb&&d.DriveType!=DriveType.Removable)continue;
                list.Add(new(letter,d.VolumeLabel,model,d.TotalSize,d.AvailableFreeSpace,d.DriveFormat,usb,DeviceNumber(@"\\.\"+letter)));
            }catch{}
        }
        return list;
    }

    // ---- eject ------------------------------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]struct InterfaceData{public int Size;public Guid Class;public int Flags;public IntPtr Reserved;}
    [StructLayout(LayoutKind.Sequential)]struct DevInfoData{public int Size;public Guid Class;public int DevInst;public IntPtr Reserved;}
    [DllImport("setupapi.dll",SetLastError=true)]static extern IntPtr SetupDiGetClassDevs(ref Guid cls,IntPtr enumerator,IntPtr hwnd,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)]static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr info,ref Guid cls,uint index,ref InterfaceData data);
    [DllImport("setupapi.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData data,IntPtr detail,int size,out int required,ref DevInfoData info);
    [DllImport("setupapi.dll")]static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Request_Device_EjectW(int devInst,out int vetoType,StringBuilder vetoName,int size,int flags);
    [DllImport("cfgmgr32.dll")]static extern int CM_Get_Parent(out int parent,int devInst,int flags);
    static Guid DiskInterface=new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

    static int DiskDevInst(int diskNumber)
    {
        var set=SetupDiGetClassDevs(ref DiskInterface,IntPtr.Zero,IntPtr.Zero,0x12); // PRESENT | DEVICEINTERFACE
        if(set==IntPtr.Zero||set==new IntPtr(-1))return 0;
        try{
            for(uint i=0;i<256;i++)
            {
                var data=new InterfaceData{Size=Marshal.SizeOf<InterfaceData>()};
                if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref DiskInterface,i,ref data))break;
                var info=new DevInfoData{Size=Marshal.SizeOf<DevInfoData>()};
                var detail=Marshal.AllocHGlobal(2048);
                try{
                    Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(set,ref data,detail,2048,out _,ref info))continue;
                    var path=Marshal.PtrToStringUni(detail+4)??"";
                    if(DeviceNumber(path)==diskNumber)return info.DevInst;
                }finally{Marshal.FreeHGlobal(detail);}
            }
        }finally{SetupDiDestroyDeviceInfoList(set);}
        return 0;
    }
    static string Veto(int type)=>type switch{
        1=>"the device type is not known",2=>"a legacy device is in use",3=>"a program or driver is still using it",
        4=>"a program or driver is still using it",5=>"a driver refused",6=>"Windows refused because it is still in use",
        7=>"the device's driver refused",8=>"the device cannot be removed",9=>"a driver does not allow removal",
        10=>"the drive is not ready",11=>"Windows refused",12=>"the drive is busy",13=>"Windows refused because it is in use",
        14=>"a driver has a pending close",_=>"Windows refused"};
    /// <summary>Asks Windows to eject the drive. Returns null on success, or Windows' reason for refusing.</summary>
    internal static string? Eject(Drive drive)
    {
        if(drive.DiskNumber<0)return "Windows did not identify the disk behind this drive.";
        int inst=DiskDevInst(drive.DiskNumber);
        if(inst==0)return "Windows did not identify the device behind this drive.";
        string? last=null;
        foreach(int target in new[]{inst,CM_Get_Parent(out int parent,inst,0)==0?parent:0})
        {
            if(target==0)continue;
            var name=new StringBuilder(520);
            int cr=CM_Request_Device_EjectW(target,out int veto,name,name.Capacity,0);
            if(cr==0&&veto==0)return null;
            last=veto!=0?$"Windows refused: {Veto(veto)}."+(name.Length>0?$" ({name})":""):$"Windows refused (code {cr}).";
        }
        return last;
    }

    // ---- what is using it -------------------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]struct RmUniqueProcess{public int Pid;public System.Runtime.InteropServices.ComTypes.FILETIME Start;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct RmProcessInfo{public RmUniqueProcess Process;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string App;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Service;public int Type;public int Status;public int Session;[MarshalAs(UnmanagedType.Bool)]public bool Restartable;}
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]static extern int RmStartSession(out uint handle,int flags,StringBuilder key);
    [DllImport("rstrtmgr.dll")]static extern int RmEndSession(uint handle);
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]static extern int RmRegisterResources(uint handle,uint files,string[] names,uint apps,IntPtr app,uint services,string[]? svc);
    [DllImport("rstrtmgr.dll")]static extern int RmGetList(uint handle,out uint needed,ref uint count,[In,Out]RmProcessInfo[]? list,ref uint reasons);

    /// <summary>Best effort; also returns how many files were checked so the page can say so.</summary>
    internal static (List<User> Users,int FilesChecked) Users(Drive drive)
    {
        var root=drive.Letter+"\\";
        var found=new Dictionary<int,User>();
        foreach(var p in Process.GetProcesses())
        {
            try{
                using(p){
                    var file=p.MainModule?.FileName;
                    if(file!=null&&file.StartsWith(root,StringComparison.OrdinalIgnoreCase))
                        found[p.Id]=new(p.Id,p.ProcessName,file,"Started from this drive",Started(p));
                }
            }catch{}
        }
        var files=new List<string>();
        var queue=new Queue<string>();queue.Enqueue(root);
        while(queue.Count>0&&files.Count<4000)
        {
            var dir=queue.Dequeue();
            try{foreach(var f in Directory.EnumerateFiles(dir)){files.Add(f);if(files.Count>=4000)break;}}catch{}
            try{foreach(var d in Directory.EnumerateDirectories(dir))queue.Enqueue(d);}catch{}
        }
        if(files.Count>0&&RmStartSession(out uint h,0,new StringBuilder(64))==0)
        {
            try{
                foreach(var chunk in files.Chunk(500))RmRegisterResources(h,(uint)chunk.Length,chunk,0,IntPtr.Zero,0,null);
                uint count=0,reasons=0;
                int rc=RmGetList(h,out uint needed,ref count,null,ref reasons);
                if(rc==234&&needed>0)
                {
                    var arr=new RmProcessInfo[needed];count=needed;
                    if(RmGetList(h,out _,ref count,arr,ref reasons)==0)
                        foreach(var i in arr.Take((int)count))
                            if(!found.ContainsKey(i.Process.Pid))
                            {
                                string path="",name="";DateTime? started=RmStart(i.Process.Start);
                                try{using var p=Process.GetProcessById(i.Process.Pid);name=p.ProcessName;started??=Started(p);try{path=p.MainModule?.FileName??"";}catch{}}catch{}
                                if(name.Length==0)name=path.Length>0?Path.GetFileNameWithoutExtension(path):"(unknown)";
                                found[i.Process.Pid]=new(i.Process.Pid,name,path,"Has a file on this drive open",started,i.App??"",i.Type);
                            }
                }
            }finally{RmEndSession(h);}
        }
        return (found.Values.OrderBy(u=>u.Name).ToList(),files.Count);
    }
    static DateTime? Started(Process p)=>ProcessSafety.StartTime(p);
    static DateTime? RmStart(System.Runtime.InteropServices.ComTypes.FILETIME f)
    {
        long t=((long)f.dwHighDateTime<<32)|(uint)f.dwLowDateTime;
        try{return t>0?DateTime.FromFileTime(t):null;}catch{return null;}
    }

    /// <summary>True when this entry must never be stopped here (Windows process, service, critical, or FusionDeck).</summary>
    internal static bool IsProtected(User u)=>ProcessSafety.IsProtected(u.Name)||u.AppType==RmService||u.AppType==RmCritical;

    /// <summary>Ends a process after checking it is still the same one (same PID and start time).</summary>
    internal static void Stop(User u)
    {
        if(IsProtected(u))throw new InvalidOperationException("Windows system processes and services are never stopped here.");
        using var p=Process.GetProcessById(u.Pid);
        string live;
        try{live=p.ProcessName;}catch{throw new InvalidOperationException("That process has already closed.");}
        if(ProcessSafety.IsProtected(live))throw new InvalidOperationException("Windows system processes are never stopped here.");
        if(!live.Equals(u.Name,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("That process ID now belongs to a different program. Refresh the list.");
        var now=Started(p);
        if(u.Started is not {} s||now is null)
            throw new InvalidOperationException("Windows did not report when this process started, so FusionDeck can't confirm it is still the same program. Close it yourself.");
        if(now.Value!=s)throw new InvalidOperationException("That process has already closed (its process ID is now used by another program). Refresh the list.");
        p.Kill();
        p.WaitForExit(5000);
    }
    /// <summary>Restarts Windows Explorer (taskbar and folders close briefly).</summary>
    internal static async Task RestartExplorer()
    {
        foreach(var p in Process.GetProcessesByName("explorer"))using(p){try{p.Kill();}catch{}}
        await Task.Delay(3000);
        // Windows normally restarts the shell itself; start it only if it did not.
        if(Process.GetProcessesByName("explorer").Length==0)UserLaunch.Program(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"");
    }
}
