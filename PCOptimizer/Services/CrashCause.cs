using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PCOptimizer.Services;

/// <summary>
/// Works out the most likely cause of an unexpected shutdown or an app crash from local Windows records around
/// that time (and FusionDeck's own PC history when it was recording). Read-only event log queries; call it off
/// the UI thread. It never guesses beyond the records: when nothing explains an incident it says so and lists
/// what was checked.
/// </summary>
internal static class CrashCause
{
    internal enum Sure { Clear, Likely, Unknown }
    internal record Evidence(DateTime At, string Source, string What);
    /// <summary>A next step. Tool: a FusionDeck feature title. Run/Args: a Windows tool. Changes: ask first.</summary>
    internal record Step(string Label, string? Tool = null, string? Run = null, string Args = "", bool Changes = false, string Ask = "");
    internal record Finding(DateTime At, string Cause, Sure Confidence, string Explanation, List<Evidence> Evidence, List<Step> Steps, List<string> Checked);

    // ---- reading the logs -----------------------------------------------------------------------------------

    record Raw(DateTime At, int Id, string Provider, Dictionary<string, string> Named, List<string> Values, string Message)
    {
        internal string Get(string name) => Named.GetValueOrDefault(name, "");
        internal string All => string.Join(" ", Values) + " " + Message;
    }

    static string Utc(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    static List<Raw> Read(string log, string condition, int max)
    {
        var list = new List<Raw>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, "*[System[" + condition + "]]") { ReverseDirection = true });
            for (int i = 0; i < max; i++)
            {
                using var item = reader.ReadEvent();
                if (item == null) break;
                var named = new Dictionary<string, string>();
                var values = new List<string>();
                try
                {
                    foreach (var data in XDocument.Parse(item.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data"))
                    {
                        values.Add(data.Value);
                        if ((string?)data.Attribute("Name") is { Length: > 0 } n) named[n] = data.Value;
                    }
                }
                catch { }
                string msg = "";
                try { msg = item.FormatDescription() ?? ""; } catch { }
                list.Add(new(item.TimeCreated ?? DateTime.MinValue, item.Id, item.ProviderName ?? "", named, values, msg));
            }
        }
        catch { /* a log that cannot be read adds no evidence */ }
        return list;
    }

    static string Between(DateTime from, DateTime to) => $"TimeCreated[@SystemTime>='{Utc(from)}' and @SystemTime<='{Utc(to)}']";

    static string FirstLine(string text, int max = 180)
    {
        var line = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > max ? line[..(max - 1)].TrimEnd() + "…" : line;
    }

    // ---- stop codes, modules and exception codes in plain words ---------------------------------------------

