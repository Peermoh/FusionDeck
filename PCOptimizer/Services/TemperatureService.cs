using System.Management;

namespace PCOptimizer.Services;

/// <summary>
/// Reads temperature from Windows' own ACPI thermal zones (no kernel driver needed).
/// Not every laptop exposes these; when none do, null is returned and the UI says "not available".
/// </summary>
public static class TemperatureService
{
    private static bool _perfCounterWorks = true, _acpiWorks = true;

    public static double? ReadCelsius()
    {
        // ASUS laptops report the real CPU temperature through ATKACPI – prefer it.
        try { if (AsusAcpi.Instance?.CpuTempC() is int asus) return asus; } catch { }
        // Any other PC: the built-in sensor library reads the real CPU temperature once PawnIO is installed.
        // Without PawnIO it cannot read the CPU, so it is not started just for this.
        try { if (HardwareSensors.PawnIoInstalled && HardwareSensors.CpuTemperature() is double cpu) return Math.Round(cpu, 1); } catch { }

        var readings = new List<double>();

        if (_perfCounterWorks)
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\CIMV2",
                    "SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
                foreach (ManagementObject o in s.Get())
                {
                    double k = Convert.ToDouble(o["HighPrecisionTemperature"] ?? 0) / 10.0;
                    if (k <= 0) k = Convert.ToDouble(o["Temperature"] ?? 0);
                    AddKelvin(readings, k);
                }
            }
            catch { _perfCounterWorks = false; }
        }

        if (readings.Count == 0 && _acpiWorks)
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                foreach (ManagementObject o in s.Get())
                    AddKelvin(readings, Convert.ToDouble(o["CurrentTemperature"] ?? 0) / 10.0);
            }
            catch { _acpiWorks = false; }
        }
        return readings.Count > 0 ? readings.Max() : null;
    }

    private static void AddKelvin(List<double> list, double kelvin)
    {
        double c = kelvin - 273.15;
        if (c is > 5 and < 125) list.Add(c); // ignore bogus/placeholder values
    }
}
