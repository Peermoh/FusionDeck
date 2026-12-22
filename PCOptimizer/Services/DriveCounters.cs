using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Numerics;
namespace PCOptimizer.Services;

internal static class DriveCounters
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle disk,uint op,byte[] input,int length,[Out] byte[] output,int size,out int returned,IntPtr overlap);

    // IOCTL_STORAGE_QUERY_PROPERTY, NVMe SMART health log 02h. No write access.
    internal static IEnumerable<string> Read(int number)
    {
        if(number<0)return [];
        try
        {
            using var disk=CreateFile(@"\\.\PhysicalDrive"+number,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            if(disk.IsInvalid)return [];
            byte[] query=new byte[560],reply=new byte[560];
            int[] fields=[50,0,3,2,2,0,40,512];
            Buffer.BlockCopy(fields,0,query,0,fields.Length*4);
            if(DeviceIoControl(disk,0x2D1400,query,query.Length,reply,reply.Length,out int count,IntPtr.Zero))
                return Decode(reply,count);
        }
        catch(Exception){}
        return [];
    }
    internal static string[] Decode(byte[] reply,int count)
    {
        int Field(int index)=>BitConverter.ToInt32(reply,index*4);
        if(count<560||count>reply.Length||Field(0)!=48||Field(1)!=48||Field(2)!=3||Field(3)!=2||
           Field(6)<40||Field(6)>count-520||Field(7)<512||Field(7)>count-8-Field(6))return [];
        int start=8+Field(6);
        if(reply.AsSpan(start,512).IndexOfAnyExcept((byte)0)<0||reply[start]==255)return [];
        var result=new List<string>();
        void Counter(string label,int offset,string unit="")
        {
            var bytes=reply.AsSpan(start+offset,16);
            if(bytes.IndexOfAnyExcept((byte)255)<0)return;
            var value=new BigInteger(bytes,true,false);
            result.Add($"{label}   {value:N0}{unit}");
        }
        Counter("Power cycles",112);
        Counter("Power-on time",128," h");
        Counter("Unsafe shutdowns",144);
        Counter("Media errors",160);
        result.Add($"NVMe wear   {reply[start+5]}%");
        result.Add($"SMART flags   {reply[start]}");
        if(reply[start+3]<=100)result.Add($"Spare capacity   {reply[start+3]}%");
        var written=new BigInteger(reply.AsSpan(start+48,16),true,false);
        if(written<=ulong.MaxValue)result.Add($"Data written   {(double)written*0.000000512:N2} TB");
        return result.ToArray();
    }
}
