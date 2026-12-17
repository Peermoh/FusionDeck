using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class CleanerView : UserControl
{
    private List<JunkCategory> _categories = new();
    public CleanerView()
    {
        InitializeComponent();
        Loaded+=(_,_)=>{JunkReport.Changed+=Display;Display();};
        Unloaded+=(_,_)=>JunkReport.Changed-=Display;
    }
    private void Display()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(Display);return; }
        bool busy=JunkReport.Busy;
        ScanBtn.IsEnabled=List.IsEnabled=!busy;
        CleanBtn.IsEnabled=!busy && JunkReport.Current!=null && JunkReport.Error=="";
        Status.Text=busy ? JunkReport.Progress : JunkReport.Error.Length>0 ? JunkReport.Error :
            JunkReport.Current==null ? "Automatic scanning is off. Choose Refresh scan to start." : $"Last scan {JunkReport.Completed:g}  ·  Largest files first";
        if (JunkReport.Current is not {} data) {Summary.Text=busy?"Checking temporary files…":"No report yet";return;}
        if (busy) return;
        var name=(List.SelectedItem as JunkCategory)?.Name;
        _categories=data;
        Summary.Text=$"{Format.Bytes(data.Sum(c=>c.SizeBytes))}  ·  {data.Sum(c=>(long)c.FileCount):N0} items across {data.Count} categories";
        List.ItemsSource=data.OrderByDescending(c=>c.SizeBytes).ToList();
        List.SelectedItem=data.FirstOrDefault(c=>c.Name==name) ?? data.Where(c=>!c.IsRecycleBin).MaxBy(c=>c.SizeBytes);
        ShowFiles();
    }
    private void Choose(object sender,SelectionChangedEventArgs e)=>ShowFiles();
    private void ShowFiles()
    {
        if(Files==null)return;
        var c=List.SelectedItem as JunkCategory;
        Files.ItemsSource=c?.Preview;
        PreviewTitle.Text=c==null?"Select a category":c.IsRecycleBin?"Recycle Bin  ·  Windows reports totals only. Emptying it removes all current items.":
            $"{c.Name}  ·  {c.FileCount:N0} files  ·  {Format.Bytes(c.SizeBytes)}";
    }
    private async void Scan_Click(object sender,RoutedEventArgs e)=>await JunkReport.Get(true);
    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var selected = _categories.Where(c => c.IsSelected && c.SizeBytes > 0).ToList();
        if (selected.Count == 0) { Status.Text = "Nothing selected to clean."; return; }
        long size = selected.Sum(c => c.SizeBytes);
        var text = $"Delete {Format.Bytes(size)} from {selected.Count} categories?\n\n" +
                   string.Join("\n", selected.Select(c => $"• {c.Name}  ({Format.Bytes(c.SizeBytes)})")) +
                   "\n\nTip: close your browsers first so their caches can be fully cleared.";
        if(selected.Any(c=>c.IsRecycleBin)) text+="\n\nThis permanently empties the entire Recycle Bin, including new items since the scan.";
        if (SkinDialog.Show(text, "Confirm cleaning", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var result=await JunkReport.Clean(selected);
        Status.Text=result==null ? "Report changed or cleanup incomplete. Refresh before retrying." :
            $"Freed {Format.Bytes(result.BytesFreed)} · {result.FilesDeleted:N0} removed · {result.FilesSkipped:N0} skipped";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var c in _categories) c.IsSelected = true; }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var c in _categories) c.IsSelected = false; }
}
