using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>One device in this PC with its current driver and the best update found for it (from any source).</summary>
public sealed class DriverRow : System.ComponentModel.INotifyPropertyChanged
{
    public string Group { get; init; } = "";
    public string Name { get; init; } = "";
    public HwDevice? Hw { get; init; }
    public DriverUpdate? Wu { get; init; }          // update from Windows Update
    public VendorDriver? Vendor { get; init; }      // update from NVIDIA / ASUS
    public string Current => Hw?.Sub ?? (Vendor != null ? (Vendor.Installed.Length > 0 ? $"You have {Vendor.Installed}" : "") : Wu?.CurrentVersion is { Length: > 0 } v ? $"You have {v}" : "");
    public string Problem => Hw?.Problem ?? "";
    public bool HasProblem => Problem.Length > 0;
    public bool HasOffer => Wu != null || Vendor != null;
    /// <summary>Whether this offer is a recommended update (fixed when the row is made; ticking/unticking doesn't change it).</summary>
    public bool Recommended { get; init; }
    public bool IsAddOn => Vendor == null && Wu != null && Wu.Class.Equals("Extension", StringComparison.OrdinalIgnoreCase);
    public bool CanInstall => Wu != null || Vendor is { CanInstall: true };
    public string Offer => Vendor != null ? $"⬆ {Vendor.Source} {Vendor.Version}" + (Vendor.Date.Length > 0 ? $" ({Vendor.Date})" : "") + (Vendor.SizeText.Length > 0 ? $" · {Vendor.SizeText}" : "") + $" — {Vendor.Title}"
                         : Wu != null ? (IsAddOn ? "＋ Windows Update add-on: " : "⬆ Windows Update: ") + Wu.Title + (Wu.Date.Length > 0 ? $" ({Wu.Date})" : "") + (Wu.Size > 0 ? $" · {Format.Bytes(Wu.Size)}" : "")
                         : "";
    public string Note
    {
        get
        {
            var parts = new List<string>();
            if (Vendor?.Warning is { Length: > 0 } vw) parts.Add(vw);
            if (Wu?.Warning is { Length: > 0 } ww) parts.Add(ww);
            return string.Join(" ", parts);
        }
    }
    public bool HasNote => Note.Length > 0;
    public string CheckState {get;init;}="Not checked";
    public string Status => HasProblem ? "Problem"
        : HasOffer && Recommended ? "Update"
        : IsAddOn ? "Add-on"
        : HasOffer ? "Optional"
        : string.IsNullOrWhiteSpace(Hw?.Version)?"Version unknown":CheckState;
    public bool NeedsAttention => HasProblem || CanInstall || CheckState is "Update held" or "Manual update";

