using System.Windows;

namespace PCOptimizer.Windows;

/// <summary>Shows a new vault's recovery key with Copy and Save buttons; Close unlocks once the user confirms they saved it.</summary>
public partial class RecoveryKeyWindow : Window
{
    private readonly Func<bool> _save;
    private bool _clipboardHasKey;

    public RecoveryKeyWindow(string key, string info, Func<bool> save)
    {
        InitializeComponent();
        _save = save;
        KeyBox.Text = key;
        Info.Text = info;
        Closing += (_, e) =>
        {
            if (!SavedBox.IsChecked == true && SkinDialog.Show(this, "You haven't confirmed you saved the recovery key. Without it, a forgotten password means the files are lost.\n\nClose anyway?",
                    "Recovery key", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
            // don't leave the master key on the clipboard
            if (!e.Cancel && _clipboardHasKey) try { if (Clipboard.GetText() == KeyBox.Text) Clipboard.Clear(); } catch { }
        };
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(KeyBox.Text); _clipboardHasKey = true; Done.Text = "✔ Copied. Paste it into your password manager – the clipboard is cleared when you close this window."; }
        catch (Exception ex) { Done.Text = "Couldn't copy (" + ex.Message + ") – select the key and press Ctrl+C."; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_save()) { Done.Text = "✔ Saved to a file."; SavedBox.IsChecked = true; CloseBtn.IsEnabled = true; }
    }

    private void Saved_Click(object sender, RoutedEventArgs e) => CloseBtn.IsEnabled = SavedBox.IsChecked == true;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
