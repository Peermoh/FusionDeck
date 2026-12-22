using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class SelfTestView : UserControl
{
    private readonly ObservableCollection<CheckResult> _results = new();

    public SelfTestView()
    {
        InitializeComponent();
        List.ItemsSource = _results;
        // the Detail column wraps inside the ListBox width
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        RunBtn.IsEnabled = CopyBtn.IsEnabled = SaveBtn.IsEnabled = false;
        _results.Clear();
        Status.Text = "Running checks…";
        EmptyHint.Visibility = Visibility.Collapsed;
        await SelfTest.RunAsync(new Progress<CheckResult>(r => _results.Add(r)));
        int fail = _results.Count(r => r.State == CheckState.Fail), warn = _results.Count(r => r.State == CheckState.Warn);
        Status.Text = $"Done: {_results.Count} checks, {fail} failed, {warn} warnings. Press Copy report to share it with support.";
        ActivityLog.Add("Self-test", $"{_results.Count} checks, {fail} failed, {warn} warnings");
        RunBtn.IsEnabled = CopyBtn.IsEnabled = SaveBtn.IsEnabled = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(SelfTest.Report(_results)); Status.Text = "Report copied – paste it into your chat."; }
        catch (Exception ex) { Status.Text = "Couldn't copy: " + ex.Message; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { FileName = $"PCOptimizer-selftest-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "Text file (*.txt)|*.txt" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        System.IO.File.WriteAllText(dlg.FileName, SelfTest.Report(_results));
        Status.Text = "Saved " + dlg.FileName;
    }
}
