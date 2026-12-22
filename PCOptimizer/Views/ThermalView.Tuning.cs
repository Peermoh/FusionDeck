using System.Management;
using System.Windows;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class ThermalView
{
    bool readingSensors;
    List<ElectricalReading>? trialReadings;
    readonly DispatcherTimer sensorTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    void SetupTune()
    {
        sensorTimer.Tick+=(_,_)=>{
            // The sensor library wakes every core to read it; only do that while someone is looking (or a trial needs it).
            if(trialReadings==null&&(!PCOptimizer.Helpers.Motion.AppActive||Window.GetWindow(this) is {WindowState:WindowState.Minimized}))return;
            RefreshSensors();};
    }
    void SensorVisibility(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!(bool)e.NewValue){sensorTimer.Stop();return;}
        sensorTimer.Start();
        RefreshSensors();
    }
    // Built-in sensors first; the LibreHardwareMonitor app's WMI provider stays as a fallback.
    static async Task<(ElectricalReading,string)> ReadElectricalAsync()
    {
        await HardwareSensors.WaitAsync(TimeSpan.FromSeconds(1.5));
        var builtIn=HardwareSensors.Electrical();
        if(builtIn!=default)return (builtIn,"Built-in sensors"+(builtIn.Volts!=null&&HardwareSensors.VoltageKind.Length>0?"   ·   voltage: "+HardwareSensors.VoltageKind:""));
        try{var wmi=ReadElectrical();if(wmi!=default)return (wmi,"LibreHardwareMonitor app");}
        catch(Exception){}
        return (default,HardwareSensors.MissingCpuReason());
    }
    static ElectricalReading ReadElectrical()
    {
        ElectricalReading result=default;
        using var query=new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
            "SELECT Parent, Name, SensorType, Value FROM Sensor WHERE SensorType='Voltage' OR SensorType='Power'");
        query.Options.Timeout=TimeSpan.FromSeconds(2);
        using var rows=query.Get();
        foreach(ManagementObject row in rows)
        using(row)
            result=result.Add(row["Parent"] as string,row["SensorType"] as string,row["Name"] as string,Convert.ToDouble(row["Value"]));
        return result;
    }
    async void RefreshSensors()
    {
        if(readingSensors||!SensorStrip.IsVisible)return;
        if(trialReadings==null&&Window.GetWindow(this) is not {IsVisible:true,WindowState:not WindowState.Minimized})return;
        readingSensors=true;
        var run=trialReadings;
        var read=Task.Run(ReadElectricalAsync);
        ElectricalReading sample=default;
        string? failure=null,source=null;
        try{(sample,source)=await read.WaitAsync(TimeSpan.FromSeconds(4));if(sample==default)failure=source;}
        catch(TimeoutException){failure="Sensor request timed out.";}
        catch(Exception){failure="Sensors could not be reached.";}
        if(SensorStrip.IsVisible)
        {
            TuneVolts.Text=sample.Volts is double v?$"{v:0.000} V":"Unavailable";
            TuneWatts.Text=sample.Watts is double w?$"{w:0.0} W":"Unavailable";
            string why=sample.Volts==null||sample.Watts==null?"   ·   Why unavailable? "+HardwareSensors.MissingCpuReason():"";
            TuneSource.Text=sample==default?"Why unavailable? "+(failure??HardwareSensors.MissingCpuReason()):
                $"{source}   ·   {DateTime.Now:T}"+why;
            if(run!=null&&run==trialReadings)run.Add(sample);
            OverviewTick();
        }
        // Never queue additional work behind a stalled WMI provider.
        try{await read;}catch(Exception){}finally{readingSensors=false;}
    }
    void TuneChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!_loading&&IsLoaded)UpdateCurve();
    }
}
