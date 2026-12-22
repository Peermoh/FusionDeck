using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class LogView : UserControl
{
    public LogView()
    {
        InitializeComponent();
        List.ItemsSource = ActivityLog.Entries;
    }

    private void Export_Click(object sender, System.Windows.RoutedEventArgs e) =>
        Helpers.ReportExport.Export(System.Windows.Window.GetWindow(this), "Activity log", List);

    private void OpenFolder_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{AppSettings.Folder}\"") { UseShellExecute = true }); }
        catch (Exception ex) { SkinDialog.Show("Couldn't open the folder: " + ex.Message, "Activity log"); }
    }
}
