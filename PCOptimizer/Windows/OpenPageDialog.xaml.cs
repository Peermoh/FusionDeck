using System.Windows;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

/// <summary>
/// "Go to this browser page" helper: shows the address with a Copy button and an Open-browser button.
/// Browsers won't open their own pages (chrome://…) when another program asks, so the person pastes it.
/// Not modal: it can stay open next to the browser while they follow the steps.
/// </summary>
public partial class OpenPageDialog : Window
{
    private readonly string? _exe;
    private readonly Action? _extra;
    private readonly string? _extraDone;

    public OpenPageDialog(string title, string intro, string browser, string? exe, string address, string steps,
                          string? note = null, string? extraLabel = null, Action? extra = null, string? extraDone = null)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Intro.Text = intro;
        Address.Text = address;
        Steps.Text = steps;
        Note.Text = note ?? "";
        _exe = exe;
        OpenBtn.Content = exe != null ? $"Open {browser}" : $"{browser} wasn't found – open it yourself";
        OpenBtn.IsEnabled = exe != null;
        if (extraLabel != null && extra != null) { ExtraBtn.Content = extraLabel; ExtraBtn.Visibility = Visibility.Visible; _extra = extra; _extraDone = extraDone; }
        Loaded += (_, _) => { Address.Focus(); Address.SelectAll(); };
    }

    private void Copy_Click(object s, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Address.Text); CopyBtn.Content = "✓ Copied"; Note.Text = "Copied – now click the browser's address bar, press Ctrl+V and Enter."; }
        catch (Exception ex) { Note.Text = "Couldn't copy: " + ex.Message + " – select the address and press Ctrl+C."; }
    }

    private void Open_Click(object s, RoutedEventArgs e)
    {
        if (_exe == null) return;
        try
        {
            Clipboard.SetText(Address.Text);
            CopyBtn.Content = "✓ Copied";
            UserLaunch.Program(_exe, $"\"{Address.Text}\""); // as the normal user, not as administrator
            Note.Text = "Opening… the address is copied: click the address bar, press Ctrl+V and Enter.";
        }
        catch (Exception ex) { Note.Text = "Couldn't open it: " + ex.Message; }
    }

    private void Extra_Click(object s, RoutedEventArgs e)
    {
        try { _extra?.Invoke(); CopyBtn.Content = "Copy address"; if (_extraDone != null) Note.Text = _extraDone; }
        catch (Exception ex) { Note.Text = ex.Message; }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
