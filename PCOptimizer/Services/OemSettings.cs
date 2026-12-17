using System.Management;
namespace PCOptimizer.Services;
internal record OemSettings(string Brand,string Label,string Current,string[] Values)
{
    const string Lenovo=@"root\wmi",HP=@"root\HP\InstrumentedBIOS";
    const string Policy="AdaptiveThermalManagementAC";
    static ManagementObject First(string scope,string table){
        using var search=new ManagementObjectSearcher(scope,"SELECT * FROM "+table);
        using var rows=search.Get();
        return rows.Cast<ManagementObject>().First();
    }
    public static async Task<OemSettings?> Read(){
        if(DeviceInfo.IsDell){
            var mode=await DellThermal.GetModeAsync();
            return mode!=null && DellThermal.Modes.Contains(mode)?new("Dell","Dell thermal management",mode,DellThermal.Modes):null;
        }
        var maker=DeviceInfo.Current.Value.Maker.ToUpperInvariant();
        bool lenovo=maker.Contains("LENOVO");
        if(!lenovo&&!maker.Contains("HEWLETT")&&!maker.StartsWith("HP"))return null;
        using var query=new ManagementObjectSearcher(lenovo?Lenovo:HP,lenovo?"SELECT * FROM Lenovo_BiosSetting":"SELECT * FROM HP_BIOSEnumeration");
        using var data=query.Get();
        foreach(ManagementObject row in data){
            if(lenovo){
                string[] field=(row["CurrentSetting"]?.ToString()??"").Split(',', ';');
                if(field.Length<2||field[0]!=Policy)continue;
                using var choices=First(Lenovo,"Lenovo_GetBiosSelections");
                using var input=choices.GetMethodParameters("GetBiosSelections");
                input["Item"]=Policy;
                using var response=choices.InvokeMethod("GetBiosSelections",input,null);
                var values=(response["Selections"]?.ToString()??"").Split(',').Select(v=>v.Trim()).Where(v=>v is "MaximizePerformance" or "Balanced").Distinct().ToArray();
                if(values.Length==2 && values.Contains(field[1]))return new("Lenovo",Policy,field[1],values);
            }else{
                string name=row["Name"]?.ToString()??"";
                if(!name.Equals("Fan Always on while on AC Power",StringComparison.OrdinalIgnoreCase)||Convert.ToBoolean(row["IsReadOnly"]))continue;
                var values=(row["PossibleValues"] as string[]??[]).Where(v=>v.ToLowerInvariant() is "enable" or "disable" or "enabled" or "disabled").ToArray();
                string current=row["CurrentValue"]?.ToString()??"";
                if(values.Length==2&&values.Contains(current))return new("HP",name,current,values);
            }
        }
        return null;
    }
    public async Task Apply(string target){
        var current=await Read();
        if(current==null||current.Brand!=Brand||current.Label!=Label||current.Current!=Current||!current.Values.Contains(target))throw new InvalidOperationException("Settings changed. Detect again.");
        if(Brand=="Dell"){
            var result=await DellThermal.SetModeAsync(target,null);
            if(!result.ok)throw new InvalidOperationException(result.message);
        }else if(Brand=="HP"){
            using var hp=First(HP,"HP_BIOSSettingInterface");
            using var args=hp.GetMethodParameters("SetBIOSSetting");
            args["Name"]=Label;args["Value"]=target;
            using var result=hp.InvokeMethod("SetBIOSSetting",args,null);
            if(result["Return"]?.ToString()!="0")throw new InvalidOperationException("HP declined this setting. Check the firmware policy.");
        }else if(Brand=="Lenovo"){
            using var set=First(Lenovo,"Lenovo_SetBiosSetting");
            using var save=First(Lenovo,"Lenovo_SaveBiosSettings");
            using var args=set.GetMethodParameters("SetBiosSetting");
            args["parameter"]=Policy+","+target;
            using var result=set.InvokeMethod("SetBiosSetting",args,null);
            if(result["return"]?.ToString()!="Success")throw new InvalidOperationException("Lenovo declined this setting.");
            using var status=save.InvokeMethod("SaveBiosSettings",null,null);
            if(status["return"]?.ToString()!="Success")throw new InvalidOperationException("Lenovo could not save this setting. Check the firmware.");
        }
    }
}