    internal static (string Name, string Meaning, string Kind) StopCode(uint code) => (code & 0x0FFFFFFF) switch
    {
        0x116 => ("VIDEO_TDR_FAILURE", "the graphics driver stopped responding and could not be recovered", "graphics"),
        0x117 => ("VIDEO_TDR_TIMEOUT_DETECTED", "the graphics driver stopped responding", "graphics"),
        0x9F => ("DRIVER_POWER_STATE_FAILURE", "a driver failed while the PC was going to sleep or waking up", "driver"),
        0x133 => ("DPC_WATCHDOG_VIOLATION", "a driver (often storage or graphics) took too long to respond", "driver"),
        0x1A => ("MEMORY_MANAGEMENT", "memory went wrong – faulty RAM or a driver writing where it should not", "memory"),
        0xEF => ("CRITICAL_PROCESS_DIED", "a core Windows process stopped – often damaged system files or a failing drive", "disk"),
        0x124 => ("WHEA_UNCORRECTABLE_ERROR", "the hardware itself reported an error (CPU, memory, power or heat)", "hardware"),
        0xD1 => ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "a driver used memory it should not have", "driver"),
        0xA => ("IRQL_NOT_LESS_OR_EQUAL", "a driver or Windows component used memory it should not have", "driver"),
        0x50 => ("PAGE_FAULT_IN_NONPAGED_AREA", "something read memory that was not there – a driver, RAM or antivirus", "memory"),
        0x3B => ("SYSTEM_SERVICE_EXCEPTION", "a driver or system service hit an error", "driver"),
        0x7E => ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "a driver hit an error it did not handle", "driver"),
        0xC2 => ("BAD_POOL_CALLER", "a driver misused Windows memory", "driver"),
        0x19 => ("BAD_POOL_HEADER", "Windows memory was damaged – usually a driver, sometimes RAM", "memory"),
        0x139 => ("KERNEL_SECURITY_CHECK_FAILURE", "Windows detected damaged data – often a driver", "driver"),
        0x101 => ("CLOCK_WATCHDOG_TIMEOUT", "a processor core stopped responding – hardware, overclocking or firmware", "hardware"),
        0x7A => ("KERNEL_DATA_INPAGE_ERROR", "Windows could not read data back from the drive", "disk"),
        0x154 => ("UNEXPECTED_STORE_EXCEPTION", "a problem reading from the drive or compressed memory", "disk"),
        0x24 => ("NTFS_FILE_SYSTEM", "the file system on a drive hit an error", "disk"),
        0x1E => ("KMODE_EXCEPTION_NOT_HANDLED", "a driver hit an error it did not handle", "driver"),
        0x7F => ("UNEXPECTED_KERNEL_MODE_TRAP", "a processor error – often hardware, heat or overclocking", "hardware"),
        0x21A => ("STATUS_SYSTEM_PROCESS_TERMINATED", "a core Windows process stopped", "disk"),
        _ => ("", "", "")
    };

    internal static string ModuleMeaning(string module)
    {
        string m = module.ToLowerInvariant();
        if (m.StartsWith("nvwgf") || m.StartsWith("nvd3d") || m.StartsWith("nvoglv") || m.StartsWith("nvlddmkm") || m.StartsWith("nvcuda") || m.StartsWith("nvapi")) return "the NVIDIA graphics driver";
        if (m.StartsWith("atiumd") || m.StartsWith("amdxx") || m.StartsWith("aticfx") || m.StartsWith("atig") || m.StartsWith("amdkmdag") || m.StartsWith("atikmdag")) return "the AMD graphics driver";
        if (m.StartsWith("igd") || m.StartsWith("ig9") || m.StartsWith("ig11") || m.StartsWith("igc64") || m.StartsWith("igdkmd")) return "the Intel graphics driver";
        if (m is "ntdll.dll") return "a core Windows library – the fault usually starts in the app itself";
        if (m is "kernelbase.dll") return "Windows passing on an error the app raised – the problem is usually in the app itself";
        if (m is "ucrtbase.dll" or "msvcrt.dll" || m.StartsWith("msvcp") || m.StartsWith("vcruntime")) return "the Visual C++ runtime – the problem is usually in the app itself";
        if (m is "clr.dll" or "coreclr.dll" or "clrjit.dll") return "the .NET runtime";
        if (m is "d3d11.dll" or "d3d12.dll" or "dxgi.dll" or "d3d9.dll" or "d3d12core.dll") return "DirectX (graphics)";
        if (m.StartsWith("audioses") || m.StartsWith("audioeng")) return "Windows audio";
        if (m.Length > 0 && m.EndsWith(".exe")) return "the app's own code";
        return "";
    }

    internal static string ExceptionMeaning(string code) => code.ToLowerInvariant().Replace("0x", "") switch
    {
        "c0000005" => "access violation – it used memory it should not have",
        "c0000409" => "stack buffer overrun – it detected damaged data and stopped itself",
        "e0434352" => ".NET exception – an unhandled error in a .NET app",
        "c0000374" => "heap corruption – its memory was damaged",
        "c00000fd" => "stack overflow",
        "e06d7363" => "C++ exception that was not handled",
        "80000003" => "breakpoint – the app stopped itself on purpose",
        "40000015" => "the app aborted itself",
        "c0000142" => "a DLL failed to start",
        "c0000135" => "a required DLL was not found",
        "c000041d" => "an unhandled error inside a Windows callback",
        "c0000096" => "privileged instruction",
        "c000001d" => "illegal instruction – sometimes an unstable overclock",
        _ => ""
    };

    static readonly Step DriverStep = new("Check driver updates", Tool: "Driver updates");
    static readonly Step MemoryStep = new("Run Windows Memory Diagnostic", Run: "mdsched.exe", Changes: true,
        Ask: "Open Windows Memory Diagnostic? It offers to restart the PC now or at the next start to test the memory. Save your work first. Nothing is changed until you choose in that window.");
    static readonly Step DiskStep = new("Check the drive", Tool: "SSD health");
    static readonly Step CoolingStep = new("Check cooling", Tool: "Cooling health");
    static readonly Step ChargerStep = new("Check charger and battery", Tool: "Charger detective");
    static readonly Step DumpStep = new("Open crash dump folder", Run: "explorer.exe", Args: @"C:\Windows\Minidump");
    static readonly Step EventStep = new("Open Event Viewer", Run: "eventvwr.msc");

    static List<Step> StepsFor(string kind) => kind switch
    {
        "graphics" => [DriverStep],
        "driver" => [DriverStep],
        "memory" => [MemoryStep, DriverStep],
        "disk" => [DiskStep],
        "hardware" => [CoolingStep, MemoryStep],
        _ => [DriverStep]
    };

    // ---- unexpected shutdowns ---------------------------------------------------------------------------------

    /// <summary>
    /// One finding per shutdown (Kernel-Power 41 and EventLog 6008 records of the same restart are merged), newest
    /// first, at most <paramref name="max"/>.
    /// </summary>
    internal static List<Finding> Shutdowns(IEnumerable<WindowsReadings.Event> records, int max = 12)
    {
        var boots = new List<List<WindowsReadings.Event>>();
        foreach (var e in records.OrderByDescending(x => x.At))
        {
            var same = boots.FirstOrDefault(b => Math.Abs((b[0].At - e.At).TotalMinutes) < 3);
            if (same != null) same.Add(e); else boots.Add([e]);
        }
        var frames = Load();
        return boots.Take(max).Select(b => Shutdown(b, frames)).ToList();
    }

    static Observations.Frame[] Load()
    {
        try { return Observations.Load<Observations.Frame>("PcTimeline"); } catch { return []; }
    }

    static Finding Shutdown(List<WindowsReadings.Event> records, Observations.Frame[] frames)
    {
        var boot = records.Min(x => x.At);
        var evidence = new List<Evidence>();
        var checkedList = new List<string>();
        var kp = records.FirstOrDefault(x => x.Id == 41);

        // When did Windows start again, and what was the last thing it logged before that?
        var start = Read("System", $"Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12 and {Between(boot.AddMinutes(-30), boot.AddSeconds(5))}", 1)
            .FirstOrDefault()?.At ?? boot;
        var last = Read("System", $"TimeCreated[@SystemTime<'{Utc(start.AddSeconds(-1))}']", 1).FirstOrDefault()?.At;
        var stopped = last ?? start.AddMinutes(-10);
        var from = stopped.AddMinutes(-10);
        if (last is { } l) evidence.Add(new(l, "Windows", "Last record before the restart – the PC stopped some time after this"));

        // Kernel-Power 41 fields
        uint bug = 0; bool longPress = false, button = false, sleeping = false;
        if (kp != null)
        {
            checkedList.Add("Kernel-Power 41 record");
            uint.TryParse(kp.Get("BugcheckCode"), out bug);
            longPress = kp.Get("LongPowerButtonPressDetected").Equals("true", StringComparison.OrdinalIgnoreCase);
            button = ulong.TryParse(kp.Get("PowerButtonTimestamp"), out var ts) && ts != 0;
            sleeping = kp.Get("SleepInProgress") is { Length: > 0 } sip && sip != "0" && !sip.Equals("false", StringComparison.OrdinalIgnoreCase);
            var parts = new List<string>();
            parts.Add(bug != 0 ? $"stop code 0x{bug:X}" : "no stop code");
            if (longPress) parts.Add("power button held down");
            else if (button) parts.Add("power button pressed");
            if (sleeping) parts.Add("sleep or wake in progress");
            evidence.Add(new(kp.At, "Kernel-Power 41", "Restarted without shutting down cleanly: " + string.Join(", ", parts)));
        }
        else checkedList.Add("Kernel-Power 41 record (none for this restart)");

        // Blue screen records written while Windows started again
        checkedList.Add("Blue screen records (BugCheck 1001)");
        string driver = "";
        foreach (var r in Read("System", $"(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] or Provider[@Name='BugCheck']) and EventID=1001 and {Between(start.AddMinutes(-2), boot.AddMinutes(20))}", 4))
        {
            var hex = Regex.Match(r.All, @"0x([0-9a-fA-F]{8})");
            if (hex.Success && bug == 0) bug = Convert.ToUInt32(hex.Groups[1].Value, 16);
            var sys = Regex.Match(r.All, @"\b[\w\-]+\.sys\b", RegexOptions.IgnoreCase);
            if (sys.Success && driver.Length == 0) driver = sys.Value;
            evidence.Add(new(r.At, "BugCheck 1001", FirstLine(r.Message.Length > 0 ? r.Message : r.All)));
        }

        // What happened in the ten minutes before the PC stopped
        checkedList.Add("Hardware errors (WHEA)");
        checkedList.Add("Graphics driver resets");
        checkedList.Add("Disk and file system errors");
        checkedList.Add("Planned restarts (User32 1074)");
        bool whea = false, display = false, disk = false, planned = false;
        string displayDriver = "", plannedText = "";
        var before = Read("System", "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] or Provider[@Name='Display'] or Provider[@Name='nvlddmkm'] or Provider[@Name='disk'] or Provider[@Name='Ntfs'] or Provider[@Name='Microsoft-Windows-Ntfs'] or Provider[@Name='Microsoft-Windows-Kernel-Power'] or Provider[@Name='User32']) and "
            + Between(from, start.AddSeconds(-1)), 200);
        foreach (var r in before.OrderBy(x => x.At))
        {
            string p = r.Provider;
            if (p.EndsWith("WHEA-Logger")) { whea = true; evidence.Add(new(r.At, "WHEA-Logger " + r.Id, "Hardware error: " + FirstLine(r.Message))); }
            else if (p == "Display" && r.Id == 4101)
            {
                display = true;
                var m = Regex.Match(r.Message, @"driver\s+(\S+)\s+stopped", RegexOptions.IgnoreCase);
                if (m.Success) displayDriver = m.Groups[1].Value;
                evidence.Add(new(r.At, "Display 4101", "Graphics driver stopped responding and was reset"));
            }
            else if (p == "nvlddmkm" && r.Id is 13 or 14) { display = true; displayDriver = "nvlddmkm"; evidence.Add(new(r.At, "nvlddmkm " + r.Id, "NVIDIA graphics driver error")); }
            else if (p == "disk" && r.Id is 7 or 51 or 153)
            {
                disk = true;
                evidence.Add(new(r.At, "disk " + r.Id, r.Id switch { 7 => "Bad block on a drive", 51 => "Error while reading or writing the page file", _ => "A drive operation had to be retried" }));
            }
            else if (p.EndsWith("Ntfs") && r.Id == 55) { disk = true; evidence.Add(new(r.At, "Ntfs 55", "File system damage found on a drive")); }
            else if (p.EndsWith("Kernel-Power") && r.Id is 105 or 125) evidence.Add(new(r.At, "Kernel-Power " + r.Id, FirstLine(r.Message.Length > 0 ? r.Message : "Windows power event")));
            else if (p == "User32" && r.Id == 1074)
            {
                planned = true;
                string proc = r.Values.Count > 0 ? System.IO.Path.GetFileName(r.Values[0].Split(' ')[0]) : "";
                string reason = r.Values.Count > 2 ? r.Values[2] : "";
                string kind = r.Values.Count > 4 ? r.Values[4] : "restart";
                plannedText = $"{kind} requested{(proc.Length > 0 ? " by " + proc : "")}{(reason.Length > 0 ? ": " + reason : "")}";
                evidence.Add(new(r.At, "User32 1074", plannedText.Length > 0 ? char.ToUpper(plannedText[0]) + plannedText[1..] : FirstLine(r.Message)));
            }
        }

        // FusionDeck's own history: battery and temperature just before
        bool flat = false, hot = false;
        double? lowCharge = null, peak = null;
        var window = frames.Where(f => f.At >= from && f.At <= start).ToArray();
        if (window.Length > 0)
        {
            checkedList.Add("Battery and CPU temperature in FusionDeck history");
            var lastFrame = window.MaxBy(f => f.At)!;
            if (!lastFrame.Ac && lastFrame.Charge is { } c && c < 5) { flat = true; lowCharge = c; evidence.Add(new(lastFrame.At, "FusionDeck history", $"On battery at {c:0} %")); }
            peak = window.Max(f => f.Temp ?? 0);
            if (peak >= 95) { hot = true; var at = window.First(f => f.Temp == peak).At; evidence.Add(new(at, "FusionDeck history", $"CPU at {peak:0} °C")); }
        }
        else checkedList.Add("FusionDeck history (nothing saved for that time)");

        evidence = evidence.OrderBy(e => e.At).ToList();
        string cause, why; Sure sure; List<Step> steps;
        string extra = whea ? " A hardware error was logged just before." : display ? " The graphics driver was reset just before." : disk ? " Drive errors were logged just before." : "";
        if (longPress)
        {
            cause = "Power button held down (forced off)"; sure = Sure.Clear;
            why = "Someone held the power button until the PC turned off – usually because it had frozen." + extra;
            steps = display ? [DriverStep] : whea ? [CoolingStep, MemoryStep] : disk ? [DiskStep] : [EventStep];
        }
        else if (bug != 0)
        {
            var (name, meaning, kind) = StopCode(bug);
            cause = $"Crashed with a blue screen (stop code 0x{bug:X}{(name.Length > 0 ? " " + name : "")})"; sure = Sure.Clear;
            why = (meaning.Length > 0 ? "This stop code means " + meaning + "." : "Windows stopped with this error code.")
                + (driver.Length > 0 ? $" The crash record names {driver}" + (ModuleMeaning(driver) is { Length: > 0 } dm ? $" ({dm})." : ".") : "")
                + @" A crash dump may have been saved in C:\Windows\Minidump.";
            steps = StepsFor(kind); steps.Add(DumpStep);
        }
        else if (planned)
        {
            cause = "Planned restart or shutdown that did not finish cleanly"; sure = Sure.Likely;
            why = $"Just before, a {plannedText}. It was planned, not a crash – but Windows did not finish shutting down normally.";
            steps = [EventStep];
        }
        else if (whea)
        {
            cause = "Hardware error just before it stopped"; sure = Sure.Likely;
            why = "Windows logged a hardware error (WHEA) minutes before. Common causes: heat, unstable memory or CPU, or the power supply.";
            steps = [CoolingStep, MemoryStep];
        }
        else if (display)
        {
            cause = "Graphics driver stopped responding just before"; sure = Sure.Likely;
            why = $"The graphics driver{(displayDriver.Length > 0 ? " (" + displayDriver + ")" : "")} was reset shortly before the PC stopped.";
            steps = [DriverStep];
        }
        else if (disk)
        {
            cause = "Drive errors just before it stopped"; sure = Sure.Likely;
            why = "Windows logged errors reading or writing a drive shortly before. Back up important files and check the drive.";
            steps = [DiskStep];
        }
        else if (flat)
        {
            cause = "Battery ran out"; sure = Sure.Likely;
            why = $"FusionDeck recorded {lowCharge:0} % on battery just before the PC stopped.";
            steps = [ChargerStep];
        }
        else if (hot)
        {
            cause = "Overheating"; sure = Sure.Likely;
            why = $"FusionDeck recorded the CPU at {peak:0} °C just before. A PC can switch itself off to protect itself.";
            steps = [CoolingStep];
        }
        else if (sleeping)
        {
            cause = "Stopped during sleep or wake"; sure = Sure.Likely;
            why = "Windows was asleep, going to sleep or waking up when it stopped. Common causes: the battery ran out during sleep, or a driver failed on sleep or wake.";
            steps = [ChargerStep, DriverStep];
        }
        else if (button)
        {
            cause = "Power button pressed while Windows was running"; sure = Sure.Likely;
            why = "Windows recorded a power button press before it went off without shutting down normally.";
            steps = [EventStep];
        }
        else if (kp != null)
        {
            cause = "Stopped without a stop code (power loss or freeze)"; sure = Sure.Unknown;
            why = "Windows did not record a stop code. That fits the battery running out, a power cut, or a hard freeze. The records cannot tell these apart.";
            steps = [ChargerStep, CoolingStep];
        }
        else
        {
            cause = "No cause recorded"; sure = Sure.Unknown;
            why = "Windows only recorded that the previous shutdown was unexpected. Nothing else in the checked records explains it.";
            steps = [EventStep];
        }
        return new(boot, cause, sure, why, evidence, steps, checkedList);
    }

    // ---- app crashes ------------------------------------------------------------------------------------------

    static string Field(WindowsReadings.Event e, string name, string pattern)
    {
        var v = e.Get(name).Trim();
        if (v.Length > 0) return v;
        var m = Regex.Match(e.Message, pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    /// <summary>The most likely cause for a group of crashes or hangs of the same app.</summary>
    internal static Finding App(IReadOnlyList<WindowsReadings.Event> group)
    {
        var latest = group[0];
        var evidence = new List<Evidence>();
        var checkedList = new List<string> { "Application Error / Hang records" };
        string app = Field(latest, "AppName", @"Faulting application name:\s*([^,\r\n]+)");
        if (latest.Id == 1002)
        {
            foreach (var e in group.Take(5)) evidence.Add(new(e.At, "Application Hang 1002", FirstLine(e.Message)));
            return new(latest.At, $"{(app.Length > 0 ? app : "The app")} stopped responding", Sure.Unknown,
                $"Windows closed it after it stopped responding{(group.Count > 1 ? $" ({group.Count} times)" : "")}. Windows does not record why an app hangs – a busy disk, low memory or a bug in the app are common reasons.",
                evidence, [new("See performance history", Tool: "Performance timeline")], checkedList);
        }
        var modules = group.Select(e => Field(e, "ModuleName", @"Faulting module name:\s*([^,\r\n]+)")).Where(m => m.Length > 0).ToList();
        string module = modules.GroupBy(m => m, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "";
        int sameModule = modules.Count(m => m.Equals(module, StringComparison.OrdinalIgnoreCase));
        string code = Field(latest, "ExceptionCode", @"Exception code:\s*(0x[0-9a-fA-F]+)");
        if (code.Length > 0 && !code.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) code = "0x" + code;
        string codeMeaning = ExceptionMeaning(code);
        foreach (var e in group.Take(5))
        {
            string mod = Field(e, "ModuleName", @"Faulting module name:\s*([^,\r\n]+)");
            string ex = Field(e, "ExceptionCode", @"Exception code:\s*(0x[0-9a-fA-F]+)");
            evidence.Add(new(e.At, "Application Error 1000", $"Module {(mod.Length > 0 ? mod : "not recorded")}{(ex.Length > 0 ? " · exception " + (ex.StartsWith("0x") ? ex : "0x" + ex) : "")}"));
        }
        // .NET apps: the runtime writes the real error just before
        if (code.Equals("0xe0434352", StringComparison.OrdinalIgnoreCase))
        {
            checkedList.Add(".NET Runtime 1026 records");
            foreach (var r in Read("Application", $"Provider[@Name='.NET Runtime'] and EventID=1026 and {Between(latest.At.AddMinutes(-2), latest.At.AddSeconds(5))}", 3))
            {
                var info = Regex.Match(r.Message, @"Exception Info:\s*([^\r\n]+)");
                evidence.Add(new(r.At, ".NET Runtime 1026", info.Success ? "Exception: " + info.Groups[1].Value.Trim() : FirstLine(r.Message)));
            }
        }
        string meaning = module.Length > 0 ? ModuleMeaning(module) : "";
        bool graphics = meaning.Contains("graphics driver");
        string cause = module.Length == 0 ? $"{(app.Length > 0 ? app : "The app")} closed unexpectedly – no module recorded"
            : $"Crashed inside {module}" + (meaning.Length > 0 ? " – " + meaning : "");
        var sure = module.Length == 0 ? Sure.Unknown : graphics && sameModule >= 2 ? Sure.Clear : Sure.Likely;
        string why = (codeMeaning.Length > 0 ? $"Error {code}: {codeMeaning}. " : code.Length > 0 ? $"Error {code}. " : "")
            + (group.Count > 1 ? (sameModule == group.Count && module.Length > 0 ? $"Same module all {group.Count} times." : $"{group.Count} crashes recorded.") : "One crash recorded.");
        List<Step> steps = graphics ? [DriverStep] : [];
        return new(latest.At, cause, sure, why.Trim(), evidence.OrderByDescending(e => e.At).ToList(), steps, checkedList);
    }

    /// <summary>The cause for a Windows stop error (WER 1001) group on its own.</summary>
    internal static Finding StopError(IReadOnlyList<WindowsReadings.Event> group)
    {
        var latest = group[0];
        var all = latest.Message + " " + string.Join(" ", latest.Data.Values);
        var hex = Regex.Match(all, @"0x([0-9a-fA-F]{8})");
        uint bug = hex.Success ? Convert.ToUInt32(hex.Groups[1].Value, 16) : 0;
        var sys = Regex.Match(all, @"\b[\w\-]+\.sys\b", RegexOptions.IgnoreCase);
        var (name, meaning, kind) = StopCode(bug);
        var ev = group.Take(5).Select(e => new Evidence(e.At, "BugCheck 1001", FirstLine(e.Message))).ToList();
        var steps = StepsFor(kind); steps.Add(DumpStep);
        if (bug == 0) return new(latest.At, "Blue screen – stop code not readable", Sure.Unknown, @"Windows recorded a blue screen but the stop code could not be read here. A crash dump may be in C:\Windows\Minidump.", ev, steps, ["BugCheck 1001 records"]);
        return new(latest.At, $"Blue screen, stop code 0x{bug:X}{(name.Length > 0 ? " " + name : "")}", Sure.Clear,
            (meaning.Length > 0 ? "This stop code means " + meaning + "." : "Windows stopped with this error code.")
            + (sys.Success ? $" The record names {sys.Value}." : "") + @" A crash dump may be in C:\Windows\Minidump.", ev, steps, ["BugCheck 1001 records"]);
    }
}
