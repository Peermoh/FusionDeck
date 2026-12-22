using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class CleanerView : UserControl
{
    private List<JunkCategory> _categories = new();
    private IReadOnlyList<string> _skipped = Array.Empty<string>();
    private readonly SortHeads _sort;
    public CleanerView()
    {
        InitializeComponent();
        _sort = new SortHeads("size", true, HeadName, HeadSize);
        Loaded+=(_,_)=>{JunkReport.Changed+=Display;Display();};
        List.SelectionChanged+=(_,_)=>{ if(List.SelectedItem is JunkCategory c) SortFiles(c); };
        Unloaded+=(_,_)=>JunkReport.Changed-=Display;
    }
    private void Display()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(Display);return; }
        bool busy=JunkReport.Busy;
        ScanBtn.IsEnabled=List.IsEnabled=SelectAllBtn.IsEnabled=SelectNoneBtn.IsEnabled=!busy; // no ticking while scanning or cleaning
        CleanBtn.IsEnabled=!busy && JunkReport.Current!=null && JunkReport.Error=="";
        Status.Text=busy ? JunkReport.Progress : JunkReport.Error.Length>0 ? JunkReport.Error :
            JunkReport.Current==null ? "Automatic scanning is off. Choose Scan again to start." : $"Last scan {JunkReport.Completed:g}  ·  Open a category to choose single files";
        if (JunkReport.Current is not {} data) {Summary.Text=busy?"Checking temporary files…":"No report yet";FoundTotal.Text="–";return;}
        if (busy) return;
        var name=(List.SelectedItem as JunkCategory)?.Name;
        _categories=data;UpdateSelection();
        FoundTotal.Text=Format.Bytes(data.Sum(c=>c.SizeBytes));
        Summary.Text=$"{data.Sum(c=>(long)c.FileCount):N0} items in {data.Count} categories";
        Present(name ?? data.Where(c=>!c.IsRecycleBin&&c.SizeBytes>0).MaxBy(c=>c.SizeBytes)?.Name);
    }
    /// <summary>Lists the categories in the chosen order and re-opens the one that was open (by name).</summary>
    private void Present(string? open)
    {
        List.ItemsSource=(_sort.Key=="name"
            ? _sort.Apply(_categories,c=>c.Name,StringComparer.CurrentCultureIgnoreCase)
            : _sort.Apply(_categories,c=>c.SizeBytes)).ToList();
        List.SelectedItem=_categories.FirstOrDefault(c=>c.Name==open);
        if(List.SelectedItem is JunkCategory c) SortFiles(c);
    }
    private void SortJunk_Click(object sender,RoutedEventArgs e){
        _sort.Click(sender,firstDescending:(sender as FrameworkElement)?.Tag as string=="size");
        Present((List.SelectedItem as JunkCategory)?.Name);
    }
    /// <summary>Totals of what is chosen: whole categories count all their files, partly ticked ones only the ticked files.</summary>
    private void UpdateSelection(){
        var sum=_categories.Sum(x=>x.SizeBytes);
        var chosen=_categories.Where(x=>x.IsSelected && x.ChosenBytes>0).ToList();
        var bytes=chosen.Sum(x=>x.ChosenBytes);
        var files=chosen.Sum(x=>(long)x.ChosenCount);
        SelectionTotal.Text=chosen.Count==0?"Nothing selected":$"{Format.Bytes(bytes)}  ·  {files:N0} files from {chosen.Count} of {_categories.Count} categories";
        Share.Value=sum>0?100d*bytes/sum:0;
        CleanBtn.Content=bytes>0?$"Clean {Format.Bytes(bytes)}":"Clean selected";
        CleanBtn.IsEnabled=!JunkReport.Busy && JunkReport.Current!=null && JunkReport.Error=="" && bytes>0;
    }
    /// <summary>The chevron on a row: open that category's files right under it, or close them again (the row tick is left as it is).</summary>
    private void ShowFiles_Click(object sender,RoutedEventArgs e){
        if(sender is not FrameworkElement {DataContext:JunkCategory c})return;
        List.SelectedItem=ReferenceEquals(List.SelectedItem,c)?null:c;
        if(List.SelectedItem!=null)List.ScrollIntoView(c);
        e.Handled=true;
    }
    private async void Scan_Click(object sender,RoutedEventArgs e){ _skipped=Array.Empty<string>(); SkippedBtn.Visibility=Visibility.Collapsed; await JunkReport.Get(true); }
    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var selected = _categories.Where(c => c.IsSelected && c.ChosenBytes > 0).ToList();
        if (selected.Count == 0) { Status.Text = "Nothing selected to clean."; return; }
        long size = selected.Sum(c => c.ChosenBytes);
        if (SkinDialog.Show(Window.GetWindow(this), ConfirmText(selected, size), "Confirm cleaning", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _skipped = Array.Empty<string>(); SkippedBtn.Visibility = Visibility.Collapsed;
        var result=await JunkReport.Clean(selected);
        if (result == null) { Status.Text = "Report changed or cleanup incomplete. Refresh before retrying."; return; }
        _skipped = result.Skipped ?? Array.Empty<string>();
        Status.Text = $"Freed {Format.Bytes(result.BytesFreed)} · {result.FilesDeleted:N0} removed" +
                      (result.FilesSkipped > 0 ? $" · {result.FilesSkipped:N0} left in place ({SkipSummary(_skipped)})" : "");
        SkippedBtn.Visibility = _skipped.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) { if (JunkReport.Busy) return; foreach (var c in _categories) c.IsSelected = true; UpdateSelection(); }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { if (JunkReport.Busy) return; foreach (var c in _categories) c.IsSelected = false; UpdateSelection(); }
}