    private bool _sel;
    public bool IsSelected { get => _sel; set { _sel = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// One button, every source: reads the devices in this PC, then asks Windows Update, NVIDIA (if there's an NVIDIA GPU)
/// and ASUS (on ASUS PCs, for the detected model) at the same time, and puts the best update next to the device it's for.
/// </summary>
public static class DriverCheck
{
    public static async Task<(List<DriverRow> rows, List<string> notes)> RunAsync(IProgress<string> progress)
    {
        var notes = new List<string>();
        progress.Report("Reading the devices in this PC…");
        var hw = await Task.Run(HardwareDrivers.Scan);

        progress.Report("Asking Windows Update" + (DeviceInfo.IsAsus ? ", ASUS" : "") + " and NVIDIA for drivers for your hardware (1–3 minutes)…");
        var wuTask = DriverUpdateService.SearchAsync();
        var nvTask = Safe(VendorDrivers.NvidiaAsync(), "NVIDIA", notes);
        Task<List<VendorDriver>?> asusTask = Task.FromResult<List<VendorDriver>?>(null);
        if (DeviceInfo.IsAsus)
        {
            var model = await Task.Run(VendorDrivers.AsusModel);
            if (model.Length > 0) asusTask = Safe(VendorDrivers.AsusAsync(model), "ASUS", notes);
            else notes.Add("ASUS: couldn't read the model code, so ASUS's list was skipped.");
        }
        List<DriverUpdate> wu = new();
        try
        {
            var (list, err) = await wuTask;
            wu = list;
            if (err != null) notes.Add("Windows Update: " + err);
        }
        catch (Exception ex) { notes.Add("Windows Update: " + ex.Message); }
        var nv = await nvTask;
        var asus = await asusTask ?? new();

        // ----- put each offer next to its device -----
        var byName = hw.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var vendorFor = new Dictionary<HwDevice, VendorDriver>();
        var wuFor = new Dictionary<HwDevice, DriverUpdate>();
        var extra = new List<DriverRow>();

        // vendor (maker) offers win over Windows Update's for the same device when they're actually newer
        foreach (var v in asus.Concat(nv != null ? new[] { nv } : Array.Empty<VendorDriver>()))
        {
            if (!v.CanInstall) continue;
            if (v.State is not ("Update" or "Not installed")) continue; // up to date / can't compare / apps: not an update
            if (v.Device.Length > 0 && byName.TryGetValue(v.Device, out var d))
            {
                // NVIDIA's own newest beats ASUS's older NVIDIA package
                if (vendorFor.TryGetValue(d, out var have) && have.Source == "NVIDIA") continue;
                vendorFor[d] = v;
            }
            else extra.Add(new DriverRow { Group = "Other updates", Name = v.Title, Vendor = v, IsSelected = v.IsSelected && v.CanInstall, Recommended = v.IsSelected && v.CanInstall });
        }
        foreach (var u in wu)
        {
            if(u.Warning.StartsWith("Blocked by"))continue;
            if (u.Status is "Not needed" or "Up to date") continue;
            if (u.Device.Length > 0 && byName.TryGetValue(u.Device, out var d))
            {
                if (vendorFor.ContainsKey(d)) continue;
                bool ext = u.Class.Equals("Extension", StringComparison.OrdinalIgnoreCase);
                // a real driver dated before the one the device already has is not an update
                if (!ext && d.Date is { } have0 && DateTime.TryParse(u.Date, out var offeredDate) && offeredDate.Date < have0.Date) continue;
                if (ext) {
                    extra.Add(new DriverRow {Group="Optional add-ons",Name=d.Name,Wu=u});
                    continue;
                }
                if (!wuFor.TryGetValue(d, out var have) || (u.OfferedVersion ?? new Version()) > (have.OfferedVersion ?? new Version())) wuFor[d] = u;
            }
            else if (u.Device.Length == 0 && u.HardwareId.Length == 0 && !u.Class.Equals("Extension",StringComparison.OrdinalIgnoreCase))
                extra.Add(new DriverRow { Group = "Other updates", Name = u.Title, Wu = u, IsSelected = u.IsSelected, Recommended = u.IsSelected });
        }

        var blocked=wu.Where(u=>u.Warning.StartsWith("Blocked by")).Select(u=>u.Device).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unavailable=asus.Concat(nv!=null?new[]{nv}:Array.Empty<VendorDriver>()).Where(v=>!v.CanInstall&&v.State=="Update").Select(v=>v.Device).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<DriverRow>();
        foreach (var d in hw)
        {
            vendorFor.TryGetValue(d, out var v);
            wuFor.TryGetValue(d, out var u);
            bool sel = v != null ? v.IsSelected && v.CanInstall : u != null && u.IsSelected;
            rows.Add(new DriverRow { Group = d.Group, Name = d.Name, Hw = d, CheckState=blocked.Contains(d.Name)?"Update held":unavailable.Contains(d.Name)?"Manual update":notes.Count>0?"Check incomplete":"Up to date", Vendor = v, Wu = v == null ? u : null, IsSelected = sel, Recommended = sel });
        }
        rows.AddRange(extra);
        rows = rows.OrderByDescending(r => r.HasOffer && r.IsSelected).ThenByDescending(r => r.HasProblem).ThenByDescending(r => r.HasOffer).ToList();
        return (rows, notes);
    }

    private static async Task<T?> Safe<T>(Task<T> t, string who, List<string> notes) where T : class?
    {
        try { return await t; }
        catch (Exception ex) { lock (notes) notes.Add($"{who}: {ex.Message}"); return null; }
    }
}
