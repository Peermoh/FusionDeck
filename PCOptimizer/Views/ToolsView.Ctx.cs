using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>Right-click menu tab: the FusionDeck menu's actions as a tidy grid of switch rows, grouped by where they appear.</summary>
public partial class ToolsView
{
    private readonly List<CheckBox> _shellBoxes = new();
    private readonly Dictionary<CheckBox, Border> _shellRows = new();

    private static readonly string[] DesktopActions = { "clean", "dns", "gadget", "explorer", "open" };

    private static string ShellPicture(string id) => id switch
    {
        "shred" => "trash", "vault" => "lock", "hash" => "check", "scan" => "shield", "net" => "globe",
        "clean" => "spark", "dns" => "signal", "gadget" => "monitor", "explorer" => "restore", "open" => "home", _ => "apps",
    };

    /// <summary>Two groups (files and folders · desktop and folder background), each a 3-column grid of switch rows.</summary>
    private void BuildShellItems()
    {
        ShellItems.Children.Clear();
        _shellBoxes.Clear(); _shellRows.Clear();
        ShellOnIcon.Content = ListUi.Glass("apps", 34);
        var groups = new[]
        {
            ("WHEN YOU RIGHT-CLICK FILES AND FOLDERS", ShellMenu.All.Where(i => !DesktopActions.Contains(i.Id)).ToList()),
            ("WHEN YOU RIGHT-CLICK THE DESKTOP OR A FOLDER'S BACKGROUND", ShellMenu.All.Where(i => DesktopActions.Contains(i.Id)).ToList()),
        };
        foreach (var (title, items) in groups)
        {
            if (items.Count == 0) continue;
            var head = ListUi.ColumnTitle(title);
            head.Margin = new Thickness(4, 12, 0, 6);
            ShellItems.Children.Add(head);
            var grid = new UniformGrid { Columns = 3 };
            foreach (var it in items) grid.Children.Add(ShellRow(it));
            ShellItems.Children.Add(grid);
        }
        ShellItems.Children.Add(new TextBlock
        {
            Text = "Switch the actions you want, then press Save menu. Nothing changes in Explorer until you save.",
            Style = (Style)FindResource("Sub"), Margin = new Thickness(4, 8, 0, 0),
        });
    }

    private Border ShellRow(ShellMenu.Item it)
    {
        var box = new CheckBox { Tag = it.Id, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), ToolTip = it.Help };
        System.Windows.Automation.AutomationProperties.SetName(box, it.Text);
        box.Click += (_, _) => PaintShellRows();
        DockPanel.SetDock(box, Dock.Right);
        var pic = ListUi.Glass(ShellPicture(it.Id), 30);
        pic.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(pic, Dock.Left);
        var name = new TextBlock { Text = it.Text, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var help = new TextBlock { Text = it.Help, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, Margin = new Thickness(0, 2, 0, 0) };
        help.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name); text.Children.Add(help);
        var dock = new DockPanel();
        dock.Children.Add(box); dock.Children.Add(pic); dock.Children.Add(text);
        var row = new Border { Child = dock, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 8, 8), ToolTip = it.Help };
        _shellBoxes.Add(box); _shellRows[box] = row;
        return row;
    }

    /// <summary>Switched-on actions and the master switch get the green "active" look; the master row also shows an On/Off pill.</summary>
    private void PaintShellRows()
    {
        foreach (var (box, row) in _shellRows) Wash(row, box.IsChecked == true && box.IsEnabled);
        bool on = ShellOn.IsChecked == true;
        Wash(ShellOnRow, on);
        ShellOnPill.Child = ListUi.Pill(on ? $"On · {_shellBoxes.Count(b => b.IsChecked == true)} actions" : "Off", on ? ListUi.Tone.Good : ListUi.Tone.Neutral);
        ShellOnPill.VerticalAlignment = VerticalAlignment.Center;
    }
}
