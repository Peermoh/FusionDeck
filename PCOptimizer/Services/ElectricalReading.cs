namespace PCOptimizer.Services;

internal readonly record struct ElectricalReading(double? Volts,double? Watts)
{
    internal ElectricalReading Add(string? parent,string? type,string? name,double value)
    {
        if(parent is not ("/amdcpu/0" or "/intelcpu/0" or "/cpu/0"))return this;
        return (type,name) switch
        {
            ("Voltage","CPU Core" or "Core Voltage" or "CPU Core Voltage" or "CPU VCore" or "Vcore" or "CPU Core (SVI2 TFN)") when value is >0 and <=2 => this with {Volts=value},
            ("Power","CPU Package" or "CPU Package Power" or "Package") when value is >0 and <=1000 => this with {Watts=value},
            _=>this
        };
    }
}

internal readonly record struct ElectricalSummary(double? Volts,double? Watts)
{
    internal static ElectricalSummary From(List<ElectricalReading> readings)
    {
        // At least 20 two-second samples, with no missing values for this channel.
        if(readings.Count<20)return default;
        return new(readings.All(x=>x.Volts.HasValue)?readings.Average(x=>x.Volts):null,
                   readings.All(x=>x.Watts.HasValue)?readings.Average(x=>x.Watts):null);
    }
    internal string Display=>"Average   "+(Volts is double v?$"{v:0.000} V":"Voltage unavailable")
        +"   ·   "+(Watts is double w?$"{w:0.0} W":"Power unavailable");
    internal string Compare(ElectricalSummary baseline,double loadDelta,double clockRatio)
    {
        if(Math.Abs(loadDelta)>5||!(clockRatio is >=0.97 and <=1.03))
            return "Load or clock differed too much to compare efficiency.";
        string voltage=(Volts-baseline.Volts) is double d?$"   ·   {d*1000:+0;-0;0} mV":"";
        return (Watts-baseline.Watts) is double delta && baseline.Watts>0
            ?$"At similar load and clock   {delta:+0.0;-0.0;0.0} W ({100*delta/baseline.Watts:+0.0;-0.0;0.0}%)"+voltage
            :"Insufficient package power samples to compare efficiency."+voltage;
    }
}
