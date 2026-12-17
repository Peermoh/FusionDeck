using System.Windows;

namespace PCOptimizer.Windows;

/// <summary>Password / text prompt. Mode "new password" asks twice and enforces a minimum length.</summary>
public partial class InputDialog : Window
{
    public enum Kind { Password, NewPassword, Text }
    private readonly Kind _kind;
    public string Value { get; private set; } = "";

    private InputDialog(string title, string prompt, Kind kind)
    {
        InitializeComponent();
        Title = title;
        Prompt.Text = prompt;
        _kind = kind;
        if (kind == Kind.Text) { Pw.Visibility = Visibility.Collapsed; Plain.Visibility = Visibility.Visible; }
        if (kind == Kind.NewPassword) { Pw2.Visibility = Visibility.Visible; Pw2.ToolTip = "Type it again"; }
        Loaded += (_, _) => (kind == Kind.Text ? (UIElement)Plain : Pw).Focus();
    }

    public static string? Ask(Window? owner, string title, string prompt, Kind kind = Kind.Password, bool topmost = false)
    {
        var d = new InputDialog(title, prompt, kind) { Topmost = topmost };
        if (topmost) d.Loaded += (_, _) => d.Activate();
        if (owner is { IsVisible: true }) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d.ShowDialog() == true ? d.Value : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string v = _kind == Kind.Text ? Plain.Text.Trim() : Pw.Password;
        if (_kind == Kind.NewPassword)
        {
            if (v.Length < 8) { ShowError("Use at least 8 characters."); return; }
            if (v != Pw2.Password) { ShowError("The two passwords don't match."); return; }
        }
        if (v.Length == 0) { ShowError("Please enter a value."); return; }
        Value = v;
        DialogResult = true;
    }

    private void ShowError(string text) { Error.Text = text; Error.Visibility = Visibility.Visible; }
}
