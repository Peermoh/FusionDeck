using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace PCOptimizer.Network;

public static class Driver
{
    public const string Url="https://github.com/basil00/WinDivert/releases/download/v2.2.2/WinDivert-2.2.2-A.zip";
    const string Digest="63CB41763BB4B20F600B6DE04E991A9C2BE73279E317D4D82F237B150C5F3F15";
    static readonly Dictionary<string,string> Files=new(){
        ["WinDivert.dll"]="C1E060EE19444A259B2162F8AF0F3FE8C4428A1C6F694DCE20DE194AC8D7D9A2",
        ["WinDivert64.sys"]="8DA085332782708D8767BCACE5327A6EC7283C17CFB85E40B03CD2323A90DDC2"
    };
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PC Optimizer Network 2.2.2");
    static bool Valid(Stream input,string expected)=>Convert.ToHexString(SHA256.HashData(input))==expected;
    public static bool Ready{
        get{
            try{
                foreach(var file in Files){
                    using var input=File.OpenRead(Path.Combine(Folder,file.Key));
                    if(!Valid(input,file.Value))return false;
                }
                return true;
            }catch{return false;}
        }
    }
    public static Dictionary<string,byte[]> Verify(byte[] zip){
        using var stream=new MemoryStream(zip);
        if(!Valid(stream,Digest))throw new InvalidDataException("Driver download failed verification.");
        stream.Position=0;
        using var archive=new ZipArchive(stream);
        Dictionary<string,byte[]> result=new();
        foreach(var file in Files){
            using var input=archive.GetEntry("WinDivert-2.2.2-A/x64/"+file.Key)!.Open();
            using var output=new MemoryStream();
            input.CopyTo(output);output.Position=0;
            if(!Valid(output,file.Value))throw new InvalidDataException("Unexpected component.");
            result[file.Key]=output.ToArray();
        }
        using var license=archive.GetEntry("WinDivert-2.2.2-A/LICENSE")!.Open();
        using var text=new MemoryStream();license.CopyTo(text);result["LICENSE.txt"]=text.ToArray();
        return result;
    }
    public static async Task Install(CancellationToken token){
        using var http=new HttpClient{MaxResponseContentBufferSize=12000000};
        var verified=Verify(await http.GetByteArrayAsync(Url,token).ConfigureAwait(false));
        Directory.CreateDirectory(Folder);
        if(File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Invalid driver folder.");
        foreach(var file in verified){
            var temp=Path.Combine(Folder,Path.GetRandomFileName());
            try{
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))output.Write(file.Value);
                File.Move(temp,Path.Combine(Folder,file.Key),true);
            }finally{File.Delete(temp);}
        }
        if(!Ready)throw new IOException("Driver components unavailable.");
    }
    static readonly Lazy<nint> Library=new(()=>{
        if(!Ready)throw new IOException("Install the verified driver first.");
        return NativeLibrary.Load(Path.Combine(Folder,"WinDivert.dll"));
    });
    static Driver()=>NativeLibrary.SetDllImportResolver(typeof(Driver).Assembly,(name,_,_)=>name=="WinDivert"?Library.Value:0);
    [DllImport("WinDivert",SetLastError=true)] internal static extern nint WinDivertOpen(string filter,int layer,short priority,ulong flags);
    [DllImport("WinDivert",SetLastError=true)] internal static extern bool WinDivertRecv(nint h,[Out]byte[] packet,uint max,out uint size,[Out]byte[] address);
    [DllImport("WinDivert",SetLastError=true)] internal static extern bool WinDivertSend(nint h,byte[] packet,uint size,out uint sent,byte[] address);
    [DllImport("WinDivert")] internal static extern bool WinDivertShutdown(nint h,int how);
    [DllImport("WinDivert")] internal static extern bool WinDivertClose(nint h);
}
