using System.Diagnostics;
using System.Runtime.InteropServices;
namespace PCOptimizer.Services;
internal sealed class AppTraffic:IDisposable
{
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(nint p,ref int size,bool order,int family,int cls,int reserved);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcpConnectionEStats(byte[] row,int type,[Out] byte[] rw,int v,int l,nint ros,int v2,int l2,[Out] byte[] data,int v3,int length);
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcpConnectionEStats(byte[] row,int type,byte[] rw,int v,int length,int offset);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcp6ConnectionEStats(byte[] row,int type,[Out] byte[] rw,int v,int l,nint ros,int v2,int l2,[Out] byte[] data,int v3,int length);
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcp6ConnectionEStats(byte[] row,int type,byte[] rw,int v,int length,int offset);
    static uint Enable(byte[] row,byte value)=>row.Length==56?SetPerTcp6ConnectionEStats(row,1,[value],0,1,0):SetPerTcpConnectionEStats(row,1,[value],0,1,0);
    readonly Dictionary<string,byte[]> owned=new();
    Dictionary<string,(long down,long up)> last=new();
    
    public record Rate(string Name,double Down,double Up);
    public List<Rate> Sample(){
        var all=new List<Rate>();Exception? problem=null;
        foreach(int family in new[]{2,23}){
            try{all.AddRange(Scan(family));}catch(Exception ex){problem=ex;}
        }
        if(all.Count==0 && problem!=null)throw problem;
        return all.GroupBy(r=>r.Name).Select(g=>new Rate(g.Key,g.Sum(r=>r.Down),g.Sum(r=>r.Up))).OrderByDescending(r=>r.Down+r.Up).ToList();
    }
    readonly Dictionary<int,long> times=new();
    List<Rate> Scan(int family){
        bool v6=family==23;
        int length=v6?56:24;
        long time=times.GetValueOrDefault(family);
        int size=0;
        GetExtendedTcpTable(0,ref size,false,family,5,0);
        if(size<4)throw new InvalidOperationException("Connection table unavailable");
        var p=Marshal.AllocHGlobal(size);
        try{
            uint result=GetExtendedTcpTable(p,ref size,false,family,5,0);
            if(result==122)return [];
            if(result!=0)throw new System.ComponentModel.Win32Exception((int)result);
            var next=last.Where(k=>k.Key.Length!=length*2).ToDictionary(p=>p.Key,p=>p.Value);
            var totals=new Dictionary<int,(long down,long up)>();
            long now=Stopwatch.GetTimestamp();
            double seconds=Math.Max(.01,Stopwatch.GetElapsedTime(time,now).TotalSeconds);
            int count=Marshal.ReadInt32(p);
            uint error=0;
            var present=new HashSet<string>();
            for(int i=0;i<count;i++){
                var row=new byte[length];Marshal.Copy(p+4+i*length,row,0,length);
                if(v6){
                    var state=BitConverter.ToInt32(row,48);
                    Array.Copy(row,0,row,4,48);
                    BitConverter.GetBytes(state).CopyTo(row,0);
                }
                if(BitConverter.ToInt32(row)!=5)continue;
                var key=Convert.ToHexString(row);
                present.Add(key);
                var rw=new byte[1];var data=new byte[96];
                uint rc=v6?GetPerTcp6ConnectionEStats(row,1,rw,0,1,0,0,0,data,0,data.Length):GetPerTcpConnectionEStats(row,1,rw,0,1,0,0,0,data,0,data.Length);
                if(rc!=0){error=rc;continue;}
                if(rw[0]==0){
                    rc=Enable(row,1);
                    if(rc!=0){error=rc;continue;}
                    owned[key]=row;next[key]=(0,0);continue;
                }
                long down=BitConverter.ToInt64(data,16),up=BitConverter.ToInt64(data,0);
                next[key]=(down,up);
                if(!last.TryGetValue(key,out var old))continue;
                int pid=BitConverter.ToInt32(row,length-4);
                var a=totals.GetValueOrDefault(pid);
                totals[pid]=(a.down+Math.Max(0,down-old.down),a.up+Math.Max(0,up-old.up));
            }
            foreach(var k in owned.Keys.Where(k=>k.Length==length*2&&!present.Contains(k)).ToArray())owned.Remove(k);
            last=next;times[family]=now;
            if(!next.Keys.Any(k=>k.Length==length*2) && error!=0)throw new System.ComponentModel.Win32Exception((int)error);
            return totals.OrderByDescending(x=>x.Value.down+x.Value.up).Select(x=>{
                string name="PID "+x.Key;
                try{using var proc=Process.GetProcessById(x.Key);name=proc.ProcessName+" · "+x.Key;}catch{}
                return new Rate(name,x.Value.down/seconds/1024,x.Value.up/seconds/1024);
            }).ToList();
        }finally{Marshal.FreeHGlobal(p);}
    }
    public void Dispose(){
        foreach(var row in owned.Values)Enable(row,0);
        owned.Clear();
    }
}
