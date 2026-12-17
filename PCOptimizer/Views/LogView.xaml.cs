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
}
